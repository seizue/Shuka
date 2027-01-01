using System.Text.Json;
using System.Text.RegularExpressions;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Services;

/// <summary>
/// Shared URL matching, site detection, and WebView JS string helpers used by browser views.
/// </summary>
public static class WebBrowserSiteHelper
{
    private static readonly Dictionary<string, Func<string, bool>> _novelPageCheckers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["quanben.io"] = url => Regex.IsMatch(
                url, @"quanben\.io/n/[a-zA-Z0-9_\-]+/?",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["czbooks.net"] = url => Regex.IsMatch(
                url, @"czbooks\.net/n/[a-zA-Z0-9_\-]+/?",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["69shuba.com"] = url => Regex.IsMatch(
                url, @"69shuba\.com/book/\d+(\.htm)?/?",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["52shuku.net"] = url => Regex.IsMatch(
                url, @"52shuku\.net/[^/]+/(?:[0-9a-zA-Z_]+/)?[a-zA-Z0-9]+\.html",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["dmxs.org"] = url => Regex.IsMatch(
                url, @"dmxs\.org/book/\d+\.html",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["ixdzs8.com"] = url => Regex.IsMatch(
                url, @"ixdzs8\.com/read/\d+/?",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["xszj.org"] = url => Regex.IsMatch(
                url, @"xszj\.org/b/\d+/?",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["jjwxc.net"] = url => Regex.IsMatch(
                url, @"jjwxc\.net/onebook\.php\?novelid=\d+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["po18.tw"] = url => Regex.IsMatch(
                url, @"po18\.tw/books/\d+/?",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["shukuge.com"] = url => Regex.IsMatch(
                url, @"shukuge\.com/book/\d+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["piaotia.com"] = url => Regex.IsMatch(
                url, @"piaotia\.com/bookinfo/\d+/\d+\.html",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["yamibo.com"] = url => Regex.IsMatch(
                url, @"yamibo\.com/novel/\d+/?(?:[?#]|$)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["noveldex.io"] = url => Regex.IsMatch(
                url, @"noveldex\.io/series/(?:[^/]+/)*[a-zA-Z0-9_\-]+/?(?:[?#]|$)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) &&
                !url.Contains("/chapter/", StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(url, @"noveldex\.io/series/?(?:[?#]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["shubaow.net"] = url => Regex.IsMatch(
                url, @"shubaow\.net/(?:book/\d+\.html|[^/]+/\d+/)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["fanqienovel.com"] = url => Regex.IsMatch(
                url, @"fanqienovel\.com/page/\d+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["qidian.com"] = url => Regex.IsMatch(
                url, @"qidian\.com/book/\d+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["arcis.fun"] = url => Regex.IsMatch(
                url, @"arcis\.fun/(?:novel|read)(?:\.html)?\?[^#]*\bid=[^&#]+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout),

            ["wtr-lab.com"] = url => Regex.IsMatch(
                url, @"wtr-lab\.com/(?:[a-z]{2}(?:-[a-z]{2})?/)?novel/\d+(?:/[^/?#]+)?/?(?:[?#]|$)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) &&
                !WtrLabAdapter.IsWtrLabChapterUrl(url),

            ["mtlverse.com"] = url => Regex.IsMatch(
                url, @"mtlverse\.com/story/[^/?#]+/?(?:[?#]|$)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) &&
                !MtlverseAdapter.IsMtlverseChapterUrl(url),

            ["mtl-novel.com"] = url => Regex.IsMatch(
                url, @"mtl-novel\.com/novel/[^/?#]+/?(?:[?#]|$)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) &&
                !MtlNovelAdapter.IsMtlNovelChapterUrl(url),
        };

    private static readonly HashSet<string> _cfSites = new(StringComparer.OrdinalIgnoreCase)
    {
        "69shuba.com", "czbooks.net"
    };

    private static readonly Dictionary<string, string> _exampleUrls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["quanben.io"] = "e.g. https://www.quanben.io/n/aoshidanshen/list.html",
        ["czbooks.net"] = "e.g. https://czbooks.net/n/cp11cgi",
        ["69shuba.com"] = "e.g. https://www.69shuba.com/book/48273.htm",
        ["dmxs.org"] = "e.g. https://www.dmxs.org/book/23204.html",
        ["52shuku.net"] = "e.g. https://www.52shuku.net/xiandaidushi/08_b/bkdKE.html",
        ["situu.cc"] = "e.g. https://www.situu.cc/5_5792/",
        ["yamibo.com"] = "e.g. https://www.yamibo.com/novel/267137",
        ["shubaow.net"] = "e.g. https://www.shubaow.net/book/12345.html",
        ["sto9.com"] = "e.g. https://sto9.com/book/17758.html",
        ["arcis.fun"] = "e.g. https://arcis.fun/novel.html?id=3abcc237-5a28-45e9-9f87-87a3d3398e7a",
        ["wtr-lab.com"] = "e.g. https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home?tab=about",
        ["mtlverse.com"] = "e.g. https://mtlverse.com/story/taoru-star-cup/",
        ["mtl-novel.com"] = "e.g. https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/",
    };

    public static string? DetectSite(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var adapter = BookService.Adapters.FirstOrDefault(a => a.Matches(url));
        return adapter?.SiteName;
    }

    public static bool IsNovelPage(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        var site = DetectSite(url);
        if (site == null) return false;
        return _novelPageCheckers.TryGetValue(site, out var check) ? check(url) : true;
    }

    public static bool IsCloudflareTranslateBlockedSite(string? site)
        => !string.IsNullOrEmpty(site) && _cfSites.Contains(site);

    public static string GetExampleUrlHint(string site)
        => _exampleUrls.TryGetValue(site, out var ex)
            ? $"Navigate to a novel's index page.\n{ex}"
            : "Navigate to a specific novel's index page first.";

    public static bool IsBlankUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return true;

        if (url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase))
            return true;

        if (url.StartsWith("about:srcdoc", StringComparison.OrdinalIgnoreCase))
            return true;

        var u = url.Trim();
        if (u.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) && u.Length < 128)
            return true;

        if (url.Equals("data:", StringComparison.OrdinalIgnoreCase))
            return true;

        if (url.Contains("translate.googleusercontent.com/translate_p", StringComparison.OrdinalIgnoreCase))
            return true;

        if (url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public static bool IsCloudflareChallengeTitle(string? title)
    {
        if (string.IsNullOrEmpty(title)) return false;
        return title.Contains("Just a moment", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Checking your browser", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Attention Required", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Security Check", StringComparison.OrdinalIgnoreCase)
            || title.Contains("请稍候", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>MAUI/Android wraps JS results as a JSON string literal — unwrap one level.</summary>
    public static string? UnwrapJsResultJsonString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        raw = raw.Trim();
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(raw); }
            catch (JsonException) { /* ignore */ }
        }

        return raw;
    }

    public static string GetReadableTabTitle(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "New Tab";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;
        return string.IsNullOrWhiteSpace(uri.Host) ? url : uri.Host;
    }

    public static string JavaScriptStringEscape(string input)
    {
        return input
            .Replace("\\", "\\\\")
            .Replace("'", "\\'")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t");
    }
}
