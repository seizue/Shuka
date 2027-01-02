using System.Collections.Concurrent;
using System.Text;

namespace Shuka.Core;

/// <summary>
/// Fetches web pages with charset auto-detection and Cloudflare detection.
/// On Android, inject a ICloudflareBypass implementation to handle CF challenges
/// via a WebView instead of Playwright.
/// </summary>
public class HttpFetcher : IBrowserFetcher, IPostFetcher, IBinaryFetcher, IDisposable
{
    private readonly HttpClient _site;
    private readonly ICloudflareBypass? _cfBypass;

    // Reader-session cookies captured from a site's ISiteAdapter.ReaderSessionUrl handshake
    // (e.g. ishuku.net's books_reader, scoped Path=/api/). Held in a small per-host jar and
    // replayed on later requests rather than relying on the handler's own cookie store, so the
    // change stays limited to sites that opt in by declaring a ReaderSessionUrl. A stale cookie
    // surfaces as 401, which triggers a fresh handshake.
    private readonly ConcurrentDictionary<string, string> _readerCookies = new(StringComparer.OrdinalIgnoreCase);

    // Register extended encodings (GBK, GB2312, Big5, etc.) once per process
    static HttpFetcher()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public HttpFetcher(ICloudflareBypass? cfBypass = null)
    {
        _cfBypass = cfBypass;

        var sh = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
        _site = new HttpClient(sh) { Timeout = TimeSpan.FromSeconds(45) }; // outer safety net
#if ANDROID
        _site.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Linux; Android 10; SM-G973F) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36");
#else
        _site.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
#endif
        _site.DefaultRequestHeaders.Add("Accept-Language", "zh-TW,zh;q=0.9,zh-CN;q=0.8");
        _site.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
    }

    public Task<string> FetchAsync(string url, Action<string>? log = null,
        CancellationToken ct = default, bool forceBypass = false) =>
        Fetch(url, log: log, ct: ct, forceBypass: forceBypass);

    public Task<byte[]?> FetchBinaryAsync(string url, string? referer = null,
        Action<string>? log = null, CancellationToken ct = default) =>
        _cfBypass is IBinaryFetcher binary
            ? binary.FetchBinaryAsync(url, referer, log, ct)
            : Task.FromResult<byte[]?>(null);

    public async Task<string> Fetch(string url, int retries = 3, Action<string>? log = null,
        CancellationToken ct = default, bool forceBypass = false)
    {
        if (forceBypass && _cfBypass != null)
        {
            log?.Invoke($"[CF bypass] Forcing bypass on {url}");
            string bypassed = await _cfBypass.FetchAsync(url, log, ct);
            if (CloudflareHelper.IsChallenge(bypassed))
                throw new CloudflareExpiredException(new Uri(url).Host, url, false);
            return bypassed;
        }

        int delay = 500;
        Exception? last = null;
        bool sessionRefreshed = false;

        for (int i = 0; i <= retries; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                var uri = new Uri(url);
                req.Headers.Add("Referer", $"{uri.Scheme}://{uri.Host}/");

                // Inject any cookies from a previous WebView/CF bypass session for this host.
                // This allows bot-checked sites (e.g. noveldex.io) to be fetched via fast
                // HttpClient after the first WebView challenge establishes the session.
                string? bypassCookies = _cfBypass is not null ? await _cfBypass.GetCookiesAsync(uri.Host, ct) : null;

                // Plus any reader-session cookie captured from a ReaderSessionUrl handshake.
                _readerCookies.TryGetValue(uri.Host, out string? readerCookie);
                string cookieHeader = string.Join("; ",
                    new[] { bypassCookies, readerCookie }.Where(c => !string.IsNullOrEmpty(c)));
                if (cookieHeader.Length > 0)
                    req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);


                // 10s per attempt — fast enough to detect dead connections,
                // long enough for slow servers. Retries handle transient failures.
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(TimeSpan.FromSeconds(10));
                using var resp = await _site.SendAsync(req, linked.Token);

                // Detect Cloudflare block (403/503 with cf-ray header or cloudflare server)
                bool isCf = resp.Headers.Contains("cf-ray") || resp.Headers.Server.ToString().Contains("cloudflare");
                if (isCf && ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 503))
                {
                    if (_cfBypass != null)
                    {
                        log?.Invoke("[cloudflare] Using bypass...");
                        return await FetchWithBypassAsync(url, log, ct);
                    }
                    last = new Exception("Cloudflare blocked the request and no bypass is configured.");
                    break;
                }

                // Also trigger bypass on any 403/503 for known CF-protected sites,
                // even if CF headers aren't present (some CDN configs omit them)
                if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 503)
                {
                    bool isKnownCfSite = IsCfProtectedSite(url);
                    if (isKnownCfSite && _cfBypass != null)
                    {
                        log?.Invoke($"[CF bypass] {(int)resp.StatusCode} (no CF header) on {url}");
                        string bypassed = await FetchWithBypassAsync(url, log, ct);
                        log?.Invoke($"[CF bypass] got {bypassed.Length}b, cf={bypassed.Contains("cf-chl-opt")}");
                        return bypassed;
                    }
                }

                // Some reader backends (e.g. ishuku.net) serve the first chapter without a session
                // and answer 401 for the rest until the client POSTs a reader-session endpoint; the
                // Set-Cookie it returns is stored and replayed on the immediate retry below.
                if ((int)resp.StatusCode == 401 && !sessionRefreshed)
                {
                    string? sessionUrl = ReaderSessionUrlFor(url);
                    if (sessionUrl is not null)
                    {
                        sessionRefreshed = true;
                        log?.Invoke($"[reader-session] 401 — establishing reader session at {sessionUrl}");
                        await EstablishReaderSessionAsync(sessionUrl, log, ct);
                        continue;
                    }
                }

                if (resp.IsSuccessStatusCode)
                {
                    byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(linked.Token);

                    // Use Latin-1 (ISO-8859-1) to scan the raw bytes — it maps all 256
                    // byte values 1:1, so ASCII-range content (like charset declarations
                    // and CF challenge markers) is preserved intact even in GBK/Big5 pages.
                    // Using ASCII would replace bytes > 127 with '?' and break the regex.
                    string latin1 = Encoding.Latin1.GetString(rawBytes);

                    bool isCfChallenge = CloudflareHelper.IsChallenge(latin1);

                    // Also detect the czbooks login-wall stub (tiny page with no real content)
                    bool isLoginWall = rawBytes.Length < 2000 &&
                                       (latin1.Contains("Facebook") || latin1.Contains("Google") || latin1.Contains("Line")) &&
                                       latin1.Contains("czbooks");

                    if (isCfChallenge || isLoginWall)
                    {
                        if (_cfBypass != null)
                        {
                            log?.Invoke(isCfChallenge
                                ? "[cloudflare] JS challenge detected, using bypass..."
                                : "[cloudflare] Login wall detected, using bypass...");
                            return await FetchWithBypassAsync(url, log, ct);
                        }
                        last = new Exception("Cloudflare/login wall detected and no bypass is configured.");
                        break;
                    }

                    return HtmlCharset.Decode(rawBytes, url, resp.Content.Headers.ContentType?.CharSet);
                }

                resp.EnsureSuccessStatusCode(); // throws for non-success
                return ""; // unreachable
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CloudflareExpiredException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                bool isKnownCfSite = IsCfProtectedSite(url);
                if (isKnownCfSite && _cfBypass != null)
                {
                    log?.Invoke($"[CF bypass] Request/connection failed on {url} ({ex.Message}). Falling back to CF bypass...");
                    try
                    {
                        return await FetchWithBypassAsync(url, log, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (CloudflareExpiredException)
                    {
                        throw;
                    }
                    catch (Exception bypassEx)
                    {
                        last = new Exception($"Standard fetch failed: {ex.Message}. Bypass also failed: {bypassEx.Message}", ex);
                    }
                }
                if (i < retries)
                {
                    await Task.Delay(delay, ct);
                    delay = Math.Min(delay * 2, 8000);
                }
            }
        }

        throw new Exception($"Fetch failed: {url} — {last?.Message}");
    }

    /// <summary>
    /// Sends an HTTP POST with a pre-encoded form body and returns the response HTML
    /// (following any redirects). Uses the same charset auto-detection as <see cref="Fetch"/>.
    /// </summary>
    public async Task<string> FetchPost(string url, string formBody, string bodyCharset = "utf-8",
        int retries = 3, Action<string>? log = null, CancellationToken ct = default)
    {
        int delay = 500;
        Exception? last = null;

        for (int i = 0; i <= retries; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                var uri = new Uri(url);
                req.Headers.Add("Referer", $"{uri.Scheme}://{uri.Host}/");

                string? bypassCookies = _cfBypass is not null ? await _cfBypass.GetCookiesAsync(uri.Host, ct) : null;
                if (!string.IsNullOrEmpty(bypassCookies))
                    req.Headers.TryAddWithoutValidation("Cookie", bypassCookies);

                // Encode the pre-built form body using ASCII (it's already %-encoded)
                var bodyBytes = Encoding.ASCII.GetBytes(formBody);
                req.Content = new ByteArrayContent(bodyBytes);
                req.Content.Headers.ContentType =
                    new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded")
                    { CharSet = bodyCharset };

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(TimeSpan.FromSeconds(15));
                using var resp = await _site.SendAsync(req, linked.Token);

                bool isCf = resp.Headers.Contains("cf-ray") || resp.Headers.Server.ToString().Contains("cloudflare");
                if (((int)resp.StatusCode == 403 || (int)resp.StatusCode == 503) && (isCf || IsCfProtectedSite(url)))
                    throw new CloudflareExpiredException(uri.Host, url, false);

                if (resp.IsSuccessStatusCode)
                {
                    byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(linked.Token);
                    string latin1 = Encoding.Latin1.GetString(rawBytes);

                    if (CloudflareHelper.IsChallenge(latin1))
                        throw new CloudflareExpiredException(uri.Host, url, false);

                    string decoded = HtmlCharset.Decode(rawBytes, url, resp.Content.Headers.ContentType?.CharSet);

                    if (CloudflareHelper.IsChallenge(decoded))
                        throw new CloudflareExpiredException(uri.Host, url, false);

                    return decoded;
                }

                resp.EnsureSuccessStatusCode();
                return "";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (CloudflareExpiredException) { throw; }
            catch (Exception ex)
            {
                last = ex;
                if (i < retries)
                {
                    await Task.Delay(delay, ct);
                    delay = Math.Min(delay * 2, 8000);
                }
            }
        }

        throw new Exception($"FetchPost failed: {url} — {last?.Message}");
    }

    /// <summary>
    /// Sends an HTTP POST with a raw body (e.g. a JSON API call) and returns the response decoded
    /// as UTF-8. Used by adapters whose chapter text is only reachable through a JSON API.
    /// </summary>
    public async Task<string> FetchPostAsync(string url, string body, string contentType,
        Action<string>? log = null, CancellationToken ct = default)
    {
        int delay = 500;
        Exception? last = null;

        for (int i = 0; i <= 3; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                var uri = new Uri(url);
                req.Headers.Add("Referer", $"{uri.Scheme}://{uri.Host}/");
                req.Content = new StringContent(body, Encoding.UTF8, contentType);

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(TimeSpan.FromSeconds(15));
                using var resp = await _site.SendAsync(req, linked.Token);

                bool isCf = resp.Headers.Contains("cf-ray") ||
                            resp.Headers.Server.ToString().Contains("cloudflare", StringComparison.OrdinalIgnoreCase);
                if (((int)resp.StatusCode is 403 or 503) && (isCf || IsCfProtectedSite(url)))
                    throw new CloudflareExpiredException(uri.Host, url, false);

                resp.EnsureSuccessStatusCode();
                byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(linked.Token);
                return Encoding.UTF8.GetString(rawBytes);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (CloudflareExpiredException) { throw; }
            catch (Exception ex)
            {
                last = ex;
                if (i < 3)
                {
                    await Task.Delay(delay, ct);
                    delay = Math.Min(delay * 2, 8000);
                }
            }
        }

        throw new Exception($"FetchPostAsync failed: {url} — {last?.Message}");
    }

    private async Task<string> FetchWithBypassAsync(string url, Action<string>? log, CancellationToken ct)
    {
        string bypassed = await _cfBypass!.FetchAsync(url, log, ct);
        if (CloudflareHelper.IsChallenge(bypassed))
            throw new CloudflareExpiredException(new Uri(url).Host, url, false);
        return bypassed;
    }

    private static bool IsCfProtectedSite(string url) =>
        BookService.Adapters.Any(a => a.RequiresCfBypass && a.Matches(url)) ||
        DiscoverService.Sources.Any(s => s.RequiresCfBypass && url.Contains(s.SiteName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Returns the reader-session endpoint declared by the adapter matching <paramref name="url"/>,
    /// or null when the site needs no session handshake.
    /// </summary>
    private static string? ReaderSessionUrlFor(string url)
    {
        foreach (var adapter in BookService.Adapters)
            if (adapter.ReaderSessionUrl is { Length: > 0 } sessionUrl && adapter.Matches(url))
                return sessionUrl;
        return null;
    }

    /// <summary>
    /// POSTs <paramref name="sessionUrl"/> and stores the Set-Cookie it returns (e.g. ishuku.net's
    /// books_reader) in the per-host reader-cookie jar so the follow-up retry carries it. A failure
    /// here is logged rather than thrown — the retry decides whether the session actually worked.
    /// </summary>
    private async Task EstablishReaderSessionAsync(string sessionUrl, Action<string>? log, CancellationToken ct)
    {
        var uri = new Uri(sessionUrl);
        using var req = new HttpRequestMessage(HttpMethod.Post, sessionUrl);
        req.Headers.Add("Referer", $"{uri.Scheme}://{uri.Host}/");
        req.Content = new ByteArrayContent(Array.Empty<byte>());

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(10));
        using var resp = await _site.SendAsync(req, linked.Token);

        string? cookie = ExtractSessionCookie(resp);
        if (cookie is not null)
            _readerCookies[uri.Host] = cookie;
        else
            _readerCookies.TryRemove(uri.Host, out _);

        log?.Invoke($"[reader-session] {(int)resp.StatusCode} (cookie {(cookie is null ? "absent" : "captured")})");
    }

    /// <summary>
    /// Returns the first "name=value" pair from the response's Set-Cookie headers — the Path,
    /// Max-Age, HttpOnly and Secure attributes are irrelevant because the cookie is replayed on
    /// the same host/path by the reader-cookie jar — or null when no cookie was set.
    /// </summary>
    private static string? ExtractSessionCookie(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Set-Cookie", out var values)) return null;
        foreach (var raw in values)
        {
            int semi = raw.IndexOf(';');
            string pair = (semi >= 0 ? raw[..semi] : raw).Trim();
            if (pair.Contains('=')) return pair;
        }
        return null;
    }

    public void Dispose() => _site.Dispose();
}

/// <summary>
/// Implement this interface per platform to handle Cloudflare challenges.
/// Windows: use Playwright. Android: use a WebView.
/// </summary>
public interface ICloudflareBypass
{
    /// <summary>
    /// Fetches <paramref name="url"/> through the platform's bypassed browser session.
    /// <paramref name="log"/> receives progress/warning lines for the caller's log (e.g. the
    /// download log) — for instance when a hidden-WebView fetch has to wait for the app to
    /// come back to the foreground.
    /// </summary>
    Task<string> FetchAsync(string url, Action<string>? log = null, CancellationToken ct = default);

    /// <summary>
    /// Returns the current cookies stored for the given host (e.g. "noveldex.io")
    /// as a single Cookie header value string, e.g. "cf_clearance=abc; __cf_bm=xyz".
    /// Returns null if no cookies are available.
    ///
    /// Async so platforms whose cookie lookup is asynchronous (e.g. Playwright on
    /// Windows) do not block the request pipeline with a sync-over-async wait.
    /// </summary>
    Task<string?> GetCookiesAsync(string host, CancellationToken ct = default);
}
