using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Combinable filter state matching <c>https://sto9.com/novels/{sort}_{cat}_{status}_{page}.html</c>.
/// </summary>
public sealed class Sto9FilterState
{
    public string Sort { get; set; } = "newhot";
    public string Category { get; set; } = "0";
    public string Status { get; set; } = "0";

    public bool IsDefault =>
        string.Equals(Sort, "newhot", StringComparison.Ordinal) &&
        string.Equals(Category, "0", StringComparison.Ordinal) &&
        string.Equals(Status, "0", StringComparison.Ordinal);

    public int ActiveFilterCount
    {
        get
        {
            int count = 0;
            if (!string.Equals(Sort, "newhot", StringComparison.Ordinal)) count++;
            if (!string.Equals(Category, "0", StringComparison.Ordinal)) count++;
            if (!string.Equals(Status, "0", StringComparison.Ordinal)) count++;
            return count;
        }
    }

    public Sto9FilterState Clone() => new() { Sort = Sort, Category = Category, Status = Status };

    public void CopyFrom(Sto9FilterState other)
    {
        Sort = other.Sort;
        Category = other.Category;
        Status = other.Status;
    }

    public void Reset()
    {
        Sort = "newhot";
        Category = "0";
        Status = "0";
    }

    public string BuildUrl(int page = 1) =>
        Sto9Browse.BuildFilterUrl(Sort, Category, Status, page);
}

/// <summary>
/// Browse/discover support for sto9.com (思兔閱讀).
///
/// Hot / New: https://sto9.com/novels/hot (page 1) -> https://sto9.com/novels/newhot_0_0_{page}.html
/// Filtered:  https://sto9.com/novels/{sort}_{cat}_{status}_{page}.html
/// Search:    POST to https://sto9.com/search with body "searchkey={query}&amp;searchtype=all"
/// </summary>
public class Sto9Browse : IBrowsableAdapter
{
    public string SiteName         => "sto9.com";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    public string HomeUrl => "https://sto9.com/novels/hot";

    public static readonly IReadOnlyList<BrowseFilterOption> SortOptions =
    [
        new("newhot",     "Hot & New"),
        new("weekvisit",  "Weekly Popular"),
        new("allvisit",   "All-Time Views"),
        new("allvote",    "Recommended"),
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
        new("2",  "Wuxia & Xianxia"),
        new("3",  "Modern Urban"),
        new("4",  "History & Military"),
        new("5",  "Sci-Fi"),
        new("6",  "Gaming & Esports"),
        new("7",  "Horror & Mystery"),
        new("8",  "Romance"),
        new("9",  "Anime & Fanfic"),
        new("10", "Other"),
    ];

    public static string BuildFilterUrl(
        string sort = "newhot",
        string category = "0",
        string status = "0",
        int page = 1)
    {
        if (page < 1) page = 1;
        string safeSort = string.IsNullOrWhiteSpace(sort) ? "newhot" : sort.Trim();
        string safeCat = string.IsNullOrWhiteSpace(category) ? "0" : category.Trim();
        string safeStatus = string.IsNullOrWhiteSpace(status) ? "0" : status.Trim();

        if (page == 1 &&
            string.Equals(safeSort, "newhot", StringComparison.Ordinal) &&
            string.Equals(safeCat, "0", StringComparison.Ordinal) &&
            string.Equals(safeStatus, "0", StringComparison.Ordinal))
        {
            return "https://sto9.com/novels/hot";
        }

        return $"https://sto9.com/novels/{safeSort}_{safeCat}_{safeStatus}_{page}.html";
    }

    public string GetRecentUrl(int page = 1) =>
        page == 1 ? "https://sto9.com/novels/hot" : $"https://sto9.com/novels/newhot_0_0_{page}.html";

    public string GetPopularUrl(int page = 1) =>
        BuildFilterUrl("weekvisit", "0", "0", page);

    public string GetSearchUrl(string query, int page = 1) =>
        "https://sto9.com/search";

    public (string postBody, string charset)? GetSearchPostBody(string query, int page = 1) =>
        ($"searchkey={Uri.EscapeDataString(query)}&searchtype=all", "utf-8");

    public IReadOnlyList<SourceFilter>? Filters => new SourceFilter[]
    {
        new("Hot & Trending",       page => page == 1 ? "https://sto9.com/novels/hot" : $"https://sto9.com/novels/newhot_0_0_{page}.html"),
        new("Weekly Popular",       page => $"https://sto9.com/novels/weekvisit_0_0_{page}.html"),
        new("Most Recommended",     page => $"https://sto9.com/novels/allvote_0_0_{page}.html"),
        new("Completed",            page => $"https://sto9.com/novels/newhot_0_1_{page}.html"),
        new("Fantasy",              page => $"https://sto9.com/novels/newhot_1_0_{page}.html"),
        new("Wuxia & Xianxia",      page => $"https://sto9.com/novels/newhot_2_0_{page}.html"),
        new("Modern Urban",         page => $"https://sto9.com/novels/newhot_3_0_{page}.html"),
        new("History & Military",   page => $"https://sto9.com/novels/newhot_4_0_{page}.html"),
        new("Sci-Fi",               page => $"https://sto9.com/novels/newhot_5_0_{page}.html"),
        new("Gaming & Esports",     page => $"https://sto9.com/novels/newhot_6_0_{page}.html"),
        new("Horror & Mystery",     page => $"https://sto9.com/novels/newhot_7_0_{page}.html"),
        new("Romance",              page => $"https://sto9.com/novels/newhot_8_0_{page}.html"),
        new("Anime & Fanfic",       page => $"https://sto9.com/novels/newhot_9_0_{page}.html"),
    };

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // sto9.com wraps each book entry in an <li> block containing an imgbox and a newnav
        var blockPattern = new Regex(
            @"<li>\s*<a[^>]*class=""imgbox""[^>]*>[\s\S]*?</li>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        foreach (Match block in blockPattern.Matches(html))
        {
            string content = block.Value;

            var titleM = Regex.Match(content,
                @"<h3><a[^>]*href=[""']([^""']+/book/(\d+)\.html)[""'][^>]*>([^<]+)</a></h3>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (!titleM.Success) continue;

            string bookUrl = titleM.Groups[1].Value.Trim();
            string bookId  = titleM.Groups[2].Value.Trim();
            string title   = System.Net.WebUtility.HtmlDecode(titleM.Groups[3].Value.Trim());

            if (!bookUrl.StartsWith("http"))
                bookUrl = "https://sto9.com" + (bookUrl.StartsWith('/') ? bookUrl : "/" + bookUrl);

            if (!seen.Add(bookUrl)) continue;

            // Author & Status from <div class="labelbox">
            string? author = null;
            string? status = null;
            var labelBoxM = Regex.Match(content,
                @"<div class=""labelbox"">([\s\S]*?)</div>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (labelBoxM.Success)
            {
                var labels = Regex.Matches(labelBoxM.Groups[1].Value,
                    @"<label>(?:<a[^>]*>)?([^<]+?)(?:</a>)?</label>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase,
                    AdapterHelpers.RegexTimeout);
                if (labels.Count > 0) author = System.Net.WebUtility.HtmlDecode(labels[0].Groups[1].Value.Trim());
                if (labels.Count > 1) status = System.Net.WebUtility.HtmlDecode(labels[1].Groups[1].Value.Trim());
            }

            // Cover from data-src (or fallback to src or computed CDN url)
            string? cover = null;
            var coverM = Regex.Match(content,
                @"<img[^>]+(?:data-src|src)=[""']([^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (coverM.Success)
            {
                cover = coverM.Groups[1].Value.Trim();
                if (cover.Contains("nocover") && int.TryParse(bookId, out int bid))
                {
                    int prefix = bid / 1000;
                    cover = $"https://sto9.com/files/article/image/{prefix}/{bookId}/{bookId}s.jpg";
                }
                else if (!cover.StartsWith("http"))
                {
                    cover = "https://sto9.com" + (cover.StartsWith('/') ? cover : "/" + cover);
                }
            }

            // Description / synopsis from <ol class="ellipsis_2">
            string? desc = null;
            var descM = Regex.Match(content,
                @"<ol[^>]*class=""[^""]*ellipsis[^""]*""[^>]*>([\s\S]*?)</ol>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (descM.Success)
            {
                desc = System.Net.WebUtility.HtmlDecode(
                    Regex.Replace(descM.Groups[1].Value, @"<[^>]+>", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());
            }

            // Latest chapter
            string? latestChapter = null;
            var chapterM = Regex.Match(content,
                @"<div class=""zxzj"">[\s\S]*?<a[^>]*>([^<]+)</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (chapterM.Success)
                latestChapter = System.Net.WebUtility.HtmlDecode(chapterM.Groups[1].Value.Trim());

            novels.Add(new NovelEntry(
                Title:        title,
                Author:       author,
                Url:          bookUrl,
                CoverUrl:     cover,
                Description:  desc,
                Tags:         status,
                ChapterText:  latestChapter
            ));
        }

        // Pagination: page has "class="next"" link
        bool hasNext = html.Contains("class=\"next\"") || html.Contains("class='next'");

        int pageNum = 1;
        var pageM = Regex.Match(pageUrl, @"_(\d+)\.html", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out pageNum);

        return new ListingPage(novels, hasNext, pageNum);
    }
}

