using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Platform;

/// <summary>
/// Android implementation of ICloudflareBypass.
/// Uses a hidden MAUI WebView to load pages and extract rendered HTML
/// after Cloudflare's JS challenge completes or Next.js SPA hydrates.
/// Handles Shell navigation, tab pages, and direct ContentPages.
///
/// Strategy (in priority order):
///   1. Cookie-first HTTP path: if Android CookieManager already has CF clearance
///      cookies from a prior user session, make a direct HttpClient fetch with those
///      cookies — fast, no WebView spin-up needed.
///   2. Silent WebView auto-verify: spin up a hidden WebView and wait up to ~20 s for
///      the CF JS challenge to auto-resolve invisibly without interrupting the UI.
///   3. Fail-fast or Interactive: in background/silent mode, throw
///      CloudflareExpiredException as soon as the silent window expires so callers
///      (DownloadManager) can notify the user instead of hijacking MainPage. When
///      interactiveOnChallenge is true (e.g. user tapped the notification or Verify),
///      bring the WebView overlay to the foreground with a Close header so the user
///      can manually check the Turnstile box.
/// </summary>
public class WebViewCloudflareBypass : ICloudflareBypass, IBinaryFetcher
{
    // Max time to wait in interactive mode while the user solves the CF challenge.
    private const int MaxWaitMs            = 120000;
    // Silent off-screen grace window before giving up on automatic JS resolution.
    // CF's managed challenge routinely needs >9 s on a WebView; a too-short window
    // made the app declare "verification needed" while the challenge was still about
    // to resolve, producing spurious, repeated verify prompts on 69shuba downloads.
    private const int SilentAutoVerifyMs   = 20000;
    // How many times a silent (off-screen) attempt is re-navigated before giving up.
    // A single fixed window lost the race whenever CF's challenge finished a moment too
    // late, which surfaced as a spurious "verify" prompt. Re-navigating also lets a
    // just-issued cf_clearance take effect without waiting for CF's own reload.
    private const int SilentAttempts       = 2;
    private const int SilentRetryDelayMs   = 2000;
    private const int PollMs               = 1000;

    private readonly bool _interactiveOnChallenge;

    public WebViewCloudflareBypass(bool interactiveOnChallenge = false)
    {
        _interactiveOnChallenge = interactiveOnChallenge;
    }

    // Register extended encodings (GBK, Big5, etc.) once
    static WebViewCloudflareBypass()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    // Shared HttpClient for the cookie-first fast path.
    // AllowAutoRedirect = false ensures sensitive Cookie headers are not stripped on redirect.
    private static readonly HttpClient _http = new(
        new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = false
        })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    // Serialize all WebView fetches — CF cookie must be established before
    // the next fetch starts. Multiple concurrent WebViews cause CF to re-challenge.
    private static readonly SemaphoreSlim _sem = new(1, 1);

    /// <summary>
    /// Fires (on the calling thread) when fresh CF clearance cookies have been flushed
    /// to Android's CookieManager — either by the hidden WebView after a successful
    /// bypass, or by WebBrowsePage when the user manually passes a CF challenge.
    /// DownloadManager subscribes to this event to auto-resume WaitingForCF downloads.
    /// </summary>
    public static event EventHandler? CookiesRefreshed;

    /// <summary>
    /// Raises <see cref="CookiesRefreshed"/>. Call this from outside the class
    /// (e.g. WebBrowsePage) when fresh CF clearance cookies are available.
    /// </summary>
    public static void RaiseCookiesRefreshed()
    {
        try { CookiesRefreshed?.Invoke(null, EventArgs.Empty); } catch { }
    }

    /// <summary>
    /// Re-navigates the persistent WebView to <paramref name="url"/> and brings its
    /// overlay to the foreground so the Cloudflare Managed Challenge is visible.
    /// Call this when the user taps the CF notification — the persistent WebView's
    /// fetch already ended (and hid the overlay) but the CF cookie is still missing,
    /// so we show the challenge again for the user to solve interactively.
    /// When the user passes the challenge, <see cref="CookiesRefreshed"/> fires and
    /// DownloadManager resumes the waiting download automatically.
    /// </summary>
    public static void ShowChallengeOverlay(string url)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                // If the persistent WebView doesn't exist yet, nothing to show.
                if (_persistentWebView == null) return;

                EnsurePersistentAttachedToCurrentPage();

                // Navigate to the failing URL so the CF challenge re-appears.
                _persistentWebView.Source = new UrlWebViewSource { Url = url };

                string host = "";
                try { host = new Uri(url).Host; } catch { }
                RevealPersistentOverlay(host, loading: false);
            }
            catch { }
        });
    }

    /// <summary>
    /// Opens the persistent WebView overlay interactively on <paramref name="url"/> so
    /// the user can complete Cloudflare verification once before the download pipeline runs.
    /// Shows the loading indicator immediately and keeps it visible until the challenge
    /// appears or verification finishes (never hides and re-opens mid-flow).
    /// </summary>
    public static async Task VerifyInteractivelyAsync(string url, CancellationToken ct = default)
    {
        try
        {
            await _sem.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            MainThread.BeginInvokeOnMainThread(HidePersistentOverlay);
            throw;
        }
        try
        {
            var helper = new WebViewCloudflareBypass(interactiveOnChallenge: true);
            await helper.FetchWithPersistentWebViewAsync(url, log: null, ct, verifyOnly: true);
        }
        finally
        {
            _sem.Release();
        }
    }

    /// <summary>
    /// Immediately reveals the verification overlay with a loading spinner so the user
    /// sees instant visual feedback after tapping a CF notification or Verify button,
    /// before the persistent WebView finishes loading the challenge page.
    /// </summary>
    public static void ShowInteractiveLoadingOverlay(string? url = null)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                _interactiveDismissedBeforeFetch = false;
                _interactiveLoadingPending = true;
                EnsurePersistentOverlayCreated();
                EnsurePersistentAttachedToCurrentPage();
                ConfigureAndroidWebView(_persistentWebView);

                // If the user is already viewing the active CF checkbox (not loading), don't cover it back up.
                if (_persistentOverlay != null &&
                    _persistentOverlay.TranslationX == 0 &&
                    _persistentLoadingOverlay != null &&
                    !_persistentLoadingOverlay.IsVisible)
                {
                    return;
                }

                string? host = null;
                if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                    host = uri.Host;

                RevealPersistentOverlay(host, loading: true);
            }
            catch { }
        });
    }

    private static void RevealPersistentOverlay(string? host = null, bool loading = false)
    {
        if (_persistentHeaderSub != null)
        {
            if (loading)
            {
                _persistentHeaderSub.Text = string.IsNullOrWhiteSpace(host)
                    ? "Loading Cloudflare verification…"
                    : $"Loading verification for {host}…";
            }
            else
            {
                _persistentHeaderSub.Text = string.IsNullOrWhiteSpace(host)
                    ? "Complete the check below to continue"
                    : $"{host} — check the box below to resume";
            }
        }
        if (_persistentLoadingOverlay != null)
        {
            _persistentLoadingOverlay.IsVisible = loading;
        }
        if (_persistentOverlay != null)
        {
            _persistentOverlay.TranslationX     = 0;
            _persistentOverlay.TranslationY     = 0;
            _persistentOverlay.InputTransparent = false;
            _persistentOverlay.ZIndex           = 9999;
        }
        if (_persistentWebView != null)
        {
            _persistentWebView.TranslationX     = 0;
            _persistentWebView.InputTransparent = false;
        }
    }

    /// <summary>
    /// Hides the persistent WebView overlay. Called on every early-exit path in
    /// FetchWithPersistentWebViewAsync so the overlay is never left visible
    /// when a new fetch starts (which would show the about:blank and URL navigations).
    /// Must be called from the main thread — executes synchronously inline.
    /// </summary>
    private static void HidePersistentOverlay()
    {
        _interactiveLoadingPending = false;
        if (_persistentLoadingOverlay != null)
        {
            _persistentLoadingOverlay.IsVisible = false;
        }
        if (_persistentOverlay != null && _persistentOverlay.TranslationX == 0)
        {
            _persistentOverlay.TranslationX    = -10000;
            _persistentOverlay.InputTransparent = true;
            _persistentOverlay.ZIndex           = -9999;
        }
        if (_persistentWebView != null && _persistentWebView.TranslationX == 0)
        {
            _persistentWebView.TranslationX    = -10000;
            _persistentWebView.InputTransparent = true;
        }
    }

    /// <summary>
    /// Used by background silent fetches so they never dismiss an interactive loading
    /// overlay that is already visible while waiting for the semaphore.
    /// </summary>
    private static void HidePersistentOverlayIfNotPending()
    {
        if (_interactiveLoadingPending) return;
        HidePersistentOverlay();
    }

    // Persistent WebView reused for Noveldex and 69shuba fetches.
    // Navigating one long-lived WebView avoids WebKit DOM accumulation that
    // causes Android to freeze after 15+ separate WebView instances.
    private static WebView?   _persistentWebView;
    private static Grid?      _persistentOverlay;
    private static Grid?      _persistentLoadingOverlay;
    private static Layout?    _persistentHost;
    private static Label?     _persistentHeaderSub;
    private static CancellationTokenSource? _interactiveDismissCts;
    private static bool       _interactiveDismissedBeforeFetch;
    private static bool       _interactiveLoadingPending;

    /// <summary>
    /// Returns cookies stored by Android's WebKit CookieManager for a given host.
    /// After a successful WebView bypass for noveldex.io, the CF clearance cookie
    /// is stored here and reused by HttpFetcher for all subsequent direct requests,
    /// eliminating the need to spin up a WebView for every chapter fetch.
    /// </summary>
    public Task<string?> GetCookiesAsync(string host, CancellationToken ct = default)
    {
#if ANDROID
        try
        {
            var cm = global::Android.Webkit.CookieManager.Instance;
            if (cm == null) return Task.FromResult<string?>(null);

            // Try full origin with and without trailing slash
            string? cookies = cm.GetCookie($"https://{host}/") ?? cm.GetCookie($"https://{host}");

            // Try alternate (www / non-www)
            if (string.IsNullOrWhiteSpace(cookies))
            {
                string altHost = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? host[4..]
                    : "www." + host;
                cookies = cm.GetCookie($"https://{altHost}/") ?? cm.GetCookie($"https://{altHost}");
            }

            if (string.IsNullOrWhiteSpace(cookies)) return Task.FromResult<string?>(null);
            return Task.FromResult<string?>(cookies);
        }
        catch { return Task.FromResult<string?>(null); }
#else
        return Task.FromResult<string?>(null);
#endif
    }

    public async Task<string> FetchAsync(string url, Action<string>? log = null, CancellationToken ct = default)
    {
        bool skipCookieFastPath = WtrLabAdapter.IsWtrLabChapterUrl(url);

        // ── Fast path: use existing CF clearance cookies from CookieManager ──────
        // If the user has previously visited this site in WebView (ShukaQuestPage /
        // WebBrowsePage), Android's CookieManager will hold cf_clearance + other
        // session cookies. Reuse them via a plain HttpClient request — no hidden
        // WebView spin-up, no 20 s wait, no semaphore held.
        if (!skipCookieFastPath)
        {
            try
            {
                string? existingCookies = GetCookiesForUrl(url);
                System.Diagnostics.Debug.WriteLine(
                    $"[CFBypass] FetchAsync fast-path: cookies={(existingCookies != null ? "present" : "null")}, cf_clearance={existingCookies?.Contains("cf_clearance") == true}");
                if (!string.IsNullOrEmpty(existingCookies))
                {
                    string? fastHtml = await TryHttpWithCookiesAsync(url, existingCookies, ct);
                    bool fastIsChallenge = fastHtml != null && CloudflareHelper.IsChallenge(fastHtml);
                    System.Diagnostics.Debug.WriteLine(
                        $"[CFBypass] FetchAsync fast-path result: html={(fastHtml?.Length ?? 0)}b, isChallenge={fastIsChallenge}");
                    if (!string.IsNullOrEmpty(fastHtml) &&
                        fastHtml.Length > 500 &&
                        !fastIsChallenge)
                    {
                        System.Diagnostics.Debug.WriteLine($"[CFBypass] FetchAsync fast-path SUCCESS for {url}");
                        if (_interactiveOnChallenge)
                            MainThread.BeginInvokeOnMainThread(HidePersistentOverlay);
                        return fastHtml;
                    }
                    // Cookies exist but are expired/invalid — fall through to WebView path
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* ignore fast-path errors/timeouts; fall through to WebView */ }
        }

        await _sem.WaitAsync(ct);
        try
        {
            // Noveldex chapter pages: reuse a persistent WebView to avoid memory accumulation
            bool isNoveldexChapter = Regex.IsMatch(url,
                @"noveldex\.io/series/.+/chapter/\d+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

            // 69shuba, shubaow, and wtr-lab pages: also reuse a persistent WebView.
            // Keeping a persistent WebView preserves the session between the index page
            // and all chapter fetches, avoiding WebKit memory exhaustion and re-challenges.
            bool is69shuba = url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase);
            bool isShubaow = url.Contains("shubaow.net", StringComparison.OrdinalIgnoreCase);
            bool isWtrLab  = WtrLabAdapter.IsWtrLabUrl(url);

            if (isNoveldexChapter || is69shuba || isShubaow || isWtrLab)
            {
                // wtr-lab renders its English chapter client-side (?service=web) after a
                // Turnstile bot-check, which needs a *visible* page. Android throttles JS and
                // stops rendering hidden WebViews, so a fetch started while Shuka is
                // backgrounded never completes — it just times out and burns the retry
                // budget, leaving the chapter as a "could not be downloaded" placeholder.
                // Pause until the app is foregrounded again; the download then resumes and
                // finishes on its own without the user babysitting it.
                if (isWtrLab)
                    await WaitForForegroundAsync(log, ct);
                return await FetchWithPersistentWebViewRetryAsync(url, log, ct);
            }

            return await FetchInternalAsync(url, ct);
        }
        finally
        {
            _sem.Release();
        }
    }

    /// <summary>
    /// Wraps <see cref="FetchWithPersistentWebViewAsync"/> with a bounded silent retry.
    /// The off-screen silent window is a race against Cloudflare's variable challenge
    /// duration, so a single attempt made a challenge that finished a moment too late
    /// surface as a spurious "verify" prompt. Re-navigating a couple of times gives the
    /// challenge extra chances. Interactive runs are never retried here — the user is
    /// already solving it, and a dismissal must propagate.
    /// </summary>
    private async Task<string> FetchWithPersistentWebViewRetryAsync(string url, Action<string>? log, CancellationToken ct)
    {
        if (_interactiveOnChallenge)
            return await FetchWithPersistentWebViewAsync(url, log, ct);

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await FetchWithPersistentWebViewAsync(url, log, ct);
            }
            catch (CloudflareExpiredException ex)
                when (!ex.UserDismissed && attempt < SilentAttempts && !ct.IsCancellationRequested)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[CFBypass] silent challenge unresolved (attempt {attempt}/{SilentAttempts}) — retrying navigation: {url}");
                await Task.Delay(SilentRetryDelayMs, ct);
            }
        }
    }

    /// <summary>
    /// Returns CF+session cookies for <paramref name="url"/> (and a same-site
    /// <paramref name="referrerUrl"/> fallback if needed) from Android's CookieManager.
    /// </summary>
    public static string? GetCookiesForHost(string url, string? referrerUrl = null)
    {
        string? cookies = GetCookiesForUrl(url);
        if (!string.IsNullOrWhiteSpace(cookies))
            return cookies;

        if (!string.IsNullOrWhiteSpace(referrerUrl) &&
            Uri.TryCreate(url, UriKind.Absolute, out var targetUri) &&
            Uri.TryCreate(referrerUrl, UriKind.Absolute, out var refUri) &&
            IsSameSiteRoot(targetUri.Host, refUri.Host))
        {
            return GetCookiesForUrl(referrerUrl);
        }

        return null;
    }

    private static bool IsSameSiteRoot(string hostA, string hostB)
    {
        if (string.Equals(hostA, hostB, StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(GetRootDomain(hostA), GetRootDomain(hostB), StringComparison.OrdinalIgnoreCase);
    }

    private static string GetRootDomain(string host)
    {
        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[^2]}.{parts[^1]}" : host;
    }

    /// <summary>
    /// Fetches raw binary bytes (e.g. Cloudflare-protected cover images on image.xbanxia.cc)
    /// using the cleared Android WebView session when plain HTTP returns 403/503 or a challenge.
    /// </summary>
    public Task<byte[]?> FetchBinaryAsync(string url, string? referer = null,
        Action<string>? log = null, CancellationToken ct = default) =>
        FetchBinarySharedAsync(url, referer, ct);

    public static async Task<byte[]?> FetchBinarySharedAsync(
        string url, string? referer = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var targetUri))
            return null;

        await _sem.WaitAsync(ct);
        try
        {
            // Fast path: another concurrent fetch may have just cleared this host and flushed cookies.
            byte[]? httpBytes = await TryFetchBinaryOverHttpAsync(targetUri, referer, ct);
            if (httpBytes != null)
                return httpBytes;

            string targetOrigin = $"{targetUri.Scheme}://{targetUri.Host}";
            return await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                try
                {
                    EnsurePersistentOverlayCreated();
                    EnsurePersistentAttachedToCurrentPage();
                    ConfigureAndroidWebView(_persistentWebView);
                    HidePersistentOverlayIfNotPending();

                    // If the persistent WebView is already on this image host's origin, a
                    // same-origin fetch() reads the bytes directly without navigating.
                    string? currentOrigin = (await EvaluateWithTimeoutAsync(
                        _persistentWebView!, "window.location.origin", TimeSpan.FromSeconds(2)))?.Trim('"');
                    if (string.Equals(currentOrigin, targetOrigin, StringComparison.OrdinalIgnoreCase))
                    {
                        byte[]? direct = await TryFetchBinaryInWebViewAsync(_persistentWebView!, url, ct);
                        if (direct != null)
                            return direct;
                    }

                    // Otherwise navigate the hidden WebView to the image URL (passing Referer) so
                    // WebKit clears any Cloudflare check and loads the image cleanly.
                    _persistentWebView!.Source = new UrlWebViewSource { Url = "about:blank" };
                    await Task.Delay(150, ct);

#if ANDROID
                    if (_persistentWebView.Handler?.PlatformView is global::Android.Webkit.WebView awvNav)
                    {
                        var headers = new Dictionary<string, string>();
                        if (!string.IsNullOrWhiteSpace(referer))
                            headers["Referer"] = referer;
                        awvNav.LoadUrl(url, headers);
                    }
                    else
                    {
                        _persistentWebView.Source = new UrlWebViewSource { Url = url };
                    }
#else
                    _persistentWebView.Source = new UrlWebViewSource { Url = url };
#endif

                    const int maxWaitMs = 15000;
                    const int pollMs    = 500;
                    int waited = 0;
                    while (waited < maxWaitMs)
                    {
                        ct.ThrowIfCancellationRequested();
                        await Task.Delay(pollMs, ct);
                        waited += pollMs;

#if ANDROID
                        if (_persistentWebView.Handler?.PlatformView is global::Android.Webkit.WebView awvPoll)
                        {
                            try { awvPoll.OnResume(); awvPoll.ResumeTimers(); } catch { }
                        }
#endif

                        string? status = (await EvaluateWithTimeoutAsync(_persistentWebView,
                            "(function(){" +
                            "  if (window.location.origin !== '" + targetOrigin + "') return 'nav';" +
                            "  var img = document.querySelector('img');" +
                            "  if (img && img.complete && img.naturalWidth > 0) return 'ready';" +
                            "  var title = document.title || '';" +
                            "  if (/Just a moment|Attention Required|Security Check/i.test(title)) return 'cf';" +
                            "  return 'wait';" +
                            "})()", TimeSpan.FromSeconds(2)))?.Trim('"');

                        if (status == "ready")
                        {
#if ANDROID
                            try { global::Android.Webkit.CookieManager.Instance?.Flush(); } catch { }
#endif
                            byte[]? fetched = await TryFetchBinaryInWebViewAsync(_persistentWebView, url, ct);
                            if (fetched != null)
                                return fetched;

                            return await TryExtractImageCanvasInWebViewAsync(_persistentWebView);
                        }
                    }

                    return null;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { return null; }
            });
        }
        finally
        {
            _sem.Release();
        }
    }

    private static async Task<byte[]?> TryFetchBinaryOverHttpAsync(
        Uri targetUri, string? referer, CancellationToken ct)
    {
        try
        {
            string? cookies = GetCookiesForHost(targetUri.AbsoluteUri, referer);
            if (string.IsNullOrEmpty(cookies))
                return null;

            using var req = new HttpRequestMessage(HttpMethod.Get, targetUri);
            req.Headers.TryAddWithoutValidation("Cookie", cookies);
            req.Headers.TryAddWithoutValidation("User-Agent", AppUserAgent.Value);
            if (!string.IsNullOrWhiteSpace(referer))
                req.Headers.TryAddWithoutValidation("Referer", referer);
            req.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
            req.Headers.TryAddWithoutValidation("sec-ch-ua",
                $"\"Chromium\";v=\"{AppUserAgent.ChromeMajor}\", \"Google Chrome\";v=\"{AppUserAgent.ChromeMajor}\", \"Not?A_Brand\";v=\"99\"");
            req.Headers.TryAddWithoutValidation("sec-ch-ua-mobile", "?1");
            req.Headers.TryAddWithoutValidation("sec-ch-ua-platform", "\"Android\"");

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromSeconds(12));
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, linked.Token);
            if (!resp.IsSuccessStatusCode)
                return null;

            string? mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (!Shuka.Core.ImageResponseValidation.IsAcceptedImageMediaType(mediaType))
                return null;

            byte[] data = await resp.Content.ReadAsByteArrayAsync(linked.Token);
            return data.Length > 0 && !Shuka.Core.ImageResponseValidation.LooksLikeHtml(data) ? data : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static async Task<byte[]?> TryFetchBinaryInWebViewAsync(
        WebView webView, string url, CancellationToken ct)
    {
        string escapedUrl = System.Text.Json.JsonSerializer.Serialize(url);
        string startJs =
            "(function(){" +
            "  window.__shukaBinState = 'pending';" +
            "  window.__shukaBinB64 = '';" +
            $"  fetch({escapedUrl}, {{ credentials: 'include' }})" +
            "    .then(function(r){" +
            "      if (!r.ok) { window.__shukaBinState = 'err'; return null; }" +
            "      var ct = (r.headers.get('content-type') || '').toLowerCase();" +
            "      if (ct && ct.indexOf('image/') !== 0 && ct.indexOf('application/octet-stream') !== 0 && ct.indexOf('binary/octet-stream') !== 0) { window.__shukaBinState = 'err'; return null; }" +
            "      return r.arrayBuffer();" +
            "    })" +
            "    .then(function(buf){" +
            "      if (!buf || buf.byteLength === 0) { window.__shukaBinState = 'err'; return; }" +
            "      var u8 = new Uint8Array(buf);" +
            "      var bin = '';" +
            "      var chunkSize = 4096;" +
            "      for (var i = 0; i < u8.length; i += chunkSize) {" +
            "        bin += String.fromCharCode.apply(null, u8.subarray(i, Math.min(i + chunkSize, u8.length)));" +
            "      }" +
            "      window.__shukaBinB64 = btoa(bin);" +
            "      window.__shukaBinState = 'ok:' + window.__shukaBinB64.length;" +
            "    })" +
            "    .catch(function(){ window.__shukaBinState = 'err'; });" +
            "  return 'started';" +
            "})()";

        await EvaluateWithTimeoutAsync(webView, startJs, TimeSpan.FromSeconds(3));

        for (int i = 0; i < 30; i++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(250, ct);
            string? state = (await EvaluateWithTimeoutAsync(
                webView, "window.__shukaBinState || 'err'", TimeSpan.FromSeconds(2)))?.Trim('"');
            if (state == "pending") continue;
            if (state != null && state.StartsWith("ok:", StringComparison.Ordinal) &&
                int.TryParse(state[3..], out int totalLen) && totalLen > 0)
            {
                return await ReadBase64GlobalBytesAsync(webView, "__shukaBinB64", totalLen);
            }
            break;
        }

        _ = EvaluateWithTimeoutAsync(webView, "delete window.__shukaBinState; delete window.__shukaBinB64;", TimeSpan.FromSeconds(2));
        return null;
    }

    private static async Task<byte[]?> TryExtractImageCanvasInWebViewAsync(WebView webView)
    {
        const string canvasJs =
            "(function(){" +
            "  try {" +
            "    var img = document.querySelector('img');" +
            "    if (!img || !img.complete || img.naturalWidth <= 0) return '0';" +
            "    var c = document.createElement('canvas');" +
            "    c.width = img.naturalWidth; c.height = img.naturalHeight;" +
            "    var ctx = c.getContext('2d');" +
            "    ctx.drawImage(img, 0, 0);" +
            "    var dataUrl = c.toDataURL('image/jpeg', 0.9);" +
            "    var idx = dataUrl.indexOf(',');" +
            "    if (idx < 0) return '0';" +
            "    window.__shukaBinB64 = dataUrl.substring(idx + 1);" +
            "    return window.__shukaBinB64.length.toString();" +
            "  } catch(e) { window.__shukaBinB64 = ''; return '0'; }" +
            "})()";

        string? lenStr = (await EvaluateWithTimeoutAsync(webView, canvasJs, TimeSpan.FromSeconds(3)))?.Trim('"');
        if (!int.TryParse(lenStr, out int totalLen) || totalLen <= 0)
            return null;

        return await ReadBase64GlobalBytesAsync(webView, "__shukaBinB64", totalLen);
    }

    private static async Task<byte[]?> ReadBase64GlobalBytesAsync(
        WebView webView, string globalName, int totalLen)
    {
        const int chunkSize = 50000;
        var sb = new StringBuilder(totalLen);
        int offset = 0;

        while (offset < totalLen)
        {
            int end = Math.Min(offset + chunkSize, totalLen);
            string chunkJs = $"window.{globalName}.substring({offset},{end})";
            string? chunk = await EvaluateWithTimeoutAsync(webView, chunkJs, TimeSpan.FromSeconds(5));
            if (chunk == null) break;
            sb.Append(chunk.Trim('"'));
            offset = end;
        }

        _ = EvaluateWithTimeoutAsync(webView, $"delete window.{globalName}", TimeSpan.FromSeconds(2));

        string b64 = sb.ToString();
        if (string.IsNullOrEmpty(b64)) return null;

        try
        {
            byte[] bytes = Convert.FromBase64String(b64);
            return bytes.Length > 0 && !Shuka.Core.ImageResponseValidation.LooksLikeHtml(bytes) ? bytes : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns CF+session cookies for <paramref name="url"/> from Android's CookieManager,
    /// or null if no cookies are stored for that host.
    /// </summary>
    private static string? GetCookiesForUrl(string url)
    {
#if ANDROID
        try
        {
            var cm = global::Android.Webkit.CookieManager.Instance;
            if (cm == null) return null;

            string? cookies = cm.GetCookie(url);
            if (!string.IsNullOrWhiteSpace(cookies)) return cookies;

            var uri = new Uri(url);
            string host = uri.Host;
            cookies = cm.GetCookie($"{uri.Scheme}://{host}/");
            if (string.IsNullOrWhiteSpace(cookies))
                cookies = cm.GetCookie($"{uri.Scheme}://{host}");

            if (string.IsNullOrWhiteSpace(cookies))
            {
                string altHost = host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? host[4..]
                    : "www." + host;

                cookies = cm.GetCookie($"{uri.Scheme}://{altHost}/");
                if (string.IsNullOrWhiteSpace(cookies))
                    cookies = cm.GetCookie($"{uri.Scheme}://{altHost}");
            }

            if (string.IsNullOrWhiteSpace(cookies)) return null;
            return cookies;
        }
        catch { return null; }
#else
        return null;
#endif
    }

    /// <summary>
    /// True when <paramref name="host"/> belongs to the same site as
    /// <paramref name="originHost"/> — identical, or differing only by a leading
    /// "www." — so the origin's cookies may be replayed. Any other host is treated
    /// as a third party and must not receive those cookies.
    /// </summary>
    private static bool IsSameCookieHost(string host, string originHost)
    {
        if (string.Equals(host, originHost, StringComparison.OrdinalIgnoreCase))
            return true;

        static string StripWww(string h) =>
            h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h;

        return string.Equals(StripWww(host), StripWww(originHost), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Makes an HttpClient GET with the given cookie header.
    /// Handles redirects up to 4 hops, replaying the Cookie header only to same-site hops.
    /// Returns null on any error or if the response is still a CF challenge.
    /// </summary>
    private static async Task<string?> TryHttpWithCookiesAsync(
        string url, string cookies, CancellationToken ct)
    {
        try
        {
            string currentUrl = url;
            string originHost = new Uri(url).Host;
            HttpResponseMessage? resp = null;
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            for (int r = 0; r < 4; r++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, currentUrl);
                var uri = new Uri(currentUrl);
                // Only replay the session/CF cookies while the request stays on the
                // original site. Sending them to a redirect target on a different host
                // would leak cf_clearance and session cookies to a third party.
                if (IsSameCookieHost(uri.Host, originHost))
                    req.Headers.TryAddWithoutValidation("Cookie", cookies);
                req.Headers.TryAddWithoutValidation("User-Agent", AppUserAgent.Value);
                string referer = $"{uri.Scheme}://{uri.Host}/";
                var bookIdMatch = System.Text.RegularExpressions.Regex.Match(currentUrl, @"/txt/(\d+)/", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                if (bookIdMatch.Success)
                    referer = $"{uri.Scheme}://{uri.Host}/book/{bookIdMatch.Groups[1].Value}/";
                req.Headers.TryAddWithoutValidation("Referer", referer);
                req.Headers.TryAddWithoutValidation("Accept-Language", "zh-TW,zh;q=0.9,zh-CN;q=0.8");
                req.Headers.TryAddWithoutValidation("Accept",
                    "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8");
                req.Headers.TryAddWithoutValidation("sec-ch-ua",
                    $"\"Chromium\";v=\"{AppUserAgent.ChromeMajor}\", \"Google Chrome\";v=\"{AppUserAgent.ChromeMajor}\", \"Not?A_Brand\";v=\"99\"");
                req.Headers.TryAddWithoutValidation("sec-ch-ua-mobile", "?1");
                req.Headers.TryAddWithoutValidation("sec-ch-ua-platform", "\"Android\"");
                req.Headers.TryAddWithoutValidation("sec-fetch-dest", "document");
                req.Headers.TryAddWithoutValidation("sec-fetch-mode", "navigate");
                req.Headers.TryAddWithoutValidation("sec-fetch-site", "same-origin");
                req.Headers.TryAddWithoutValidation("sec-fetch-user", "?1");
                req.Headers.TryAddWithoutValidation("upgrade-insecure-requests", "1");

                resp = await _http.SendAsync(req, linked.Token);

                if ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null)
                {
                    var nextUri = new Uri(uri, resp.Headers.Location);
                    currentUrl = nextUri.ToString();
                    resp.Dispose();
                    resp = null;
                    continue;
                }
                break;
            }

            if (resp == null || !resp.IsSuccessStatusCode)
            {
                resp?.Dispose();
                return null;
            }

            using (resp)
            {
                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(linked.Token);
                return HtmlCharset.Decode(bytes, url, resp.Content.Headers.ContentType?.CharSet);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>
    /// Navigates the persistent singleton WebView to a new URL and waits for content.
    /// The same WebView instance is reused across chapter fetches for sites that download
    /// many chapters (e.g. Noveldex, 69shuba), so WebKit never accumulates stale DOM trees
    /// from hundreds of separate instances.
    /// </summary>
    private Task<string> FetchWithPersistentWebViewAsync(string url, Action<string>? log, CancellationToken ct, bool verifyOnly = false)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            using var interactiveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (_interactiveOnChallenge)
            {
                _interactiveLoadingPending = false;
                _interactiveDismissCts = interactiveCts;
            }
            var loopCt = interactiveCts.Token;

            void HideOverlayForThisFetch()
            {
                if (_interactiveOnChallenge)
                    HidePersistentOverlay();
                else
                    HidePersistentOverlayIfNotPending();
            }

            try
            {
                Uri targetUri;
                try { targetUri = new Uri(url); } catch { targetUri = new Uri("about:blank"); }
                string targetHost = targetUri.Host;

                if (_interactiveOnChallenge && _interactiveDismissedBeforeFetch)
                {
                    _interactiveDismissedBeforeFetch = false;
                    HidePersistentOverlay();
                    tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(targetHost, url, userDismissed: true));
                    return;
                }

                // Create the persistent WebView and framed overlay once
                EnsurePersistentOverlayCreated();
                EnsurePersistentAttachedToCurrentPage();
                ConfigureAndroidWebView(_persistentWebView);

                if (_interactiveOnChallenge)
                {
                    // Keep/show the overlay with its loading indicator right away so the user
                    // sees immediate feedback while the challenge page loads.
                    RevealPersistentOverlay(targetHost, loading: true);
                }
                else
                {
                    // Hide any leftover overlay before starting a background navigation, unless
                    // an interactive verification session is already waiting on the semaphore.
                    HideOverlayForThisFetch();
                }

                // Navigate to the new chapter URL.
                // First navigate to about:blank to flush the previous page's DOM — this
                // prevents GetPageHtmlAsync from returning stale content from the last chapter
                // during the initial settle period before the new page finishes loading.
                _persistentWebView!.Source = new UrlWebViewSource { Url = "about:blank" };
                await Task.Delay(300, loopCt);
                _persistentWebView.Source = new UrlWebViewSource { Url = url };

                using var reg = ct.Register(() => tcs.TrySetCanceled(ct));

                // Brief settle delay then poll
                await Task.Delay(1500, loopCt);

                string? html = null;
                int waited = 0;
                bool timedOut = false;
                bool sawChallenge = false;
                bool overlayShown = false;

                while (waited < MaxWaitMs)
                {
                    loopCt.ThrowIfCancellationRequested();
                    await Task.Delay(PollMs, loopCt);
                    waited += PollMs;

#if ANDROID
                    if (_persistentWebView.Handler?.PlatformView is global::Android.Webkit.WebView awv2)
                    {
                        try { awv2.OnResume(); awv2.ResumeTimers(); } catch { }
                    }
#endif

                    // Fast title check before dumping heavy DOM HTML
                    string? pageTitle = null;
#if ANDROID
                    if (_persistentWebView.Handler?.PlatformView is global::Android.Webkit.WebView awvTitle)
                    {
                        try { pageTitle = awvTitle.Title; } catch { }
                    }
#endif
                    if (string.IsNullOrEmpty(pageTitle))
                    {
                        pageTitle = await EvaluateWithTimeoutAsync(_persistentWebView, "document.title", TimeSpan.FromSeconds(2));
                        pageTitle = pageTitle?.Trim('"');
                    }

                    bool titleIsChallenge = !string.IsNullOrEmpty(pageTitle) && (
                        pageTitle.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("Checking your browser", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("Attention Required", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("Security Check", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("请稍候", StringComparison.OrdinalIgnoreCase));

                    if (titleIsChallenge)
                    {
                        sawChallenge = true;
                        bool hasCfClearanceCookie = false;
#if ANDROID
                        try
                        {
                            string? ck = GetCookiesForUrl(url);
                            hasCfClearanceCookie = !string.IsNullOrEmpty(ck) &&
                                ck.Contains("cf_clearance", StringComparison.OrdinalIgnoreCase);
                        }
                        catch { }
#endif
                        if (_interactiveOnChallenge)
                        {
                            if (!overlayShown)
                            {
                                overlayShown = true;
                                System.Diagnostics.Debug.WriteLine($"[CFBypass] PersistentWebView revealing interactive CF challenge (hasClearance={hasCfClearanceCookie}): {url}");
                                await MainThread.InvokeOnMainThreadAsync(() =>
                                {
                                    EnsurePersistentAttachedToCurrentPage();
                                    RevealPersistentOverlay(targetHost, loading: false);
                                });
                            }
                            System.Diagnostics.Debug.WriteLine($"[CFBypass] PersistentWebView interactive CF title at {waited}ms, hasClearance={hasCfClearanceCookie} — waiting for user: {url}");
                            if (waited >= MaxWaitMs) timedOut = true;
                            continue;
                        }
                        else
                        {
                            // Silent mode: stay off-screen up to SilentAutoVerifyMs so JS challenges
                            // can resolve without interrupting MainPage. If still blocked, fail fast
                            // so DownloadManager can notify the user instead.
                            System.Diagnostics.Debug.WriteLine($"[CFBypass] PersistentWebView silent CF check at {waited}ms/{SilentAutoVerifyMs}ms (hasClearance={hasCfClearanceCookie}): {url}");
                            if (waited >= SilentAutoVerifyMs)
                                break;
                            continue;
                        }
                    }

                    // Now read the actual page HTML
                    html = await GetPageHtmlAsync(_persistentWebView);
                    loopCt.ThrowIfCancellationRequested();
                    if (html == null || html.Length < 300)
                    {
                        if (sawChallenge && !_interactiveOnChallenge && waited >= SilentAutoVerifyMs)
                            break;
                        if (waited >= MaxWaitMs) timedOut = true;
                        continue;
                    }

                    // Guard against stale content: verify the WebView has navigated to
                    // the target host. If the page still shows about:blank or the previous
                    // chapter's domain, skip this poll cycle and keep waiting.
                    string? currentHref = await EvaluateWithTimeoutAsync(_persistentWebView,
                        "window.location.href", TimeSpan.FromSeconds(2));
                    currentHref = currentHref?.Trim('"');
                    if (!string.IsNullOrEmpty(targetHost) &&
                        !string.IsNullOrEmpty(currentHref) &&
                        !currentHref.Contains(targetHost, StringComparison.OrdinalIgnoreCase))
                    {
                        html = null;
                        if (waited >= MaxWaitMs) timedOut = true;
                        continue;
                    }

                    bool isChallenge = IsCloudflareChallenge(html);

                    if (isChallenge)
                    {
                        sawChallenge = true;
                        if (_interactiveOnChallenge)
                        {
                            if (!overlayShown)
                            {
                                overlayShown = true;
                                await MainThread.InvokeOnMainThreadAsync(() =>
                                {
                                    EnsurePersistentAttachedToCurrentPage();
                                    RevealPersistentOverlay(targetHost, loading: false);
                                });
                            }
                            if (waited >= MaxWaitMs) timedOut = true;
                            continue;
                        }

                        if (waited >= SilentAutoVerifyMs)
                            break;
                        continue;
                    }

                    // Challenge passed — hide the overlay if we made it visible
                    if (overlayShown || _interactiveOnChallenge)
                    {
                        overlayShown = false;
                        await MainThread.InvokeOnMainThreadAsync(HidePersistentOverlay);
                    }
                    break;
                }

                bool hasCfChallenge = IsCloudflareChallenge(html) ||
                    (sawChallenge && !_interactiveOnChallenge && (string.IsNullOrEmpty(html) || html.Length < 300));
                if (hasCfChallenge)
                {
                    HideOverlayForThisFetch();
                    tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(
                        new Uri(url).Host, url, false));
                    return;
                }

                if (!verifyOnly)
                {
                    // Noveldex-only: wait for Next.js SPA hydration and extract chapter text
                    bool isNoveldex = Regex.IsMatch(url,
                        @"noveldex\.io/series/.+/chapter/\d+",
                        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                    if (isNoveldex)
                    {
                        await WaitForNoveldexChapterAsync(_persistentWebView, ct);
                        ct.ThrowIfCancellationRequested();
                        html = await GetPageHtmlAsync(_persistentWebView);
                        if (string.IsNullOrEmpty(html) || !html.Contains("xorEncryption"))
                        {
                            string? noveldexHtml = await ExtractNoveldexChapterHtmlAsync(_persistentWebView);
                            if (!string.IsNullOrEmpty(noveldexHtml)) html = noveldexHtml;
                        }
                    }

                    // wtr-lab.com chapter pages (?service=web): wait for client-side translation
                    if (WtrLabAdapter.IsWtrLabChapterUrl(url))
                    {
                        var wtrWait = await WaitForWtrLabChapterAsync(_persistentWebView, targetHost, _interactiveOnChallenge, ct, log);
                        ct.ThrowIfCancellationRequested();
                        string? wtrHtml = await ExtractWtrLabChapterHtmlAsync(
                            _persistentWebView, WtrLabAdapter.GetChapterOrder(url));
                        if (!string.IsNullOrEmpty(wtrHtml))
                        {
                            html = wtrHtml;
                        }
                        else if (wtrWait == WtrLabChapterWaitResult.Locked)
                        {
                            // Genuine locked / not-released chapter: keep the page HTML so
                            // BookService skips it exactly as before.
                            html = await GetPageHtmlAsync(_persistentWebView);
                        }
                        else
                        {
                            // Turnstile still unresolved or no chapter text rendered: this is a
                            // transient per-request bot-check, not a paywall and not a Cloudflare
                            // site challenge (wtr-lab is not CF-fronted). Raise a plain retryable
                            // failure so BookService retries with backoff — never the user-facing
                            // Cloudflare verify flow, which would pop a spurious prompt.
                            HideOverlayForThisFetch();
                            tcs.TrySetException(new TimeoutException(
                                $"wtr-lab bot-check did not clear for chapter {url}"));
                            return;
                        }
                    }

                    // 69shuba-only: wait for server-rendered content to appear.
                    // For chapters, wait for .txtnav. For book index, wait for chapter links or book title.
                    bool is69shuba = url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase);
                    bool is69shubaChapter = is69shuba && (url.Contains("/txt/") || Regex.IsMatch(url, @"/txt/\d+/\d+", RegexOptions.Compiled, AdapterHelpers.RegexTimeout));
                    bool is69shubaIndex = is69shuba && (url.Contains("/book/") || Regex.IsMatch(url, @"/book/\d+", RegexOptions.Compiled, AdapterHelpers.RegexTimeout));

                    if (is69shubaChapter && (string.IsNullOrEmpty(html) || !html.Contains("txtnav", StringComparison.OrdinalIgnoreCase)))
                    {
                        for (int extra = 0; extra < 8; extra++)
                        {
                            ct.ThrowIfCancellationRequested();
                            await Task.Delay(1000, ct);
                            html = await GetPageHtmlAsync(_persistentWebView);
                            if (!string.IsNullOrEmpty(html) && html.Contains("txtnav", StringComparison.OrdinalIgnoreCase))
                                break;
                        }

                        if (string.IsNullOrEmpty(html) || !html.Contains("txtnav", StringComparison.OrdinalIgnoreCase))
                        {
                            if (IsCloudflareChallenge(html) || (html != null && (html.Contains("cloudflare", StringComparison.OrdinalIgnoreCase) || html.Contains("cf-", StringComparison.OrdinalIgnoreCase))))
                            {
                                HideOverlayForThisFetch();
                                tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(new Uri(url).Host, url, false));
                                return;
                            }
                            HideOverlayForThisFetch();
                            tcs.TrySetException(new InvalidOperationException($"69shuba chapter content container (.txtnav) not found on {url}"));
                            return;
                        }
                    }
                    else if (is69shubaIndex)
                    {
                        static bool Has69shubaCatalog(string? h) =>
                            !string.IsNullOrEmpty(h) &&
                            (h.Contains("id=\"catalog\"", StringComparison.OrdinalIgnoreCase) ||
                             h.Contains("id='catalog'", StringComparison.OrdinalIgnoreCase) ||
                             h.Contains("class=\"catalog\"", StringComparison.OrdinalIgnoreCase) ||
                             h.Contains("mu_contain", StringComparison.OrdinalIgnoreCase));

                        bool isCatalogUrl = Regex.IsMatch(url, @"/book/\d+/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                        bool needsWait = string.IsNullOrEmpty(html) ||
                                         (!html.Contains("/txt/", StringComparison.OrdinalIgnoreCase) &&
                                          !html.Contains("bookname", StringComparison.OrdinalIgnoreCase)) ||
                                         (isCatalogUrl && !Has69shubaCatalog(html));

                        if (needsWait)
                        {
                            int maxPolls = isCatalogUrl && !Has69shubaCatalog(html) ? 5 : 8;
                            for (int extra = 0; extra < maxPolls; extra++)
                            {
                                ct.ThrowIfCancellationRequested();
                                await Task.Delay(1000, ct);
                                html = await GetPageHtmlAsync(_persistentWebView);
                                if (Has69shubaCatalog(html) ||
                                    (!isCatalogUrl && !string.IsNullOrEmpty(html) &&
                                     (html.Contains("/txt/", StringComparison.OrdinalIgnoreCase) ||
                                      html.Contains("bookname", StringComparison.OrdinalIgnoreCase))))
                                    break;
                            }
                        }
                    }

                    // Re-check after site-specific waits
                    if (IsCloudflareChallenge(html))
                    {
                        HideOverlayForThisFetch();
                        tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(
                            new Uri(url).Host, url, false));
                        return;
                    }
                }

                if ((timedOut || waited >= MaxWaitMs) && (string.IsNullOrEmpty(html) || html.Length < 300))
                {
                    HideOverlayForThisFetch();
                    tcs.TrySetException(new TimeoutException($"Page load timed out for {url}"));
                    return;
                }

#if ANDROID
                try { global::Android.Webkit.CookieManager.Instance?.Flush(); } catch { }
#endif
                // Notify subscribers (DownloadManager) that fresh CF cookies are available.
                try { CookiesRefreshed?.Invoke(null, EventArgs.Empty); } catch { }

                tcs.TrySetResult(html ?? "");
            }
            catch (OperationCanceledException)
            {
                HideOverlayForThisFetch();
                if (!ct.IsCancellationRequested && interactiveCts.IsCancellationRequested)
                {
                    tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(
                        new Uri(url).Host, url, userDismissed: true));
                }
                else
                {
                    tcs.TrySetCanceled(ct);
                }
            }
            catch (Exception ex)
            {
                HideOverlayForThisFetch();
                tcs.TrySetException(ex);
            }
            finally
            {
                if (ReferenceEquals(_interactiveDismissCts, interactiveCts))
                    _interactiveDismissCts = null;
            }
            // NOTE: intentionally NOT cleaning up _persistentWebView here — it stays alive
        });

        return tcs.Task;
    }

    private Task<string> FetchInternalAsync(string url, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            var webView = new WebView
            {
                IsVisible         = true,
                Opacity           = 1.0,
                InputTransparent  = true,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions   = LayoutOptions.Fill,
                TranslationX      = -10000,
            };

#if ANDROID
            webView.HandlerChanged += (s, e) =>
            {
                if (webView.Handler?.PlatformView is global::Android.Webkit.WebView androidWebView)
                {
                    try
                    {
                        var settings = androidWebView.Settings;
                        settings.JavaScriptEnabled = true;
                        settings.DomStorageEnabled = true;
                        settings.DatabaseEnabled = true;
                        settings.UseWideViewPort = true;
                        settings.LoadWithOverviewMode = true;
                        settings.SetSupportMultipleWindows(false);
                        settings.JavaScriptCanOpenWindowsAutomatically = false;
                        settings.UserAgentString = AppUserAgent.Value;
                        androidWebView.OnResume();
                        androidWebView.ResumeTimers();
                    }
                    catch { }
                }
            };
#endif

            var (hostLayout, overlay) = AttachWebView(webView);

            // Ensure UA is configured before setting Source so initial request doesn't send Version/4.0
#if ANDROID
            if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awvInit)
            {
                try
                {
                    awvInit.Settings.UserAgentString = AppUserAgent.Value;
                    awvInit.OnResume();
                    awvInit.ResumeTimers();
                }
                catch { }
            }
#endif

            webView.Source = new UrlWebViewSource { Url = url };

            using var reg = ct.Register(() =>
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    tcs.TrySetCanceled(ct);
                    Cleanup(hostLayout, overlay, webView);
                });
            });

            try
            {
                // Give the WebView time to start loading before we poll
                await Task.Delay(1500, ct);

                string? html = null;
                int waited = 0;
                bool timedOut = false;

                while (waited < MaxWaitMs)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Delay(PollMs, ct);
                    waited += PollMs;

#if ANDROID
                    if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awv)
                    {
                        try
                        {
                            awv.OnResume();
                            awv.ResumeTimers();
                        }
                        catch { }
                    }
#endif

                    // Fast title check before dumping heavy DOM HTML
                    string? pageTitle = null;
#if ANDROID
                    if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awvTitle)
                    {
                        try { pageTitle = awvTitle.Title; } catch { }
                    }
#endif
                    if (string.IsNullOrEmpty(pageTitle))
                    {
                        pageTitle = await EvaluateWithTimeoutAsync(webView, "document.title", TimeSpan.FromSeconds(2));
                        pageTitle = pageTitle?.Trim('"');
                    }

                    bool titleIsChallenge = !string.IsNullOrEmpty(pageTitle) && (
                        pageTitle.Contains("Just a moment", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("Checking your browser", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("Attention Required", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("Security Check", StringComparison.OrdinalIgnoreCase) ||
                        pageTitle.Contains("请稍候", StringComparison.OrdinalIgnoreCase));

                    if (titleIsChallenge)
                    {
                        // Fast-fail for CF Managed Challenge ONLY when no valid cf_clearance cookie
                        // exists in CookieManager. If a cf_clearance cookie is present, CF is doing
                        // a legitimate server-side cookie validation — it briefly shows "Just a moment"
                        // while checking the clearance token before serving the real page. We must
                        // keep waiting (up to MaxWaitMs) for that to resolve.
                        // Without any clearance cookie, a Managed Challenge (Turnstile) can NEVER
                        // auto-resolve in a hidden WebView, so we fast-fail to avoid a 20 s hang.
                        bool hasCfClearanceCookie = false;
#if ANDROID
                        try
                        {
                            string? ck = GetCookiesForUrl(url);
                            hasCfClearanceCookie = !string.IsNullOrEmpty(ck) &&
                                ck.Contains("cf_clearance", StringComparison.OrdinalIgnoreCase);
                        }
                        catch { }
#endif
                        if (!hasCfClearanceCookie && waited <= 3000)
                        {
                            System.Diagnostics.Debug.WriteLine($"[CFBypass] FetchInternal fast-fail (no clearance cookie, Managed Challenge) at {waited}ms: {url}");
                            tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(
                                new Uri(url).Host, url, false));
                            return;
                        }
                        System.Diagnostics.Debug.WriteLine($"[CFBypass] FetchInternal CF title at {waited}ms, hasClearance={hasCfClearanceCookie} — waiting: {url}");
                        if (waited >= MaxWaitMs) timedOut = true;
                        continue;
                    }

                    html = await GetPageHtmlAsync(webView);
                    ct.ThrowIfCancellationRequested();
                    if (html == null || html.Length < 300)
                    {
                        if (waited >= MaxWaitMs) timedOut = true;
                        continue;
                    }

                    // Still on a CF challenge page — keep waiting
                    bool isChallenge = IsCloudflareChallenge(html);

                    if (!isChallenge) break;

                    if (waited >= MaxWaitMs) timedOut = true;
                }

                // For noveldex.io chapter pages, wait for paragraph/prose content to appear (Next.js hydration)
                if (!timedOut && Regex.IsMatch(url, @"noveldex\.io/series/.+/chapter/\d+", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
                {
                    await WaitForNoveldexChapterAsync(webView, ct);
                    ct.ThrowIfCancellationRequested();
                    html = await GetPageHtmlAsync(webView);
                    if (string.IsNullOrEmpty(html) || !html.Contains("xorEncryption"))
                    {
                        string? noveldexHtml = await ExtractNoveldexChapterHtmlAsync(webView);
                        if (!string.IsNullOrEmpty(noveldexHtml)) html = noveldexHtml;
                    }
                }

                // For wtr-lab.com chapter pages (?service=web), wait for client-side translation
                if (!timedOut && WtrLabAdapter.IsWtrLabChapterUrl(url))
                {
                    var wtrWait = await WaitForWtrLabChapterAsync(webView, new Uri(url).Host, interactive: false, ct, log: null);
                    ct.ThrowIfCancellationRequested();
                    string? wtrHtml = await ExtractWtrLabChapterHtmlAsync(
                        webView, WtrLabAdapter.GetChapterOrder(url));
                    if (!string.IsNullOrEmpty(wtrHtml))
                    {
                        html = wtrHtml;
                    }
                    else if (wtrWait == WtrLabChapterWaitResult.Locked)
                    {
                        // Genuine locked / not-released chapter: keep the page HTML so
                        // BookService skips it exactly as before.
                        html = await GetPageHtmlAsync(webView);
                    }
                    else
                    {
                        // Transient wtr-lab bot-check / no-content result: retryable, and never
                        // routed to the user-facing Cloudflare verify flow.
                        tcs.TrySetException(new TimeoutException(
                            $"wtr-lab bot-check did not clear for chapter {url}"));
                        return;
                    }
                }

                // For noveldex.io series index pages, wait for series title and chapter list to hydrate
                if (!timedOut && url.Contains("noveldex.io/series/") && !url.Contains("/chapter/"))
                {
                    await WaitForNoveldexIndexAsync(webView, ct);
                    ct.ThrowIfCancellationRequested();
                    html = await GetPageHtmlAsync(webView);
                    html = await InjectNoveldexCoverMetaAsync(webView, html);
                }

                // For czbooks index pages, also wait for chapter links to render
                if (!timedOut && url.Contains("czbooks.net/n/") &&
                    !Regex.IsMatch(url, @"czbooks\.net/n/[^/]+/[^/]+", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                {
                    await WaitForCzBooksChaptersAsync(webView, ct);
                    ct.ThrowIfCancellationRequested();
                    html = await GetPageHtmlAsync(webView);
                }

                // ONLY throw CloudflareExpiredException if real Cloudflare challenge markers are present
                bool hasCfChallenge = IsCloudflareChallenge(html);

                if (hasCfChallenge)
                {
                    tcs.TrySetException(new Shuka.Core.CloudflareExpiredException(
                        new Uri(url).Host, url, false));
                    return;
                }

                if (timedOut)
                {
                    tcs.TrySetException(new TimeoutException($"Page load timed out for {url}"));
                    return;
                }

#if ANDROID
                try { global::Android.Webkit.CookieManager.Instance?.Flush(); } catch { }
#endif
                try { CookiesRefreshed?.Invoke(null, EventArgs.Empty); } catch { }

                tcs.TrySetResult(html ?? "");
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                Cleanup(hostLayout, overlay, webView);
            }
        });

        return tcs.Task;
    }

    /// <summary>
    /// For noveldex.io series index pages (Next.js SPA), polls until the title
    /// and chapter list / total count hydrate in the DOM — up to 25s.
    /// </summary>
    private static async Task WaitForNoveldexIndexAsync(WebView webView, CancellationToken ct)
    {
        const int pollMs  = 600;
        const int maxWait = 25000;
        int waited = 0;

        while (waited < maxWait)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(pollMs, ct);
            waited += pollMs;

#if ANDROID
            if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awv)
            {
                try
                {
                    awv.OnResume();
                    awv.ResumeTimers();
                }
                catch { }
            }
#endif

            // Check if loader is gone and real title/chapters have appeared
            string? js = await EvaluateWithTimeoutAsync(webView,
                "(function(){ " +
                "  var loader = document.querySelector('.glitch-loader'); " +
                "  if (loader) return '0'; " +
                "  var h1 = document.querySelector('h1'); " +
                "  var links = document.querySelectorAll('a[href*=\"/chapter/\"]'); " +
                "  if (h1 && (links.length > 0 || (document.body && document.body.innerText.indexOf('Chapters') !== -1))) return '1'; " +
                "  var nextData = document.getElementById('__NEXT_DATA__'); " +
                "  if (nextData && nextData.innerText.length > 500) return '1'; " +
                "  return (document.body && document.body.innerText.length > 800) ? '1' : '0'; " +
                "})()", TimeSpan.FromSeconds(5));

            if (js?.Trim('"') == "1")
            {
                await Task.Delay(400, ct);
                return;
            }
        }
    }

    /// <summary>
    /// For noveldex.io chapter pages (Next.js SPA), polls until paragraph/prose content
    /// appears in the DOM — up to 30s. This prevents the download from stalling
    /// on chapters that take longer to hydrate.
    /// </summary>
    private static async Task WaitForNoveldexChapterAsync(WebView webView, CancellationToken ct)
    {
        const int pollMs  = 800;
        const int maxWait = 30000;
        int waited = 0;

        while (waited < maxWait)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(pollMs, ct);
            waited += pollMs;

#if ANDROID
            if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awv)
            {
                try
                {
                    awv.OnResume();
                    awv.ResumeTimers();
                }
                catch { }
            }
#endif

            // Check if the page is locked / paywalled — return immediately if found
            string? lockedJs = await EvaluateWithTimeoutAsync(webView,
                "(function(){ " +
                "  var t = (document.body ? document.body.innerText : ''); " +
                "  if (!t) return '0'; " +
                "  return (t.indexOf('Unlock to continue reading') !== -1 || " +
                "          t.indexOf('Sign in to Unlock') !== -1 || " +
                "          t.indexOf('Unlock Chapter') !== -1 || " +
                "          t.indexOf('Unlock this chapter') !== -1 || " +
                "          /\\bunlock\\b.{1,40}\\bcoins?\\b/i.test(t) || " +
                "          /\\bcoins?\\b.{1,40}\\bunlock\\b/i.test(t)) ? '1' : '0'; " +
                "})()", TimeSpan.FromSeconds(5));

            if (lockedJs?.Trim('"') == "1")
            {
                return; // Locked chapter — exit poll immediately
            }

            // Wait for actual story paragraphs from the XOR-decrypted content.
            // Noveldex encrypts chapter text client-side; we poll until >=3 long paragraphs
            // appear inside section[data-chapter-number] (post-React-hydration),
            // not just any body text (which fires early from the unencrypted stats bar).
            string? js = await EvaluateWithTimeoutAsync(webView,
                "(function(){ " +
                "  var loader = document.querySelector('.glitch-loader, [class*=\"skeleton\"]'); " +
                "  if (loader) return '0'; " +
                "  var count = 0; " +
                "  var ps = document.querySelectorAll(" +
                "    'section[data-chapter-number] p, " +
                "     [class*=\"reader-content\"] p, " +
                "     [class*=\"chapter-content\"] p, " +
                "     article p, .prose p'" +
                "  ); " +
                "  for (var i = 0; i < ps.length; i++) { " +
                "    var el = ps[i]; " +
                "    if (el.closest('[class*=\"reader-footer\"], [class*=\"reader-stats\"], footer, [data-composer-slot], aside, nav')) continue; " +
                "    var t = (el.innerText || '').trim(); " +
                "    if (t.length > 60) count++; " +
                "  } " +
                "  return count.toString(); " +
                "})()", TimeSpan.FromSeconds(5));

            if (int.TryParse(js?.Trim('"'), out int paraCount) && paraCount >= 3)
            {
                await Task.Delay(600, ct);
                return;
            }
        }
    }

    /// <summary>
    /// For czbooks.net index pages (client-side rendered), polls until
    /// chapter links appear in the DOM — up to 25s.
    /// </summary>
    private static async Task WaitForCzBooksChaptersAsync(WebView webView, CancellationToken ct)
    {
        const int pollMs  = 1000;
        const int maxWait = 25000;
        int waited = 0;

        while (waited < maxWait)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(pollMs, ct);
            waited += pollMs;

#if ANDROID
            if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awv)
            {
                try
                {
                    awv.OnResume();
                    awv.ResumeTimers();
                }
                catch { }
            }
#endif

            string? js = await EvaluateWithTimeoutAsync(webView,
                "document.querySelectorAll('a[href*=\"/n/\"]').length.toString()", TimeSpan.FromSeconds(5));

            if (int.TryParse(js?.Trim('"'), out int count) && count > 5)
            {
                await Task.Delay(500, ct);
                return;
            }
        }
    }

    /// <summary>
    /// Extracts the real cover CDN URL from the live DOM and injects it as og:image
    /// so NoveldexAdapter can reliably find it (mirrors PlaywrightFetcher on Windows).
    /// </summary>
    private static async Task<string?> InjectNoveldexCoverMetaAsync(WebView webView, string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return html;

        try
        {
            string? coverUrl = await EvaluateWithTimeoutAsync(webView,
                """
                (function() {
                    function decodeImg(src) {
                        if (!src) return null;
                        if (src.indexOf('/_next/image') !== -1) {
                            try {
                                var p = new URL(src, location.href).searchParams.get('url');
                                if (p) return p;
                            } catch (e) {}
                        }
                        return src;
                    }
                    var sels = ['[class*="cover" i] img', 'img[alt*="cover" i]'];
                    for (var s = 0; s < sels.length; s++) {
                        var el = document.querySelector(sels[s]);
                        if (el && el.src) {
                            var u = decodeImg(el.src);
                            if (u && u.indexOf('media.noveldex.io') !== -1) return u;
                        }
                    }
                    var nextImgs = document.querySelectorAll('img[src*="/_next/image"]');
                    for (var i = 0; i < nextImgs.length; i++) {
                        try {
                            var urlParam = new URL(nextImgs[i].src, location.href).searchParams.get('url');
                            if (urlParam && urlParam.indexOf('cover') !== -1) return urlParam;
                        } catch (e) {}
                    }
                    for (var j = 0; j < nextImgs.length; j++) {
                        try {
                            var p2 = new URL(nextImgs[j].src, location.href).searchParams.get('url');
                            if (p2 && p2.indexOf('media.noveldex.io') !== -1) return p2;
                        } catch (e) {}
                    }
                    var cdnImgs = document.querySelectorAll('img[src*="media.noveldex.io"]');
                    for (var k = 0; k < cdnImgs.length; k++) {
                        if (cdnImgs[k].src && cdnImgs[k].src.indexOf('cover') !== -1) return cdnImgs[k].src;
                    }
                    if (cdnImgs.length > 0) return cdnImgs[0].src;
                    var og = document.querySelector('meta[property="og:image"]');
                    if (og) {
                        var c = og.getAttribute('content');
                        if (c && c.indexOf('uploads/settings/ogImage') === -1) return c;
                    }
                    return null;
                })()
                """, TimeSpan.FromSeconds(5));

            coverUrl = coverUrl?.Trim('"');
            if (string.IsNullOrWhiteSpace(coverUrl) || coverUrl == "null")
                return html;

            string escaped = System.Security.SecurityElement.Escape(coverUrl);
            string injected = $"<meta property=\"og:image\" content=\"{escaped}\" data-shuka-injected=\"1\" />";

            int headIdx = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);
            int gtIdx   = headIdx >= 0 ? html.IndexOf('>', headIdx) : -1;
            return gtIdx >= 0
                ? html.Insert(gtIdx + 1, injected)
                : injected + html;
        }
        catch
        {
            return html;
        }
    }

    /// <summary>
    /// Extracts the full page HTML without JSON-escaping corruption.
    /// EvaluateJavaScriptAsync wraps the result in a JSON string, which mangles
    /// quotes, backslashes, and Unicode. We base64-encode in JS and decode in C#.
    /// Uses chunked extraction to handle large pages without timing out.
    /// </summary>
    /// <summary>
    /// Evaluates JS inside the WebView to extract only chapter paragraphs,
    /// wrapping them into &lt;div id=&quot;shuka-extracted&quot;&gt; and completely omitting
    /// page headers, navbars, and footers (RSS, comments, about us).
    /// </summary>
    /// <summary>
    /// Outcome of waiting for a wtr-lab.com chapter to render.
    /// <see cref="ContentReady"/> and <see cref="Locked"/> are terminal; <see cref="Retryable"/>
    /// marks a transient Turnstile / no-content result that the caller should surface as a
    /// retryable Cloudflare condition rather than skip.
    /// </summary>
    private enum WtrLabChapterWaitResult
    {
        ContentReady,
        Locked,
        Retryable,
    }

    /// <summary>
    /// Blocks while Shuka is in the background. Android throttles JavaScript and stops
    /// rendering for a WebView whose window is not visible, so a hidden-WebView fetch such as
    /// wtr-lab.com's client-side <c>?service=web</c> translation (and its Turnstile check)
    /// makes no progress until the app is visible again. Waiting here — instead of letting
    /// the fetch time out and fail — keeps the chapter downloadable and lets the download
    /// resume automatically the moment the user returns, so it finishes unattended.
    /// </summary>
    private static Task WaitForForegroundAsync(Action<string>? log, CancellationToken ct) =>
        Shuka.Core.BackgroundPauseGate.WaitUntilForegroundAsync(
            () => MainActivity.IsAppInForeground,
            onPauseChanged: paused =>
            {
                if (paused)
                    log?.Invoke("[wtr-lab] App moved to the background. Pausing the chapter fetch until Shuka is visible again.");
                try { Shuka.Android.Platforms.Android.DownloadForegroundService.SetBackgroundPaused(paused); }
                catch { }
            },
            ct);

    private static async Task<WtrLabChapterWaitResult> WaitForWtrLabChapterAsync(
        WebView webView, string targetHost, bool interactive, CancellationToken ct, Action<string>? log)
    {
        const int pollMs = 600;
        const int silentTurnstileMaxWaitMs = 15000;
        int maxWait = interactive ? 90000 : 25000;
        int waited = 0;
        int turnstileWaited = 0;
        bool overlayRevealed = false;

        while (waited < maxWait)
        {
            ct.ThrowIfCancellationRequested();

            // Don't count time spent backgrounded against the render budget: the hidden
            // WebView can't render — or clear its Turnstile — while Shuka isn't visible, so
            // waiting here lets the chapter finish on the next foreground instead of timing
            // out and being turned into a "could not be downloaded" placeholder.
            await WaitForForegroundAsync(log, ct);

            await Task.Delay(pollMs, ct);
            waited += pollMs;

#if ANDROID
            if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awv)
            {
                try
                {
                    awv.OnResume();
                    awv.ResumeTimers();
                }
                catch { }
            }
#endif

            string? state = await EvaluateWithTimeoutAsync(webView,
                "(function(){ " +
                "  var bodyText = document.body ? (document.body.innerText || '') : ''; " +
                "  if (/You are not logged in|CHAPTER_LOCKED/i.test(bodyText)) return 'locked'; " +
                "  var isTurnstile = !!document.querySelector('.turnstile-challenge') || /Please complete the (?:security check|Turnstile challenge)|unusual reading activity/i.test(bodyText); " +
                "  if (isTurnstile) return 'turnstile'; " +
                "  var lines = document.querySelectorAll('.chapter-body .wtr-line'); " +
                "  if (!lines || lines.length === 0) return 'wait'; " +
                "  var text = ''; " +
                "  for (var i = 0; i < lines.length; i++) text += (lines[i].innerText || ''); " +
                "  return (text.trim().length > 50 && !/[\\u4e00-\\u9fff]/.test(text)) ? 'content' : 'wait'; " +
                "})()", TimeSpan.FromSeconds(5));

            state = state?.Trim('"');
            if (state == "content" || state == "locked")
            {
                if (overlayRevealed)
                    await MainThread.InvokeOnMainThreadAsync(HidePersistentOverlay);
                return state == "content"
                    ? WtrLabChapterWaitResult.ContentReady
                    : WtrLabChapterWaitResult.Locked;
            }

            if (state == "turnstile")
            {
                if (!interactive)
                {
                    // Allow up to 15s for silent off-screen auto-verification before surfacing a prompt.
                    turnstileWaited += pollMs;
                    if (turnstileWaited >= silentTurnstileMaxWaitMs)
                        return WtrLabChapterWaitResult.Retryable;
                    continue;
                }

                if (!overlayRevealed)
                {
                    overlayRevealed = true;
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        EnsurePersistentAttachedToCurrentPage();
                        RevealPersistentOverlay(targetHost, loading: false);
                    });
                }
            }
            else
            {
                turnstileWaited = 0;
            }
        }

        // No chapter line rendered and no locked/not-released marker appeared — this is the
        // transient wtr-lab Turnstile / bot-check case. Report it as retryable so the caller
        // raises a Cloudflare condition instead of silently dropping the chapter from the EPUB.
        return WtrLabChapterWaitResult.Retryable;
    }

    private static async Task<string?> ExtractWtrLabChapterHtmlAsync(WebView webView, int chapterOrder)
    {
        try
        {
            // Scope to the requested chapter's container (#chapter-{order}). The reader mounts
            // neighbouring chapters (prefetch in single_page mode, all chapters in
            // "infinite" reader_mode), so a global .chapter-body .wtr-line query would also
            // collect the NEXT chapter's lines — making chapter N's content contain chapter N+1.
            // Fall back to the global query when the scoped container has no rendered lines yet.
            string orderLit = chapterOrder.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string initJs = @"
                (function() {
                    try {
                        var order = __CHAPTER_ORDER__;
                        function collect(nodeList) {
                            var out = [];
                            for (var i = 0; i < nodeList.length; i++) {
                                var el = nodeList[i];
                                var t = (el.innerText || '').trim();
                                if (!t) continue;
                                if (out.length === 0 && el.getAttribute('data-line') === '0' && /^Chapter\s+\d+\b/i.test(t))
                                    continue;
                                out.push(t);
                            }
                            return out;
                        }
                        var root = order >= 0 ? document.getElementById('chapter-' + order) : null;
                        var result = root ? collect(root.querySelectorAll('.chapter-body .wtr-line')) : [];
                        if (result.length === 0) result = collect(document.querySelectorAll('.chapter-body .wtr-line'));
                        if (result.length === 0) {
                            window.__shukaChapterB64 = '';
                            return '0';
                        }
                        var json = JSON.stringify(result);
                        var enc = new TextEncoder();
                        var u8 = enc.encode(json);
                        var bin = '';
                        var chunkSize = 4096;
                        for (var i = 0; i < u8.length; i += chunkSize) {
                            var chunk = u8.subarray(i, Math.min(i + chunkSize, u8.length));
                            bin += String.fromCharCode.apply(null, chunk);
                        }
                        window.__shukaChapterB64 = btoa(bin);
                        return window.__shukaChapterB64.length.toString();
                    } catch(e) {
                        window.__shukaChapterB64 = '';
                        return '0';
                    }
                })()".Replace("__CHAPTER_ORDER__", orderLit);

            return await ReadExtractedChapterHtmlAsync(webView, initJs);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> ReadExtractedChapterHtmlAsync(WebView webView, string initJs)
    {
        string? lenStr = await EvaluateWithTimeoutAsync(webView, initJs, TimeSpan.FromSeconds(5));
        lenStr = lenStr?.Trim('"');
        if (!int.TryParse(lenStr, out int totalLen) || totalLen == 0) return null;

        const int chunkSize = 50000;
        var sbB64 = new System.Text.StringBuilder(totalLen);
        int offset = 0;
        while (offset < totalLen)
        {
            int end = Math.Min(offset + chunkSize, totalLen);
            string chunkJs = $"window.__shukaChapterB64.substring({offset},{end})";
            string? chunk = await EvaluateWithTimeoutAsync(webView, chunkJs, TimeSpan.FromSeconds(5));
            if (chunk == null) break;
            chunk = chunk.Trim('"');
            sbB64.Append(chunk);
            offset = end;
        }

        _ = EvaluateWithTimeoutAsync(webView, "delete window.__shukaChapterB64", TimeSpan.FromSeconds(2));

        string b64 = sbB64.ToString();
        if (string.IsNullOrEmpty(b64)) return null;

        byte[] bytes = Convert.FromBase64String(b64);
        string decodedJson = System.Text.Encoding.UTF8.GetString(bytes);

        var paragraphs = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decodedJson);
        if (paragraphs == null || paragraphs.Count == 0) return null;

        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body><div id=\"shuka-extracted\">");
        foreach (var para in paragraphs)
        {
            string escaped = System.Security.SecurityElement.Escape(para);
            sb.Append("<p>").Append(escaped).Append("</p>");
        }
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    private static async Task<string?> ExtractNoveldexChapterHtmlAsync(WebView webView)
    {
        try
        {
            // Step 1: execute extraction in JS and encode result to base64 in window.__shukaChapterB64
            const string initJs = @"
                (function() {
                    try {
                        var ps = document.querySelectorAll('section[data-chapter-number] p, [class*=""reader-content""] p, [class*=""chapter-content""] p');
                        if (!ps || ps.length < 3) {
                            ps = document.querySelectorAll('article p, .prose p, p');
                        }
                        var result = [];
                        for (var i = 0; i < ps.length; i++) {
                            var p = ps[i];
                            // Exclude header, footer, nav, stats bar, and comment sections
                            if (p.closest('footer, header, nav, aside, [class*=""site-footer""], [data-composer-slot], [class*=""comment""], [class*=""reader-footer""], [class*=""reader-stats""]'))
                                continue;
                            var t = (p.innerText || '').trim();
                            if (t.length >= 3) {
                                // Filter out boilerplate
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
                                    continue;
                                result.push(t);
                            }
                        }
                        if (result.length === 0) {
                            window.__shukaChapterB64 = '';
                            return '0';
                        }
                        var json = JSON.stringify(result);
                        var enc = new TextEncoder();
                        var u8 = enc.encode(json);
                        var bin = '';
                        var chunkSize = 4096;
                        for (var i = 0; i < u8.length; i += chunkSize) {
                            var chunk = u8.subarray(i, Math.min(i + chunkSize, u8.length));
                            bin += String.fromCharCode.apply(null, chunk);
                        }
                        window.__shukaChapterB64 = btoa(bin);
                        return window.__shukaChapterB64.length.toString();
                    } catch(e) {
                        window.__shukaChapterB64 = '';
                        return '0';
                    }
                })()";

            string? lenStr = await EvaluateWithTimeoutAsync(webView, initJs, TimeSpan.FromSeconds(5));
            lenStr = lenStr?.Trim('"');
            if (!int.TryParse(lenStr, out int totalLen) || totalLen == 0) return null;

            // Step 2: read chunked base64
            const int chunkSize = 50000;
            var sbB64 = new System.Text.StringBuilder(totalLen);
            int offset = 0;
            while (offset < totalLen)
            {
                int end = Math.Min(offset + chunkSize, totalLen);
                string chunkJs = $"window.__shukaChapterB64.substring({offset},{end})";
                string? chunk = await EvaluateWithTimeoutAsync(webView, chunkJs, TimeSpan.FromSeconds(5));
                if (chunk == null) break;
                chunk = chunk.Trim('"');
                sbB64.Append(chunk);
                offset = end;
            }

            // Step 3: clean up global
            _ = EvaluateWithTimeoutAsync(webView, "delete window.__shukaChapterB64", TimeSpan.FromSeconds(2));

            string b64 = sbB64.ToString();
            if (string.IsNullOrEmpty(b64)) return null;

            byte[] bytes = Convert.FromBase64String(b64);
            string decodedJson = System.Text.Encoding.UTF8.GetString(bytes);

            var paragraphs = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decodedJson);
            if (paragraphs == null || paragraphs.Count == 0) return null;

            var sb = new System.Text.StringBuilder();
            sb.Append("<html><body><div id=\"shuka-extracted\">");
            foreach (var para in paragraphs)
            {
                string escaped = System.Security.SecurityElement.Escape(para);
                sb.Append("<p>").Append(escaped).Append("</p>");
            }
            sb.Append("</div></body></html>");
            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }
    private static async Task<string?> EvaluateWithTimeoutAsync(
        WebView webView, string script, TimeSpan timeout)
    {
        try
        {
            var task = webView.EvaluateJavaScriptAsync(script);
            if (await Task.WhenAny(task, Task.Delay(timeout)) == task)
            {
                return await task;
            }
            return null; // timed out
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> GetPageHtmlAsync(WebView webView)
    {
        // Step 1: store the base64 in a JS global and get the total length safely
        const string initJs = @"
            (function() {
                try {
                    var html = document.documentElement ? document.documentElement.outerHTML : '';
                    if (!html) return '0';
                    var enc = new TextEncoder();
                    var u8 = enc.encode(html);
                    var bin = '';
                    var chunkSize = 4096;
                    for (var i = 0; i < u8.length; i += chunkSize) {
                        var chunk = u8.subarray(i, Math.min(i + chunkSize, u8.length));
                        bin += String.fromCharCode.apply(null, chunk);
                    }
                    window.__shukaB64 = btoa(bin);
                    return window.__shukaB64.length.toString();
                } catch(e) {
                    try {
                        var html2 = document.documentElement ? document.documentElement.outerHTML : '';
                        window.__shukaB64 = btoa(unescape(encodeURIComponent(html2)));
                        return window.__shukaB64.length.toString();
                    } catch(e2) {
                        window.__shukaB64 = '';
                        return '0';
                    }
                }
            })()";

        string? lenStr = await EvaluateWithTimeoutAsync(webView, initJs, TimeSpan.FromSeconds(5));
        lenStr = lenStr?.Trim('"');
        if (!int.TryParse(lenStr, out int totalLen) || totalLen == 0) return null;

        // Step 2: read the base64 string in chunks of 50000 chars
        const int chunkSize = 50000;
        var sb = new System.Text.StringBuilder(totalLen);
        int offset = 0;

        while (offset < totalLen)
        {
            int end = Math.Min(offset + chunkSize, totalLen);
            string chunkJs = $"window.__shukaB64.substring({offset},{end})";
            string? chunk = await EvaluateWithTimeoutAsync(webView, chunkJs, TimeSpan.FromSeconds(5));
            if (chunk == null) break;
            chunk = chunk.Trim('"');
            sb.Append(chunk);
            offset = end;
        }

        // Step 3: clean up global
        _ = EvaluateWithTimeoutAsync(webView, "delete window.__shukaB64", TimeSpan.FromSeconds(2));

        string b64 = sb.ToString();
        if (string.IsNullOrEmpty(b64)) return null;

        try
        {
            byte[] bytes = Convert.FromBase64String(b64);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static void EnsurePersistentOverlayCreated()
    {
        if (_persistentWebView == null)
        {
            _persistentWebView = new WebView
            {
                IsVisible         = true,
                Opacity           = 1.0,
                InputTransparent  = true,
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions   = LayoutOptions.Fill,
                TranslationX      = -10000,
            };

#if ANDROID
            _persistentWebView.HandlerChanged += (s, e) =>
            {
                ConfigureAndroidWebView(_persistentWebView);
            };
#endif

            _persistentOverlay = CreatePersistentOverlay(_persistentWebView);
        }
        else if (_persistentOverlay == null)
        {
            _persistentOverlay = CreatePersistentOverlay(_persistentWebView);
        }
    }

    private static Grid CreatePersistentOverlay(WebView webView)
    {
        var titleLabel = new Label
        {
            Text           = "Human Verification Required",
            FontSize       = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode  = LineBreakMode.TailTruncation,
            MaxLines       = 1
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var subLabel = new Label
        {
            Text          = "Complete the check below to continue",
            FontSize      = 11,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines      = 1
        };
        subLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        _persistentHeaderSub = subLabel;

        var titleStack = new VerticalStackLayout
        {
            Spacing         = 2,
            VerticalOptions = LayoutOptions.Center,
            Children        = { titleLabel, subLabel }
        };

        var closeIcon = new Label
        {
            Text            = "\uE5CD", // close
            FontFamily      = "MaterialSymbols",
            FontSize        = 15,
            VerticalOptions = LayoutOptions.Center
        };
        closeIcon.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var closeText = new Label
        {
            Text            = "Later",
            FontSize        = 12,
            FontAttributes  = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        };
        closeText.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var closeBtn = new Border
        {
            StrokeThickness   = 1,
            StrokeShape       = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding           = new Thickness(10, 6),
            VerticalOptions   = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.End,
            Content           = new HorizontalStackLayout
            {
                Spacing  = 4,
                Children = { closeIcon, closeText }
            }
        };
        closeBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        closeBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
        closeBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                HidePersistentOverlay();
                if (_interactiveDismissCts != null)
                {
                    try { _interactiveDismissCts.Cancel(); } catch { }
                }
                else
                {
                    _interactiveDismissedBeforeFetch = true;
                }
            })
        });

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 12,
            Padding       = new Thickness(16, 12)
        };
        headerGrid.SetDynamicResource(Grid.BackgroundColorProperty, "BgCard");
        headerGrid.Add(titleStack, 0, 0);
        headerGrid.Add(closeBtn, 1, 0);

        var divider = new BoxView { HeightRequest = 1 };
        divider.SetDynamicResource(BoxView.ColorProperty, "Stroke");

        var headerContainer = new VerticalStackLayout
        {
            Spacing  = 0,
            Children = { headerGrid, divider }
        };

        var spinner = new ActivityIndicator
        {
            IsRunning         = true,
            WidthRequest      = 36,
            HeightRequest     = 36,
            HorizontalOptions = LayoutOptions.Center
        };
        spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "AccentLight");

        var loadingTitle = new Label
        {
            Text                    = "Loading Cloudflare verification…",
            FontSize                = 14,
            FontAttributes          = FontAttributes.Bold,
            HorizontalTextAlignment = TextAlignment.Center
        };
        loadingTitle.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var loadingSub = new Label
        {
            Text                    = "Please wait while the check appears",
            FontSize                = 12,
            HorizontalTextAlignment = TextAlignment.Center
        };
        loadingSub.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var loadingStack = new VerticalStackLayout
        {
            Spacing           = 10,
            Padding           = new Thickness(24),
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
            Children          = { spinner, loadingTitle, loadingSub }
        };

        var loadingOverlay = new Grid
        {
            IsVisible         = false,
            InputTransparent  = false,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions   = LayoutOptions.Fill,
            Children          = { loadingStack }
        };
        loadingOverlay.SetDynamicResource(Grid.BackgroundColorProperty, "BgPage");
        _persistentLoadingOverlay = loadingOverlay;

        var contentHost = new Grid
        {
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions   = LayoutOptions.Fill,
            Children          = { webView, loadingOverlay }
        };

        var overlay = new Grid
        {
            RowDefinitions = new RowDefinitionCollection
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Star }
            },
            IsVisible         = true,
            Opacity           = 1.0,
            InputTransparent  = true,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions   = LayoutOptions.Fill,
            TranslationX      = -10000,
            ZIndex            = -9999
        };
        overlay.SetDynamicResource(Grid.BackgroundColorProperty, "BgPage");

        Grid.SetRow(headerContainer, 0);
        Grid.SetRow(contentHost, 1);
        overlay.Add(headerContainer);
        overlay.Add(contentHost);
        return overlay;
    }

    private static void EnsurePersistentAttachedToCurrentPage()
    {
        if (_persistentOverlay == null || _persistentWebView == null) return;

        var page = GetCurrentPage();
        Layout? targetHost = page != null ? FindAttachableLayout(page) : null;
        if (targetHost == null) return;

        bool isAttached = true;
#if ANDROID
        if (_persistentWebView.Handler?.PlatformView is global::Android.Views.View nv)
            isAttached = nv.IsAttachedToWindow;
#endif
        if (ReferenceEquals(_persistentHost, targetHost) && isAttached && targetHost.Contains(_persistentOverlay))
            return;

        if (_persistentHost != null && _persistentHost.Contains(_persistentOverlay))
        {
            try { _persistentHost.Remove(_persistentOverlay); } catch { }
        }

        if (targetHost is Grid)
        {
            Grid.SetRow(_persistentOverlay, 0);
            Grid.SetColumn(_persistentOverlay, 0);
            Grid.SetRowSpan(_persistentOverlay, 99);
            Grid.SetColumnSpan(_persistentOverlay, 99);
        }
        targetHost.Add(_persistentOverlay);
        _persistentHost = targetHost;
    }

    private static void ConfigureAndroidWebView(WebView? webView)
    {
#if ANDROID
        if (webView?.Handler?.PlatformView is global::Android.Webkit.WebView awv)
        {
            try
            {
                var settings = awv.Settings;
                settings.JavaScriptEnabled  = true;
                settings.DomStorageEnabled  = true;
                settings.DatabaseEnabled    = true;
                settings.UseWideViewPort    = true;
                settings.LoadWithOverviewMode = true;
                settings.SetSupportMultipleWindows(false);
                settings.JavaScriptCanOpenWindowsAutomatically = false;
                settings.UserAgentString    = AppUserAgent.Value;
                awv.OnResume();
                awv.ResumeTimers();
            }
            catch { }
        }
#endif
    }

    /// <summary>
    /// Attaches a hidden WebView to the current visible page's layout.
    /// Spans all rows/columns anchored with full size but positioned off-screen (TranslationX = -10000),
    /// ensuring it never alters or shifts the host page's layout or causes UI jumping, while allowing
    /// WebKit and Cloudflare verification to run with normal full-viewport opacity without being flagged as an invisible bot.
    /// </summary>
    private static (Layout? hostLayout, Grid? overlay) AttachWebView(WebView webView)
    {
        var overlay = new Grid
        {
            IsVisible         = true,
            Opacity           = 1.0,
            InputTransparent  = true,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions   = LayoutOptions.Fill,
            TranslationX      = -10000,
            ZIndex            = -9999
        };
        overlay.Add(webView);

        var page = GetCurrentPage();
        if (page == null) return (null, null);

        Layout? host = FindAttachableLayout(page);
        if (host != null)
        {
            if (host is Grid)
            {
                Grid.SetRow(overlay, 0);
                Grid.SetColumn(overlay, 0);
                Grid.SetRowSpan(overlay, 99);
                Grid.SetColumnSpan(overlay, 99);
            }
            host.Add(overlay);
#if ANDROID
            if (webView.Handler?.PlatformView is global::Android.Webkit.WebView awv)
            {
                try
                {
                    var settings = awv.Settings;
                    settings.JavaScriptEnabled = true;
                    settings.DomStorageEnabled = true;
                    settings.DatabaseEnabled = true;
                    settings.UseWideViewPort = true;
                    settings.LoadWithOverviewMode = true;
                    settings.SetSupportMultipleWindows(false);
                    settings.JavaScriptCanOpenWindowsAutomatically = false;
                    settings.UserAgentString = AppUserAgent.Value;
                    awv.OnResume();
                    awv.ResumeTimers();
                }
                catch { }
            }
#endif
            return (host, overlay);
        }

        return (null, null);
    }

    private static void Cleanup(Layout? hostLayout, Grid? overlay, WebView? webView = null)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                if (webView != null)
                {
                    webView.Source = null;
#if ANDROID
                    if (webView.Handler?.PlatformView is global::Android.Webkit.WebView androidWebView)
                    {
                        androidWebView.StopLoading();
                        androidWebView.LoadUrl("about:blank");
                    }
#endif
                    webView.Handler?.DisconnectHandler();
                }

                if (overlay != null)
                {
                    overlay.Clear();
                    if (hostLayout != null && hostLayout.Contains(overlay))
                        hostLayout.Remove(overlay);
                }
            }
            catch { /* ignore cleanup errors */ }
        });
    }

    /// <summary>
    /// Gets the currently visible page, traversing Shell/NavigationPage/TabbedPage wrappers.
    /// </summary>
    private static Page? GetCurrentPage()
    {
        var root = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (root == null) return null;

        return UnwrapPage(root);
    }

    private static Page UnwrapPage(Page page)
    {
        return page switch
        {
            Shell shell           => UnwrapPage(shell.CurrentPage),
            NavigationPage nav    => UnwrapPage(nav.CurrentPage),
            TabbedPage tabbed     => UnwrapPage(tabbed.CurrentPage),
            FlyoutPage flyout     => UnwrapPage(flyout.Detail),
            _                     => page
        };
    }

    /// <summary>
    /// Finds a Layout inside the page that we can safely add a child to.
    /// </summary>
    private static Layout? FindAttachableLayout(Page page)
    {
        if (page is ContentPage cp)
        {
            if (cp.Content is Grid g)    return g;
            if (cp.Content is Layout l)  return l;

            var wrapper = new Grid();
            var existing = cp.Content;
            cp.Content = wrapper;
            if (existing != null) wrapper.Add(existing);
            return wrapper;
        }

        return null;
    }

    private static bool IsCloudflareChallenge(string? html)
    {
        return CloudflareHelper.IsChallenge(html);
    }
}
