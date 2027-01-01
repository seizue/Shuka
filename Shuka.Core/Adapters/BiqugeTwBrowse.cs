using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for biquge.tw (笔趣阁).
///
/// Category listings (the browse filters), page 1 vs page &gt; 1:
///   全部      https://www.biquge.tw/sort/            → /sort/{page}.html
///   玄幻魔法  https://www.biquge.tw/sort/xuanhuan/   → /sort/xuanhuan/{page}.html
///   武侠修真  https://www.biquge.tw/sort/wuxia/
///   都市言情  https://www.biquge.tw/sort/dushi/
///   历史军事  https://www.biquge.tw/sort/lishi/
///   科幻灵异  https://www.biquge.tw/sort/kehuan/
///   游戏竞技  https://www.biquge.tw/sort/youxi/
///   女生耽美  https://www.biquge.tw/sort/nvsheng/
///   其他类型  https://www.biquge.tw/sort/qita/
///
/// Category/search listing items: <c>&lt;div class="item"&gt;</c> with a <c>dl</c> holding
/// title/author/intro. The site-wide search (<c>/search/?searchkey=…</c>) uses a newer
/// <c>&lt;div class="result-card"&gt;</c> template and returns Traditional Chinese.
///
/// biquge.tw is fronted by Cloudflare → <see cref="RequiresCfBypass"/>.
/// </summary>
public class BiqugeTwBrowse : IBrowsableAdapter
{
    private const string Host = "https://www.biquge.tw";

    public string SiteName         => "biquge.tw";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => true;

    public string HomeUrl => $"{Host}/sort/";

    public static readonly IReadOnlyList<BrowseFilterOption> CategoryOptions =
    [
        new("",         "All"),
        new("xuanhuan", "Fantasy"),
        new("wuxia",    "Wuxia & Xianxia"),
        new("dushi",    "Urban Life"),
        new("lishi",    "History & Military"),
        new("kehuan",   "Sci-Fi & Supernatural"),
        new("youxi",    "Game & Esports"),
        new("nvsheng",  "Female & Danmei"),
        new("qita",     "Other"),
    ];

    public static string BuildUrlForKey(string key, int page = 1) =>
        string.IsNullOrWhiteSpace(key) ? AllUrl(page) : CategoryUrl(key.Trim(), page);

    public IReadOnlyList<SourceFilter>? Filters =>
    [
        new("All",                    page => AllUrl(page)),
        new("Fantasy",                page => CategoryUrl("xuanhuan", page)),
        new("Wuxia & Xianxia",        page => CategoryUrl("wuxia", page)),
        new("Urban Life",             page => CategoryUrl("dushi", page)),
        new("History & Military",     page => CategoryUrl("lishi", page)),
        new("Sci-Fi & Supernatural",  page => CategoryUrl("kehuan", page)),
        new("Game & Esports",         page => CategoryUrl("youxi", page)),
        new("Female & Danmei",        page => CategoryUrl("nvsheng", page)),
        new("Other",                  page => CategoryUrl("qita", page)),
    ];

    private static string AllUrl(int page) =>
        page <= 1 ? $"{Host}/sort/" : $"{Host}/sort/{page}.html";

    private static string CategoryUrl(string slug, int page) =>
        page <= 1 ? $"{Host}/sort/{slug}/" : $"{Host}/sort/{slug}/{page}.html";

    public string GetRecentUrl(int page = 1)  => AllUrl(page);

    public string GetPopularUrl(int page = 1) => CategoryUrl("xuanhuan", page);

    public string GetSearchUrl(string query, int page = 1)
    {
        string q = Uri.EscapeDataString(query);
        return page <= 1
            ? $"{Host}/search/?searchkey={q}"
            : $"{Host}/search/?searchkey={q}&page={page}";
    }

    public ListingPage ParseListing(string html, string pageUrl)
    {
        if (html.Contains("result-card", StringComparison.OrdinalIgnoreCase))
            return ParseSearchResults(html, pageUrl);

        return ParseCategoryListing(html, pageUrl);
    }

    // ── Category / "全部" listings ─────────────────────────────────────────────

    private static ListingPage ParseCategoryListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Each entry: <div class="item"> … <dl> … </dl>
        var itemRe = new Regex(@"<div class=""item"">([\s\S]*?)</dl>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        foreach (Match m in itemRe.Matches(html))
        {
            string block = m.Value;

            var linkM = Regex.Match(block,
                @"href=[""'](?:https?://(?:www\.|m\.)?biquge\.tw)?/book/(\d+)\.html[""'][^>]*title=[""']([^""']*)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!linkM.Success) continue;

            string id = linkM.Groups[1].Value;
            if (!seen.Add(id)) continue;

            string title = System.Net.WebUtility.HtmlDecode(linkM.Groups[2].Value.Trim());
            if (string.IsNullOrWhiteSpace(title))
            {
                var alt = Regex.Match(block,
                    @"/book/" + Regex.Escape(id) + @"\.html[""'][^>]*>\s*([^<]{1,100}?)\s*</a>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (alt.Success) title = System.Net.WebUtility.HtmlDecode(alt.Groups[1].Value.Trim());
            }
            if (string.IsNullOrWhiteSpace(title)) continue;

            // Author / description from the <dl>
            string? author = null;
            var authM = Regex.Match(block, @"<dd class=""author"">\s*([^<]*?)\s*</dd>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (authM.Success)
            {
                author = System.Net.WebUtility.HtmlDecode(authM.Groups[1].Value.Trim());
                if (author.Length == 0) author = null;
            }

            string? desc = null;
            var descM = Regex.Match(block, @"<dd class=""intro"">([\s\S]*?)</dd>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (descM.Success)
            {
                string raw = Regex.Replace(descM.Groups[1].Value, @"<[^>]+>", " ",
                    RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                desc = System.Net.WebUtility.HtmlDecode(raw).Trim();
                if (desc.Length == 0 || desc == "...") desc = null;
            }

            // Tags: the "玄幻 / 全本" caption under the cover.
            string? tags = null;
            var tagM = Regex.Match(block, @"<div class=""cover"">[\s\S]*?</a>\s*<span>([^<]+)</span>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (tagM.Success) tags = System.Net.WebUtility.HtmlDecode(tagM.Groups[1].Value.Trim());

            string? cover = null;
            var imgM = Regex.Match(block, @"<img[^>]+(?:data-src|src)=[""']([^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (imgM.Success) cover = NormalizeCover(imgM.Groups[1].Value.Trim());

            novels.Add(new NovelEntry(title, author, $"{Host}/book/{id}.html", cover, desc, tags));
        }

        bool hasNext   = HasCategoryNext(html, pageUrl);
        int currentPage = ParseCategoryPage(pageUrl);

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    /// <summary>
    /// On the last page the pager's "下一页" link points back to the current page, so a next
    /// page exists only when that link resolves somewhere else.
    /// </summary>
    private static bool HasCategoryNext(string html, string pageUrl)
    {
        var nextM = Regex.Match(html,
            @"<li class=""next"">\s*<a[^>]*href=[""']([^""']+)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!nextM.Success) return false;

        string next = AdapterHelpers.ResolveUrl(pageUrl, nextM.Groups[1].Value).TrimEnd('/');
        return !string.Equals(next, pageUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }

    private static int ParseCategoryPage(string pageUrl)
    {
        var m = Regex.Match(pageUrl, @"/sort/(?:[a-z0-9\-]+/)?(\d+)\.html",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int p) && p > 0) return p;
        return 1;
    }

    // ── Site-wide search results ───────────────────────────────────────────────

    private static ListingPage ParseSearchResults(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var parts = Regex.Split(html, @"<div class=""result-card""",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        for (int i = 1; i < parts.Length; i++)
        {
            string block = parts[i];

            var linkM = Regex.Match(block,
                @"<a[^>]+href=[""'](?:https?://(?:www\.|m\.)?biquge\.tw)?/book/(\d+)\.html[""'][^>]*class=[""']book-title[""'][^>]*>([^<]+)</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!linkM.Success)
                linkM = Regex.Match(block,
                    @"<a[^>]+class=[""']book-title[""'][^>]*href=[""'](?:https?://(?:www\.|m\.)?biquge\.tw)?/book/(\d+)\.html[""'][^>]*>([^<]+)</a>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!linkM.Success) continue;

            string id = linkM.Groups[1].Value;
            if (!seen.Add(id)) continue;

            string title = System.Net.WebUtility.HtmlDecode(linkM.Groups[2].Value.Trim());
            if (string.IsNullOrWhiteSpace(title)) continue;

            string? author = null;
            var authM = Regex.Match(block, @"<span class=""author"">([^<]+)</span>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (authM.Success) author = System.Net.WebUtility.HtmlDecode(authM.Groups[1].Value.Trim());

            string? tags = null;
            var tagM = Regex.Match(block, @"<span class=""badge[^""]*"">([^<]+)</span>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (tagM.Success) tags = System.Net.WebUtility.HtmlDecode(tagM.Groups[1].Value.Trim());

            string? desc = null;
            var descM = Regex.Match(block, @"<div class=""book-intro"">([\s\S]*?)</div>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (descM.Success)
            {
                string raw = Regex.Replace(descM.Groups[1].Value, @"<[^>]+>", " ",
                    RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                desc = System.Net.WebUtility.HtmlDecode(raw).Trim();
                if (desc.Length == 0) desc = null;
            }

            string? cover = null;
            var imgM = Regex.Match(block, @"<img[^>]+src=[""']([^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (imgM.Success) cover = NormalizeCover(imgM.Groups[1].Value.Trim());

            novels.Add(new NovelEntry(title, author, $"{Host}/book/{id}.html", cover, desc, tags));
        }

        // Pagination: <span class="page-current">1 / 25</span>
        int currentPage = 1, totalPages = 1;
        var pc = Regex.Match(html, @"class=""page-current"">\s*(\d+)\s*/\s*(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (pc.Success)
        {
            int.TryParse(pc.Groups[1].Value, out currentPage);
            int.TryParse(pc.Groups[2].Value, out totalPages);
        }
        if (currentPage <= 0) currentPage = 1;

        // Fall back to the ?page= query parameter when the pager text is absent.
        var qs = Regex.Match(pageUrl, @"[?&]page=(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (qs.Success && int.TryParse(qs.Groups[1].Value, out int qp) && qp > 0 && currentPage == 1)
            currentPage = qp;

        bool hasNext = currentPage < totalPages;

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    private static string? NormalizeCover(string src)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        if (src.Contains("nocover", StringComparison.OrdinalIgnoreCase)) return null;
        if (src.StartsWith("//")) return "https:" + src;
        if (src.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return src;
        return $"{Host}/{src.TrimStart('/')}";
    }
}
