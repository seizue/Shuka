using System.Text.RegularExpressions;

namespace Shuka.Android.Services;

/// <summary>
/// Shared WebView platform configuration, ad-blocker cosmetic filter injection,
/// long-press hit testing, Chinese site compatibility JS, and in-page search highlighting.
/// </summary>
public static class WebViewScriptController
{
    public enum LongPressHitKind
    {
        ImageOnly,
        LinkOnly,
        ImageAndLink
    }

    public static void ConfigureWebViewForBrowser(
        WebView webView,
        Func<bool> isCleanedUp,
        ref bool longClickListenerAttached,
        Func<LongPressHitKind, string, Task> onLongPressHit)
    {
        try
        {
            if (isCleanedUp())
                return;

#if ANDROID
            if (webView.Handler?.PlatformView is not global::Android.Webkit.WebView androidWebView)
                return;

            var settings = androidWebView.Settings;
            settings.UserAgentString =
                "Mozilla/5.0 (Linux; Android 10; SM-G973F) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36";
            settings.DomStorageEnabled = true;
            settings.DatabaseEnabled = true;
            settings.JavaScriptEnabled = true;
            settings.AllowFileAccess = false;
            settings.AllowContentAccess = false;
            settings.MixedContentMode = global::Android.Webkit.MixedContentHandling.CompatibilityMode;
            settings.DefaultTextEncodingName = "UTF-8";
            settings.MinimumFontSize = 8;
            settings.MinimumLogicalFontSize = 8;
            settings.SetSupportZoom(true);
            settings.BuiltInZoomControls = true;
            settings.DisplayZoomControls = false;
            settings.TextZoom = 100;
            settings.UseWideViewPort = true;
            settings.LoadWithOverviewMode = true;
            settings.JavaScriptCanOpenWindowsAutomatically = false;
            settings.SetSupportMultipleWindows(false);

            if (longClickListenerAttached) return;
            longClickListenerAttached = true;

            androidWebView.SetOnLongClickListener(new AndroidViewLongClickListener(v =>
            {
                try
                {
                    var hit = androidWebView.GetHitTestResult();
                    if (hit == null) return false;

                    string? extra = hit.Extra;

                    if (hit.Type == global::Android.Webkit.HitTestResult.SrcImageAnchorType)
                    {
                        if (!string.IsNullOrWhiteSpace(extra))
                            _ = onLongPressHit(LongPressHitKind.ImageAndLink, extra);
                        return true;
                    }

                    bool isLink =
                        hit.Type == global::Android.Webkit.HitTestResult.AnchorType ||
                        hit.Type == global::Android.Webkit.HitTestResult.SrcAnchorType;

                    if (isLink)
                    {
                        if (!string.IsNullOrWhiteSpace(extra))
                            _ = onLongPressHit(LongPressHitKind.LinkOnly, extra);
                        return true;
                    }

                    if (hit.Type == global::Android.Webkit.HitTestResult.ImageType)
                    {
                        if (!string.IsNullOrWhiteSpace(extra))
                            _ = onLongPressHit(LongPressHitKind.ImageOnly, extra);
                        return true;
                    }

                    return false;
                }
                catch
                {
                    return false;
                }
            }));
#endif
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewScriptController] Configure error: {ex.Message}");
        }
    }

    public static async Task<string?> TryGetAnchorHrefAtLongTapAsync(WebView webView)
    {
        try
        {
            var jsResult = await webView.EvaluateJavaScriptAsync(
                "(function(){" +
                "  var el = document.elementFromPoint(" +
                "    window.__shukaLongTapX || 0, window.__shukaLongTapY || 0);" +
                "  while(el && el.tagName !== 'A') el = el.parentElement;" +
                "  return el ? el.href : null;" +
                "})()");
            if (!string.IsNullOrWhiteSpace(jsResult) && jsResult != "null")
                return jsResult.Trim('"');
        }
        catch { /* JS failed — treat as image-only */ }

        return null;
    }

    public static async Task InjectAdBlockerAsync(WebView webView, Func<bool> isCleanedUp)
    {
        try
        {
            if (isCleanedUp()) return;

            const string coordsJs = """
(function(){
  if (!window.__shukaCoordsRegistered) {
    window.__shukaCoordsRegistered = true;
    window.__shukaLongTapX = 0;
    window.__shukaLongTapY = 0;
    window.addEventListener('touchstart', function(e) {
      if (e.touches.length > 0) {
        window.__shukaLongTapX = e.touches[0].clientX;
        window.__shukaLongTapY = e.touches[0].clientY;
      }
    }, {passive: true});
    window.addEventListener('contextmenu', function(e) {
      window.__shukaLongTapX = e.clientX;
      window.__shukaLongTapY = e.clientY;
    });
  }
})();
""";
            await webView.EvaluateJavaScriptAsync(coordsJs);

            var js = AdBlockerService.Instance.GetCosmeticFilterScript();
            if (string.IsNullOrEmpty(js))
                return;

            // Multi-pass cosmetic filtering for lazy/script-injected ads
            int[] delaysMs = [0, 500, 500, 1000, 1500, 2000];
            foreach (var delay in delaysMs)
            {
                if (delay > 0) await Task.Delay(delay);
                if (isCleanedUp()) return;
                await webView.EvaluateJavaScriptAsync(js);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewScriptController] AdBlocker inject error: {ex.Message}");
        }
    }

    public static async Task InjectChineseSiteCompatibilityAsync(WebView webView, string? currentUrl)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(currentUrl) || !Uri.TryCreate(currentUrl, UriKind.Absolute, out var uri))
                return;

            string host = uri.Host.ToLowerInvariant();
            if (!host.Contains("jjwxc") && !host.Contains("69shuba") &&
                !host.Contains("czbooks") && !host.Contains("52shuku"))
                return;

            const string script = """
                (function() {
                    if (document.characterSet && document.characterSet.toLowerCase().indexOf('gb') !== -1) {
                        document.charset = 'utf-8';
                    }
                    const simulateHuman = () => {
                        if (Math.random() < 0.3) {
                            const event = new MouseEvent('mousemove', {
                                clientX: Math.random() * window.innerWidth,
                                clientY: Math.random() * window.innerHeight,
                                bubbles: true
                            });
                            document.dispatchEvent(event);
                        }
                        if (Math.random() < 0.2) {
                            window.scrollBy(0, Math.random() * 100 - 50);
                        }
                    };
                    const interval = setInterval(simulateHuman, 3000 + Math.random() * 2000);
                    setTimeout(() => clearInterval(interval), 30000);
                    Object.defineProperty(navigator, 'webdriver', { get: () => undefined });
                    const viewport = document.querySelector('meta[name=viewport]');
                    if (!viewport) {
                        const meta = document.createElement('meta');
                        meta.name = 'viewport';
                        meta.content = 'width=device-width, initial-scale=1.0, maximum-scale=5.0, user-scalable=yes';
                        document.head.appendChild(meta);
                    }
                })();
            """;

            await webView.EvaluateJavaScriptAsync(script);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewScriptController] Chinese site compat error: {ex.Message}");
        }
    }

    public static async Task<int?> SearchInPageAsync(WebView webView, string query)
    {
        try
        {
            await ClearSearchHighlightsAsync(webView);

            string escapedQuery = WebBrowserSiteHelper.JavaScriptStringEscape(query);
            string escapedRegex = Regex.Escape(query);

            string script = $@"
                (function() {{
                    let query = '{escapedQuery}';
                    if (!query) return 0;

                    document.querySelectorAll('.shuka-quest-highlight').forEach(el => {{
                        let parent = el.parentNode;
                        parent.replaceChild(document.createTextNode(el.textContent), el);
                        parent.normalize();
                    }});

                    let walker = document.createTreeWalker(
                        document.body,
                        NodeFilter.SHOW_TEXT,
                        {{
                            acceptNode: function(node) {{
                                if (node.parentNode.nodeName === 'SCRIPT' ||
                                    node.parentNode.nodeName === 'STYLE' ||
                                    node.parentNode.nodeName === 'NOSCRIPT') {{
                                    return NodeFilter.FILTER_REJECT;
                                }}
                                return NodeFilter.FILTER_ACCEPT;
                            }}
                        }}
                    );

                    let matches = 0;
                    let nodes = [];
                    let node;
                    while (node = walker.nextNode()) {{
                        if (node.textContent.toLowerCase().includes(query.toLowerCase())) {{
                            nodes.push(node);
                        }}
                    }}

                    nodes.forEach(textNode => {{
                        let regex = new RegExp('({escapedRegex})', 'gi');
                        let fragment = document.createDocumentFragment();
                        let lastIdx = 0;
                        let match;

                        while ((match = regex.exec(textNode.textContent)) !== null) {{
                            fragment.appendChild(document.createTextNode(
                                textNode.textContent.substring(lastIdx, match.index)
                            ));
                            let span = document.createElement('span');
                            span.className = 'shuka-quest-highlight';
                            span.style.backgroundColor = '#ffff00';
                            span.style.color = '#000000';
                            span.style.fontWeight = 'bold';
                            span.textContent = match[0];
                            fragment.appendChild(span);
                            lastIdx = regex.lastIndex;
                            matches++;
                        }}
                        fragment.appendChild(document.createTextNode(
                            textNode.textContent.substring(lastIdx)
                        ));
                        textNode.parentNode.replaceChild(fragment, textNode);
                    }});

                    let firstMatch = document.querySelector('.shuka-quest-highlight');
                    if (firstMatch) {{
                        firstMatch.scrollIntoView({{ behavior: 'smooth', block: 'center' }});
                    }}

                    return matches;
                }})();
            ";

            string result = await webView.EvaluateJavaScriptAsync(script);
            return int.TryParse(result, out int count) ? count : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewScriptController] Search error: {ex.Message}");
            return null;
        }
    }

    public static async Task ClearSearchHighlightsAsync(WebView webView)
    {
        try
        {
            const string script = """
                (function() {
                    document.querySelectorAll('.shuka-quest-highlight').forEach(el => {
                        let parent = el.parentNode;
                        parent.replaceChild(document.createTextNode(el.textContent), el);
                        parent.normalize();
                    });
                    return 0;
                })();
            """;
            await webView.EvaluateJavaScriptAsync(script);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewScriptController] Clear search error: {ex.Message}");
        }
    }

    public static void CleanupNativeWebView(WebView? webView, bool flushCookies = true)
    {
        if (webView == null) return;

        try { webView.Source = null; }
        catch { }

#if ANDROID
        if (webView.Handler?.PlatformView is global::Android.Webkit.WebView androidWebView)
        {
            if (flushCookies)
            {
                try { global::Android.Webkit.CookieManager.Instance?.Flush(); }
                catch { }
            }

            try
            {
                androidWebView.StopLoading();
                androidWebView.ClearCache(true);
                androidWebView.ClearHistory();
                androidWebView.RemoveAllViews();
                androidWebView.Destroy();
            }
            catch { }
        }
#endif

        try { webView.Handler?.DisconnectHandler(); }
        catch { }
    }

#if ANDROID
    private sealed class AndroidViewLongClickListener : Java.Lang.Object, global::Android.Views.View.IOnLongClickListener
    {
        private readonly Func<global::Android.Views.View?, bool> _handler;

        public AndroidViewLongClickListener(Func<global::Android.Views.View?, bool> handler)
            => _handler = handler;

        public bool OnLongClick(global::Android.Views.View? v)
        {
            try { return _handler(v); }
            catch { return false; }
        }
    }
#endif
}
