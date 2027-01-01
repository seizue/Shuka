using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Combinable filter state matching <c>https://www.69shuba.com/novels/{sort}_{cat}_{status}_{page}.htm</c>.
/// </summary>
public sealed class ShubaFilterState
{
    public string Sort { get; set; } = "monthvisit";
    public string Category { get; set; } = "0";
    public string Status { get; set; } = "0";

    public bool IsDefault =>
        string.Equals(Sort, "monthvisit", StringComparison.Ordinal) &&
        string.Equals(Category, "0", StringComparison.Ordinal) &&
        string.Equals(Status, "0", StringComparison.Ordinal);

    public int ActiveFilterCount
    {
        get
        {
            int count = 0;
            if (!string.Equals(Sort, "monthvisit", StringComparison.Ordinal)) count++;
            if (!string.Equals(Category, "0", StringComparison.Ordinal)) count++;
            if (!string.Equals(Status, "0", StringComparison.Ordinal)) count++;
            return count;
        }
    }

    public ShubaFilterState Clone() => new() { Sort = Sort, Category = Category, Status = Status };

    public void CopyFrom(ShubaFilterState other)
    {
        Sort = other.Sort;
        Category = other.Category;
        Status = other.Status;
    }

    public void Reset()
    {
        Sort = "monthvisit";
        Category = "0";
        Status = "0";
    }

    public string BuildUrl(int page = 1) =>
        ShubaBrowse.BuildFilterUrl(Sort, Category, Status, page);
}

/// <summary>
/// Browse/discover support for 69shuba.com (69书吧).
///
/// Recent:  https://www.69shuba.com/novels/lastupdate_0_0_{page}.htm
/// Popular: https://www.69shuba.com/novels/monthvisit_0_0_{page}.htm
/// Search:  https://www.69shuba.com/search.htm?searchkey={query}&amp;page={page}
///
/// Book URLs use the .htm extension: /book/{id}.htm
/// Cloudflare Managed Challenge — requires WebView bypass.
/// </summary>
public class ShubaBrowse : IBrowsableAdapter
{
    public string SiteName         => "69shuba.com";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => true;

    /// <summary>Ranking pages always contain exactly this many entries.</summary>
    private const int PageSize = 50;

    public string HomeUrl => "https://www.69shuba.com/novels/monthvisit_0_0_1.htm";

    public static readonly IReadOnlyList<BrowseFilterOption> SortOptions =
    [
        new("monthvisit", "Monthly Views"),
        new("weekvisit",  "Weekly Views"),
        new("allvisit",   "All-Time Views"),
        new("monthvote",  "Monthly Recs"),
        new("weekvote",   "Weekly Recs"),
        new("allvote",    "All-Time Recs"),
        new("goodnum",    "Top Favorites"),
        new("lastupdate", "Recently Updated"),
        new("postdate",   "New Releases"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> StatusOptions =
    [
        new("0", "All"),
        new("1", "Completed"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> CategoryOptions =
    [
        new("0",  "All"),
        new("1",  "Fantasy"),
        new("2",  "Cultivation & Wuxia"),
        new("3",  "Romance"),
        new("4",  "History & Military"),
        new("5",  "Gaming & Sports"),
        new("6",  "Sci-Fi"),
        new("7",  "Mystery & Horror"),
        new("8",  "Fanfiction"),
        new("9",  "Urban"),
        new("10", "Workplace"),
        new("11", "Time Travel"),
        new("12", "Campus"),
    ];

    public static string BuildFilterUrl(
        string sort = "monthvisit",
        string category = "0",
        string status = "0",
        int page = 1)
    {
        if (page < 1) page = 1;
        string safeSort = string.IsNullOrWhiteSpace(sort) ? "monthvisit" : sort.Trim();
        string safeCat = string.IsNullOrWhiteSpace(category) ? "0" : category.Trim();
        string safeStatus = string.IsNullOrWhiteSpace(status) ? "0" : status.Trim();
        return $"https://www.69shuba.com/novels/{safeSort}_{safeCat}_{safeStatus}_{page}.htm";
    }

    public string GetRecentUrl(int page = 1) =>
        $"https://www.69shuba.com/novels/monthvisit_0_0_{page}.htm";

    public string GetPopularUrl(int page = 1) =>
        $"https://www.69shuba.com/novels/monthvisit_0_0_{page}.htm";

    public string GetSearchUrl(string query, int page = 1) =>
        $"https://www.69shuba.com/search.htm?searchkey={Uri.EscapeDataString(query)}&page={page}";

    // Category codes are the site's /novels/monthvisit_{cat}_0_{page}.htm ids:
    // 1 玄幻魔法 2 修真武侠 3 言情小说 4 历史军事 5 游戏竞技 6 科幻空间
    // 7 悬疑惊悚 8 同人小说 9 都市小说 10 官场职场 11 穿越时空 12 青春校园
    public IReadOnlyList<SourceFilter>? Filters => new SourceFilter[]
    {
        new("Monthly Rankings",     page => $"https://www.69shuba.com/novels/monthvisit_0_0_{page}.htm"),
        new("Fantasy",              page => $"https://www.69shuba.com/novels/monthvisit_1_0_{page}.htm"),
        new("Cultivation & Wuxia",  page => $"https://www.69shuba.com/novels/monthvisit_2_0_{page}.htm"),
        new("Romance",              page => $"https://www.69shuba.com/novels/monthvisit_3_0_{page}.htm"),
        new("History & Military",   page => $"https://www.69shuba.com/novels/monthvisit_4_0_{page}.htm"),
        new("Gaming & Sports",      page => $"https://www.69shuba.com/novels/monthvisit_5_0_{page}.htm"),
        new("Sci-Fi",               page => $"https://www.69shuba.com/novels/monthvisit_6_0_{page}.htm"),
        new("Mystery & Horror",     page => $"https://www.69shuba.com/novels/monthvisit_7_0_{page}.htm"),
        new("Fanfiction",           page => $"https://www.69shuba.com/novels/monthvisit_8_0_{page}.htm"),
        new("Urban",                page => $"https://www.69shuba.com/novels/monthvisit_9_0_{page}.htm"),
    };

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Book links: /book/{id}.htm or /txt/{id}.htm or /book/{id}/
        // The popular/ranking pages wrap each entry in an <li> or <div> block with nested <div>s.
        string cleanHtml = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var bookLinkRe = new Regex(
            @"href=[""'](?:https?://(?:www\.)?69shuba\.[a-z]+)?/(?:book|txt)/?(\d+)(?:\.html?|/)?[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        void CollectFromBlocks(IEnumerable<string> blocks)
        {
            foreach (string content in blocks)
            {
                var matches = bookLinkRe.Matches(content);
                if (matches.Count == 0) continue;

                // Skip outer wrapper blocks (e.g. nav lists or container divs) that hold multiple books
                string? singleId = null;
                bool multipleBooks = false;
                foreach (Match bm in matches)
                {
                    string id = bm.Groups[1].Value;
                    if (singleId == null)
                        singleId = id;
                    else if (!string.Equals(singleId, id, StringComparison.OrdinalIgnoreCase))
                    {
                        multipleBooks = true;
                        break;
                    }
                }
                if (multipleBooks || singleId == null) continue;

                string bookId = singleId;
                if (!seen.Add(bookId)) continue;

                string url = $"https://www.69shuba.com/book/{bookId}.htm";

                // Title: prefer <h3> or <h4> or <a> title attribute, fall back to link text
                string title = "";
                var titleM = Regex.Match(content,
                    @"<h[34][^>]*>([\s\S]*?)</h[34]>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (titleM.Success)
                {
                    string rawTitle = Regex.Replace(titleM.Groups[1].Value, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
                    title = System.Net.WebUtility.HtmlDecode(rawTitle);
                }
                if (string.IsNullOrWhiteSpace(title))
                {
                    var aM = Regex.Match(content,
                        @"href=[""'][^""']*/(?:book|txt)/?" + Regex.Escape(bookId) + @"(?:\.html?|/)?[""'][^>]*>\s*([^<]{2,80})\s*</a>",
                        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                    if (aM.Success) title = System.Net.WebUtility.HtmlDecode(aM.Groups[1].Value.Trim());
                }
                if (string.IsNullOrWhiteSpace(title)) continue;

                // Cover image
                string? cover = null;
                var imgM = Regex.Match(content,
                    @"<img[^>]+src=[""'](https?://[^""']+)[""']",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (imgM.Success) cover = imgM.Groups[1].Value;
                if (cover == null && int.TryParse(bookId, out int bid))
                    cover = $"https://cdn.cdnshu.com/files/article/image/{bid / 1000}/{bookId}/{bookId}s.jpg";

                // Author
                string? author = null;
                var authM = Regex.Match(content, @"作者[：:]\s*([^\s<,，]{1,30})", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                if (!authM.Success)
                    authM = Regex.Match(content, @"<p[^>]*>\s*([^\s<]{2,20})\s*(?:连载|全本)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                if (authM.Success) author = authM.Groups[1].Value.Trim();

                // Description
                string? desc = null;
                var descM = Regex.Match(content,
                    @"<p[^>]*class=""[^""]*(?:desc|intro|summary)[^""]*""[^>]*>([^<]{10,})</p>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (descM.Success) desc = System.Net.WebUtility.HtmlDecode(descM.Groups[1].Value.Trim());

                var chMeta = ExtractChapterMeta(content);
                novels.Add(new NovelEntry(title, author, url, cover, desc, null, chMeta.count, chMeta.text));
            }
        }

        CollectFromBlocks(AdapterHelpers.ExtractAllBalancedTags(cleanHtml, @"<li\b[^>]*>", "li", advancePastMatch: false));
        if (novels.Count == 0)
            CollectFromBlocks(AdapterHelpers.ExtractAllBalancedTags(cleanHtml, @"<div\b[^>]*>", "div", advancePastMatch: false));

        // Fallback: direct /book/{id}.htm or /txt/{id}.htm link scan
        if (novels.Count == 0)
        {
            var linkPattern = new Regex(
                @"href=[""'](?:https?://(?:www\.)?69shuba\.[a-z]+)?/(?:book|txt)/?(\d+)(?:\.html?|/)?[""'][^>]*>\s*([^<]{2,80})\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            foreach (Match m in linkPattern.Matches(html))
            {
                string bookId = m.Groups[1].Value;
                if (!seen.Add(bookId)) continue;
                string title = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim());
                if (title.Length < 2) continue;
                string? cover = int.TryParse(bookId, out int bid)
                    ? $"https://cdn.cdnshu.com/files/article/image/{bid / 1000}/{bookId}/{bookId}s.jpg"
                    : null;
                novels.Add(new NovelEntry(title, null,
                    $"https://www.69shuba.com/book/{bookId}.htm", cover, null, null));
            }
        }

        // Pagination: ranking pages ship no "next" link and no pager markup at all,
        // so the only reliable signal is a full results page. Every page holds
        // PageSize entries, so a full page implies another one exists.
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"_(\d+)\.htm$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        bool hasNext = html.Contains("下一页") || novels.Count >= PageSize;

        return new ListingPage(novels, hasNext, currentPage);
    }

    private static (int? count, string? text) ExtractChapterMeta(string window)
    {
        var cn = Regex.Match(window, @"(?:共|总)?\s*([0-9]{1,5})\s*章", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (cn.Success && int.TryParse(cn.Groups[1].Value, out int cnCount) && cnCount > 0)
            return (cnCount, $"{cnCount} ch");
        var en = Regex.Match(window, @"\b([0-9]{1,5})\s*chapters?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (en.Success && int.TryParse(en.Groups[1].Value, out int enCount) && enCount > 0)
            return (enCount, $"{enCount} ch");
        return (null, null);
    }
}
