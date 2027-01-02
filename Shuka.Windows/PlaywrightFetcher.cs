using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka;

/// <summary>
/// Windows Playwright-based ICloudflareBypass + general HTTP fetcher.
/// Reuses a single persistent browser context across all fetches for performance.
/// CF clearance cookies are stored in %LocalAppData%\Shuka\browser-profile and
/// survive between runs — after one successful --solve-cf the headless fetches
/// work without retries.
/// </summary>
internal sealed class PlaywrightFetcher : IBrowserFetcher, IPostFetcher, ICloudflareBypass, IBinaryFetcher, IAsyncDisposable
{
    private const int MaxSharedPageUses = 100;

    // How long to wait for a Cloudflare challenge to clear in headless mode before escalating to a
    // visible browser. Headless Chromium clears a lightweight JS challenge in a few seconds; a
    // managed challenge that is still up after this long never clears headlessly (e.g. xbanxia.cc),
    // so a visible browser is required.
    private static readonly TimeSpan HeadlessChallengeTimeout = TimeSpan.FromSeconds(15);
    private const int HeadedChallengeTimeoutSeconds = 40;
    private static readonly NoveldexAdapter SharedNoveldexAdapter = new();
    private static readonly Regex ShubaCatalogUrlRegex = new(
        @"/book/\d+/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private readonly HttpClient _site;
    private readonly Action<string>? _defaultLog;
    private readonly SemaphoreSlim _sem = new(1, 1);

    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private IPage? _sharedPage;
    private int _sharedPageUses;
    private IBrowserContext? _noveldexContext;  // visible (non-headless) context for noveldex
    private IPage? _noveldexWarmPage;           // kept open to maintain session activity
    private int _disposed;

    // Reader-session cookies captured from a site's ISiteAdapter.ReaderSessionUrl handshake
    // (e.g. ishuku.net's books_reader, scoped Path=/api/). Playwright's CookiesAsync(host) only
    // returns cookies matching the bare host URL, so a path-scoped /api/ cookie would be missed;
    // capturing it against the session URL and replaying it here keeps the retry authenticated.
    private readonly ConcurrentDictionary<string, string> _readerCookies = new(StringComparer.OrdinalIgnoreCase);

    // Set once a headless fetch is stuck on a Cloudflare challenge that only clears in a visible
    // browser (e.g. xbanxia.cc's managed challenge). From then on the shared context is launched
    // non-headless so every later fetch and the cover download reuse the same cleared session.
    private bool _headedMode;

    public PlaywrightFetcher(HttpClient siteClient, Action<string>? defaultLog = null)
    {
        _site = siteClient;
        _defaultLog = defaultLog;
    }

    // ── ICloudflareBypass explicit implementation — GetCookiesAsync ───────────

    /// <inheritdoc/>
    public async Task<string?> GetCookiesAsync(string host, CancellationToken ct = default)
    {
        // On Windows, Playwright maintains cookies in its browser profile directory.
        // We read them from the active context so HttpFetcher can inject them.
        // Take the context lock so a concurrent ResetBrowserContextAsync / noveldex setup
        // cannot close the context out from under this read.
        await _sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ctx = _noveldexContext ?? _context;
            if (ctx == null) return null;

            var cookies = await ctx.CookiesAsync(new[] { $"https://{host}" }).ConfigureAwait(false);
            if (cookies == null || cookies.Count == 0) return null;
            return string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
        }
        catch { return null; }
        finally { _sem.Release(); }
    }

    // ── Public fetch entry point ──────────────────────────────────────────────

    /// <summary>
    /// Fetches a URL. For JS-rendered sites goes straight to Playwright;
    /// for other sites tries plain HTTP first and falls back on CF detection.
    /// </summary>
    public async Task<string> FetchAsync(string url, int retries = 2, CancellationToken ct = default, Action<string>? log = null)
    {
        log ??= _defaultLog;

        // Known JS-rendered sites — skip HTTP entirely and use Playwright
        if (url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase) ||
            WtrLabAdapter.IsWtrLabChapterUrl(url))
            return await FetchWithPlaywrightVerified(url, ct: ct, log: log);

        int delay = 1000;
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

                // Reuse any clearance cookies already obtained by an active Playwright session,
                // plus any reader-session cookie captured from a ReaderSessionUrl handshake.
                string? clearanceCookies = null;
                if (_context != null || _noveldexContext != null)
                    clearanceCookies = await GetCookiesAsync(uri.Host, ct).ConfigureAwait(false);

                _readerCookies.TryGetValue(uri.Host, out string? readerCookie);
                string cookieHeader = string.Join("; ",
                    new[] { clearanceCookies, readerCookie }.Where(c => !string.IsNullOrEmpty(c)));
                if (cookieHeader.Length > 0)
                    req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

                bool usePlaywright = false;
                byte[] bytes = Array.Empty<byte>();
                string? contentTypeCharSet = null;

                using (var resp = await _site.SendAsync(req, linked.Token))
                {
                    bool isCf = resp.Headers.Contains("cf-ray") ||
                                resp.Headers.Server.ToString().Contains("cloudflare", StringComparison.OrdinalIgnoreCase);
                    if (((int)resp.StatusCode is 403 or 503) && (isCf || IsCfProtectedSite(url)))
                    {
                        usePlaywright = true;
                    }
                    // Some reader backends (e.g. ishuku.net) serve the first chapter without a
                    // session and answer 401 for the rest until the client POSTs a reader-session
                    // endpoint; the cookie is captured and replayed by the injection above on retry.
                    else if ((int)resp.StatusCode == 401 && !sessionRefreshed &&
                             ReaderSessionUrlFor(url) is { } sessionUrl)
                    {
                        sessionRefreshed = true;
                        log?.Invoke($"[reader-session] 401 — establishing reader session at {sessionUrl}");
                        await EstablishReaderSessionAsync(sessionUrl, log, ct);
                        continue;
                    }
                    else
                    {
                        resp.EnsureSuccessStatusCode();
                        bytes = await resp.Content.ReadAsByteArrayAsync(linked.Token);
                        contentTypeCharSet = resp.Content.Headers.ContentType?.CharSet;
                        string latin1Pre = Encoding.Latin1.GetString(bytes);
                        if (CloudflareHelper.IsChallenge(latin1Pre))
                            usePlaywright = true;
                    }
                }

                if (usePlaywright)
                    return await FetchWithPlaywrightVerified(url, ct: ct, log: log);

                string result = HtmlCharset.Decode(bytes, url, contentTypeCharSet);

                if (CloudflareHelper.IsChallenge(result) ||
                    (result.Contains("请稍候", StringComparison.OrdinalIgnoreCase) &&
                     result.Contains("cloudflare", StringComparison.OrdinalIgnoreCase)))
                    return await FetchWithPlaywrightVerified(url, ct: ct, log: log);

                return result;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CloudflareExpiredException)
            {
                throw;
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                throw new Exception($"Fetch failed ({(int)ex.StatusCode}): {url}", ex);
            }
            catch (Exception ex)
            {
                last = ex;
                if (i < retries)
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    delay = Math.Min(delay * 2, 16000);
                }
            }
        }
        throw new Exception($"Fetch failed: {url} — {last?.Message}");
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
    /// POSTs a site's reader-session endpoint (e.g. ishuku.net's /api/reader/session) through the
    /// Playwright context so the Set-Cookie it returns lands in that context's cookie jar, then
    /// captures it for the host. The cookie is replayed by FetchAsync's Cookie-header injection on
    /// the retry. A failure here is logged rather than thrown — the retry decides if it worked.
    /// </summary>
    private async Task EstablishReaderSessionAsync(string sessionUrl, Action<string>? log, CancellationToken ct)
    {
        await _sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_context == null && _noveldexContext == null)
                await EnsureBrowserAsync(log).ConfigureAwait(false);

            var ctx = _noveldexContext ?? _context;
            if (ctx == null) return;

            var uri = new Uri(sessionUrl);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            await using var resp = await ctx.APIRequest.PostAsync(sessionUrl, new APIRequestContextOptions
            {
                Headers = new Dictionary<string, string> { ["Referer"] = $"{uri.Scheme}://{uri.Host}/" },
                Timeout = 30000,
                FailOnStatusCode = false,
            }).WaitAsync(timeoutCts.Token).ConfigureAwait(false);

            // Read the cookies against the session URL (not the bare host) so a path-scoped
            // /api/ cookie is included; CookiesAsync(host) would filter it out.
            var cookies = await ctx.CookiesAsync(new[] { sessionUrl }).ConfigureAwait(false);
            if (cookies is { Count: > 0 })
                _readerCookies[uri.Host] = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
            else
                _readerCookies.TryRemove(uri.Host, out _);

            log?.Invoke($"[reader-session] {(int)resp.Status} (cookie {(cookies is { Count: > 0 } ? "captured" : "absent")})");
        }
        catch (Exception ex)
        {
            log?.Invoke($"[reader-session] failed: {ex.Message}");
        }
        finally
        {
            _sem.Release();
        }
    }

    Task<string> IBrowserFetcher.FetchAsync(string url, Action<string>? log, CancellationToken ct, bool forceBypass) =>
        forceBypass
            ? FetchWithPlaywrightVerified(url, ct: ct, log: log ?? _defaultLog)
            : FetchAsync(url, ct: ct, log: log ?? _defaultLog);

    /// <inheritdoc/>
    public async Task<string> FetchPostAsync(string url, string body, string contentType,
        Action<string>? log = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        var uri = new Uri(url);
        req.Headers.Add("Referer", $"{uri.Scheme}://{uri.Host}/");
        req.Content = new StringContent(body, Encoding.UTF8, contentType);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(TimeSpan.FromSeconds(30));
        using var resp = await _site.SendAsync(req, linked.Token);
        resp.EnsureSuccessStatusCode();
        byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync(linked.Token);
        return Encoding.UTF8.GetString(rawBytes);
    }

    // ICloudflareBypass — used by Shuka.Core's HttpFetcher on Android;
    // on Windows we call FetchWithPlaywrightVerified directly.
    Task<string> ICloudflareBypass.FetchAsync(string url, Action<string>? log = null, CancellationToken ct = default) =>
        FetchWithPlaywrightVerified(url, ct: ct, log: log ?? _defaultLog);

    // ── IBinaryFetcher — raw bytes through the cleared browser session ────────

    /// <inheritdoc/>
    public async Task<byte[]?> FetchBinaryAsync(string url, string? referer = null,
        Action<string>? log = null, CancellationToken ct = default)
    {
        await _sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ctx = _noveldexContext ?? _context;
            if (ctx == null)
            {
                await EnsureBrowserAsync(log ?? _defaultLog);
                ctx = _noveldexContext ?? _context;
            }


            if (ctx == null) return null;

            // BrowserContext.APIRequest shares the context's cookie jar, so a CF-protected cover
            // host such as image.xbanxia.cc is served once the context holds the site's clearance.
            var headers = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(referer)) headers["Referer"] = referer;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

            await using var resp = await ctx.APIRequest.GetAsync(url, new APIRequestContextOptions
            {
                Headers = headers,
                Timeout = 30000,
                FailOnStatusCode = false,
            }).WaitAsync(timeoutCts.Token).ConfigureAwait(false);

            if (!resp.Ok) return null;
            byte[] body = await resp.BodyAsync().ConfigureAwait(false);
            return body.Length > 0 ? body : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
        finally
        {
            _sem.Release();
        }
    }

    // ── Playwright verified fetch ─────────────────────────────────────────────

    private async Task<string> FetchWithPlaywrightVerified(
        string url, int maxAttempts = 3, CancellationToken ct = default, Action<string>? log = null)
    {
        log ??= _defaultLog;
        int attempts = WtrLabAdapter.IsWtrLabChapterUrl(url) ? 1 : maxAttempts;
        await _sem.WaitAsync(ct);
        try
        {
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                string html = await FetchWithPlaywright(url, ct, log);

                bool isChallenge = CloudflareHelper.IsChallenge(html) ||
                    (html.Contains("请稍候", StringComparison.OrdinalIgnoreCase) &&
                     html.Contains("cloudflare", StringComparison.OrdinalIgnoreCase));

                if (!isChallenge) return html;

                if (attempt < attempts)
                {
                    log?.Invoke($"[CF retry {attempt}/{attempts}, waiting {attempt * 4}s]");
                    await Task.Delay(attempt * 4000, ct);
                }
            }
            // All retries exhausted — still getting CF challenge. Throw so callers know why.
            string host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
            throw new CloudflareBlockedException(host, url);
        }
        finally
        {
            _sem.Release();
        }
    }

    private async Task<string> FetchWithPlaywright(string url, CancellationToken ct = default, Action<string>? log = null)
    {
        // noveldex.io chapter pages encrypt content and detect headless Chromium.
        // Try headless first, fall back to visible context if content doesn't load.
        // Once the visible noveldex context is open, keep reusing it directly to avoid
        // persistent profile lock collisions with the headless context.
        if (IsNoveldexUrl(url))
        {
            if (_noveldexContext != null)
                return await FetchWithNoveldexStrategy(url, _noveldexContext, ct, useHeadless: false, log);

            await EnsureBrowserAsync(log);

            // Try headless first (reuses main context)
            string html = await FetchWithNoveldexStrategy(url, _context!, ct, useHeadless: true, log);

            bool isLockedHtml = NoveldexAdapter.IsNoveldexPaywalled(html);

            // If headless failed to get real content AND it's not a paywalled/locked chapter, try visible context as fallback
            if (IsNoveldexChapterUrl(url) && html.Length < 1000 && !isLockedHtml)
            {
                log?.Invoke("[noveldex] Headless failed, trying visible browser...");
                html = await FetchWithNoveldexStrategy(url, await EnsureNoveldexContextAsync(log, ct), ct, useHeadless: false, log);
            }
            return html;
        }

        // Non-noveldex sites reuse a persistent page inside the shared context (rotated
        // periodically) to avoid per-chapter tab creation overhead and unconditional sleeps.
        for (int browserAttempt = 0; browserAttempt < 2; browserAttempt++)
        {
            await EnsureBrowserAsync(log);
            try
            {
                var page = await GetOrCreateSharedPageAsync(ct);
                ct.ThrowIfCancellationRequested();
                await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });

                // Wait for CF/bot challenges to clear. Headless gets a short deadline: a challenge
                // still up after it never clears without a visible browser (see below), so there is
                // nothing to gain from waiting the full window.
                var deadline = _headedMode
                    ? DateTime.UtcNow.AddSeconds(HeadedChallengeTimeoutSeconds)
                    : DateTime.UtcNow.Add(HeadlessChallengeTimeout);
                bool loggedWait = false;
                bool cleared = false;
                while (DateTime.UtcNow < deadline)
                {
                    ct.ThrowIfCancellationRequested();
                    string? t = null;
                    try { t = await page.TitleAsync(); }
                    catch (PlaywrightException) { /* page redirecting */ }

                    // The <title> flips to the target page's own title while a challenge is still in
                    // flight (the response is a truncated stub carrying the real title), so also
                    // require that the challenge redirect parameter is gone before calling it clear.
                    if (t != null && !CloudflareHelper.IsChallengeTitle(t) &&
                        !CloudflareHelper.IsChallengeInFlightUrl(page.Url))
                    {
                        cleared = true;
                        break;
                    }

                    // JSON API endpoints (e.g. /api/chapters/...) have an empty document.title
                    // which IsChallengeTitle("") treats as pending; accept them right away.
                    if (string.IsNullOrEmpty(t) && !CloudflareHelper.IsChallengeInFlightUrl(page.Url))
                    {
                        string? contentType = null;
                        try { contentType = await page.EvaluateAsync<string>("() => document.contentType || ''"); }
                        catch (PlaywrightException) { }
                        if (contentType != null && contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                        {
                            cleared = true;
                            break;
                        }
                    }

                    if (!loggedWait)
                    {
                        log?.Invoke("Waiting for Cloudflare challenge...");
                        loggedWait = true;
                    }
                    await Task.Delay(1000, ct);
                }

                ct.ThrowIfCancellationRequested();

                // Headless could not clear the challenge: escalate to a visible browser for the
                // rest of the session and retry. Some managed challenges (e.g. xbanxia.cc) never
                // clear headlessly, and clearance obtained while visible is not accepted headless,
                // so the whole session must stay visible once escalated.
                if (!cleared && !_headedMode && browserAttempt == 0)
                {
                    log?.Invoke("[cloudflare] Headless challenge did not clear — retrying with a visible browser...");
                    _headedMode = true;
                    await DiscardSharedPageAsync();
                    await ResetBrowserContextCoreAsync();
                    continue;
                }

                // If we waited through a CF challenge interstitial, give the post-challenge
                // target document a moment to settle after redirecting.
                if (loggedWait)
                {
                    try { await page.WaitForLoadStateAsync(LoadState.DOMContentLoaded, new() { Timeout = 10000 }); }
                    catch (TimeoutException) { }
                    await Task.Delay(300, ct);
                }

                // On 69shuba catalog/chapter pages, wait for the main container to appear in the DOM
                // (resolves immediately for SSR pages; avoids an unconditional 1.5s sleep per chapter).
                if (url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase))
                {
                    if (ShubaCatalogUrlRegex.IsMatch(url))
                    {
                        try
                        {
                            await page.WaitForSelectorAsync("#catalog li, .catalog li, .mu_contain li",
                                new() { Timeout = 5000 });
                            await Task.Delay(250, ct);
                        }
                        catch { /* fall through — page may be an info page or already static */ }
                    }
                    else if (url.Contains("/txt/", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            await page.WaitForSelectorAsync(".txtnav", new() { Timeout = 3000 });
                        }
                        catch { /* fall through */ }
                    }
                }

                if (WtrLabAdapter.IsWtrLabChapterUrl(url))
                {
                    string? extractedHtml = await ExtractWtrLabChapterHtmlAsync(
                        page, WtrLabAdapter.GetChapterOrder(url), _headedMode, ct, log);
                    if (!string.IsNullOrEmpty(extractedHtml))
                    {
                        _sharedPageUses++;
                        return extractedHtml;
                    }

                    string rawHtml = await page.ContentAsync();
                    if (!_headedMode && CloudflareHelper.IsChallenge(rawHtml))
                    {
                        // Unlike Cloudflare's TLS-bound Managed Challenge on xbanxia.cc,
                        // WTR-LAB's Turnstile only checks an IP/session limit: solve it in
                        // a temporary visible window, copy cookies back to headless, and
                        // close the window immediately so downloading stays silent.
                        string? verifiedHtml = await VerifyWtrLabInVisibleBrowserAsync(url, ct, log);
                        if (!string.IsNullOrEmpty(verifiedHtml))
                        {
                            _sharedPageUses++;
                            return verifiedHtml;
                        }
                    }

                    _sharedPageUses++;
                    return rawHtml;
                }

                string html = await page.ContentAsync();
                _sharedPageUses++;
                return html;
            }
            catch (PlaywrightException ex) when (browserAttempt == 0 && !ct.IsCancellationRequested && IsBrowserClosedException(ex))
            {
                log?.Invoke("[cloudflare] Browser context closed unexpectedly — restarting...");
                await ResetBrowserContextCoreAsync();
                await EnsureBrowserAsync(log);
            }
            catch
            {
                await DiscardSharedPageAsync();
                throw;
            }
        }

        throw new InvalidOperationException($"Playwright fetch failed unexpectedly for {url}");
    }

    /// <summary>
    /// Opens a temporary visible Chromium window when WTR-LAB triggers Turnstile/reCAPTCHA,
    /// waits for the user to complete verification and the chapter to render, syncs cookies back
    /// to the headless context, and closes the visible window immediately so subsequent chapters
    /// continue headlessly.
    /// </summary>
    private async Task<string?> VerifyWtrLabInVisibleBrowserAsync(
        string url, CancellationToken ct, Action<string>? log)
    {
        log?.Invoke("[wtr-lab] Security verification needed — opening browser window (it will close automatically once solved)...");
        await EnsurePlaywrightAsync(log);

        string userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Shuka", "browser-profile-headed");
        Directory.CreateDirectory(userDataDir);

        var launchOptions = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless          = false,
            Channel           = "chromium",
            Args              = BrowserLaunchSecurity.DefaultArgs,
            IgnoreDefaultArgs = ["--enable-automation"],
            ViewportSize      = new() { Width = 1280, Height = 800 },
            JavaScriptEnabled = true,
        };

        IBrowserContext? visibleCtx = null;
        try
        {
            visibleCtx = await LaunchPersistentSafeAsync(_playwright!, userDataDir, "browser-profile-headed", launchOptions, log);
            await ApplyStealthInitScriptAsync(visibleCtx);

            if (_context != null)
                await CopyCookiesAsync(_context, visibleCtx);

            var visiblePage = visibleCtx.Pages.Count > 0
                ? visibleCtx.Pages[0]
                : await visibleCtx.NewPageAsync();

            await visiblePage.GotoAsync(url, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });

            string? extractedHtml = await ExtractWtrLabChapterHtmlAsync(
                visiblePage, WtrLabAdapter.GetChapterOrder(url), headed: true, ct, log);
            if (!string.IsNullOrEmpty(extractedHtml))
            {
                if (_context != null)
                    await CopyCookiesAsync(visibleCtx, _context);
                return extractedHtml;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[wtr-lab] Verification window failed: {ex.Message}");
        }
        finally
        {
            if (visibleCtx != null)
            {
                try { await visibleCtx.CloseAsync(); } catch { }
            }
        }

        return null;
    }

    private static async Task CopyCookiesAsync(IBrowserContext from, IBrowserContext to)
    {
        try
        {
            var cookies = await from.CookiesAsync();
            if (cookies.Count == 0) return;
            await to.AddCookiesAsync(cookies.Select(c => new Microsoft.Playwright.Cookie
            {
                Name     = c.Name,
                Value    = c.Value,
                Domain   = c.Domain,
                Path     = c.Path,
                Expires  = c.Expires,
                HttpOnly = c.HttpOnly,
                Secure   = c.Secure,
                SameSite = c.SameSite,
            }));
        }
        catch { /* best effort */ }
    }

    private static async Task<IBrowserContext> LaunchPersistentSafeAsync(
        IPlaywright playwright,
        string userDataDir,
        string profileName,
        BrowserTypeLaunchPersistentContextOptions launchOptions,
        Action<string>? log)
    {
        try
        {
            return await playwright.Chromium.LaunchPersistentContextAsync(userDataDir, launchOptions);
        }
        catch (PlaywrightException ex) when (IsProfileLockedException(ex))
        {
            log?.Invoke("[cloudflare] Browser profile is locked — retrying...");
            await Task.Delay(1500);
            try
            {
                return await playwright.Chromium.LaunchPersistentContextAsync(userDataDir, launchOptions);
            }
            catch (PlaywrightException ex2) when (IsProfileLockedException(ex2))
            {
                string altDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Shuka", profileName + "-alt");
                Directory.CreateDirectory(altDir);
                return await playwright.Chromium.LaunchPersistentContextAsync(altDir, launchOptions);
            }
        }
        catch
        {
            launchOptions.Channel = null;
            return await playwright.Chromium.LaunchPersistentContextAsync(userDataDir, launchOptions);
        }
    }

    private static async Task<string?> ExtractWtrLabChapterHtmlAsync(
        IPage page, int chapterOrder, bool headed, CancellationToken ct, Action<string>? log)
    {
        try
        {
            int timeoutMs = headed
                ? Math.Max(HeadedChallengeTimeoutSeconds, 90) * 1000
                : 25000;
            int headlessChallengeWaitMs = (int)HeadlessChallengeTimeout.TotalMilliseconds;
            await page.WaitForFunctionAsync(
                @"(arg) => {
                    const { isHeaded, headlessWaitMs } = arg;
                    const start = (window.__shukaWtrWaitStart ??= Date.now());
                    const bodyText = document.body ? (document.body.innerText || '') : '';
                    if (/You are not logged in|CHAPTER_LOCKED/i.test(bodyText)) return true;
                    const lines = document.querySelectorAll('.chapter-body .wtr-line');
                    if (lines && lines.length > 0) {
                        let text = '';
                        lines.forEach(el => { text += (el.innerText || ''); });
                        if (text.trim().length > 50 && !/[\u4e00-\u9fff]/.test(text)) return true;
                    }
                    // Give headless Chromium up to 15s (HeadlessChallengeTimeout) to auto-pass
                    // Turnstile without popping a visible window; escalate only if still blocked.
                    if (!isHeaded) {
                        const hasTurnstile = !!document.querySelector('.turnstile-challenge') ||
                            /Please complete the security check|unusual reading activity/i.test(bodyText);
                        if (hasTurnstile && (Date.now() - start) >= headlessWaitMs) return true;
                    }
                    return false;
                }",
                new { isHeaded = headed, headlessWaitMs = headlessChallengeWaitMs },
                new() { Timeout = timeoutMs });
        }
        catch (TimeoutException)
        {
            log?.Invoke("[wtr-lab] Chapter translation timed out.");
        }
        finally
        {
            try { await page.EvaluateAsync("() => { delete window.__shukaWtrWaitStart; }"); } catch { }
        }

        try
        {
            // Scope to the requested chapter's container (#chapter-{order}). The reader mounts
            // neighbouring chapters (prefetch in single_page mode, all chapters in "infinite"
            // reader_mode), so a global .chapter-body .wtr-line query would also collect the NEXT
            // chapter's lines. Fall back to the global query when the scoped container is empty.
            string orderLit = chapterOrder.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var paragraphs = await page.EvaluateAsync<string[]>(@"
                () => {
                    const order = __CHAPTER_ORDER__;
                    const collect = (nodeList) => {
                        const out = [];
                        nodeList.forEach(el => {
                            const t = (el.innerText || '').trim();
                            if (!t) return;
                            if (out.length === 0 && el.getAttribute('data-line') === '0' && /^Chapter\s+\d+\b/i.test(t))
                                return;
                            out.push(t);
                        });
                        return out;
                    };
                    const root = order >= 0 ? document.getElementById('chapter-' + order) : null;
                    let result = root ? collect(root.querySelectorAll('.chapter-body .wtr-line')) : [];
                    if (result.length === 0) result = collect(document.querySelectorAll('.chapter-body .wtr-line'));
                    return result;
                }".Replace("__CHAPTER_ORDER__", orderLit));

            if (paragraphs != null && paragraphs.Length > 0)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append("<html><body><div id=\"shuka-extracted\">");
                foreach (string para in paragraphs)
                {
                    sb.Append("<p>")
                      .Append(System.Net.WebUtility.HtmlEncode(para))
                      .Append("</p>");
                }
                sb.Append("</div></body></html>");
                return sb.ToString();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* fall back to page.ContentAsync() */ }

        return null;
    }

    private async Task<IPage> GetOrCreateSharedPageAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_sharedPage != null && !_sharedPage.IsClosed && _sharedPageUses < MaxSharedPageUses)
            return _sharedPage;

        await DiscardSharedPageAsync();
        _sharedPage = await _context!.NewPageAsync();
        _sharedPageUses = 0;
        return _sharedPage;
    }

    private async Task DiscardSharedPageAsync()
    {
        if (_sharedPage != null)
        {
            try { await _sharedPage.CloseAsync(); } catch { }
            _sharedPage = null;
        }
        _sharedPageUses = 0;
    }

    private static bool IsBrowserClosedException(PlaywrightException ex) =>
        ex.Message.Contains("closed", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("Target", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("disposed", StringComparison.OrdinalIgnoreCase);

    private static bool IsProfileLockedException(PlaywrightException ex) =>
        ex.Message.Contains("already in use", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("existing browser session", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("SingletonLock", StringComparison.OrdinalIgnoreCase);

    private async Task<string> FetchWithNoveldexStrategy(
        string url, IBrowserContext ctx, CancellationToken ct, bool useHeadless, Action<string>? log = null)
    {
        // For noveldex, reuse the warm page if available (and still open) to avoid creating 145+ tabs
        IPage page;
        bool shouldClose;
        if (!useHeadless)
        {
            if (_noveldexWarmPage is { IsClosed: true })
                _noveldexWarmPage = null;

            if (_noveldexWarmPage != null)
            {
                page = _noveldexWarmPage;
                shouldClose = false;
            }
            else
            {
                page = await ctx.NewPageAsync();
                _noveldexWarmPage = page;
                shouldClose = false;
            }
        }
        else
        {
            page = await ctx.NewPageAsync();
            shouldClose = true;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            await page.GotoAsync(url, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });

            // Wait for CF/bot challenges to clear
            var deadline = DateTime.UtcNow.AddSeconds(40);
            bool loggedWait = false;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                string? t = null;
                try { t = await page.TitleAsync(); }
                catch (PlaywrightException) { /* page redirecting */ }

                if (t != null && !CloudflareHelper.IsChallengeTitle(t))
                    break;

                if (!loggedWait)
                {
                    log?.Invoke("Waiting for Cloudflare challenge...");
                    loggedWait = true;
                }
                await Task.Delay(1000, ct);
            }

            ct.ThrowIfCancellationRequested();

            string extracted = await WaitForNoveldexHydrationAsync(page, url, ct, log);

            // For chapter pages: WaitForNoveldexHydrationAsync has already waited for
            // the page to fully hydrate (RSC Flight payload is loaded). Return the full
            // ContentAsync() so NoveldexAdapter.TryDecryptXorPayload can read the RSC
            // Flight payload and get the complete, unscrambled chapter text.
            //
            // If WaitForNoveldexHydrationAsync returned a paywall sentinel, propagate it.
            // If hydration timed out (extracted is empty) and the raw HTML contains no
            // extractable chapter text, return empty string so the visible browser fallback triggers.
            bool isChapterPage = url.Contains("/chapter/", StringComparison.OrdinalIgnoreCase);
            if (isChapterPage)
            {
                if (!string.IsNullOrEmpty(extracted) && NoveldexAdapter.IsNoveldexPaywalled(extracted))
                    return extracted; // paywall sentinel — keep short-circuit so caller skips

                string fullHtml = await page.ContentAsync();
                if (!string.IsNullOrEmpty(extracted))
                    return fullHtml;

                if (SharedNoveldexAdapter.ExtractChapterText(fullHtml).Count > 0)
                    return fullHtml;

                return string.Empty;
            }

            return await page.ContentAsync();
        }
        catch (PlaywrightException) when (!useHeadless)
        {
            if (page == _noveldexWarmPage)
                _noveldexWarmPage = null;
            throw;
        }
        finally
        {
            if (shouldClose)
            {
                try { await page.CloseAsync(); } catch { }
            }
        }
    }

    private static bool IsNoveldexUrl(string url) =>
        url.Contains("noveldex.io", StringComparison.OrdinalIgnoreCase);

    private static bool IsNoveldexChapterUrl(string url) =>
        url.Contains("noveldex.io", StringComparison.OrdinalIgnoreCase) &&
        url.Contains("/chapter/",   StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns (creating if needed) a non-headless browser context for noveldex.io.
    /// Closes the headless context first so only one persistent context holds
    /// %LocalAppData%\Shuka\browser-profile at a time, preserving saved login sessions.
    /// </summary>
    private async Task<IBrowserContext> EnsureNoveldexContextAsync(Action<string>? log = null, CancellationToken ct = default)
    {
        if (_noveldexContext != null) return _noveldexContext;

        await EnsurePlaywrightAsync(log);

        // Close headless context before opening visible context on the same persistent profile.
        await DiscardSharedPageAsync();
        if (_context != null)
        {
            try { await _context.CloseAsync(); } catch { }
            _context = null;
        }

        string userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Shuka", "browser-profile");
        Directory.CreateDirectory(userDataDir);

        var noveldexCtx = await _playwright!.Chromium.LaunchPersistentContextAsync(userDataDir, new()
        {
            Headless          = false,
            Channel           = "chromium",
            Args              = BrowserLaunchSecurity.DefaultArgs,
            IgnoreDefaultArgs = ["--enable-automation"],
            ViewportSize      = new() { Width = 1280, Height = 800 },
            JavaScriptEnabled = true,
        });

        try
        {
            await ApplyStealthInitScriptAsync(noveldexCtx);
        }
        catch
        {
            try { await noveldexCtx.CloseAsync(); } catch { }
            throw;
        }

        _noveldexContext = noveldexCtx;

        // Warm up: navigate to noveldex home AND the series list so the browser
        // builds up real browsing history/cookies before any chapter is fetched.
        // noveldex checks referrer chain — home → series → chapter looks natural.
        log?.Invoke("[noveldex] Warming up browser session...");
        var warmPage = await _noveldexContext.NewPageAsync();
        try
        {
            // Step 1: land on home
            await warmPage.GotoAsync("https://noveldex.io",
                new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
            await Task.Delay(1500, ct);

            // Step 2: navigate to the series list (simulates browsing)
            await warmPage.GotoAsync("https://noveldex.io/series?type=Light+Novel%2CWeb+Novel%2CPublished+Novel%2COriginal+Fiction%2COne+Shot%2CFanfiction%2CNovel",
                new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
            await Task.Delay(2000, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* ignore warm-up failures */ }
        finally
        {
            // Keep the page open — noveldex may check that a tab is still alive
            _noveldexWarmPage = warmPage;
        }
        log?.Invoke("[noveldex] Browser session ready.");

        return _noveldexContext;
    }

    /// <summary>
    /// Waits for noveldex.io page hydration, then extracts content directly from
    /// the live DOM via JS — bypassing ContentAsync which always includes noscript
    /// blocks verbatim.
    ///
    /// For chapter pages: waits for paragraph content to appear, then returns a
    /// synthetic HTML string with the extracted text wrapped in shuka-extracted div.
    /// For series/index pages: waits for chapter links, then returns ContentAsync
    /// with noscript blocks stripped.
    /// Returns empty string if extraction fails (caller falls back to ContentAsync).
    /// </summary>
    private static async Task<string> WaitForNoveldexHydrationAsync(
        IPage page, string url, CancellationToken ct, Action<string>? log = null)
    {
        bool isChapterPage = url.Contains("/chapter/", StringComparison.OrdinalIgnoreCase);

        if (isChapterPage)
        {
            // ── Paywall / locked chapter fast-path ────────────────────────────
            // Check for coin-lock UI before waiting 40 seconds for hydration.
            // If the page body says "Unlock to continue reading" or "Sign in to Unlock"
            // we return a minimal HTML with those markers so ExtractChapterText
            // can detect it as paywalled and return empty (skip the chapter).
            try
            {
                string bodyText = await page.EvaluateAsync<string>(
                    "() => document.body ? document.body.innerText : ''");
                bool locked = NoveldexAdapter.IsNoveldexPaywalled(bodyText);

                if (locked)
                {
                    log?.Invoke("[noveldex] Chapter is locked/paywalled.");
                    return "<html><body><p>Unlock to continue reading</p><p>coinsSign in to Unlock</p></body></html>";
                }
            }
            catch { /* ignore — fall through to normal hydration wait */ }

            // Wait until real paragraph content is in the DOM.
            // Chapter paragraphs appear inside the main content area, not in nav/footer.
            // We check for at least 8 paragraphs with 80+ chars — footer only has ~2 short paragraphs.
            try
            {
                await page.WaitForFunctionAsync(
                    @"() => {
                        let count = 0;
                        const ps = document.querySelectorAll('p');
                        for (const p of ps) {
                            if ((p.innerText || '').trim().length > 80) count++;
                        }
                        return count >= 8;
                    }",
                    null,
                    new() { Timeout = 40000, PollingInterval = 600 });
            }
            catch (TimeoutException)
            {
                // One last paywall check after the timeout — the page may have
                // finished loading a locked state during the wait period.
                try
                {
                    string bodyText = await page.EvaluateAsync<string>(
                        "() => document.body ? document.body.innerText : ''");
                    bool locked = NoveldexAdapter.IsNoveldexPaywalled(bodyText);
                    if (locked)
                    {
                        log?.Invoke("[noveldex] Chapter is locked/paywalled.");
                        return "<html><body><p>Unlock to continue reading</p><p>coinsSign in to Unlock</p></body></html>";
                    }
                }
                catch { }

                log?.Invoke("[noveldex] Hydration timed out.");
                return string.Empty;
            }

            // Extract paragraphs directly — completely bypasses ContentAsync/noscript
            try
            {
                var paragraphs = await page.EvaluateAsync<string[]>(@"
                    () => {
                        const result = [];
                        let ps = document.querySelectorAll('section[data-chapter-number] p, [class*=""reader-content""] p, [class*=""chapter-content""] p');
                        if (!ps || ps.length < 3) {
                            ps = document.querySelectorAll('article p, .prose p, p');
                        }
                        ps.forEach(p => {
                            if (p.closest('footer, header, nav, aside, [class*=""site-footer""], [data-composer-slot], [class*=""comment""], [class*=""reader-footer""], [class*=""reader-stats""]'))
                                return;
                            const t = (p.innerText || '').trim();
                            if (t.length >= 3) {
                                if (/^(?:JavaScript|Cookies|Privacy|Terms|Copyright|Unlock|Sign in|Please enable|Toggle Menu)/i.test(t) ||
                                    /^(?:First chapter|Last chapter|Next chapter|Previous chapter)$/i.test(t) ||
                                    /(?:NovelDex\s*[-–—]\s*Your Ultimate Destination For the Best Web Novels)/i.test(t) ||
                                    /^(?:Made by Vine|Vine)$/i.test(t) ||
                                    /(?:RSS Feed|Privacy Policy|Terms of Service|Content Takedown Policy|Refund Policy|About Us)/i.test(t) ||
                                    /(?:All Rights Reserved|CULTURAL COMMUNICATION|Join the conversation|Sign in to leave a comment)/i.test(t) ||
                                    /^(?:Home|Series|Collections|Community|Library|Coins Shop|Novels|Comics|Search series)/i.test(t) ||
                                    /^\d{1,3}(?:,\d{3})*\s+words/i.test(t) ||
                                    /^\d{1,3}(?:,\d{3})*\s+views/i.test(t) ||
                                    /^Report\s+Issue/i.test(t) ||
                                    /^Like\s+\d+/i.test(t) ||
                                    /^\d+[\s\d,]*words[\s\d,]*views/i.test(t) ||
                                    t.indexOf('permanent access') !== -1 ||
                                    t.indexOf('Unlocking grants') !== -1 ||
                                    t.indexOf('requestAnimationFrame') !== -1)
                                    return;
                                result.push(t);
                            }
                        });
                        return result;
                    }");

                if (paragraphs != null && paragraphs.Length > 0)
                {
                    // Return as synthetic HTML that ExtractChapterText can parse
                    var sb = new System.Text.StringBuilder();
                    sb.Append("<html><body><div id=\"shuka-extracted\">");
                    foreach (string para in paragraphs)
                    {
                        string escaped = para
                            .Replace("&", "&amp;")
                            .Replace("<", "&lt;")
                            .Replace(">", "&gt;");
                        sb.Append("<p>").Append(escaped).Append("</p>");
                    }
                    sb.Append("</div></body></html>");
                    return sb.ToString();
                }
            }
            catch { /* fall through */ }

            return string.Empty;
        }
        else
        {
            // Series/index page: wait for chapter links and cover images then return stripped HTML
            try
            {
                await page.WaitForSelectorAsync(
                    "a[href*=\"/chapter/\"]",
                    new() { Timeout = 25000 });
            }
            catch (TimeoutException)
            {
                log?.Invoke("[noveldex] Index hydration timed out.");
            }

            // Wait for cover images to load (they're loaded dynamically).
            // noveldex.io uses Next.js <Image> which proxies through /_next/image,
            // so the src attribute won't contain media.noveldex.io directly.
            try
            {
                await page.WaitForFunctionAsync(
                    @"() => {
                        const imgs = document.querySelectorAll('img[src*=""media.noveldex.io""], img[src*=""/_next/image""], img[src*=""cover""]');
                        return imgs.length > 0 && imgs[0].complete && imgs[0].naturalWidth > 0;
                    }",
                    null,
                    new() { Timeout = 10000 });
            }
            catch (TimeoutException)
            {
                // Cover image might not load, continue anyway
            }

            // Extract the real cover CDN URL directly from the live DOM.
            // Next.js encodes the true URL in the `src` query param (url=...) of
            // the /_next/image proxy — evaluate JS to decode it before serialising.
            string? coverCdnUrl = null;
            try
            {
                coverCdnUrl = await page.EvaluateAsync<string?>(@"
                    () => {
                        // Priority 1: img whose src goes through /_next/image proxy
                        const nextImgs = document.querySelectorAll('img[src*=""/_next/image""]');
                        for (const img of nextImgs) {
                            try {
                                const urlParam = new URL(img.src, location.href).searchParams.get('url');
                                if (urlParam && urlParam.includes('media.noveldex.io')) return urlParam;
                            } catch (_) {}
                        }
                        // Priority 2: img whose src goes directly to CDN
                        const cdnImgs = document.querySelectorAll('img[src*=""media.noveldex.io""]');
                        if (cdnImgs.length > 0) return cdnImgs[0].src;
                        // Priority 3: og:image meta tag
                        const og = document.querySelector('meta[property=""og:image""]');
                        if (og) return og.getAttribute('content');
                        return null;
                    }");
            }
            catch { /* ignore — fall through to HTML parsing */ }

            // Strip noscript blocks from the serialised DOM before returning
            string raw = await page.ContentAsync();
            string stripped = Regex.Replace(raw, @"<noscript[\s\S]*?</noscript>", "",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

            // Inject the cover URL as an og:image meta so the adapter's HTML
            // parsing can reliably find it regardless of Next.js proxy encoding.
            if (!string.IsNullOrWhiteSpace(coverCdnUrl))
            {
                string escaped = System.Security.SecurityElement.Escape(coverCdnUrl);
                string injected = $"<meta property=\"og:image\" content=\"{escaped}\" data-shuka-injected=\"1\" />";
                // Insert after <head> if present, otherwise prepend
                int headIdx = stripped.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
                int gtIdx   = headIdx >= 0 ? stripped.IndexOf('>', headIdx) : -1;
                stripped = gtIdx >= 0
                    ? stripped.Insert(gtIdx + 1, injected)
                    : injected + stripped;
            }

            return stripped;
        }
    }

    // ── Browser lifecycle ─────────────────────────────────────────────────────

    private async Task EnsurePlaywrightAsync(Action<string>? log = null)
    {
        if (_playwright != null) return;

        // Auto-install / update Chromium when the Playwright version changes.
        // The installer bundles a pre-downloaded .playwright folder alongside the exe,
        // so if the install command fails (e.g. no internet, proxy, permissions) we
        // check whether a usable browser binary is already present before giving up.
        string version = typeof(Microsoft.Playwright.Playwright)
            .Assembly.GetName().Version?.ToString() ?? "unknown";
        string markerPath = Path.Combine(AppContext.BaseDirectory, ".playwright-version");
        string installed  = File.Exists(markerPath) ? File.ReadAllText(markerPath).Trim() : "";

        if (installed != version)
        {
            log?.Invoke(installed == ""
                ? "[cloudflare] Installing browser (first run)..."
                : $"[cloudflare] Updating browser ({installed} → {version})...");

            // The install command is a long, synchronous CLI call (can take minutes).
            // Run it on the thread pool so it never blocks the async fetch pipeline.
            int exit = await Task.Run(() => Microsoft.Playwright.Program.Main(["install", "chromium"])).ConfigureAwait(false);
            if (exit != 0)
            {
                // Install failed — check if a bundled/cached browser is already present.
                bool bundledBrowserExists = BundledChromiumExists();
                if (bundledBrowserExists)
                {
                    // Browser is there from the installer bundle — log a warning and proceed,
                    // without writing the version marker since the install itself did not succeed.
                    log?.Invoke($"[cloudflare] Browser install returned exit {exit} but a bundled browser was found — continuing.");
                }
                else
                {
                    throw new Exception(
                        $"Playwright browser install failed (exit {exit}) and no bundled browser was found.\n" +
                        $"Fix: run  Shuka.exe playwright install chromium  from the app folder, or reinstall Shuka.");
                }
            }
            else
            {
                // Mark the version only when install succeeded so we don't report up-to-date on fallback.
                File.WriteAllText(markerPath, version);
            }
        }

        _playwright = await Playwright.CreateAsync();
    }

    private async Task EnsureBrowserAsync(Action<string>? log = null)
    {
        if (_playwright != null && _context != null) return;

        // Close visible noveldex context before opening headless context on the same persistent profile.
        if (_noveldexWarmPage is not null)
        {
            try { await _noveldexWarmPage.CloseAsync(); } catch { }
            _noveldexWarmPage = null;
        }
        if (_noveldexContext is not null)
        {
            try { await _noveldexContext.CloseAsync(); } catch { }
            _noveldexContext = null;
        }

        log?.Invoke(_headedMode
            ? "[cloudflare] Starting visible browser..."
            : "[cloudflare] Starting headless browser...");
        await EnsurePlaywrightAsync(log);

        // Headed (Cloudflare-solving) sessions use their own profile directory. Escalating from
        // headless closes the headless context and relaunches immediately, but Chromium has not
        // yet released the profile lock, so reusing "browser-profile" makes the new launch fail
        // with "Opening in existing browser session" — the visible browser never becomes
        // controllable and the challenge is never solved. A dedicated profile sidesteps the lock
        // entirely (the same reason noveldex keeps browser-profile-noveldex).
        string profileName = _headedMode ? "browser-profile-headed" : "browser-profile";
        string userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Shuka", profileName);
        Directory.CreateDirectory(userDataDir);

        string? userAgent = _headedMode
            ? null
            : BuildMatchingUserAgent(_playwright!.Chromium.ExecutablePath);
        var launchOptions = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless          = !_headedMode,
            Channel           = "chromium",
            Args              = BrowserLaunchSecurity.DefaultArgs,
            IgnoreDefaultArgs = ["--enable-automation"],
            UserAgent         = userAgent,
            ViewportSize      = new() { Width = 1280, Height = 800 },
            JavaScriptEnabled = true,
        };

        IBrowserContext? ctx = null;
        try
        {
            ctx = await LaunchPersistentSafeAsync(_playwright!, userDataDir, profileName, launchOptions, log);

            // Stealth: patch all the common headless fingerprints
            await ApplyStealthInitScriptAsync(ctx);

            _context = ctx;
        }
        catch
        {
            if (ctx != null)
            {
                try { await ctx.CloseAsync(); } catch { }
            }
            if (_context == null && _noveldexContext == null)
            {
                try { _playwright?.Dispose(); } catch { }
                _playwright = null;
            }
            throw;
        }
    }

    /// <summary>
    /// Returns true when a Chromium binary already exists in either the app-local
    /// .playwright folder (bundled by the installer) or the user's ms-playwright cache.
    /// This lets us survive a failed <c>playwright install</c> network call when the
    /// browser was already shipped alongside the exe.
    /// </summary>
    internal static bool BundledChromiumExists()
    {
        // 1. App-local bundle: {AppBaseDir}\.playwright\chromium-*\chrome-win\chrome.exe
        string appBase = AppContext.BaseDirectory;
        string appLocalPlaywright = Path.Combine(appBase, ".playwright");
        if (ChromiumExistsUnder(appLocalPlaywright)) return true;

        // 2. User-level Playwright cache (default install target on user machines)
        string userCache = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ms-playwright");
        if (ChromiumExistsUnder(userCache)) return true;

        return false;
    }

    private static bool ChromiumExistsUnder(string root)
    {
        if (!Directory.Exists(root)) return false;
        // Playwright uses chromium-NNNN folders. The inner bin dir has changed across
        // versions: older builds used chrome-win, newer ones use chrome-win64.
        // We also check for an INSTALLATION_COMPLETE marker file (written by newer Playwright)
        // which is the most reliable signal that install succeeded.
        foreach (string dir in Directory.EnumerateDirectories(root, "chromium-*"))
        {
            if (File.Exists(Path.Combine(dir, "INSTALLATION_COMPLETE")))      return true;
            if (File.Exists(Path.Combine(dir, "chrome-win64", "chrome.exe"))) return true;
            if (File.Exists(Path.Combine(dir, "chrome-win",   "chrome.exe"))) return true;
            if (File.Exists(Path.Combine(dir, "chrome-linux", "chrome")))     return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the current Playwright/Chromium installation status for display in the TUI.
    /// </summary>
    public static PlaywrightStatus GetPlaywrightStatus()
    {
        string dllVersion = typeof(Microsoft.Playwright.Playwright)
            .Assembly.GetName().Version?.ToString() ?? "unknown";

        string markerPath = Path.Combine(AppContext.BaseDirectory, ".playwright-version");
        string installedVersion = File.Exists(markerPath)
            ? File.ReadAllText(markerPath).Trim()
            : "";

        bool browserFound = BundledChromiumExists();
        bool upToDate = installedVersion == dllVersion && browserFound;

        return new PlaywrightStatus(dllVersion, installedVersion, browserFound, upToDate);
    }

    /// <summary>
    /// Runs <c>playwright install chromium</c> and updates the version marker.
    /// Returns true on success, false if the install command failed.
    /// </summary>
    public static bool InstallOrUpdateChromium(Action<string>? log = null)
    {
        string dllVersion = typeof(Microsoft.Playwright.Playwright)
            .Assembly.GetName().Version?.ToString() ?? "unknown";
        string markerPath = Path.Combine(AppContext.BaseDirectory, ".playwright-version");

        log?.Invoke("Running: playwright install chromium ...");
        int exit = Microsoft.Playwright.Program.Main(["install", "chromium"]);
        if (exit != 0)
        {
            log?.Invoke($"Install exited with code {exit}.");
            return false;
        }

        File.WriteAllText(markerPath, dllVersion);
        log?.Invoke("Browser updated successfully.");
        return true;
    }

    public record PlaywrightStatus(
        string DllVersion,
        string InstalledVersion,
        bool BrowserFound,
        bool UpToDate);

    /// <summary>
    /// Opens a visible browser window so the user can solve a CF challenge manually.
    /// Cookies are saved to the persistent profile and reused by headless runs.
    /// </summary>
    public static async Task SolveCfInteractiveAsync(string targetUrl) =>
        await SolveInteractiveAsync(targetUrl, "CF cookies saved. Future downloads should work without retries.");

    /// <summary>
    /// Opens a visible browser window for noveldex.io so the user can trigger
    /// the chapter content to load (and optionally log in), saving the session
    /// to the persistent profile for reuse by headless runs.
    /// </summary>
    public static async Task SolveNoveldexInteractiveAsync(string targetUrl) =>
        await SolveInteractiveAsync(targetUrl, "Session saved. Run your download again — chapter content should now load.");

    private static async Task SolveInteractiveAsync(string targetUrl, string doneMessage)
    {
        if (WtrLabAdapter.IsWtrLabUrl(targetUrl) &&
            !WtrLabAdapter.IsWtrLabChapterUrl(targetUrl) &&
            !targetUrl.Contains("/challenge", StringComparison.OrdinalIgnoreCase))
        {
            targetUrl = "https://wtr-lab.com/en/profile/challenge";
        }

        bool isWtrLabTarget = WtrLabAdapter.IsWtrLabUrl(targetUrl);
        bool isWtrLabChapter = WtrLabAdapter.IsWtrLabChapterUrl(targetUrl);

        string userDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Shuka", "browser-profile");
        Directory.CreateDirectory(userDataDir);

        Console.WriteLine($"Opening browser for: {targetUrl}");
        Console.WriteLine("Complete any verification in the browser, wait for the page to load, then press Enter here.");
        Console.WriteLine();

        using var pw = await Playwright.CreateAsync();
        var launchOptions = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless          = false,
            Channel           = "chromium",
            Args              = BrowserLaunchSecurity.DefaultArgs,
            IgnoreDefaultArgs = ["--enable-automation"],
            ViewportSize      = new() { Width = 1280, Height = 800 },
        };
        IBrowserContext ctx;
        try
        {
            ctx = await pw.Chromium.LaunchPersistentContextAsync(userDataDir, launchOptions);
        }
        catch
        {
            launchOptions.Channel = null;
            ctx = await pw.Chromium.LaunchPersistentContextAsync(userDataDir, launchOptions);
        }

        await ApplyStealthInitScriptAsync(ctx);

        try
        {
            var page = await ctx.NewPageAsync();
            await page.GotoAsync(targetUrl, new() { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60000 });

            Console.Write("Waiting for page to load");
            using var cts = new CancellationTokenSource();

            var autoWait = Task.Run(async () =>
            {
                var deadline = DateTime.UtcNow.AddSeconds(isWtrLabTarget ? 120 : 60);
                while (DateTime.UtcNow < deadline && !cts.Token.IsCancellationRequested)
                {
                    try
                    {
                        if (isWtrLabTarget)
                        {
                            // WTR-LAB mounts its Turnstile card asynchronously via /api/reader/get
                            // or on /en/profile/challenge, so only auto-finish once the chapter
                            // body actually renders in English (or the challenge page redirects/clears).
                            bool done = await page.EvaluateAsync<bool>(@"(isChapter) => {
                                if (document.querySelector('.turnstile-challenge')) return false;
                                if (isChapter) {
                                    const lines = document.querySelectorAll('.chapter-body .wtr-line');
                                    if (!lines || lines.length === 0) return false;
                                    let text = '';
                                    lines.forEach(el => { text += (el.innerText || ''); });
                                    return text.trim().length > 50 && !/[\u4e00-\u9fff]/.test(text);
                                }
                                const hasWidget = !!document.querySelector('[name=""cf-turnstile-response""], [name=""g-recaptcha-response""], iframe[src*=""challenges.cloudflare.com""], iframe[src*=""recaptcha""]');
                                if (hasWidget) return false;
                                return !/\/challenge(?:[?#]|$)/i.test(window.location.pathname);
                            }", isWtrLabChapter);

                            if (done)
                            {
                                string tWtr = await page.TitleAsync();
                                Console.WriteLine($"\nPage loaded: {tWtr}");
                                return;
                            }
                        }
                        else
                        {
                            string t = await page.TitleAsync();
                            if (!CloudflareHelper.IsChallengeTitle(t))
                            {
                                string html = await page.ContentAsync();
                                if (!CloudflareHelper.IsChallenge(html))
                                {
                                    Console.WriteLine($"\nPage loaded: {t}");
                                    return;
                                }
                            }
                        }
                    }
                    catch { /* navigating */ }
                    Console.Write(".");
                    await Task.Delay(1000, cts.Token);
                }
            }, cts.Token);

            var enterWait = WaitForEnterAsync(cts.Token);

            try
            {
                await Task.WhenAny(autoWait, enterWait);
            }
            finally
            {
                cts.Cancel();
            }

            try { await Task.WhenAll(autoWait, enterWait); }
            catch (OperationCanceledException) { }

            await Task.Delay(2000);
        }
        finally
        {
            try { await ctx.CloseAsync(); } catch { }
        }

        Console.WriteLine(doneMessage);
    }

    private static async Task WaitForEnterAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!Console.IsInputRedirected)
            {
                try
                {
                    if (Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(intercept: true);
                        if (key.Key == ConsoleKey.Enter)
                            return;
                    }
                }
                catch (InvalidOperationException)
                {
                    // Console input unavailable — fall through to cancellation wait so autoWait can complete
                    await Task.Delay(Timeout.Infinite, ct);
                    return;
                }
            }

            await Task.Delay(80, ct);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string BuildMatchingUserAgent(string? executablePath)
    {
        int major = 130;
        try
        {
            if (!string.IsNullOrEmpty(executablePath) && File.Exists(executablePath))
            {
                var ver = System.Diagnostics.FileVersionInfo.GetVersionInfo(executablePath);
                if (ver.ProductMajorPart >= 100)
                    major = ver.ProductMajorPart;
                else if (ver.FileMajorPart >= 100)
                    major = ver.FileMajorPart;
            }
        }
        catch { }

        return $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{major}.0.0.0 Safari/537.36";
    }

    private static Task ApplyStealthInitScriptAsync(IBrowserContext ctx) =>
        ctx.AddInitScriptAsync(@"
            // Avoid overwriting native navigator.plugins or window.chrome when they already
            // exist (Chromium with --disable-blink-features=AutomationControlled + no
            // --enable-automation already exposes genuine values; synthetic overrides like a
            // fake Native Client plugin trip Cloudflare Turnstile error 600010).
            if (navigator.webdriver === true) {
                try {
                    Object.defineProperty(Navigator.prototype, 'webdriver', { get: () => false });
                } catch {}
            }
            if (!window.chrome) {
                window.chrome = { runtime: {} };
            }
            delete window.__playwright;
            delete window.__pw_manual;
            delete window.__selenium_unwrapped;
        ");

    /// <summary>
    /// Closes and disposes active browser contexts so that external/interactive
    /// processes can access the browser-profile folder, and fresh cookies will be
    /// picked up on the next fetch.
    /// </summary>
    public async Task ResetBrowserContextAsync()
    {
        await _sem.WaitAsync();
        try
        {
            // Reset headed escalation so the next fetch reads cookies saved to
            // "browser-profile" by SolveInteractiveAsync instead of "browser-profile-headed".
            _headedMode = false;
            await ResetBrowserContextCoreAsync();
        }
        finally
        {
            _sem.Release();
        }
    }

    private async Task ResetBrowserContextCoreAsync()
    {
        await DiscardSharedPageAsync();
        if (_noveldexWarmPage is not null)
        {
            try { await _noveldexWarmPage.CloseAsync(); } catch { }
            _noveldexWarmPage = null;
        }
        if (_noveldexContext is not null)
        {
            try { await _noveldexContext.CloseAsync(); } catch { }
            _noveldexContext = null;
        }
        if (_context is not null)
        {
            try { await _context.CloseAsync(); } catch { }
            _context = null;
        }
        if (_playwright is not null)
        {
            try { _playwright.Dispose(); } catch { }
            _playwright = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        await ResetBrowserContextAsync();
        _sem.Dispose();
    }
}

/// <summary>
/// Thrown when Playwright exhausts all CF-bypass retries and the site still
/// returns a Cloudflare challenge page. The user must run --solve-cf first.
/// </summary>
internal sealed class CloudflareBlockedException : CloudflareExpiredException
{
    public string Host { get; }
    public string Url  { get; }

    public CloudflareBlockedException(string host, string url)
        : base(host, $"Cloudflare is blocking access to {host}. Run --solve-cf to bypass it, then retry the download.")
    {
        Host = host;
        Url  = url;
    }
}
