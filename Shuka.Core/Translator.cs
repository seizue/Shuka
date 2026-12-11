using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core;

public class Translator : ITextTranslator
{
    private readonly HttpClient _http;

    public bool IsRateLimited => IsGoogleRateLimited;

    // ── Adaptive Concurrency ──────────────────────────────────────────────────
    // Standard mode: 3 concurrent requests with 200ms delay.
    // Throttled mode (rate-limited / error recovery): 1 request at a time with 1500ms delay.
    private static readonly SemaphoreSlim _standardSem = new(3, 3);
    private static readonly SemaphoreSlim _throttledSem = new(1, 1);

    // 800 chars — comfortable chunk size
    private const int ChunkSize = 800;

    // ── Cross-chapter rate-limit & Circuit Breaker tracking ───────────────────
    private static bool _googleRateLimited;
    private static DateTime _googleRateLimitReset = DateTime.MinValue;
    private static readonly object _rateLimitLock = new();
    private static bool _isProbingGoogle = false;

    // ── Bing session caching ──────────────────────────────────────────────────
    private sealed record BingSession(string Ig, string Iid, string Key, string Token, DateTime Expiry);
    private static BingSession? _bingSession;
    private static readonly object _bingSessionLock = new();
    private static readonly SemaphoreSlim _bingAuthLock = new(1, 1);

    private static readonly Regex SignificantChineseRegex =
        new(@"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]{8,}", RegexOptions.Compiled);

    private static readonly Regex AnyChineseRegex =
        new(@"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled);

    public static bool IsGoogleRateLimited
    {
        get
        {
            lock (_rateLimitLock)
            {
                return _googleRateLimited && DateTime.UtcNow < _googleRateLimitReset;
            }
        }
    }

    public static void MarkGoogleRateLimited(TimeSpan? duration = null)
    {
        lock (_rateLimitLock)
        {
            _googleRateLimited = true;
            _googleRateLimitReset = DateTime.UtcNow + (duration ?? TimeSpan.FromMinutes(20));
            _isProbingGoogle = false;
        }
    }

    public static void ClearGoogleRateLimit()
    {
        lock (_rateLimitLock)
        {
            _googleRateLimited = false;
            _googleRateLimitReset = DateTime.MinValue;
            _isProbingGoogle = false;
        }
    }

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

        return ContainsUntranslatedChinese(result);
    }

    /// <summary>
    /// Checks whether a standalone text (e.g., a checkpointed chapter body where the original
    /// source text is unavailable) contains significant untranslated Chinese characters.
    /// </summary>
    public static bool ContainsUntranslatedChinese(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;

        // Count Chinese characters in the text (including ideographs across standard CJK blocks)
        int chineseCount = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if ((c >= 0x4e00 && c <= 0x9fff) ||
                (c >= 0x3400 && c <= 0x4dbf) ||
                (c >= 0xf900 && c <= 0xfaff))
            {
                chineseCount++;
            }
        }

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

    public Translator(HttpClient http)
    {
        _http = http;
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

        // ── 1. MyMemory — ideal for short strings ─────────────────────────────
        try
        {
            string? mm = await CallMyMemory(text, ct);
            if (mm != null && !IsUntranslatedChinese(text, mm))
                return mm;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* fall through */ }

        // ── 2. Google GTX ─────────────────────────────────────────────────────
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

        // ── 3. Bing ───────────────────────────────────────────────────────────
        try
        {
            string? b = await CallBingTranslator(text, ct, "auto-detect");
            if (b != null && !IsUntranslatedChinese(text, b))
                return b;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* fall through */ }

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
        var chunks = new List<string>();
        var cur    = new StringBuilder(ChunkSize + 200);

        foreach (var line in text.Split('\n'))
        {
            if (cur.Length + line.Length + 1 > ChunkSize && cur.Length > 0)
            {
                chunks.Add(cur.ToString());
                cur.Clear();
            }
            if (cur.Length > 0) cur.Append('\n');
            cur.Append(line);
        }
        if (cur.Length > 0) chunks.Add(cur.ToString());

        // ── Translate chunks with adaptive throttling ─────────────────────────
        var tasks = chunks.Select(async (chunk, i) =>
        {
            // Pick semaphore based on rate-limit status (1 at a time when throttled, 3 when normal)
            var sem = IsGoogleRateLimited ? _throttledSem : _standardSem;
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
                        int delayMs = IsGoogleRateLimited ? 1500 : 200;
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
    /// Translates a single chunk through multi-layer fallbacks:
    /// 1. Google GTX API (GET/POST) — fastest when not rate-limited
    /// 2. Bing Translator — reliable independent Microsoft backend
    /// 3. MyMemory — free community translation API
    /// 4. Google Mobile Web — scraping fallback
    /// If all fail, throws TranslationFailedException so callers can track untranslated chapters.
    /// </summary>
    private async Task<string> TranslateChunk(string chunk, Action<string>? log,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(chunk)) return chunk;
        if (!AnyChineseRegex.IsMatch(chunk)) return chunk;

        // ── 1. Google GTX Circuit Breaker & Single-Probe Recovery ────────────
        bool canTryGoogle = false;
        bool isProbe = false;
        bool probeInProgress = false;
        TimeSpan remainingCooldown = TimeSpan.Zero;

        lock (_rateLimitLock)
        {
            if (!_googleRateLimited)
            {
                canTryGoogle = true;
            }
            else if (DateTime.UtcNow >= _googleRateLimitReset)
            {
                // Cooldown period expired (20 mins).
                // Use a single-probe pattern so we test Google with only 1 request rather than a burst of parallel chunks.
                if (!_isProbingGoogle)
                {
                    _isProbingGoogle = true;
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
                remainingCooldown = _googleRateLimitReset - DateTime.UtcNow;
            }
        }

        if (canTryGoogle)
        {
            bool probeSucceeded = false;
            try
            {
                if (isProbe)
                {
                    log?.Invoke("[Google 20-min cooldown expired — probing Google with 1 chunk to verify recovery...]");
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
                                    ClearGoogleRateLimit();
                                }
                                return result;
                            }

                            log?.Invoke("[Google GTX returned untranslated text — rate limit active, switching to Bing (20m cooldown)]");
                            MarkGoogleRateLimited(TimeSpan.FromMinutes(20));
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
                            log?.Invoke("[Google rate limit detected (429/blocked) — switching to Bing (20m cooldown)]");
                            MarkGoogleRateLimited(TimeSpan.FromMinutes(20));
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
                    lock (_rateLimitLock)
                    {
                        _isProbingGoogle = false;
                        // If probe failed or returned untranslated, re-extend cooldown for 20 minutes from now
                        if (!probeSucceeded && _googleRateLimited)
                        {
                            _googleRateLimitReset = DateTime.UtcNow + TimeSpan.FromMinutes(20);
                            log?.Invoke("[Google recovery probe did not succeed — remaining on Bing for another 20 minutes]");
                        }
                    }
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
                int remMins = Math.Max(1, (int)Math.Ceiling(remainingCooldown.TotalMinutes));
                log?.Invoke($"[Google cooldown active ({remMins}m remaining) — translating via Bing]");
            }
        }

        // ── 2. Bing Translator (independent high-quality fallback) ───────────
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
                log?.Invoke("[Bing Translator fallback ok]");
                return bingRes;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (IsConnectionAbortedByOs(ex))
                log?.Invoke($"[Bing failed: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted' in phone settings]");
            else
                log?.Invoke($"[Bing failed: {ex.Message}]");
        }

        // ── 3. MyMemory API ───────────────────────────────────────────────────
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
            if (IsConnectionAbortedByOs(ex))
                log?.Invoke($"[MyMemory failed: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted']");
            else
                log?.Invoke($"[MyMemory failed: {ex.Message}]");
        }

        // ── 4. Google Mobile Web scraper ─────────────────────────────────────
        try
        {
            string truncated = chunk.Length > 600 ? chunk[..600] : chunk;
            string? result = await CallGoogleMobileWeb(truncated, ct);
            if (result != null && !IsUntranslatedChinese(chunk, result))
                return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* ignored as mobile endpoint is usually 429 when GTX is */ }

        // ── All endpoints failed: throw so caller can record failure ──────────
        log?.Invoke("[all translation endpoints failed for chunk]");
        throw new TranslationFailedException("All translation endpoints failed or were rate-limited.");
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
            BingSession? session = null;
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

    private static void InvalidateBingSession(BingSession failedSession)
    {
        lock (_bingSessionLock)
        {
            if (ReferenceEquals(_bingSession, failedSession))
                _bingSession = null;
        }
    }

    private async Task<BingSession?> EnsureBingSessionAsync(CancellationToken ct, bool forceRefresh = false)
    {
        if (!forceRefresh)
        {
            lock (_bingSessionLock)
            {
                if (_bingSession is { } cached && DateTime.UtcNow < cached.Expiry)
                    return cached;
            }
        }

        await _bingAuthLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh)
            {
                lock (_bingSessionLock)
                {
                    if (_bingSession is { } cached && DateTime.UtcNow < cached.Expiry)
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

            var igMatch = Regex.Match(html, @"IG:""([a-zA-Z0-9]+)""");
            string ig = igMatch.Success ? igMatch.Groups[1].Value : "";

            var iidMatch = Regex.Match(html, @"data-iid=""([^""]+)""");
            string iid = iidMatch.Success ? iidMatch.Groups[1].Value : "translator.5026";

            var helperMatch = Regex.Match(html, @"params_AbusePreventionHelper\s*=\s*\[\s*(\d+)\s*,\s*""([^""]+)""");
            BingSession? refreshed = helperMatch.Success
                ? new BingSession(ig, iid, helperMatch.Groups[1].Value, helperMatch.Groups[2].Value, DateTime.UtcNow + TimeSpan.FromMinutes(10))
                : null;

            lock (_bingSessionLock)
            {
                _bingSession = refreshed;
            }

            return refreshed;
        }
        finally
        {
            _bingAuthLock.Release();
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
            RegexOptions.IgnoreCase);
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
