using System.Text;
using System.Text.RegularExpressions;

namespace Shuka.Core;

/// <summary>
/// Fetches web pages with charset auto-detection and Cloudflare detection.
/// On Android, inject a ICloudflareBypass implementation to handle CF challenges
/// via a WebView instead of Playwright.
/// </summary>
public class HttpFetcher : IBrowserFetcher, IDisposable
{
    private readonly HttpClient _site;
    private readonly ICloudflareBypass? _cfBypass;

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

    public async Task<string> Fetch(string url, int retries = 3, Action<string>? log = null,
        CancellationToken ct = default, bool forceBypass = false)
    {
        if (forceBypass && _cfBypass != null)
        {
            log?.Invoke($"[CF bypass] Forcing bypass on {url}");
            string bypassed = await _cfBypass.FetchAsync(url, ct);
            if (CloudflareHelper.IsChallenge(bypassed))
                throw new CloudflareExpiredException(new Uri(url).Host, url, false);
            return bypassed;
        }

        int delay = 500;
        Exception? last = null;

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
                string? bypassCookies = _cfBypass?.GetCookies(uri.Host);
                if (!string.IsNullOrEmpty(bypassCookies))
                    req.Headers.TryAddWithoutValidation("Cookie", bypassCookies);


                // 10s per attempt — fast enough to detect dead connections,
                // long enough for slow servers. Retries handle transient failures.
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(TimeSpan.FromSeconds(10));
                var resp = await _site.SendAsync(req, linked.Token);

                // Detect Cloudflare block (403/503 with cf-ray header or cloudflare server)
                bool isCf = resp.Headers.Contains("cf-ray") || resp.Headers.Server.ToString().Contains("cloudflare");
                if (isCf && ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 503))
                {
                    if (_cfBypass != null)
                    {
                        log?.Invoke("[cloudflare] Using bypass...");
                        string bypassed = await _cfBypass.FetchAsync(url, ct);
                        if (CloudflareHelper.IsChallenge(bypassed))
                            throw new CloudflareExpiredException(new Uri(url).Host, url, false);
                        return bypassed;
                    }
                    throw new Exception("Cloudflare blocked the request and no bypass is configured.");
                }

                // Also trigger bypass on any 403/503 for known CF-protected sites,
                // even if CF headers aren't present (some CDN configs omit them)
                if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 503)
                {
                    bool isKnownCfSite = IsCfProtectedSite(url);
                    if (isKnownCfSite && _cfBypass != null)
                    {
                        log?.Invoke($"[CF bypass] {(int)resp.StatusCode} (no CF header) on {url}");
                        string bypassed = await _cfBypass.FetchAsync(url, ct);
                        if (CloudflareHelper.IsChallenge(bypassed))
                            throw new CloudflareExpiredException(new Uri(url).Host, url, false);
                        log?.Invoke($"[CF bypass] got {bypassed.Length}b, cf={bypassed.Contains("cf-chl-opt")}");
                        return bypassed;
                    }
                }

                if (resp.IsSuccessStatusCode)
                {
                    byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(ct);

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
                            string bypassed = await _cfBypass.FetchAsync(url, ct);
                            if (CloudflareHelper.IsChallenge(bypassed))
                                throw new CloudflareExpiredException(new Uri(url).Host);
                            return bypassed;
                        }
                        throw new Exception("Cloudflare/login wall detected and no bypass is configured.");
                    }

                    // Detect charset: prioritize HTML meta tag for CJK encodings (CDNs like Cloudflare often inject false UTF-8 headers)
                    string head = latin1[..Math.Min(latin1.Length, 4096)];
                    var cm = Regex.Match(head, @"charset\s*=\s*[""']?\s*([\w-]+)", RegexOptions.IgnoreCase);

                    string charset;
                    if (cm.Success && (cm.Groups[1].Value.Equals("gbk", StringComparison.OrdinalIgnoreCase) ||
                                       cm.Groups[1].Value.Equals("gb2312", StringComparison.OrdinalIgnoreCase) ||
                                       cm.Groups[1].Value.Equals("big5", StringComparison.OrdinalIgnoreCase) ||
                                       cm.Groups[1].Value.Equals("gb18030", StringComparison.OrdinalIgnoreCase)))
                    {
                        charset = cm.Groups[1].Value.Trim();
                    }
                    else if (url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase))
                    {
                        charset = "gbk";
                    }
                    else if (!string.IsNullOrWhiteSpace(resp.Content.Headers.ContentType?.CharSet))
                    {
                        charset = resp.Content.Headers.ContentType.CharSet.Trim().Trim('"');
                    }
                    else if (cm.Success)
                    {
                        charset = cm.Groups[1].Value.Trim();
                    }
                    else
                    {
                        charset = "utf-8";
                    }

                    // Normalize common aliases that .NET may not recognise by name
                    charset = charset.ToLowerInvariant() switch
                    {
                        "gb2312" or "gb_2312" or "csgb2312" or "x-gbk" or "chinese" => "gbk",
                        "big5" or "csbig5" or "x-x-big5" => "big5",
                        _ => charset
                    };

                    Encoding enc;
                    try { enc = Encoding.GetEncoding(charset); }
                    catch { enc = Encoding.UTF8; }

                    string decoded = enc.GetString(rawBytes);

                    // If decoded as UTF-8 but contains replacement character markers, retry with GBK
                    if (enc == Encoding.UTF8 && decoded.Contains('\uFFFD'))
                    {
                        try
                        {
                            var gbkEnc = Encoding.GetEncoding("gbk");
                            string gbkDecoded = gbkEnc.GetString(rawBytes);
                            if (!gbkDecoded.Contains('\uFFFD'))
                                decoded = gbkDecoded;
                        }
                        catch { }
                    }

                    return decoded;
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
                        return await _cfBypass.FetchAsync(url, ct);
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
                await Task.Delay(delay, ct);
                delay = Math.Min(delay * 2, 8000);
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

                string? bypassCookies = _cfBypass?.GetCookies(uri.Host);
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
                var resp = await _site.SendAsync(req, linked.Token);

                bool isCf = resp.Headers.Contains("cf-ray") || resp.Headers.Server.ToString().Contains("cloudflare");
                if (((int)resp.StatusCode == 403 || (int)resp.StatusCode == 503) && (isCf || IsCfProtectedSite(url)))
                    throw new CloudflareExpiredException(uri.Host, url, false);

                if (resp.IsSuccessStatusCode)
                {
                    byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(ct);
                    string latin1 = Encoding.Latin1.GetString(rawBytes);

                    if (CloudflareHelper.IsChallenge(latin1))
                        throw new CloudflareExpiredException(uri.Host, url, false);

                    string charset = "utf-8";
                    string? ctHeader = resp.Content.Headers.ContentType?.CharSet;
                    if (!string.IsNullOrWhiteSpace(ctHeader))
                        charset = ctHeader.Trim().Trim('"');
                    else
                    {
                        string head = latin1[..Math.Min(latin1.Length, 4096)];
                        var cm = Regex.Match(head, @"charset\s*=\s*[""']?\s*([\w-]+)", RegexOptions.IgnoreCase);
                        if (cm.Success) charset = cm.Groups[1].Value.Trim();
                    }

                    charset = charset.ToLowerInvariant() switch
                    {
                        "gb2312" or "gb_2312" or "csgb2312" or "x-gbk" or "chinese" => "gbk",
                        "big5" or "csbig5" or "x-x-big5" => "big5",
                        _ => charset
                    };

                    Encoding enc;
                    try { enc = Encoding.GetEncoding(charset); }
                    catch { enc = Encoding.UTF8; }
                    string decoded = enc.GetString(rawBytes);

                    if (CloudflareHelper.IsChallenge(decoded))
                        throw new CloudflareExpiredException(uri.Host, url, false);

                    return decoded;
                }

                resp.EnsureSuccessStatusCode();
                return "";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (CloudflareExpiredException) { throw; }
            catch (Exception ex) { last = ex; await Task.Delay(delay, ct); delay = Math.Min(delay * 2, 8000); }
        }

        throw new Exception($"FetchPost failed: {url} — {last?.Message}");
    }

    private static bool IsCfProtectedSite(string url) =>
        BookService.Adapters.Any(a => a.RequiresCfBypass && a.Matches(url)) ||
        DiscoverService.Sources.Any(s => s.RequiresCfBypass && url.Contains(s.SiteName, StringComparison.OrdinalIgnoreCase));

    public void Dispose() => _site.Dispose();
}

/// <summary>
/// Implement this interface per platform to handle Cloudflare challenges.
/// Windows: use Playwright. Android: use a WebView.
/// </summary>
public interface ICloudflareBypass
{
    Task<string> FetchAsync(string url, CancellationToken ct = default);

    /// <summary>
    /// Returns the current cookies stored for the given host (e.g. "noveldex.io")
    /// as a single Cookie header value string, e.g. "cf_clearance=abc; __cf_bm=xyz".
    /// Returns null if no cookies are available.
    /// </summary>
    string? GetCookies(string host);
}
