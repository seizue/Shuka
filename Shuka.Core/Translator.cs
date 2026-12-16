using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shuka.Core.Adapters;

namespace Shuka.Core;

/// <summary>
/// Which translation backend to use. <see cref="Auto"/> prefers a user-supplied keyed
/// provider when one is configured, otherwise falls back to the free scrapers.
/// </summary>
public enum TranslationEngine
{
    Auto,
    DeepL,
    Azure,
    OpenAI,
    Claude,
    Gemini,
    Free
}

public class Translator : ITextTranslator, IDisposable
{
    private readonly HttpClient _http;

    // Yandex.Translate (via the GTranslate library) is an independent free backend used behind
    // Bing. The translator holds a shared HttpClient and is created once, then disposed with us.
    private readonly object _yandexLock = new();
    private GTranslate.Translators.YandexTranslator? _yandex;

    /// <summary>True only when the free scrapers are in use and Google is cooling down.
    /// A user-configured keyed provider (DeepL / Azure) has its own quota, so Google's
    /// cooldown must not throttle the pipeline while one is active.</summary>
    public bool IsRateLimited => _state.ActiveEngine == TranslationEngine.Free && _state.IsGoogleRateLimited;

    // The cross-chapter rate-limit/circuit-breaker state, BYOK configuration and cached
    // Bing session live on this object. Every Translator shares TranslationState.Shared by
    // default (preserving the previous process-wide static behaviour) but a caller can inject
    // its own instance for isolation/testing.
    private readonly TranslationState _state;

    // 800 chars — comfortable chunk size
    private const int ChunkSize = 800;

    private static readonly Regex SignificantChineseRegex =
        new(@"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]{8,}", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private static readonly Regex AnyChineseRegex =
        new(@"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    // ── Process-wide state compatibility shims ────────────────────────────────
    // The real logic lives on TranslationState (held per Translator in _state). These
    // public static members are retained so external callers (Android / Windows) keep
    // compiling and continue to drive the one shared TranslationState.Shared instance.

    /// <summary>See <see cref="TranslationState.IsGoogleRateLimited"/>.</summary>
    public static bool IsGoogleRateLimited => TranslationState.Shared.IsGoogleRateLimited;

    public static void MarkGoogleRateLimited(TimeSpan? duration = null)
        => TranslationState.Shared.MarkGoogleRateLimited(duration);

    public static void ClearGoogleRateLimit() => TranslationState.Shared.ClearGoogleRateLimit();

    public static bool IsBingRateLimited => TranslationState.Shared.IsBingRateLimited;

    public static void MarkBingRateLimited(TimeSpan? duration = null)
        => TranslationState.Shared.MarkBingRateLimited(duration);

    public static void ClearBingRateLimit() => TranslationState.Shared.ClearBingRateLimit();

    public static bool IsMyMemoryExhausted => TranslationState.Shared.IsMyMemoryExhausted;

    public static void MarkMyMemoryExhausted(TimeSpan? duration = null)
        => TranslationState.Shared.MarkMyMemoryExhausted(duration);

    public static void ClearMyMemoryExhausted() => TranslationState.Shared.ClearMyMemoryExhausted();

    public static void ConfigureProviders(TranslationEngine engine,
        IReadOnlyDictionary<TranslationEngine, string> keys, string? azureRegion)
        => TranslationState.Shared.ConfigureProviders(engine, keys, azureRegion);

    /// <summary>Exponential backoff with jitter: ~1s, ~2s, ... (+ up to 500ms) so parallel
    /// chunks don't retry a rate-limited provider in lockstep.</summary>
    private static TimeSpan BackoffDelay(int attempt)
        => TimeSpan.FromSeconds(Math.Pow(2, attempt - 1) + Random.Shared.NextDouble() * 0.5);

    /// <summary>See <see cref="TranslationState.ActiveEngine"/>.</summary>
    public static TranslationEngine ActiveEngine => TranslationState.Shared.ActiveEngine;

    internal static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public static bool IsUntranslatedChinese(string original, string result)
    {
        if (string.IsNullOrWhiteSpace(result)) return true;
        if (!AnyChineseRegex.IsMatch(original)) return false;

        // If the translation resulted in the exact same text, it was echoed/untranslated
        if (string.Equals(result.Trim(), original.Trim(), StringComparison.Ordinal))
            return true;

        // If short text (e.g. title) still contains any Chinese characters
        if (original.Length < 30)
            return AnyChineseRegex.IsMatch(result);

        // Long body: a legitimate translation may keep a few Chinese proper nouns (short
        // bursts, e.g. personal/place names). Flag as untranslated only when a substantial
        // run of Chinese survives (an untouched clause/sentence) or the result is
        // overwhelmingly Chinese. A handful of preserved names must not sink an otherwise
        // good translation and force the chapter to fall back to the Chinese source.
        return SignificantChineseRegex.IsMatch(result) || IsPredominantlyChinese(result);
    }

    /// <summary>
    /// True when Han characters make up an overwhelming share of the text — the result is
    /// effectively still Chinese rather than a translation that kept a few names.
    /// </summary>
    private static bool IsPredominantlyChinese(string text)
    {
        if (text.Length == 0) return false;
        int han = CountHanCharacters(text);
        return (double)han / text.Length > 0.30;
    }

    /// <summary>Counts Han ideographs across the standard CJK blocks.</summary>
    private static int CountHanCharacters(string text)
    {
        int n = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if ((c >= 0x4e00 && c <= 0x9fff) ||
                (c >= 0x3400 && c <= 0x4dbf) ||
                (c >= 0xf900 && c <= 0xfaff))
            {
                n++;
            }
        }
        return n;
    }

    /// <summary>
    /// Checks whether a standalone text (e.g., a checkpointed chapter body where the original
    /// source text is unavailable) contains significant untranslated Chinese characters.
    /// </summary>
    public static bool ContainsUntranslatedChinese(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        int chineseCount = CountHanCharacters(text);

        // If there are 5 or more Chinese characters, it definitely contains untranslated Chinese
        if (chineseCount >= 5)
            return true;

        // Or if Chinese characters make up more than 5% of the string
        if (text.Length > 0 && (double)chineseCount / text.Length > 0.05)
            return true;

        return false;
    }

    /// <summary>
    /// Detects if an exception was caused by the OS terminating or aborting network sockets,
    /// which happens on Android when switching apps or entering battery power save (ECONNABORTED).
    /// </summary>
    public static bool IsConnectionAbortedByOs(Exception ex)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is System.Net.Sockets.SocketException se &&
                (se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionAborted ||
                 se.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionReset ||
                 se.NativeErrorCode == 103 || se.NativeErrorCode == 10053))
            {
                return true;
            }
            if (cur.Message.Contains("Software caused connection abort", StringComparison.OrdinalIgnoreCase) ||
                cur.Message.Contains("connection abort", StringComparison.OrdinalIgnoreCase) ||
                cur.Message.Contains("ECONNABORTED", StringComparison.OrdinalIgnoreCase) ||
                cur.Message.Contains("Socket closed", StringComparison.OrdinalIgnoreCase) ||
                cur.Message.Contains("Connection reset by peer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Recognises rate-limit / quota errors from any provider's exception message.</summary>
    private static bool IsRateLimitError(string message) =>
        message.Contains("429") ||
        message.Contains("403") ||
        message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("quota", StringComparison.OrdinalIgnoreCase);

    /// <summary>Human-readable cooldown for log messages ("20 minutes", "6 hours", "24 hours").</summary>
    private static string DescribeGoogleCooldown(TimeSpan t)
        => t.TotalMinutes < 60 ? $"{t.TotalMinutes:0} minutes" : $"{t.TotalHours:0.#} hours";

    public Translator(HttpClient http) : this(http, TranslationState.Shared) { }

    internal Translator(HttpClient http, TranslationState state)
    {
        _http = http;
        _state = state;
    }

    /// <summary>Releases the <see cref="HttpClient"/> this instance was constructed with. Only the
    /// owner of that client should dispose the translator (e.g. <see cref="BookService"/>).</summary>
    public void Dispose()
    {
        lock (_yandexLock)
        {
            _yandex?.Dispose();
            _yandex = null;
        }
        _http.Dispose();
    }

    /// <summary>
    /// Translates a short string (title, author name) with MyMemory first,
    /// then falls back to Google and Bing. MyMemory is preferred for short text
    /// because it requires no session setup and has no rate limits on short strings.
    /// </summary>
    public async Task<string> TranslateTitle(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (!AnyChineseRegex.IsMatch(text)) return text;

        // ── 0. User-configured keyed provider (DeepL / Azure) — preferred when set ──
        string? keyed = await TryKeyedProviderAsync(text, null, ct);
        if (keyed != null) return keyed;

        // ── 1. MyMemory — ideal for short strings (skipped when its quota is exhausted) ──
        if (!_state.IsMyMemoryExhausted)
        {
            try
            {
                string? mm = await CallMyMemory(text, ct);
                if (mm != null && !IsUntranslatedChinese(text, mm))
                    return mm;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* fall through */ }
        }

        // ── 2. Google GTX (skipped while Google is cooling down) ──────────────
        if (!_state.IsGoogleRateLimited)
        {
            try
            {
                string? g = text.Length > 400
                    ? await CallGooglePost(text, ct)
                    : await CallGoogleGtx(text, ct);
                if (g != null && !IsUntranslatedChinese(text, g))
                    return g;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* fall through */ }
        }

        // ── 3. Bing (skipped while Bing is cooling down) ──────────────────────
        if (!_state.IsBingRateLimited)
        {
            try
            {
                string? b = await CallBingTranslator(text, ct, "auto-detect");
                if (b != null && !IsUntranslatedChinese(text, b))
                    return b;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* fall through */ }
        }

        // All failed — return original
        return text;
    }

    /// <summary>Split text into chunks and translate them with adaptive concurrency.</summary>
    public async Task<string> Translate(string text, Action<string>? log = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (!AnyChineseRegex.IsMatch(text)) return text;

        // ── Build chunks ──────────────────────────────────────────────────────
        var chunks = BuildChunks(text);

        // ── Translate chunks with adaptive throttling ─────────────────────────
        // A keyed provider (DeepL / Azure) has its own quota, so Google's cooldown
        // must not force the whole pipeline into the 1-at-a-time throttled mode.
        bool throttled = _state.ActiveEngine == TranslationEngine.Free && _state.IsGoogleRateLimited;

        var tasks = chunks.Select(async (chunk, i) =>
        {
            // Pick semaphore based on rate-limit status (1 at a time when throttled, 3 when normal)
            var sem = throttled ? _state._throttledSem : _state._standardSem;
            await sem.WaitAsync(ct);
            try
            {
                return (i, text: await TranslateChunk(chunk, log, ct));
            }
            finally
            {
                try
                {
                    if (!ct.IsCancellationRequested)
                    {
                        int delayMs = throttled ? 1500 : 200;
                        await Task.Delay(delayMs, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch { }
                finally
                {
                    sem.Release();
                }
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks);
        return string.Join("\n", results.OrderBy(r => r.i).Select(r => r.text));
    }

    /// <summary>
    /// Splits <paramref name="text"/> into chunks of at most <paramref name="chunkSize"/>
    /// characters, packing whole lines where possible. A single line longer than the limit
    /// (a chapter that arrived with no paragraph breaks) is hard-split, so no chunk is ever
    /// sent to a provider above its payload limit.
    /// </summary>
    internal static List<string> BuildChunks(string text, int chunkSize = ChunkSize)
    {
        var chunks = new List<string>();
        var cur    = new StringBuilder(chunkSize + 200);

        foreach (var line in text.Split('\n'))
        {
            // Line-boundary packing cannot break a line bigger than the limit on its own,
            // so flush what is pending and hard-split the over-long line by character count.
            if (line.Length > chunkSize)
            {
                if (cur.Length > 0)
                {
                    chunks.Add(cur.ToString());
                    cur.Clear();
                }

                for (int pos = 0; pos < line.Length; pos += chunkSize)
                    chunks.Add(line.Substring(pos, Math.Min(chunkSize, line.Length - pos)));

                continue;
            }

            if (cur.Length + line.Length + 1 > chunkSize && cur.Length > 0)
            {
                chunks.Add(cur.ToString());
                cur.Clear();
            }
            if (cur.Length > 0) cur.Append('\n');
            cur.Append(line);
        }
        if (cur.Length > 0) chunks.Add(cur.ToString());
        return chunks;
    }

    /// <summary>
    /// Translates a single chunk through multi-layer fallbacks:
    /// 1. Google GTX API (GET/POST) — fastest when not rate-limited
    /// 2. Bing Translator — reliable independent Microsoft backend
    /// 3. Yandex.Translate (via GTranslate) — second independent free backend
    /// 4. MyMemory — free community translation API
    /// 5. Google Mobile Web — scraping fallback
    /// If all fail, throws TranslationFailedException so callers can track untranslated chapters.
    /// </summary>
    private async Task<string> TranslateChunk(string chunk, Action<string>? log,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(chunk)) return chunk;
        if (!AnyChineseRegex.IsMatch(chunk)) return chunk;

        // ── 0. User-configured keyed provider (DeepL / Azure) — tried first when set ──
        string? keyed = await TryKeyedProviderAsync(chunk, log, ct);
        if (keyed != null) return keyed;

        // ── 1. Google GTX Circuit Breaker & Single-Probe Recovery ────────────
        bool canTryGoogle = false;
        bool isProbe = false;
        bool probeInProgress = false;
        TimeSpan remainingCooldown = TimeSpan.Zero;

        lock (_state._rateLimitLock)
        {
            if (!_state._googleRateLimited)
            {
                canTryGoogle = true;
            }
            else if (DateTime.UtcNow >= _state._googleRateLimitReset)
            {
                // Cooldown period expired.
                // Use a single-probe pattern so we test Google with only 1 request rather than a burst of parallel chunks.
                if (!_state._isProbingGoogle)
                {
                    _state._isProbingGoogle = true;
                    isProbe = true;
                    canTryGoogle = true;
                }
                else
                {
                    probeInProgress = true;
                }
            }
            else
            {
                remainingCooldown = _state._googleRateLimitReset - DateTime.UtcNow;
            }
        }

        if (canTryGoogle)
        {
            bool probeSucceeded = false;
            try
            {
                if (isProbe)
                {
                    log?.Invoke("[Google cooldown expired — probing Google with 1 chunk to verify recovery...]");
                }

                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        string? result = chunk.Length > 400
                            ? await CallGooglePost(chunk, ct)
                            : await CallGoogleGtx(chunk, ct);

                        if (result != null)
                        {
                            if (!IsUntranslatedChinese(chunk, result))
                            {
                                if (isProbe)
                                {
                                    log?.Invoke("[Google recovery probe succeeded! Google Translate is primary again]");
                                    probeSucceeded = true;
                                    _state.ClearGoogleRateLimit();
                                }
                                return result;
                            }

                            // A probe's failure is recorded once in the finally block (which also
                            // escalates the backoff), so only a normal attempt arms it here.
                            if (!isProbe)
                            {
                                log?.Invoke("[Google GTX returned untranslated text — rate limit active, switching to Bing]");
                                _state.MarkGoogleRateLimited();
                            }
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (OperationCanceledException)
                    {
                        log?.Invoke($"[Google GTX timeout attempt {attempt}/2]");
                        if (attempt < 2) await Task.Delay(400 * attempt, ct);
                    }
                    catch (Exception ex)
                    {
                        if (IsConnectionAbortedByOs(ex))
                            log?.Invoke($"[Google failed: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted']");
                        else
                            log?.Invoke($"[Google GTX attempt {attempt}/2 failed: {ex.Message}]");

                        if (ex.Message.Contains("429") || ex.Message.Contains("rate limit") || ex.Message.Contains("HTML"))
                        {
                            if (!isProbe)
                            {
                                log?.Invoke("[Google rate limit detected (429/blocked) — switching to Bing]");
                                _state.MarkGoogleRateLimited();
                            }
                            break;
                        }
                        if (attempt < 2) await Task.Delay(400 * attempt, ct);
                    }
                }
            }
            finally
            {
                if (isProbe)
                {
                    bool extended = false;
                    TimeSpan next = default;
                    lock (_state._rateLimitLock)
                    {
                        _state._isProbingGoogle = false;
                        // Probe failed or returned nothing: re-arm at the next escalated interval so
                        // the pipeline keeps using Bing until Google is confirmed back. A successful
                        // probe already cleared the limit, so this only runs while still rate-limited.
                        if (!probeSucceeded && _state._googleRateLimited)
                        {
                            next = _state.MarkGoogleRateLimited();
                            extended = true;
                        }
                    }
                    if (extended)
                        log?.Invoke($"[Google recovery probe did not succeed — remaining on Bing for {DescribeGoogleCooldown(next)}]");
                }
            }
        }
        else
        {
            if (probeInProgress)
            {
                log?.Invoke("[Google cooldown expired — recovery probe in progress, translating via Bing]");
            }
            else
            {
                log?.Invoke($"[Google cooldown active ({DescribeGoogleCooldown(remainingCooldown)} remaining) — translating via Bing]");
            }
        }

        // ── 2. Bing Translator (independent high-quality fallback) ───────────
        if (!_state.IsBingRateLimited)
        {
            try
            {
                string? bingRes = await CallBingTranslator(chunk, ct, "auto-detect");
                if (bingRes == null || IsUntranslatedChinese(chunk, bingRes))
                {
                    // If auto-detect returned untranslated Chinese, retry once explicitly with zh-Hans
                    if (AnyChineseRegex.IsMatch(chunk))
                    {
                        bingRes = await CallBingTranslator(chunk, ct, "zh-Hans");
                    }
                }

                if (bingRes != null && !IsUntranslatedChinese(chunk, bingRes))
                {
                    _state.ClearBingRateLimit();
                    log?.Invoke("[Bing Translator fallback ok]");
                    return bingRes;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (IsRateLimitError(ex.Message))
                {
                    _state.MarkBingRateLimited();
                    log?.Invoke("[Bing rate limit detected — cooling down Bing for 10m]");
                }
                else if (IsConnectionAbortedByOs(ex))
                    log?.Invoke($"[Bing failed: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted' in phone settings]");
                else
                    log?.Invoke($"[Bing failed: {ex.Message}]");
            }
        }
        else
        {
            log?.Invoke("[Bing cooling down — skipping]");
        }

        // ── 3. Yandex.Translate (via GTranslate) — second independent free backend ──
        if (!_state.IsYandexRateLimited)
        {
            try
            {
                string? yx = await CallYandex(chunk, ct);
                if (yx != null && !IsUntranslatedChinese(chunk, yx))
                {
                    _state.ClearYandexRateLimit();
                    log?.Invoke("[Yandex fallback ok]");
                    return yx;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (IsRateLimitError(ex.Message))
                {
                    _state.MarkYandexRateLimited();
                    log?.Invoke("[Yandex rate limit detected — cooling down Yandex for 10m]");
                }
                else if (IsConnectionAbortedByOs(ex))
                    log?.Invoke($"[Yandex failed: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted' in phone settings]");
                else
                    log?.Invoke($"[Yandex failed: {ex.Message}]");
            }
        }
        else
        {
            log?.Invoke("[Yandex cooling down — skipping]");
        }

        // ── 4. MyMemory API ───────────────────────────────────────────────────
        if (!_state.IsMyMemoryExhausted)
        {
            try
            {
                string? mm = await CallMyMemory(chunk, ct);
                if (mm != null && !IsUntranslatedChinese(chunk, mm))
                {
                    log?.Invoke("[MyMemory fallback ok]");
                    return mm;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                if (IsRateLimitError(ex.Message))
                {
                    _state.MarkMyMemoryExhausted();
                    log?.Invoke("[MyMemory quota/limit reached — cooling down until UTC midnight]");
                }
                else if (IsConnectionAbortedByOs(ex))
                    log?.Invoke($"[MyMemory failed: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted']");
                else
                    log?.Invoke($"[MyMemory failed: {ex.Message}]");
            }
        }

        // ── 5. Google Mobile Web scraper (last resort) ────────────────────────
        // The mobile endpoint silently truncates long input, so only use it when the whole
        // chunk fits — otherwise we would accept a partial translation and drop the tail of
        // the text without any error.
        if (chunk.Length <= 600)
        {
            try
            {
                string? result = await CallGoogleMobileWeb(chunk, ct);
                if (result != null && !IsUntranslatedChinese(chunk, result))
                    return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* ignored as mobile endpoint is usually 429 when GTX is */ }
        }

        // ── All endpoints failed: throw so caller can record failure ──────────
        log?.Invoke("[all translation endpoints failed for chunk]");
        throw new TranslationFailedException("All translation endpoints failed or were rate-limited.");
    }

    /// <summary>
    /// Tries the user's configured keyed provider (DeepL or Azure). Returns the translation,
    /// or null when none is configured / the provider failed — so the caller falls through to
    /// the free scrapers. Successful calls to a keyed engine never touch the scraper breakers.
    /// </summary>
    private async Task<string?> TryKeyedProviderAsync(string text, Action<string>? log, CancellationToken ct)
    {
        var provider = _state.ActiveEngine;
        if (provider == TranslationEngine.Free) return null;

        // Keyed providers rate-limit by request rate (DeepL and friends return HTTP 429 when
        // you send too many requests in a short window). Retry such a 429 a couple of times
        // with exponential backoff + jitter — honoring Retry-After when the server sends one —
        // then cool the provider down so later chunks use the free engines for a short while.
        const int maxAttempts = 3;   // 1 initial try + 2 retries

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                string? result = provider switch
                {
                    TranslationEngine.DeepL  => await CallDeepL(text, ct),
                    TranslationEngine.Azure  => await CallAzure(text, ct),
                    TranslationEngine.OpenAI => await CallOpenAI(text, ct),
                    TranslationEngine.Claude => await CallClaude(text, ct),
                    TranslationEngine.Gemini => await CallGemini(text, ct),
                    _ => null
                };

                if (result != null && !IsUntranslatedChinese(text, result))
                {
                    log?.Invoke($"[{ProviderLabel(provider)} (your API key) ok]");
                    return result;
                }
                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // Only a rate-limit response is worth retrying; everything else (bad key,
                // quota, generic failure) is terminal for this chunk.
                if (ex is not ProviderHttpException pex || !pex.IsRateLimit)
                {
                    HandleKeyedFailure(ex, provider, log);
                    return null;
                }

                if (attempt < maxAttempts)
                {
                    var wait = pex.RetryAfter ?? BackoffDelay(attempt);
                    log?.Invoke($"[{ProviderLabel(provider)} rate limited (HTTP {pex.StatusCode}) — retry {attempt}/{maxAttempts - 1} in {wait.TotalSeconds:0.#}s]");
                    await Task.Delay(wait, ct);
                    continue;
                }

                _state.MarkProviderRateLimited(provider);
                log?.Invoke($"[{ProviderLabel(provider)} still rate limited — cooling down {TranslationState.ProviderCooldownSeconds}s; using the free engines meanwhile]");
                return null;
            }
        }
        return null;
    }

    internal static string ProviderLabel(TranslationEngine engine) => engine switch
    {
        TranslationEngine.DeepL  => "DeepL",
        TranslationEngine.Azure  => "Azure Translator",
        TranslationEngine.OpenAI => "OpenAI (ChatGPT)",
        TranslationEngine.Claude => "Claude",
        TranslationEngine.Gemini => "Gemini",
        TranslationEngine.Free   => "Free (Google / Bing / MyMemory)",
        _                        => "Auto"
    };

    private void HandleKeyedFailure(Exception ex, TranslationEngine provider, Action<string>? log)
    {
        string name = ProviderLabel(provider);
        string msg = ex.Message;

        if (msg.Contains("401") || msg.Contains("403"))
        {
            lock (_state._rateLimitLock) _state._rejected.Add(provider);
            log?.Invoke($"[{name} rejected the API key (401/403) — disabling it for this session; check your key in Settings]");
        }
        else if (msg.Contains("456"))
        {
            // DeepL returns 456 when a plan's character quota is used up.
            log?.Invoke($"[{name} character quota exceeded — falling back to the free engines]");
        }
        else if (IsRateLimitError(msg))
        {
            log?.Invoke($"[{name} rate limited — falling back to the free engines]");
        }
        else if (IsConnectionAbortedByOs(ex))
        {
            log?.Invoke($"[{name} failed: Connection aborted by OS power saving when switching apps]");
        }
        else
        {
            log?.Invoke($"[{name} failed: {msg}]");
        }
    }

    /// <summary>Non-success HTTP response from a keyed provider. Carries the status code and,
    /// for a 429, whatever Retry-After hint the server sent so the caller can back off well.</summary>
    private sealed class ProviderHttpException(string label, int statusCode, TimeSpan? retryAfter)
        : Exception($"{label} HTTP {statusCode}")
    {
        public int StatusCode { get; } = statusCode;
        public TimeSpan? RetryAfter { get; } = retryAfter;
        public bool IsRateLimit => StatusCode == 429;
    }

    /// <summary>Builds a <see cref="ProviderHttpException"/> from a failed response, parsing the
    /// Retry-After header (delta-seconds or HTTP-date) when present.</summary>
    private static ProviderHttpException HttpError(string label, HttpResponseMessage resp)
    {
        TimeSpan? retryAfter = null;
        var ra = resp.Headers.RetryAfter;
        if (ra?.Delta is { } delta && delta > TimeSpan.Zero) retryAfter = delta;
        else if (ra?.Date is { } date)
        {
            var d = date - DateTimeOffset.UtcNow;
            if (d > TimeSpan.Zero) retryAfter = d;
        }
        return new ProviderHttpException(label, (int)resp.StatusCode, retryAfter);
    }

    /// <summary>DeepL REST API. Free keys (ending in ":fx") use api-free.deepl.com.</summary>
    private async Task<string?> CallDeepL(string text, CancellationToken ct)
    {
        string key = _state.GetKey(TranslationEngine.DeepL);

        string host = key.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
            ? "api-free.deepl.com" : "api.deepl.com";

        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v2/translate");
        req.Headers.TryAddWithoutValidation("Authorization", $"DeepL-Auth-Key {key}");
        req.Headers.TryAddWithoutValidation("User-Agent", "Shuka/1.0");
        req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            { "text", text },
            { "target_lang", "EN" },
            { "source_lang", "ZH" }
        });

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw HttpError("DeepL", resp);

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        using var jdoc = JsonDocument.Parse(json);
        if (!jdoc.RootElement.TryGetProperty("translations", out var arr) || arr.GetArrayLength() == 0)
            return null;

        string? result = arr[0].TryGetProperty("text", out var t) ? t.GetString() : null;
        return string.IsNullOrWhiteSpace(result) ? null : result.Trim();
    }

    /// <summary>Azure Cognitive Services Translator (v3 REST API).</summary>
    private async Task<string?> CallAzure(string text, CancellationToken ct)
    {
        string key = _state.GetKey(TranslationEngine.Azure);
        string? region;
        lock (_state._rateLimitLock) region = _state._azureRegion;

        const string url = "https://api.cognitive.microsofttranslator.com/translate" +
            "?api-version=3.0&from=zh-Hans&to=en";

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", key);
        if (!string.IsNullOrEmpty(region))
            req.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", region);
        req.Headers.TryAddWithoutValidation("X-ClientTraceId", Guid.NewGuid().ToString());
        req.Content = new StringContent(
            $"[{{\"Text\":{JsonSerializer.Serialize(text)}}}]", Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw HttpError("Azure", resp);

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        using var jdoc = JsonDocument.Parse(json);
        if (jdoc.RootElement.ValueKind != JsonValueKind.Array || jdoc.RootElement.GetArrayLength() == 0)
            return null;

        if (!jdoc.RootElement[0].TryGetProperty("translations", out var arr) || arr.GetArrayLength() == 0)
            return null;

        string? result = arr[0].TryGetProperty("text", out var t) ? t.GetString() : null;
        return string.IsNullOrWhiteSpace(result) ? null : result.Trim();
    }

    // ── LLM providers (OpenAI / Claude / Gemini) ──────────────────────────────
    // These are chat-completion APIs used as translators. The model defaults below are
    // used when the user has not set a model in Settings; model names change over time
    // as vendors ship new versions, so they are user-overridable.

    internal const string DefaultOpenAiModel = "gpt-4o-mini";
    internal const string DefaultClaudeModel = "claude-3-5-haiku-latest";
    internal const string DefaultGeminiModel = "gemini-2.0-flash";

    /// <summary>See <see cref="TranslationState.ConfigureModels"/>.</summary>
    public static void ConfigureModels(IReadOnlyDictionary<TranslationEngine, string> models)
        => TranslationState.Shared.ConfigureModels(models);

    private const string TranslateSystemPrompt =
        "You are a professional literary translator. Translate the user's text from Chinese " +
        "into natural, fluent English. Preserve the original meaning and tone. " +
        "Output ONLY the English translation — no notes, explanations, or quotation marks.";

    /// <summary>Removes stray wrapping quotes/surrounding whitespace an LLM may add.</summary>
    private static string? CleanLlm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string r = s.Trim();
        if (r.Length > 1 && r[0] == '"' && r[^1] == '"') r = r[1..^1].Trim();
        return r.Length == 0 ? null : r;
    }

    private static HttpRequestMessage JsonPost(string url, object payload, Action<HttpRequestMessage>? headers = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        headers?.Invoke(req);
        return req;
    }

    private async Task<string?> CallOpenAI(string text, CancellationToken ct)
    {
        string key = _state.GetKey(TranslationEngine.OpenAI);
        var payload = new
        {
            model = _state.ModelFor(TranslationEngine.OpenAI),
            temperature = 0,
            messages = new object[]
            {
                new { role = "system", content = TranslateSystemPrompt },
                new { role = "user",   content = text }
            }
        };
        using var req = JsonPost("https://api.openai.com/v1/chat/completions", payload,
            r => r.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}"));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw HttpError("OpenAI", resp);

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        using var jdoc = JsonDocument.Parse(json);
        if (!jdoc.RootElement.TryGetProperty("choices", out var ch) || ch.GetArrayLength() == 0)
            return null;
        return ch[0].TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c)
            ? CleanLlm(c.GetString()) : null;
    }

    private async Task<string?> CallClaude(string text, CancellationToken ct)
    {
        string key = _state.GetKey(TranslationEngine.Claude);
        var payload = new
        {
            model = _state.ModelFor(TranslationEngine.Claude),
            max_tokens = 4096,
            temperature = 0,
            system = TranslateSystemPrompt,
            messages = new object[] { new { role = "user", content = text } }
        };
        using var req = JsonPost("https://api.anthropic.com/v1/messages", payload, r =>
        {
            r.Headers.TryAddWithoutValidation("x-api-key", key);
            r.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        });

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw HttpError("Claude", resp);

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        using var jdoc = JsonDocument.Parse(json);
        if (!jdoc.RootElement.TryGetProperty("content", out var arr) || arr.GetArrayLength() == 0)
            return null;
        return arr[0].TryGetProperty("text", out var t) ? CleanLlm(t.GetString()) : null;
    }

    private async Task<string?> CallGemini(string text, CancellationToken ct)
    {
        string key = _state.GetKey(TranslationEngine.Gemini);
        var payload = new
        {
            systemInstruction = new { parts = new object[] { new { text = TranslateSystemPrompt } } },
            contents = new object[] { new { parts = new object[] { new { text } } } },
            generationConfig = new { temperature = 0 }
        };
        string model = _state.ModelFor(TranslationEngine.Gemini);
        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent";
        // Pass the key via header rather than the ?key= query string so it never appears in
        // request URLs (proxy/CDN/access logs). Google supports x-goog-api-key for this API.
        using var req = JsonPost(url, payload,
            r => r.Headers.TryAddWithoutValidation("x-goog-api-key", key));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw HttpError("Gemini", resp);

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        using var jdoc = JsonDocument.Parse(json);
        if (!jdoc.RootElement.TryGetProperty("candidates", out var cand) || cand.GetArrayLength() == 0)
            return null;
        if (!cand[0].TryGetProperty("content", out var content) ||
            !content.TryGetProperty("parts", out var parts) || parts.GetArrayLength() == 0 ||
            !parts[0].TryGetProperty("text", out var t))
            return null;
        return CleanLlm(t.GetString());
    }

    /// <summary>Google Translate unofficial GET endpoint (gtx client).</summary>
    private async Task<string?> CallGoogleGtx(string chunk, CancellationToken ct)
    {
        string url = "https://translate.googleapis.com/translate_a/single" +
            $"?client=gtx&sl=auto&tl=en&dt=t&q={Uri.EscapeDataString(chunk)}";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw new Exception($"HTTP {(int)resp.StatusCode}");

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        if (json.TrimStart().StartsWith('<'))
            throw new Exception("Got HTML instead of JSON (rate limited or blocked)");

        return ParseGoogleJson(json, chunk);
    }

    /// <summary>Google Translate via POST to avoid URL length limits.</summary>
    private async Task<string?> CallGooglePost(string chunk, CancellationToken ct)
    {
        const string url = "https://translate.googleapis.com/translate_a/single" +
            "?client=gtx&sl=auto&tl=en&dt=t";

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        req.Content = new StringContent($"q={Uri.EscapeDataString(chunk)}", Encoding.UTF8, "application/x-www-form-urlencoded");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw new Exception($"HTTP {(int)resp.StatusCode}");

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        if (json.TrimStart().StartsWith('<'))
            throw new Exception("Got HTML instead of JSON (rate limited or blocked)");

        return ParseGoogleJson(json, chunk);
    }

    /// <summary>
    /// Microsoft Bing Translator web API. Caches session parameters for up to 10 minutes.
    /// Handles socket closes, connection aborts, and stale sessions with automatic self-recovery.
    /// </summary>
    private async Task<string?> CallBingTranslator(string chunk, CancellationToken ct, string fromLang = "auto-detect")
    {
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            TranslationState.BingSession? session = null;
            try
            {
                session = await EnsureBingSessionAsync(ct, forceRefresh: attempt > 1);
                if (session == null)
                    return null;

                string postUrl = $"https://www.bing.com/ttranslatev3?isVertical=1&IG={session.Ig}&IID={session.Iid}";
                var form = new Dictionary<string, string>
                {
                    { "fromLang", fromLang },
                    { "to", "en" },
                    { "text", chunk },
                    { "token", session.Token },
                    { "key", session.Key }
                };

                using var postReq = new HttpRequestMessage(HttpMethod.Post, postUrl);
                postReq.Headers.TryAddWithoutValidation("User-Agent",
                    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
                postReq.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                // Disable keep-alive socket reuse for bulk chapter requests so dead sockets don't throw 'socket closed'
                postReq.Headers.ConnectionClose = true;
                postReq.Content = new FormUrlEncodedContent(form);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(12));

                using var resp = await _http.SendAsync(postReq, cts.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    InvalidateBingSession(session);
                    throw new Exception($"Bing HTTP {(int)resp.StatusCode}");
                }

                string json = await resp.Content.ReadAsStringAsync(cts.Token);
                using var jdoc = JsonDocument.Parse(json);
                var root = jdoc.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                {
                    string detail = root.ValueKind == JsonValueKind.Object &&
                        root.TryGetProperty("statusCode", out var sc)
                        ? $"statusCode {sc}"
                        : root.ValueKind.ToString();
                    InvalidateBingSession(session);
                    throw new Exception($"Bing returned error payload ({detail})");
                }

                if (root.GetArrayLength() > 0)
                {
                    var first = root[0];
                    if (first.TryGetProperty("translations", out var transArray) && transArray.GetArrayLength() > 0)
                    {
                        string? text = transArray[0].TryGetProperty("text", out var textProp)
                            ? textProp.GetString()
                            : null;
                        if (!string.IsNullOrWhiteSpace(text))
                            return text.Trim();
                    }
                }

                return null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                // Invalidate only the session snapshot that failed so a newer session refreshed concurrently is preserved
                if (session != null)
                    InvalidateBingSession(session);
                if (attempt == 2) throw;
                await Task.Delay(300 * attempt, ct);
            }
        }

        return null;
    }

    private void InvalidateBingSession(TranslationState.BingSession failedSession)
    {
        lock (_state._bingSessionLock)
        {
            if (ReferenceEquals(_state._bingSession, failedSession))
                _state._bingSession = null;
        }
    }

    private async Task<TranslationState.BingSession?> EnsureBingSessionAsync(CancellationToken ct, bool forceRefresh = false)
    {
        if (!forceRefresh)
        {
            lock (_state._bingSessionLock)
            {
                if (_state._bingSession is { } cached && DateTime.UtcNow < cached.Expiry)
                    return cached;
            }
        }

        await _state._bingAuthLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh)
            {
                lock (_state._bingSessionLock)
                {
                    if (_state._bingSession is { } cached && DateTime.UtcNow < cached.Expiry)
                        return cached;
                }
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.bing.com/translator");
            req.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            req.Headers.ConnectionClose = true;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var resp = await _http.SendAsync(req, cts.Token);
            string html = await resp.Content.ReadAsStringAsync(cts.Token);

            var igMatch = Regex.Match(html, @"IG:""([a-zA-Z0-9]+)""", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            string ig = igMatch.Success ? igMatch.Groups[1].Value : "";

            var iidMatch = Regex.Match(html, @"data-iid=""([^""]+)""", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            string iid = iidMatch.Success ? iidMatch.Groups[1].Value : "translator.5026";

            var helperMatch = Regex.Match(html, @"params_AbusePreventionHelper\s*=\s*\[\s*(\d+)\s*,\s*""([^""]+)""", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            TranslationState.BingSession? refreshed = helperMatch.Success
                ? new TranslationState.BingSession(ig, iid, helperMatch.Groups[1].Value, helperMatch.Groups[2].Value, DateTime.UtcNow + TimeSpan.FromMinutes(10))
                : null;

            lock (_state._bingSessionLock)
            {
                _state._bingSession = refreshed;
            }

            return refreshed;
        }
        finally
        {
            _state._bingAuthLock.Release();
        }
    }

    /// <summary>Google Translate mobile web page — scrapes result-container div.</summary>
    private async Task<string?> CallGoogleMobileWeb(string chunk, CancellationToken ct)
    {
        string url = $"https://translate.google.com/m?sl=auto&tl=en&q={Uri.EscapeDataString(chunk)}";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Linux; Android 10; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Mobile Safari/537.36");
        req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw new Exception($"HTTP {(int)resp.StatusCode}");

        string html = await resp.Content.ReadAsStringAsync(cts.Token);
        var m = Regex.Match(html,
            @"class=""result-container""[^>]*>([\s\S]*?)</div>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (!m.Success) return null;

        string result = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        return string.IsNullOrEmpty(result) ? null : result;
    }

    private static string? ParseGoogleJson(string json, string original)
    {
        using var jdoc = JsonDocument.Parse(json);
        var root = jdoc.RootElement;

        // Response format: [[["translated","original",null,null,10],...],...]
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            return null;

        var firstArray = root[0];
        if (firstArray.ValueKind != JsonValueKind.Array)
            return null;

        var sb = new StringBuilder(original.Length * 2);
        foreach (var seg in firstArray.EnumerateArray())
        {
            if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0
                && seg[0].ValueKind == JsonValueKind.String)
                sb.Append(seg[0].GetString());
        }

        string result = sb.ToString().Trim();
        return string.IsNullOrEmpty(result) ? null : result;
    }

    /// <summary>
    /// Yandex.Translate through the GTranslate library. GTranslate exposes no CancellationToken,
    /// so the call is raced against a timeout and abandoned (not cancelled) if it overruns; the
    /// shared <see cref="HttpClient"/>'s own timeout then bounds the abandoned request.
    /// <paramref name="timeout"/> is a test seam (mirroring <see cref="BuildChunks"/>) and
    /// defaults to 15s in production.
    /// </summary>
    internal async Task<string?> CallYandex(string chunk, CancellationToken ct, TimeSpan? timeout = null)
    {
        GTranslate.Translators.YandexTranslator translator;
        lock (_yandexLock)
        {
            translator = _yandex ??= new GTranslate.Translators.YandexTranslator(_http);
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));

        var translate = translator.TranslateAsync(chunk, "en");
        Task finished = await Task.WhenAny(translate, Task.Delay(Timeout.Infinite, cts.Token));
        if (finished != translate)
        {
            // Observe the abandoned task's exception so it doesn't surface as unobserved.
            _ = translate.ContinueWith(static t => _ = t.Exception,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            ct.ThrowIfCancellationRequested();
            throw new TimeoutException("Yandex translate timed out");
        }

        var result = await translate;
        string? text = result?.Translation;
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private async Task<string?> CallMyMemory(string chunk, CancellationToken ct)
    {
        // MyMemory caps at 500 chars — split and reassemble
        if (chunk.Length <= 450)
            return (await CallMyMemoryChunk(chunk, ct))?.Trim();

        var parts = SplitMyMemorySegments(chunk, 400);
        var sb = new StringBuilder(chunk.Length * 2);

        for (int i = 0; i < parts.Count; i++)
        {
            string? r = await CallMyMemoryChunk(parts[i].Text, ct);
            // A single unmatched/echoed segment must not discard the whole chunk.
            // Keep the original segment; the caller still validates the combined
            // result for leftover Chinese before accepting it.
            r ??= parts[i].Text;

            if (i > 0)
            {
                string sep = parts[i - 1].SeparatorAfter;
                if (sep.Length > 0)
                {
                    while (sb.Length > 0 && (sb[sb.Length - 1] == '\n' || sb[sb.Length - 1] == '\r'))
                        sb.Length--;
                    sb.Append(sep);
                    r = r.TrimStart('\r', '\n');
                }
                else
                {
                    bool prevEndsWithWs = sb.Length > 0 && char.IsWhiteSpace(sb[sb.Length - 1]);
                    bool nextStartsWithWs = r.Length > 0 && char.IsWhiteSpace(r[0]);
                    bool nextStartsWithClosingPunct = r.Length > 0 &&
                        r[0] is '.' or ',' or '!' or '?' or ';' or ':' or ')' or ']';
                    if (!prevEndsWithWs && !nextStartsWithWs && !nextStartsWithClosingPunct)
                        sb.Append(' ');
                }
            }

            sb.Append(r);
            if (i < parts.Count - 1)
                await Task.Delay(100, ct);
        }

        string combined = sb.ToString().Trim();
        return string.IsNullOrEmpty(combined) ? null : combined;
    }

    private static List<(string Text, string SeparatorAfter)> SplitMyMemorySegments(string text, int maxLen)
    {
        var lines = new List<(string Line, string SepAfter)>();
        int pos = 0;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            if (nl < 0)
            {
                lines.Add((text[pos..], ""));
                break;
            }

            int sepEnd = nl + 1;
            while (sepEnd < text.Length && text[sepEnd] == '\n')
                sepEnd++;
            lines.Add((text[pos..nl], text[nl..sepEnd]));
            pos = sepEnd;
        }

        var segments = new List<(string Text, string SeparatorAfter)>();
        var cur = new StringBuilder(maxLen + 50);

        for (int i = 0; i < lines.Count; i++)
        {
            var (line, _) = lines[i];
            if (line.Length == 0 && cur.Length == 0)
                continue;

            if (line.Length > maxLen)
            {
                if (cur.Length > 0)
                {
                    segments.Add((cur.ToString(), lines[i - 1].SepAfter));
                    cur.Clear();
                }

                int offset = 0;
                while (offset < line.Length)
                {
                    int remaining = line.Length - offset;
                    if (remaining <= maxLen)
                    {
                        cur.Append(line, offset, remaining);
                        break;
                    }

                    int splitLen = FindMyMemorySplitLength(line, offset, maxLen);
                    segments.Add((line.Substring(offset, splitLen), ""));
                    offset += splitLen;
                }
            }
            else
            {
                string pendingSep = cur.Length > 0 ? lines[i - 1].SepAfter : "";
                if (cur.Length > 0 && cur.Length + pendingSep.Length + line.Length > maxLen)
                {
                    segments.Add((cur.ToString(), pendingSep));
                    cur.Clear();
                    pendingSep = "";
                }

                if (pendingSep.Length > 0)
                    cur.Append(pendingSep);
                cur.Append(line);
            }
        }

        if (cur.Length > 0)
            segments.Add((cur.ToString(), ""));

        return segments;
    }

    private static int FindMyMemorySplitLength(string line, int offset, int maxLen)
    {
        int minOffset = offset + maxLen / 2;
        int maxEnd = offset + maxLen;

        for (int i = maxEnd - 1; i >= minOffset; i--)
        {
            char c = line[i];
            if (c is '。' or '！' or '？' or '；' or '.' or '!' or '?' or ';')
                return i - offset + 1;
        }

        for (int i = maxEnd - 1; i >= minOffset; i--)
        {
            char c = line[i];
            if (c is '，' or '、' or ',' or ' ' or '\t')
                return i - offset + 1;
        }

        if (char.IsHighSurrogate(line[maxEnd - 1]))
            return maxLen - 1;

        return maxLen;
    }

    private async Task<string?> CallMyMemoryChunk(string chunk, CancellationToken ct)
    {
        string url = "https://api.mymemory.translated.net/get" +
            $"?q={Uri.EscapeDataString(chunk)}&langpair=zh|en-US";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(10));

        using var resp = await _http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode)
            throw new Exception($"HTTP {(int)resp.StatusCode}");

        string json = await resp.Content.ReadAsStringAsync(cts.Token);
        using var jdoc = JsonDocument.Parse(json);
        var root = jdoc.RootElement;

        // MyMemory returns responseStatus as a JSON number on success (e.g. 200),
        // but as a JSON *string* on errors (e.g. "403"/"429"). Parse both shapes.
        int responseStatus = ReadMyMemoryStatus(root);

        if (responseStatus != 200)
            throw new Exception($"MyMemory status {responseStatus}{ReadMyMemoryDetail(root)}");

        string? result = root.GetProperty("responseData")
            .GetProperty("translatedText")
            .GetString();

        // Guard against quota/limit notices that sometimes arrive with status 200.
        if (result != null && result.StartsWith("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase))
            throw new Exception("MyMemory daily quota exceeded");

        return !string.IsNullOrWhiteSpace(result) &&
               !string.Equals(result.Trim(), chunk.Trim(), StringComparison.Ordinal)
            ? result
            : null;
    }

    /// <summary>
    /// Reads MyMemory's <c>responseStatus</c>, which is a JSON number on success but a
    /// JSON string on error responses. Returns -1 when it cannot be parsed.
    /// </summary>
    private static int ReadMyMemoryStatus(JsonElement root)
    {
        if (!root.TryGetProperty("responseStatus", out var status))
            return -1;

        return status.ValueKind switch
        {
            JsonValueKind.Number => status.TryGetInt32(out int n) ? n : -1,
            JsonValueKind.String => int.TryParse(status.GetString(), out int s) ? s : -1,
            _ => -1
        };
    }

    /// <summary>Returns MyMemory's human-readable <c>responseDetails</c> (or translatedText) for a failed request.</summary>
    private static string ReadMyMemoryDetail(JsonElement root)
    {
        string? detail = null;
        if (root.TryGetProperty("responseDetails", out var rd) && rd.ValueKind == JsonValueKind.String)
            detail = rd.GetString();
        if (string.IsNullOrWhiteSpace(detail) &&
            root.TryGetProperty("responseData", out var rdata) &&
            rdata.TryGetProperty("translatedText", out var tt) && tt.ValueKind == JsonValueKind.String)
            detail = tt.GetString();
        return string.IsNullOrWhiteSpace(detail) ? "" : $": {detail}";
    }
}
