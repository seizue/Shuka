using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Combinable filter state matching the category/fandom archives and sort-order-filter bar
/// on <c>https://mtlverse.com/stories/</c>.
/// </summary>
public sealed class MtlverseFilterState
{
    public string Collection { get; set; } = "";
    public string Fandom { get; set; } = "";
    public string OrderBy { get; set; } = "modified";
    public string Order { get; set; } = "desc";

    public bool IsDefault =>
        string.IsNullOrEmpty(Collection) &&
        string.IsNullOrEmpty(Fandom) &&
        string.Equals(OrderBy, "modified", StringComparison.Ordinal) &&
        string.Equals(Order, "desc", StringComparison.Ordinal);

    public int ActiveFilterCount
    {
        get
        {
            int count = 0;
            if (!string.IsNullOrEmpty(Collection)) count++;
            if (!string.IsNullOrEmpty(Fandom)) count++;
            if (!string.Equals(OrderBy, "modified", StringComparison.Ordinal) ||
                !string.Equals(Order, "desc", StringComparison.Ordinal))
                count++;
            return count;
        }
    }

    public MtlverseFilterState Clone() => new()
    {
        Collection = Collection,
        Fandom = Fandom,
        OrderBy = OrderBy,
        Order = Order,
    };

    public void CopyFrom(MtlverseFilterState other)
    {
        Collection = other.Collection;
        Fandom = other.Fandom;
        OrderBy = other.OrderBy;
        Order = other.Order;
    }

    public void Reset()
    {
        Collection = "";
        Fandom = "";
        OrderBy = "modified";
        Order = "desc";
    }

    public string BuildUrl(int page = 1) =>
        MtlverseBrowse.BuildFilterUrl(Collection, Fandom, OrderBy, Order, page);
}

/// <summary>
/// Browse/discover support for mtlverse.com — pre-translated Chinese/anime fan-fiction.
///
/// Listings are plain HTML pages (WordPress + Fictioneer theme):
///   Recent:  https://mtlverse.com/stories/            (page N: /stories/page/N/)
///   Popular: https://mtlverse.com/stories/?orderby=comment_count&amp;order=desc
///   Genre:   https://mtlverse.com/genre/{slug}/       (page N: /genre/{slug}/page/N/)
///   Fandom:  https://mtlverse.com/fandom/{slug}/      (page N: /fandom/{slug}/page/N/)
///   Search:  https://mtlverse.com/?s={query}&amp;post_type=fcn_story  (page N: /page/N/?s={query}&amp;post_type=fcn_story)
/// Cards are <c>&lt;li id="story-card-{id}"&gt;</c> elements.
/// </summary>
public class MtlverseBrowse : IBrowsableAdapter
{
    private const string Host = "https://mtlverse.com";

    public string SiteName         => "mtlverse.com";
    public string Description      => "Chinese & Anime fanfiction · Translated";
    public string IconGlyph        => "\uE894"; // language
    public bool   RequiresCfBypass => false;

    public string HomeUrl => $"{Host}/stories/";

    public static readonly IReadOnlyList<BrowseFilterOption> CollectionOptions =
    [
        new("",                                    "All"),
        new("/genre/fantasy/",                     "Fantasy"),
        new("/genre/fanfiction/",                  "Fanfiction"),
        new("/genre/anime-fanfiction/",            "Anime Fanfiction"),
        new("/genre/game-fanfiction/",             "Game Fanfiction"),
        new("/genre/movie-fanfiction/",            "Movie Fanfiction"),
        new("/genre/chinese-fantasy-fanfictions/", "Chinese Fantasy"),
        new("/fanfiction/comprehensive/",          "Comprehensive"),
        new("/genre/faloo/",                       "Faloo"),
        new("/qidian/",                            "Qidian"),
        new("/chat-group/",                        "Chat Group"),
        new("/fantasy/horror/",                    "Horror"),
        new("/genre/prehistoric/",                 "Prehistoric"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> FandomOptions =
    [
        new("",                "All"),
        new("anime",           "Anime"),
        new("chinese-fantasy", "Chinese Fantasy"),
        new("games",           "Games"),
        new("movies",          "Movies"),
        new("akame-ga-kill",   "Akame ga Kill"),
        new("black-bullet",    "Black Bullet"),
        new("black-clover",    "Black Clover"),
        new("btth",            "BTTH"),
        new("danmachi",        "Danmachi"),
        new("demon-slayer",    "Demon Slayer"),
        new("douluo-dalu",     "Douluo Dalu"),
        new("fate",            "Fate"),
        new("honghuang",       "Honghuang"),
        new("honkai-star-rail","Honkai: Star Rail"),
        new("hunter-x-hunter", "Hunter x Hunter"),
        new("jujutsu-kaisen",  "Jujutsu Kaisen"),
        new("marvel",          "Marvel"),
        new("mondaiji",        "Mondaiji"),
        new("one-piece",       "One Piece"),
        new("swallowed-star",  "Swallowed Star"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> OrderByOptions =
    [
        new("modified",      "Updated"),
        new("date",          "Published"),
        new("comment_count", "Comments"),
        new("words",         "Words"),
        new("title",         "Title"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> OrderOptions =
    [
        new("desc", "Descending"),
        new("asc",  "Ascending"),
    ];

    public static string BuildFilterUrl(
        string collection = "",
        string fandom = "",
        string orderBy = "modified",
        string order = "desc",
        int page = 1)
    {
        if (page < 1) page = 1;

        string basePath;
        if (!string.IsNullOrWhiteSpace(fandom))
            basePath = $"/fandom/{fandom.Trim()}/";
        else if (!string.IsNullOrWhiteSpace(collection))
            basePath = collection.Trim();
        else
            basePath = "/stories/";

        if (!basePath.StartsWith('/')) basePath = "/" + basePath;
        if (!basePath.EndsWith('/')) basePath += "/";

        string url = page <= 1 ? $"{Host}{basePath}" : $"{Host}{basePath}page/{page}/";

        string safeOrderBy = string.IsNullOrWhiteSpace(orderBy) ? "modified" : orderBy.Trim();
        string safeOrder = string.IsNullOrWhiteSpace(order) ? "desc" : order.Trim();
        if (!string.Equals(safeOrderBy, "modified", StringComparison.Ordinal) ||
            !string.Equals(safeOrder, "desc", StringComparison.Ordinal))
        {
            url += $"?orderby={Uri.EscapeDataString(safeOrderBy)}&order={Uri.EscapeDataString(safeOrder)}";
        }

        return url;
    }

    public IReadOnlyList<SourceFilter>? Filters => _filters;

    private static readonly SourceFilter[] _filters =
    [
        new("All",      page => StoriesUrl(page)),
        new("Popular",  page => StoriesUrl(page, "comment_count")),
        GenreFilter("Fantasy",            "fantasy"),
        GenreFilter("Fanfiction",         "fanfiction"),
        GenreFilter("Anime Fanfiction",   "anime-fanfiction"),
        GenreFilter("Game Fanfiction",    "game-fanfiction"),
        GenreFilter("Movie Fanfiction",   "movie-fanfiction"),
        GenreFilter("Chinese Fantasy",    "chinese-fantasy-fanfictions"),
        GenreFilter("Faloo",              "faloo"),
        GenreFilter("Prehistoric",        "prehistoric"),
    ];

    private static SourceFilter GenreFilter(string name, string slug) =>
        new(name, page => page <= 1
            ? $"{Host}/genre/{slug}/"
            : $"{Host}/genre/{slug}/page/{page}/");

    private static string StoriesUrl(int page, string? orderby = null)
    {
        if (page < 1) page = 1;
        string path = page <= 1 ? $"{Host}/stories/" : $"{Host}/stories/page/{page}/";
        return string.IsNullOrEmpty(orderby) ? path : $"{path}?orderby={orderby}&order=desc";
    }

    public string GetRecentUrl(int page = 1) => StoriesUrl(page);

    public string GetPopularUrl(int page = 1) => StoriesUrl(page, "comment_count");

    public string GetSearchUrl(string query, int page = 1)
    {
        string q = Uri.EscapeDataString(query ?? "");
        return page <= 1
            ? $"{Host}/?s={q}&post_type=fcn_story"
            : $"{Host}/page/{page}/?s={q}&post_type=fcn_story";
    }

    private static readonly Regex CurrentPageRe = new(
        @"/page/(?<n>\d+)/",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex NextPageRe = new(
        @"<a\b[^>]*\bclass=[""'][^""']*\bnext\b[^""']*\bpage-numbers\b[^""']*[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex CardTitleRe = new(
        @"<h3\b[^>]*\bclass=[""'][^""']*\bcard__title\b[^""']*[""'][^>]*>\s*<a\b[^>]*\bhref=[""'](?<url>[^""']+)[""'][^>]*>(?<title>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex PostImageTagRe = new(
        @"<img\b[^>]*\bwp-post-image\b[^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex SrcAttrRe = new(
        @"\bsrc=[""'](?<src>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex AuthorAnchorRe = new(
        @"<a\b[^>]*\bclass=[""'][^""']*\bauthor\b[^""']*[""'][^>]*>(?<t>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex FooterChaptersRe = new(
        @"<span\b[^>]*\bclass=[""'][^""']*\bcard__footer-chapters\b[^""']*[""'][^>]*>(?<inner>.*?)</span>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex CountDigitsRe = new(
        @"\d+",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private static readonly Regex TagStripRe = new(
        @"<[^>]+>",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private const string CellDescPattern   = @"<div\b[^>]*\bclass=[""'][^""']*\bcell-desc\b[^""']*[""'][^>]*>";
    private const string ByAuthorSpanPattern = @"<span\b[^>]*\bclass=[""'][^""']*\bcard__by-author\b[^""']*[""'][^>]*>";

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        int currentPage = ParseCurrentPage(pageUrl);

        if (string.IsNullOrWhiteSpace(html))
            return new ListingPage(novels, false, currentPage);

        foreach (string card in AdapterHelpers.ExtractAllBalancedTags(html, @"<li\b[^>]*\bid=[""']story-card-", "li"))
        {
            var titleMatch = CardTitleRe.Match(card);
            if (!titleMatch.Success) continue;

            string url   = titleMatch.Groups["url"].Value.Trim();
            string title = CleanText(titleMatch.Groups["title"].Value);
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(title)) continue;

            string? cover = null;
            var imgMatch = PostImageTagRe.Match(card);
            if (imgMatch.Success)
            {
                var srcMatch = SrcAttrRe.Match(imgMatch.Value);
                if (srcMatch.Success) cover = System.Net.WebUtility.HtmlDecode(srcMatch.Groups["src"].Value).Trim();
            }

            string? author = null;
            var authorMatch = AuthorAnchorRe.Match(card);
            if (authorMatch.Success)
            {
                string a = CleanText(authorMatch.Groups["t"].Value);
                if (!string.IsNullOrWhiteSpace(a)) author = a;
            }

            string? description = ExtractDescription(card);

            int? chapterCount = null;
            var ccMatch = FooterChaptersRe.Match(card);
            if (ccMatch.Success)
            {
                var numMatch = CountDigitsRe.Match(ccMatch.Groups["inner"].Value);
                if (numMatch.Success && int.TryParse(numMatch.Value, out int cc)) chapterCount = cc;
            }

            novels.Add(new NovelEntry(
                title,
                author,
                url,
                string.IsNullOrWhiteSpace(cover) ? null : cover,
                description,
                Tags: null,
                ChapterCount: chapterCount,
                ChapterText: chapterCount.HasValue ? $"{chapterCount} ch" : null));
        }

        bool hasNext = NextPageRe.IsMatch(html);
        return new ListingPage(novels, hasNext, currentPage);
    }

    /// <summary>
    /// Pulls the synopsis out of the card's <c>cell-desc</c> block, dropping the
    /// "by {author} —" prefix span.
    /// </summary>
    private static string? ExtractDescription(string card)
    {
        string? inner = AdapterHelpers.ExtractBalancedTag(card, CellDescPattern, "div");
        if (string.IsNullOrWhiteSpace(inner)) return null;

        string withoutAuthor = AdapterHelpers.RemoveBalancedTags(inner, ByAuthorSpanPattern, "span");
        string text = CleanText(withoutAuthor);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string CleanText(string htmlFragment)
    {
        string plain = TagStripRe.Replace(htmlFragment, "");
        plain = System.Net.WebUtility.HtmlDecode(plain);
        return plain.Replace("\r", "").Replace("\n", " ").Trim();
    }

    private static int ParseCurrentPage(string? pageUrl)
    {
        if (string.IsNullOrWhiteSpace(pageUrl)) return 1;
        var m = CurrentPageRe.Match(pageUrl);
        return m.Success && int.TryParse(m.Groups["n"].Value, out int p) && p > 0 ? p : 1;
    }
}
