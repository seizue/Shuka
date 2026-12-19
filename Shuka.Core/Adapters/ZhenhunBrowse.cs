using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for zhenhunxiaoshuo.com (镇魂小说网).
///
/// The site's old listing pages (…/newbook/, …/paihangbang/, …/search/) now 404.
/// The only server-rendered listings left are the category pages, and they are
/// the browse filters this adapter exposes:
///
///   纯爱小说  https://www.zhenhunxiaoshuo.com/chunai/    page &gt; 1: /chunai{n}/
///   言情小说  https://www.zhenhunxiaoshuo.com/yanqing/   page &gt; 1: /yanqing{n}/
///   百合小说  https://www.zhenhunxiaoshuo.com/baihexiaoshuo/  (single page)
///
/// Book URLs: https://www.zhenhunxiaoshuo.com/{slug}/
/// No Cloudflare protection.
/// </summary>
public class ZhenhunBrowse : IBrowsableAdapter
{
    private const string Host = "https://www.zhenhunxiaoshuo.com";

    public string SiteName        => "zhenhunxiaoshuo.com";
    public string Description     => "Chinese novels";
    public string IconGlyph       => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    // The site root still serves a landing page (with the latest updates list).
    public string HomeUrl => $"{Host}/";

    /// <summary>
    /// Category listings are the only browse endpoints the site still serves,
    /// so they replace the standard Recent/Popular pills.
    /// </summary>
    public IReadOnlyList<SourceFilter>? Filters =>
    [
        new("Romance", page => CategoryUrl("yanqing", page)),   
        new("BL",      page => CategoryUrl("chunai", page)),
        new("GL",      page => CategoryUrl("baihexiaoshuo", page)),
    ];

    private static string CategoryUrl(string slug, int page) =>
        page <= 1 ? $"{Host}/{slug}/" : $"{Host}/{slug}{page}/";

    // Kept for the IBrowsableAdapter contract / browser entry point.
    public string GetRecentUrl(int page = 1) => CategoryUrl("chunai", page);

    public string GetPopularUrl(int page = 1) => CategoryUrl("yanqing", page);

    // The site no longer offers a server-side search (its search UI is a
    // client-side Google CSE / Bing widget), so point at the search page which
    // simply yields no parseable results rather than 404-ing.
    public string GetSearchUrl(string query, int page = 1) => $"{Host}/chaxun.html";

    /// <summary>Category slugs (optionally paged, e.g. chunai2) are listings, never books.</summary>
    private static readonly HashSet<string> NonBookSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        "newbook", "paihangbang", "search", "tag", "author", "authors", "zuozhe",
        "category", "categories", "list", "complete", "update", "img", "css", "js",
        "about", "contact", "sitemap", "notice", "chunai", "yanqing", "baihe",
        "baihexiaoshuo", "danmei", "gl", "bl", "home", "index", "page", "chaxun"
    };

    private static readonly Regex PagedCategoryRe = new(
        @"^(?:chunai|yanqing|baihexiaoshuo)\d+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        AdapterHelpers.RegexTimeout);

    private static bool IsListingSlug(string slug) =>
        NonBookSlugs.Contains(slug) || PagedCategoryRe.IsMatch(slug);

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Book URLs are slug-only paths: href="/slug/" or href="/slug" or full https://...
        var linkRe = new Regex(
            @"<a\b([^>]*\bhref=[""'](?:https?:)?(?://(?:www\.)?zhenhunxiaoshuo\.com)?/([a-z0-9][a-z0-9\-]*[a-z0-9])/?[""'][^>]*)>([\s\S]*?)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        var skipTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "纯爱小说", "言情小说", "百合小说", "耽美小说", "作者", "首页", "排行榜",
            "最新小说", "完结小说", "分类", "标签", "搜索", "全本", "目录", "查询",
            "纯爱", "言情", "百合", "耽美"
        };

        foreach (Match m in linkRe.Matches(html))
        {
            string attrs = m.Groups[1].Value;
            string slug = m.Groups[2].Value;
            string innerHtml = m.Groups[3].Value;
            if (IsListingSlug(slug)) continue;
            if (!seen.Add(slug)) continue;

            string url = $"{Host}/{slug}/";

            // Grab a context window around the link for metadata extraction
            int winStart = Math.Max(0, m.Index - 600);
            int winLen   = Math.Min(html.Length - winStart, 1200);
            string window = html.Substring(winStart, winLen);

            // Title: look for title= attribute on the <a>, inner text of this <a>, or adjacent <h2>/<h3>
            string title = "";
            var titleAttr = Regex.Match(attrs, @"title=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (titleAttr.Success)
                title = System.Net.WebUtility.HtmlDecode(titleAttr.Groups[1].Value.Trim());

            if (string.IsNullOrWhiteSpace(title))
            {
                string anchorText = Regex.Replace(innerHtml, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
                anchorText = System.Net.WebUtility.HtmlDecode(anchorText);
                if (anchorText.Length >= 2 && anchorText.Length <= 80)
                    title = anchorText;
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                var hTag = Regex.Match(window, @"<h[23][^>]*>([^<]{2,80})</h[23]>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (hTag.Success)
                    title = System.Net.WebUtility.HtmlDecode(hTag.Groups[1].Value.Trim());
            }

            // If we still have no title, fall back to slug as display name
            if (string.IsNullOrWhiteSpace(title))
                title = slug;

            title = Regex.Replace(title, @"\s*(最新章节|全文阅读|免费阅读|在线阅读).*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
            if (title.Length < 2) continue;
            if (skipTitles.Contains(title)) continue;
            if (Regex.IsMatch(title, @"^(?:首页|下一页|上一页|末页|页次|第\d+页)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout)) continue;

            // Author
            string? author = null;
            var authM = Regex.Match(window,
                @"作者[：:]\s*<a[^>]*>([^<]+)</a>|作者[：:]\s*([^\s<\n,，【】]{1,30})",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (authM.Success)
                author = (authM.Groups[1].Success ? authM.Groups[1] : authM.Groups[2]).Value.Trim();

            // Cover
            string? cover = null;
            var imgM = Regex.Match(window, @"<img[^>]+src=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (imgM.Success)
            {
                cover = imgM.Groups[1].Value.Trim();
                cover = AdapterHelpers.ResolveUrl($"{Host}/", cover);
            }

            // Description
            string? desc = null;
            var descM = Regex.Match(window,
                @"<(?:p|div)[^>]*class=[""'][^""']*(?:desc|intro|summary|introduce)[^""']*[""'][^>]*>([^<]{15,})</(?:p|div)>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (descM.Success)
                desc = System.Net.WebUtility.HtmlDecode(descM.Groups[1].Value.Trim());

            // Chapter count from context window
            var chMeta = ExtractChapterMeta(window);

            novels.Add(new NovelEntry(title, author, url, cover, desc, null, chMeta.count, chMeta.text));
        }

        // Pagination: the pager links "下一页" back to the current page on the last
        // page, so a next page exists only when that link points somewhere else.
        bool hasNext = false;
        var nextM = Regex.Match(html, @"<a\b[^>]*\bhref=[""']([^""']+)[""'][^>]*>\s*下一页\s*</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (nextM.Success)
        {
            string nextUrl = AdapterHelpers.ResolveUrl(pageUrl, nextM.Groups[1].Value);
            hasNext = !string.Equals(nextUrl.TrimEnd('/'), pageUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }

        // Current page from paged category URLs (/chunai/ → 1, /chunai6/ → 6)
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"^https?://[^/]+/[a-z]+(\d+)/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    private static (int? count, string? text) ExtractChapterMeta(string window)
    {
        // Chinese: 共123章 / 总123章 / 123章
        var cn = Regex.Match(window, @"(?:共|总)?\s*([0-9]{1,5})\s*章", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (cn.Success && int.TryParse(cn.Groups[1].Value, out int cnCount) && cnCount > 0)
            return (cnCount, $"{cnCount} ch");

        // English: 123 chapters
        var en = Regex.Match(window, @"\b([0-9]{1,5})\s*chapters?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (en.Success && int.TryParse(en.Groups[1].Value, out int enCount) && enCount > 0)
            return (enCount, $"{enCount} ch");

        return (null, null);
    }
}
