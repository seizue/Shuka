using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for xbanxia.cc (半夏小說).
///
/// Category listings: https://www.xbanxia.cc/list/{cat}_{page}.html  (cat 1..12, 30 entries/page)
/// Search:            https://www.xbanxia.cc/modules/article/search_t.php?searchkey={query}
/// Book URLs:         https://www.xbanxia.cc/books/{id}.html
///
/// Listings and search results share the same markup:
///   &lt;li class="pop-book2"&gt;&lt;a href="…/books/{id}.html" title="{Title}"&gt;&lt;img src="…/{id}s.jpg"&gt;&lt;/a&gt;
///   &lt;a href="…"&gt;&lt;h2 class="pop-tit"&gt;{Title}&lt;/h2&gt;&lt;/a&gt;
///   &lt;span class="pop-intro" title="{Author}"&gt;{Author}&lt;/span&gt;&lt;/li&gt;
///
/// Cloudflare fronts the site, so all fetches go through the headless-browser bypass.
/// </summary>
public class XbanxiaBrowse : IBrowsableAdapter
{
    private const string Host      = "https://www.xbanxia.cc";
    private const string ImageHost = "https://image.xbanxia.cc";

    public string SiteName         => "xbanxia.cc";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => true;

    public string HomeUrl => $"{Host}/";

    private static readonly (int Cat, string Name)[] Categories =
    [
        (1,  "BL / Fanfic"),
        (2,  "Male Lead"),
        (3,  "Modern Romance"),
        (4,  "Historical Romance"),
        (5,  "Transmigration & Rebirth"),
        (6,  "Other Romance"),
        (7,  "Taiwanese Romance"),
        (8,  "Gaming & Sci-Fi"),
        (9,  "Horror & Mystery"),
        (10, "Xianxia Romance"),
        (11, "Fantasy Romance"),
        (12, "BG Fanfic"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> CategoryOptions =
        Categories.Select(c => new BrowseFilterOption(c.Cat.ToString(), c.Name)).ToArray();

    public static string BuildUrlForKey(string key, int page = 1)
    {
        if (page < 1) page = 1;
        int cat = int.TryParse(key, out int parsed) && parsed > 0 ? parsed : 1;
        return CategoryUrl(cat, page);
    }

    private static string CategoryUrl(int cat, int page) => $"{Host}/list/{cat}_{page}.html";

    // Category listings are the site's browse endpoints, exposed as filters.
    public IReadOnlyList<SourceFilter>? Filters =>
        Categories.Select(c => new SourceFilter(c.Name, page => CategoryUrl(c.Cat, page))).ToList();

    // Kept for the IBrowsableAdapter contract / browser entry point.
    public string GetRecentUrl(int page = 1)  => CategoryUrl(1, page);
    public string GetPopularUrl(int page = 1) => CategoryUrl(2, page);

    public string GetSearchUrl(string query, int page = 1) =>
        $"{Host}/modules/article/search_t.php?searchkey={Uri.EscapeDataString(query)}";

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var linkRe = new Regex(
            @"<a\b([^>]*?\bhref=[""'](?:https?://(?:www\.)?xbanxia\.cc)?/books/(\d+)\.html[""'][^>]*)>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        foreach (Match m in linkRe.Matches(html))
        {
            string attrs  = m.Groups[1].Value;
            string bookId = m.Groups[2].Value;
            if (!seen.Add(bookId)) continue;

            // A card is two anchors plus the author span; grab a window starting at the first
            // anchor so title (pop-tit) and author (pop-intro) fall inside it.
            int start  = Math.Max(0, m.Index);
            int length = Math.Min(html.Length - start, 900);
            string window = html.Substring(start, length);

            // Title: anchor title= attr, then <h2 class="pop-tit">, then the img alt.
            string title = FirstGroup(attrs, @"\btitle=[""']([^""']+)[""']");
            if (string.IsNullOrWhiteSpace(title))
                title = FirstGroup(window, @"<h2[^>]*class=[""'][^""']*pop-tit[^""']*[""'][^>]*>([^<]+)</h2>");
            if (string.IsNullOrWhiteSpace(title))
                title = FirstGroup(window, @"<img[^>]*\balt=[""']([^""']+)[""']");
            title = System.Net.WebUtility.HtmlDecode(title.Trim());
            if (string.IsNullOrWhiteSpace(title)) continue;

            // Author: <span class="pop-intro" title="…">Author</span>
            string? author = FirstGroup(window, @"<span[^>]*class=[""'][^""']*pop-intro[^""']*[""'][^>]*>([^<]+)</span>").Trim();
            if (author.Length == 0) author = null;

            // Cover: prefer data-original over lazy placeholders, upgrade http:// to https://, else CDN formula.
            string? srcCover  = FirstGroup(window, @"<img[^>]*\bsrc=[""']([^""']+)[""']");
            string? lazyCover = FirstGroup(window, @"<img[^>]*\bdata-original=[""']([^""']+)[""']");
            string? cover = PickCoverUrl(srcCover, lazyCover);
            if (!string.IsNullOrWhiteSpace(cover))
            {
                cover = AdapterHelpers.ResolveUrl($"{Host}/", cover);
                cover = cover.Replace("http://image.xbanxia.cc", ImageHost, StringComparison.OrdinalIgnoreCase);
            }
            else if (int.TryParse(bookId, out int bid))
                cover = $"{ImageHost}/files/article/image/{bid / 1000}/{bookId}/{bookId}s.jpg";

            novels.Add(new NovelEntry(title, author, $"{Host}/books/{bookId}.html", cover, null, null));
        }

        // Pagination: /list/{cat}_{page}.html. A next page exists when the pager links to page+1.
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"/list/\d+_(\d+)\.html",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        bool hasNext = novels.Count > 0 && Regex.IsMatch(html,
            $@"/list/\d+_{currentPage + 1}\.html",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        return new ListingPage(novels, hasNext, currentPage);
    }

    private static string? PickCoverUrl(string src, string lazy)
    {
        bool lazyIsReal = !string.IsNullOrWhiteSpace(lazy) &&
                          (lazy.Contains("image.xbanxia.cc", StringComparison.OrdinalIgnoreCase) ||
                           lazy.Contains("/files/article/image", StringComparison.OrdinalIgnoreCase));
        bool srcIsReal = !string.IsNullOrWhiteSpace(src) &&
                         !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
                         (src.Contains("image.xbanxia.cc", StringComparison.OrdinalIgnoreCase) ||
                          src.Contains("/files/article/image", StringComparison.OrdinalIgnoreCase));

        if (srcIsReal) return src;
        if (lazyIsReal) return lazy;
        if (!string.IsNullOrWhiteSpace(src) && !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return src;
        return string.IsNullOrWhiteSpace(lazy) ? null : lazy;
    }

    private static string FirstGroup(string input, string pattern)
    {
        var m = Regex.Match(input, pattern, RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return m.Success ? m.Groups[1].Value : "";
    }
}
