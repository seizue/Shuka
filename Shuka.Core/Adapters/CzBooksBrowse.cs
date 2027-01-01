using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for czbooks.net.
///
/// czbooks.net is behind Cloudflare and blocks all HTTP fetches (403).
/// It works fine in a real browser/WebView. The URLs below are used by
/// WebBrowsePage to open the site — ParseListing is a best-effort fallback
/// but will typically return empty (the WebView handles browsing directly).
///
/// Recent:  https://czbooks.net/new/1
/// Popular: https://czbooks.net/hot/1
/// Search:  https://czbooks.net/search?q={query}
/// </summary>
public class CzBooksBrowse : IBrowsableAdapter
{
    public string SiteName => "czbooks.net";
    public string Description => "Chinese novels";
    public string IconGlyph => "\uE894"; // language (globe)
    public bool RequiresCfBypass => false;

    public string HomeUrl => "https://czbooks.net/c/all";

    public string GetRecentUrl(int page = 1) =>
        page <= 1 ? "https://czbooks.net/c/all" : $"https://czbooks.net/c/all/{page}";
    public string GetPopularUrl(int page = 1) =>
        page <= 1 ? "https://czbooks.net/c/all" : $"https://czbooks.net/c/all/{page}";
    public string GetSearchUrl(string query, int page = 1) =>
        $"https://czbooks.net/s/{Uri.EscapeDataString(query)}/{page}";

    public static readonly IReadOnlyList<BrowseFilterOption> RankingOptions =
    [
        new("all",      "Popular"),
        new("normal",   "Featured"),
        new("favorite", "Bookmarked"),
        new("finish",   "Completed"),
        new("creator",  "Originals"),
        new("hot",      "Adult Ranking"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> GenreOptions =
    [
        new("xuanhuan",    "Fantasy"),
        new("yanqing",     "Romance"),
        new("xianxia",     "Xianxia"),
        new("lishi",       "Military & History"),
        new("wangyou",     "Sci-Fi"),
        new("lingyi",      "Supernatural"),
        new("fanatsy",     "Fantasy Adventure"),
        new("danmei",      "BL"),
        new("baihe",       "GL"),
        new("tongren",     "Female Fanfic"),
        new("erciyuan",    "Original & Fanfic"),
        new("japan",       "Japanese"),
        new("drama",       "TV Drama"),
        new("classicbook", "Classics"),
        new("suspense",    "Mystery"),
        new("girl",        "Female-Oriented"),
        new("short",       "Short Stories"),
        new("herotic",     "Adult"),
        new("blerotic",    "BL Adult"),
    ];

    public static string BuildUrlForKey(string key, int page = 1)
    {
        if (page < 1) page = 1;
        string k = string.IsNullOrWhiteSpace(key) ? "all" : key.Trim().Trim('/');
        return page <= 1 ? $"https://czbooks.net/c/{k}" : $"https://czbooks.net/c/{k}/{page}";
    }

    public IReadOnlyList<SourceFilter>? Filters => _filters;
    private static readonly SourceFilter[] _filters =
    [
        CategoryFilter("Popular",           "all"),
        CategoryFilter("Featured",          "normal"),
        CategoryFilter("Bookmarked",        "favorite"),
        CategoryFilter("Completed",         "finish"),
        CategoryFilter("Originals",         "creator"),
        CategoryFilter("Fantasy",           "xuanhuan"),
        CategoryFilter("Romance",           "yanqing"),
        CategoryFilter("Xianxia",           "xianxia"),
        CategoryFilter("Military & History","lishi"),
        CategoryFilter("Sci-Fi",            "wangyou"),
        CategoryFilter("Supernatural",      "lingyi"),
        CategoryFilter("Fantasy Adventure", "fanatsy"),
        CategoryFilter("BL",                "danmei"),
        CategoryFilter("GL",                "baihe"),
        CategoryFilter("Female Fanfic",     "tongren"),
        CategoryFilter("Original & Fanfic", "erciyuan"),
        CategoryFilter("Japanese",          "japan"),
        CategoryFilter("TV Drama",          "drama"),
        CategoryFilter("Classics",          "classicbook"),
        CategoryFilter("Mystery",           "suspense"),
        CategoryFilter("Female-Oriented",   "girl"),
        CategoryFilter("Short Stories",     "short"),
        CategoryFilter("Adult Ranking",     "hot"),
        CategoryFilter("Adult",             "herotic"),
        CategoryFilter("BL Adult",          "blerotic"),
    ];

    private static SourceFilter CategoryFilter(string name, string slug) =>
        new(name, page => BuildUrlForKey(slug, page));

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // czbooks book links: /n/{bookId}  (no chapter sub-path)
        var linkPattern = new Regex(
            @"href=[""'](?:https?:)?(?://czbooks\.net)?/n/([a-zA-Z0-9]+)(?:/[^""'#\s]*|\?[^""'#\s]*)?[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        foreach (Match m in linkPattern.Matches(html))
        {
            string bookId = m.Groups[1].Value;
            if (bookId.Length < 3) continue; // skip noise
            if (string.Equals(bookId, "info", StringComparison.OrdinalIgnoreCase)) continue;

            // Skip chapter links (e.g. /n/bookId/chapterId)
            string fullHref = m.Value;
            if (Regex.IsMatch(fullHref, @"/n/[a-zA-Z0-9]+/[a-zA-Z0-9]+", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
                continue;

            if (!seen.Add(bookId)) continue;

            // Grab context around this link for metadata extraction
            int start = Math.Max(0, m.Index - 400);
            int end   = Math.Min(html.Length, m.Index + 800);
            string ctx = html.Substring(start, end - start);

            // ── Title ─────────────────────────────────────────────────────────────
            string title = "";
            var titleM = Regex.Match(ctx,
                @"(?:novel-item-title|class=[""'][^""']*\btitle\b[^""']*[""'])[^>]*>\s*([^<]{2,120})",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (titleM.Success)
                title = System.Net.WebUtility.HtmlDecode(titleM.Groups[1].Value.Trim());

            if (string.IsNullOrWhiteSpace(title))
            {
                var hM = Regex.Match(ctx,
                    @"<h[1-6][^>]*>\s*([^<]{2,120})\s*</h[1-6]>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (hM.Success) title = System.Net.WebUtility.HtmlDecode(hM.Groups[1].Value.Trim());
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                var aM = Regex.Match(ctx,
                    @"href=[""'](?:https?:)?(?://czbooks\.net)?/n/" + Regex.Escape(bookId) + @"(?:/[^""'#\s]*|\?[^""'#\s]*)?[""'][^>]*>\s*([^<]{2,120}?)\s*</a>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase,
                    AdapterHelpers.RegexTimeout);
                if (aM.Success) title = System.Net.WebUtility.HtmlDecode(aM.Groups[1].Value.Trim());
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                var altM = Regex.Match(ctx, @"<img[^>]+alt=[""']([^""']{2,120})[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (altM.Success) title = System.Net.WebUtility.HtmlDecode(altM.Groups[1].Value.Trim());
            }

            if (string.IsNullOrWhiteSpace(title)) continue;

            // ── Author ────────────────────────────────────────────────────────────
            string? author = null;
            var authM = Regex.Match(ctx,
                @"(?:novel-item-author|author)[^>]*>(?:[\s\S]{0,60}?<a[^>]*>([^<]+)</a>|\s*([^<]{1,40}))",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (authM.Success)
            {
                string val = authM.Groups[1].Success ? authM.Groups[1].Value : authM.Groups[2].Value;
                author = System.Net.WebUtility.HtmlDecode(val.Trim());
            }
            if (string.IsNullOrWhiteSpace(author))
            {
                authM = Regex.Match(ctx, @"作者[：:\s]*([^\s<,，\n]{1,30})", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                if (authM.Success) author = authM.Groups[1].Value.Trim();
            }

            // ── Cover ─────────────────────────────────────────────────────────────
            string? cover = null;
            var imgM = Regex.Match(ctx,
                @"(?:src|data-src|srcset)=[""']?((?:https?:)?//[^""'\s>]+\.(?:jpg|jpeg|png|webp))", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (imgM.Success)
            {
                cover = imgM.Groups[1].Value;
                if (cover.StartsWith("//")) cover = "https:" + cover;
            }

            var chapterMeta = ExtractChapterMeta(ctx);
            novels.Add(new NovelEntry(
                title, author,
                $"https://czbooks.net/n/{bookId}",
                cover, null, null,
                chapterMeta.count, chapterMeta.text));
        }

        bool hasNext = html.Contains("下一頁") || html.Contains("下一页") ||
                       html.Contains("pagination") ||
                       Regex.IsMatch(html, @"/c/[a-zA-Z0-9]+/\d+", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
                       Regex.IsMatch(html, @"/(?:new|hot)/\d+", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"/c/[a-zA-Z0-9]+/(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!pageM.Success) pageM = Regex.Match(pageUrl, @"/(?:new|hot|s/[^/]+)/(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!pageM.Success) pageM = Regex.Match(pageUrl, @"/(\d+)$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    private static (int? count, string? text) ExtractChapterMeta(string sample)
    {
        if (string.IsNullOrWhiteSpace(sample))
            return (null, null);

        var cn = Regex.Match(sample, @"(?:共|总)?\s*([0-9]{1,5})\s*章", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (cn.Success && int.TryParse(cn.Groups[1].Value, out int cnCount))
            return (cnCount, $"{cnCount} chapters");

        var en = Regex.Match(sample, @"\b([0-9]{1,5})\s*chapters?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (en.Success && int.TryParse(en.Groups[1].Value, out int enCount))
            return (enCount, $"{enCount} chapters");

        return (null, null);
    }
}
