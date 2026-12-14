using System.Text.Json;
using System.Text.RegularExpressions;
using Shuka.Android.Platforms.Android;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Services;

public enum WebTranslateMode
{
    None,
    GoogleProxy
}

/// <summary>
/// Manages Google Translate proxy sessions for a WebView: wrapping URLs, tracking the
/// underlying reader URL inside translate frames, and unwrapping back to the original page.
/// </summary>
public sealed class WebViewTranslationController
{
    private int _embeddedSyncGeneration;

    public WebTranslateMode Mode { get; private set; } = WebTranslateMode.None;
    public string OriginalUrl { get; private set; } = string.Empty;
    public bool IsActive => Mode != WebTranslateMode.None;

    public void Reset()
    {
        Mode = WebTranslateMode.None;
        OriginalUrl = string.Empty;
        TranslateEmbeddedFrameTracker.Clear();
    }

    public async Task<string?> BuildTranslateProxyUrlAsync(WebView webView, string currentUrl)
    {
        TranslateEmbeddedFrameTracker.Clear();

        string targetUrl = currentUrl;
        if (IsGoogleTranslateWrapperPage(currentUrl))
        {
            var acc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await AddLeaveCandidatesFromTranslateDomAsync(webView, acc).ConfigureAwait(true);
            AddLeaveCandidatesFromString(currentUrl, acc);
            var best = PickLongestLeaveTarget(acc);
            if (!string.IsNullOrWhiteSpace(best))
                targetUrl = best;
        }

        if (string.IsNullOrWhiteSpace(targetUrl))
            return null;

        OriginalUrl = targetUrl;
        Mode = WebTranslateMode.GoogleProxy;

        string encoded = Uri.EscapeDataString(targetUrl);
        return $"https://translate.google.com/translate?sl=auto&tl=en&u={encoded}";
    }

    public async Task<string?> LeaveTranslateAndPickUrlAsync(
        WebView webView, string currentUrl, string? addressBarText)
    {
        if (Mode != WebTranslateMode.GoogleProxy)
            return null;

        string? leaveUrl = SanitizeLeaveTranslateTarget(
            await PickBestLeaveTranslateUrlAsync(webView, currentUrl, addressBarText).ConfigureAwait(true));

        Reset();
        return leaveUrl;
    }

    public void ScheduleEmbeddedOriginalSync(WebView webView, Func<string> getCurrentUrl)
    {
        int gen = Interlocked.Increment(ref _embeddedSyncGeneration);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(450).ConfigureAwait(false);
                if (gen != _embeddedSyncGeneration)
                    return;

                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    try
                    {
                        if (Mode != WebTranslateMode.GoogleProxy)
                            return;
                        var acc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        if (TranslateEmbeddedFrameTracker.TryGetLatest(out var t))
                            AddLeaveCandidatesFromString(t, acc);
                        await AddLeaveCandidatesFromTranslateDomAsync(webView, acc).ConfigureAwait(true);
                        AddLeaveCandidatesFromString(getCurrentUrl(), acc);
                        var best = PickLongestLeaveTarget(acc);
                        if (!string.IsNullOrWhiteSpace(best))
                            OriginalUrl = best;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[WebViewTranslationController] Sync: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebViewTranslationController] Sync outer: {ex.Message}");
            }
        });
    }

    public static bool IsGoogleTranslateWrapperPage(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        string host = uri.IdnHost ?? uri.Host;
        return host.Equals("translate.google.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".translate.google.com", StringComparison.OrdinalIgnoreCase)
            || host.Equals("translate.googleusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".translate.goog", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryUnwrapTranslateGoogProxyUrl(string? url, out string originalUrl)
    {
        originalUrl = "";
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        var host = (uri.IdnHost ?? uri.Host).ToLowerInvariant();
        const string googSuffix = ".translate.goog";
        if (!host.EndsWith(googSuffix, StringComparison.OrdinalIgnoreCase))
            return false;

        string encodedHost = host[..^googSuffix.Length];
        if (string.IsNullOrEmpty(encodedHost))
            return false;

        string realHost = encodedHost.Replace('-', '.');
        if (string.IsNullOrEmpty(realHost))
            return false;

        var kept = new List<string>();
        string q = uri.Query;
        if (!string.IsNullOrEmpty(q) && q[0] == '?')
            q = q[1..];

        if (!string.IsNullOrEmpty(q))
        {
            foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                string name = eq >= 0 ? part[..eq] : part;
                if (name.StartsWith("_x_tr_", StringComparison.OrdinalIgnoreCase))
                    continue;
                kept.Add(part);
            }
        }

        try
        {
            var ub = new UriBuilder(uri) { Host = realHost };
            ub.Query = kept.Count > 0 ? string.Join("&", kept) : string.Empty;
            originalUrl = ub.Uri.AbsoluteUri;
            return Uri.TryCreate(originalUrl, UriKind.Absolute, out var ok)
                && (ok.Scheme == Uri.UriSchemeHttp || ok.Scheme == Uri.UriSchemeHttps);
        }
        catch
        {
            return false;
        }
    }

    private async Task<string?> PickBestLeaveTranslateUrlAsync(
        WebView webView, string currentUrl, string? addressBarText)
    {
        string? bar = GetAddressBarUrlForLeave(currentUrl, addressBarText);
        var acc = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (TranslateEmbeddedFrameTracker.TryGetLatest(out var tracked))
                AddLeaveCandidatesFromString(tracked, acc);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewTranslationController] tracker: {ex.Message}");
        }

        try
        {
            await AddLeaveCandidatesFromTranslateDomAsync(webView, acc).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewTranslationController] dom: {ex.Message}");
        }

        string? topJsHref = null;
        try
        {
            string? topRaw = await webView.EvaluateJavaScriptAsync("window.location.href").ConfigureAwait(true);
            topJsHref = WebBrowserSiteHelper.UnwrapJsResultJsonString(topRaw);
            AddLeaveCandidatesFromString(topJsHref, acc);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewTranslationController] top href: {ex.Message}");
        }

        AddLeaveCandidatesFromString(bar, acc);
        AddLeaveCandidatesFromString(currentUrl, acc);
        AddLeaveCandidatesFromString(addressBarText, acc);
        AddLeaveCandidatesFromString(OriginalUrl, acc);

        var best = PickLongestLeaveTarget(acc);
        if (!string.IsNullOrWhiteSpace(best))
            return best;

        return FallbackDecodeFromTranslateWrapper(bar)
            ?? FallbackDecodeFromTranslateWrapper(currentUrl)
            ?? FallbackDecodeFromTranslateWrapper(topJsHref)
            ?? (TranslateEmbeddedFrameTracker.IsPlausibleReaderSiteUrl(OriginalUrl) ? OriginalUrl : null)
            ?? (IsLeaveTargetRelaxed(OriginalUrl) ? OriginalUrl : null);
    }

    private static string? GetAddressBarUrlForLeave(string currentUrl, string? addressBarText)
    {
        string? label = addressBarText?.Trim();
        if (!string.IsNullOrWhiteSpace(label) &&
            (label.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             label.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return label;

        string? cur = currentUrl?.Trim();
        return !string.IsNullOrWhiteSpace(cur) ? cur : null;
    }

    private static async Task AddLeaveCandidatesFromTranslateDomAsync(WebView webView, HashSet<string> acc)
    {
        const string collectRawJs = """
(function(){
  var out = [];
  function push(s) {
    if (!s) return;
    s = String(s).trim();
    if (!s) return;
    if (out.indexOf(s) < 0) out.push(s);
  }
  var ifs = document.querySelectorAll('iframe');
  for (var i = 0; i < ifs.length; i++) {
    var f = ifs[i];
    try {
      if (f.contentWindow && f.contentWindow.location && f.contentWindow.location.href)
        push(f.contentWindow.location.href);
    } catch (e) {}
    push(f.src || '');
  }
  if (window.location && window.location.href) push(window.location.href);
  return JSON.stringify({ raw: out });
})()
""";

        string? raw = await webView.EvaluateJavaScriptAsync(collectRawJs).ConfigureAwait(true);
        string? json = WebBrowserSiteHelper.UnwrapJsResultJsonString(raw)?.Trim();
        if (string.IsNullOrEmpty(json))
            return;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("raw", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return;

            foreach (var el in arr.EnumerateArray())
                AddLeaveCandidatesFromString(el.GetString(), acc);
        }
        catch (JsonException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[WebViewTranslationController] dom parse: {ex.Message}");
        }
    }

    private static void AddLeaveCandidatesFromString(string? blob, HashSet<string> acc, int depth = 0)
    {
        if (depth > 8 || string.IsNullOrWhiteSpace(blob))
            return;

        blob = blob.Trim();
        if (TryUnwrapTranslateGoogProxyUrl(blob, out var fromGoog))
        {
            acc.Add(fromGoog);
            AddLeaveCandidatesFromString(fromGoog, acc, depth + 1);
        }

        foreach (Match m in Regex.Matches(blob, @"[?&]u=([^&]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
        {
            string enc = m.Groups[1].Value;
            if (string.IsNullOrEmpty(enc))
                continue;

            string? dec = TryDecodeTranslateUValueToHttpUrl(enc.Replace('+', ' '));
            if (string.IsNullOrWhiteSpace(dec))
                continue;

            acc.Add(dec);
            AddLeaveCandidatesFromString(dec, acc, depth + 1);
        }

        if (TranslateEmbeddedFrameTracker.IsPlausibleReaderSiteUrl(blob))
            acc.Add(blob);
    }

    private static string? PickLongestLeaveTarget(HashSet<string> acc)
    {
        IEnumerable<string> NonShell(IEnumerable<string> q) =>
            q.Where(s => !IsGoogleTranslateWrapperPage(s) && !IsGoogleSearchOrRedirectShell(s));

        var strict = NonShell(acc.Where(TranslateEmbeddedFrameTracker.IsPlausibleReaderSiteUrl))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var pool = strict.Count > 0
            ? strict
            : NonShell(acc.Where(IsLeaveTargetRelaxed)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (pool.Count == 0)
            return null;

        return pool
            .OrderByDescending(u => u.Length)
            .ThenByDescending(u => Uri.TryCreate(u, UriKind.Absolute, out var x) ? x.AbsolutePath.Length : 0)
            .First();
    }

    private static bool IsGoogleSearchOrRedirectShell(string? u)
    {
        if (string.IsNullOrWhiteSpace(u) || !Uri.TryCreate(u.Trim(), UriKind.Absolute, out var x))
            return false;

        var h = (x.IdnHost ?? x.Host).ToLowerInvariant();
        return h is "google.com" or "www.google.com"
            || h.EndsWith(".googleusercontent.com", StringComparison.Ordinal)
            || h.EndsWith(".gstatic.com", StringComparison.Ordinal);
    }

    private static string? SanitizeLeaveTranslateTarget(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        url = url.Trim();
        if (TryUnwrapTranslateGoogProxyUrl(url, out var googUnwrapped))
            url = googUnwrapped;

        for (var i = 0; i < 6 && (IsGoogleTranslateWrapperPage(url) || IsGoogleSearchOrRedirectShell(url)); i++)
        {
            string? next = FallbackDecodeFromTranslateWrapper(url);
            if (string.IsNullOrWhiteSpace(next) && TryExtractLastEmbeddedUParameter(url, out var one))
                next = one;
            if (string.IsNullOrWhiteSpace(next) || string.Equals(next.Trim(), url, StringComparison.OrdinalIgnoreCase))
                return null;
            url = next.Trim();
        }

        if (IsGoogleTranslateWrapperPage(url) || IsGoogleSearchOrRedirectShell(url))
            return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) ||
            (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            return null;

        return BookService.EnsureHttpsIfKnownReaderSite(url);
    }

    private static bool IsLeaveTargetRelaxed(string? u)
    {
        if (string.IsNullOrWhiteSpace(u))
            return false;
        if (!Uri.TryCreate(u.Trim(), UriKind.Absolute, out var x))
            return false;
        if (x.Scheme != Uri.UriSchemeHttp && x.Scheme != Uri.UriSchemeHttps)
            return false;

        var h = (x.IdnHost ?? x.Host).ToLowerInvariant();
        if (h.Contains("translate.google", StringComparison.Ordinal))
            return false;
        if (h is "translate.googleusercontent.com")
            return false;
        return !IsGoogleSearchOrRedirectShell(u);
    }

    private static string? FallbackDecodeFromTranslateWrapper(string? wrapperUrl)
    {
        if (string.IsNullOrWhiteSpace(wrapperUrl))
            return null;

        var decoded = new List<string>();
        foreach (Match m in Regex.Matches(wrapperUrl.Trim(), @"[?&]u=([^&]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
        {
            string? d = TryDecodeTranslateUValueToHttpUrl(m.Groups[1].Value.Replace('+', ' '));
            if (!string.IsNullOrWhiteSpace(d))
                decoded.Add(d!);
        }

        if (decoded.Count == 0)
            return null;

        var strict = decoded.Where(TranslateEmbeddedFrameTracker.IsPlausibleReaderSiteUrl).ToList();
        var pool = strict.Count > 0 ? strict : decoded.Where(IsLeaveTargetRelaxed).ToList();
        if (pool.Count == 0)
            return null;

        var picked = pool
            .OrderByDescending(u => u.Length)
            .ThenByDescending(u => Uri.TryCreate(u, UriKind.Absolute, out var x) ? x.AbsolutePath.Length : 0)
            .First();

        return IsGoogleTranslateWrapperPage(picked) || IsGoogleSearchOrRedirectShell(picked) ? null : picked;
    }

    private static bool TryExtractLastEmbeddedUParameter(string? url, out string embeddedUrl)
    {
        embeddedUrl = "";
        if (string.IsNullOrWhiteSpace(url))
            return false;

        MatchCollection matches = Regex.Matches(url, @"[?&]u=([^&]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (matches.Count == 0)
            return false;

        string encVal = matches[^1].Groups[1].Value;
        if (string.IsNullOrEmpty(encVal))
            return false;

        string? decoded = TryDecodeTranslateUValueToHttpUrl(encVal.Replace('+', ' '));
        if (string.IsNullOrWhiteSpace(decoded))
            return false;

        embeddedUrl = decoded;
        return true;
    }

    private static string? TryDecodeTranslateUValueToHttpUrl(string value)
    {
        string s = value;
        for (var pass = 0; pass < 4; pass++)
        {
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return uri.ToString();

            try
            {
                string next = Uri.UnescapeDataString(s);
                if (next == s)
                    return null;
                s = next;
            }
            catch (UriFormatException)
            {
                return null;
            }
        }

        return null;
    }
}
