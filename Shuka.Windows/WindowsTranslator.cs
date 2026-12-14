using System.Text.RegularExpressions;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka;

/// <summary>
/// Routes translation calls to the appropriate engine with automatic failover:
///
/// 1. Default (Google):
///    Uses fast HttpClient scraper. If rate-limited (429/CAPTCHA or untranslated Chinese),
///    marks Google as rate-limited with a cooldown and automatically falls back to
///    Browser Translate (Playwright).
/// 2. Second-line fallback (Browser Translate / Playwright):
///    Uses bundled Chromium on translate.google.com (immune to scraper 429s).
/// 3. Last-resort fallback (Local AI · Qwen2.5 GGUF):
///    100% offline on-device translation.
///    If the model (~468MB) is NOT installed, throws LocalAiNotInstalledException so the UI
///    can guide the user to download the configuration or exit cleanly.
/// </summary>
internal sealed class WindowsTranslator : ITextTranslator, IAsyncDisposable
{
    private readonly TranslatorSettings    _settings;
    private readonly Translator            _google;
    private readonly object                _engineLock = new();
    private          LocalLlamaTranslator? _localLlama;
    private          PlaywrightTranslator? _playwright;
    private          bool                  _disposed;

    // Google scraper rate limit & single-probe tracking
    private bool     _googleRateLimited;
    private DateTime _googleRateLimitReset = DateTime.MinValue;
    private readonly object _rateLimitLock = new();
    private bool     _isProbingGoogle;

    private static readonly Regex SignificantChineseRegex =
        new(@"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]{8,}", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private static readonly Regex AnyChineseRegex =
        new(@"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    public WindowsTranslator(TranslatorSettings settings, Translator googleFallback)
    {
        _settings = settings;
        _google   = googleFallback;
    }

    /// <summary>Only the Google free-scraper engine is subject to the scraper rate limit.
    /// Browser Translate (Playwright) and Local AI map to the core <c>Free</c> provider but do
    /// not use the Google scraper, so Google's cooldown must not throttle them.</summary>
    public bool IsRateLimited =>
        _settings.Engine == TranslatorEngine.Google && IsGoogleRateLimited;

    public bool IsGoogleRateLimited
    {
        get
        {
            lock (_rateLimitLock)
            {
                return _googleRateLimited && DateTime.UtcNow < _googleRateLimitReset;
            }
        }
    }

    public void MarkGoogleRateLimited(TimeSpan? duration = null)
    {
        lock (_rateLimitLock)
        {
            _googleRateLimited = true;
            _googleRateLimitReset = DateTime.UtcNow + (duration ?? TimeSpan.FromMinutes(20));
        }
    }

    public void ClearGoogleRateLimit()
    {
        lock (_rateLimitLock)
        {
            _googleRateLimited = false;
            _googleRateLimitReset = DateTime.MinValue;
            _isProbingGoogle = false;
        }
    }

    public LocalLlamaTranslator LocalLlama
    {
        get
        {
            lock (_engineLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _localLlama ??= new LocalLlamaTranslator();
            }
        }
    }

    public PlaywrightTranslator PwTranslate
    {
        get
        {
            lock (_engineLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _playwright ??= new PlaywrightTranslator();
            }
        }
    }

    public async Task<string> Translate(string text, Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (!AnyChineseRegex.IsMatch(text)) return text;

        switch (_settings.Engine)
        {
            case TranslatorEngine.LocalLlama:
                return await TranslateViaLocalLlamaWithFallbacks(text, log, ct);

            case TranslatorEngine.PlaywrightTranslate:
                return await TranslateViaPlaywrightWithFallbacks(text, log, ct);

            case TranslatorEngine.Auto:
            case TranslatorEngine.DeepL:
            case TranslatorEngine.Azure:
            case TranslatorEngine.OpenAI:
            case TranslatorEngine.Claude:
            case TranslatorEngine.Gemini:
                return await TranslateViaCoreWithFallbacks(text, log, ct);

            default: // Google
                return await TranslateViaGoogleWithFallbacks(text, log, ct);
        }
    }

    /// <summary>
    /// BYOK path: routes through the core <see cref="Shuka.Core.Translator"/>, which tries the
    /// user-configured keyed provider first and only falls back to the free scrapers when the
    /// key is absent, rejected, or rate-limited. Keyed providers rate-limit by request rate
    /// (they return HTTP 429 under burst), so this call is never gated behind the Windows-level
    /// Google circuit breaker — the core owns the keyed retry/backoff/cooldown logic.
    /// </summary>
    private async Task<string> TranslateViaCoreWithFallbacks(string text, Action<string>? log, CancellationToken ct)
    {
        try
        {
            string res = await _google.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, res))
                return res;
            log?.Invoke("[Keyed provider / free scrapers returned untranslated text — falling back to Browser Translate]");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Invoke($"[Keyed translation failed: {ex.Message} — falling back to Browser Translate]");
        }

        // Fallback to Browser Translate (Playwright)
        try
        {
            string pwRes = await PwTranslate.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, pwRes))
                return pwRes;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Invoke($"[Browser Translate failed: {ex.Message}]");
        }

        // Last-resort fallback: Local AI (Qwen2.5)
        return await TranslateViaLocalLlamaOrThrow(text, log, ct);
    }

    private async Task<string> TranslateViaGoogleWithFallbacks(string text, Action<string>? log, CancellationToken ct)
    {
        // 1. Google Circuit Breaker & Single-Probe Recovery
        bool canTryGoogle = false;
        bool isProbe = false;

        lock (_rateLimitLock)
        {
            if (!_googleRateLimited)
            {
                canTryGoogle = true;
            }
            else if (DateTime.UtcNow >= _googleRateLimitReset)
            {
                // 20-min cooldown expired: elect 1 request as single probe
                if (!_isProbingGoogle)
                {
                    _isProbingGoogle = true;
                    isProbe = true;
                    canTryGoogle = true;
                }
            }
        }

        if (canTryGoogle)
        {
            if (isProbe)
            {
                log?.Invoke("[Google cooldown expired — probing with 1 chunk to verify scraper recovery...]");
            }

            try
            {
                string res = await _google.Translate(text, log, ct);
                if (!IsUntranslatedChinese(text, res))
                {
                    if (isProbe)
                    {
                        log?.Invoke("[Google scraper probe succeeded! Google Translate is primary again]");
                        ClearGoogleRateLimit();
                    }
                    return res;
                }

                // If result is untranslated Chinese, Google returned chunk (rate-limited / bot blocked)
                MarkGoogleRateLimited();
                log?.Invoke("[Google API rate limit / block detected — auto-falling back to Browser Translate]");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                MarkGoogleRateLimited();
                log?.Invoke($"[Google API failed: {ex.Message} — auto-falling back to Browser Translate]");
            }
            finally
            {
                if (isProbe)
                {
                    lock (_rateLimitLock)
                    {
                        _isProbingGoogle = false;
                        if (_googleRateLimited)
                        {
                            _googleRateLimitReset = DateTime.UtcNow + TimeSpan.FromMinutes(20);
                            log?.Invoke("[Google scraper probe did not succeed — remaining on Browser Translate for another 20 minutes]");
                        }
                    }
                }
            }
        }
        else
        {
            TimeSpan rem;
            lock (_rateLimitLock) { rem = _googleRateLimitReset - DateTime.UtcNow; }
            int remMins = Math.Max(1, (int)Math.Ceiling(rem.TotalMinutes));
            log?.Invoke($"[Google cooldown active ({remMins}m remaining) — routing directly to Browser Translate]");
        }

        // 2. Auto-fallback to Browser Translate (Playwright)
        try
        {
            string pwRes = await PwTranslate.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, pwRes))
            {
                return pwRes;
            }
            log?.Invoke("[Browser Translate incomplete or returned untranslated text]");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Invoke($"[Browser Translate failed: {ex.Message}]");
        }

        // 3. Last-resort fallback: Local AI (Qwen2.5)
        return await TranslateViaLocalLlamaOrThrow(text, log, ct);
    }

    private async Task<string> TranslateViaPlaywrightWithFallbacks(string text, Action<string>? log, CancellationToken ct)
    {
        try
        {
            string pwRes = await PwTranslate.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, pwRes))
            {
                return pwRes;
            }
            log?.Invoke("[Browser Translate incomplete or returned untranslated text]");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Invoke($"[Browser Translate failed: {ex.Message}]");
        }

        // If Browser Translate failed, try Google if not rate-limited
        if (!IsGoogleRateLimited)
        {
            try
            {
                string res = await _google.Translate(text, log, ct);
                if (!IsUntranslatedChinese(text, res))
                    return res;
                MarkGoogleRateLimited();
            }
            catch (OperationCanceledException) { throw; }
            catch { MarkGoogleRateLimited(); }
        }

        // Last resort: Local AI
        return await TranslateViaLocalLlamaOrThrow(text, log, ct);
    }

    private async Task<string> TranslateViaLocalLlamaWithFallbacks(string text, Action<string>? log, CancellationToken ct)
    {
        if (!LocalLlama.IsModelDownloaded())
        {
            log?.Invoke("[Local AI selected but model is not installed]");
            throw new LocalAiNotInstalledException();
        }

        try
        {
            string localRes = await LocalLlama.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, localRes))
                return localRes;
            log?.Invoke("[Local AI returned untranslated text — falling back to Browser Translate]");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Invoke($"[Local AI failed: {ex.Message} — falling back to Browser Translate]");
        }

        // Fallback to Browser Translate
        try
        {
            string pwRes = await PwTranslate.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, pwRes))
                return pwRes;
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        // Fallback to Google if not rate limited
        if (!IsGoogleRateLimited)
        {
            try
            {
                string res = await _google.Translate(text, log, ct);
                if (!IsUntranslatedChinese(text, res))
                    return res;
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        throw new Exception("All translation engines (Local AI, Browser Translate, Google) failed.");
    }

    private async Task<string> TranslateViaLocalLlamaOrThrow(string text, Action<string>? log, CancellationToken ct)
    {
        if (!LocalLlama.IsModelDownloaded())
        {
            log?.Invoke("[Offline Local AI fallback required, but model is not installed]");
            throw new LocalAiNotInstalledException();
        }

        log?.Invoke("[Falling back to Local AI · Qwen2.5 (offline)]");
        try
        {
            string localRes = await LocalLlama.Translate(text, log, ct);
            if (!IsUntranslatedChinese(text, localRes))
            {
                return localRes;
            }
            throw new Exception("Local AI completed inference but output contained untranslated Chinese text.");
        }
        catch (OperationCanceledException) { throw; }
        catch (LocalAiNotInstalledException) { throw; }
        catch (Exception ex)
        {
            throw new Exception($"All translation engines failed. Local AI error: {ex.Message}", ex);
        }
    }

    public static bool IsUntranslatedChinese(string original, string result) =>
        Translator.IsUntranslatedChinese(original, result);

    /// <summary>Drop cached engine instances so they re-initialise with new settings.</summary>
    public async Task ReloadEnginesAsync()
    {
        ClearGoogleRateLimit();

        LocalLlamaTranslator? oldLlama;
        PlaywrightTranslator? oldPw;
        lock (_engineLock)
        {
            oldLlama = _localLlama;
            _localLlama = null;
            oldPw = _playwright;
            _playwright = null;
        }

        oldLlama?.Dispose();
        if (oldPw != null)
        {
            try { await oldPw.DisposeAsync(); } catch { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        LocalLlamaTranslator? oldLlama;
        PlaywrightTranslator? oldPw;
        lock (_engineLock)
        {
            if (_disposed) return;
            _disposed = true;
            oldLlama = _localLlama;
            _localLlama = null;
            oldPw = _playwright;
            _playwright = null;
        }

        oldLlama?.Dispose();
        if (oldPw != null)
            await oldPw.DisposeAsync();
    }
}
