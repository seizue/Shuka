using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

public sealed record MtlNovelFilterOption(string Value, string Label);

/// <summary>
/// Combinable filter state matching the filter form on <c>https://mtl-novel.com/novel/</c>.
/// </summary>
public sealed class MtlNovelFilterState
{
    public string OrderBy { get; set; } = "date";
    public string Order { get; set; } = "desc";
    public string Status { get; set; } = "all";
    public string Genre { get; set; } = "";
    public bool IsDailyRank { get; set; }

    public bool IsDefault =>
        !IsDailyRank &&
        string.Equals(OrderBy, "date", StringComparison.Ordinal) &&
        string.Equals(Order, "desc", StringComparison.Ordinal) &&
        string.Equals(Status, "all", StringComparison.Ordinal) &&
        string.IsNullOrEmpty(Genre);

    public int ActiveFilterCount
    {
        get
        {
            if (IsDailyRank) return 1;
            int count = 0;
            if (!string.Equals(OrderBy, "date", StringComparison.Ordinal) ||
                !string.Equals(Order, "desc", StringComparison.Ordinal))
                count++;
            if (!string.Equals(Status, "all", StringComparison.Ordinal))
                count++;
            if (!string.IsNullOrEmpty(Genre))
                count++;
            return count;
        }
    }

    public MtlNovelFilterState Clone() => new()
    {
        OrderBy = OrderBy,
        Order = Order,
        Status = Status,
        Genre = Genre,
        IsDailyRank = IsDailyRank,
    };

    public void CopyFrom(MtlNovelFilterState other)
    {
        OrderBy = other.OrderBy;
        Order = other.Order;
        Status = other.Status;
        Genre = other.Genre;
        IsDailyRank = other.IsDailyRank;
    }

    public void Reset()
    {
        OrderBy = "date";
        Order = "desc";
        Status = "all";
        Genre = "";
        IsDailyRank = false;
    }

    public string BuildUrl(int page = 1)
    {
        if (IsDailyRank)
            return MtlNovelBrowse.DailyRankUrl;

        return MtlNovelBrowse.BuildFilterUrl(OrderBy, Order, Status, Genre, page);
    }
}

/// <summary>
/// Browse/discover support for mtl-novel.com — pre-translated (MTL) web novels.
///
/// Listings are plain HTML pages (WordPress):
///   Recent:     https://mtl-novel.com/novel/           (page N: /novel/page/N/)
///   Popular:    https://mtl-novel.com/novel/?orderby=view&amp;order=desc&amp;status=all
///   Filtered:   https://mtl-novel.com/novel/?orderby={orderby}&amp;order={order}&amp;status={status}&amp;genre={genre}
///   Daily Rank: https://mtl-novel.com/daily-rank/      (single page; /daily-rank/page/2/ is 404 on site)
///   Search:     https://mtl-novel.com/?s={query}&amp;post_type=novel  (page N: /page/N/?s={query}&amp;post_type=novel)
/// Cards are <c>&lt;div class="box wide"&gt;</c> elements with an <c>a.list-title</c>, a
/// <c>img.list-img</c> cover, a <c>span.desc-more</c> synopsis, and a <c>span.ch</c> chapter count.
/// </summary>
public class MtlNovelBrowse : IBrowsableAdapter
{
    private const string Host = "https://mtl-novel.com";
    internal const string DailyRankUrl = $"{Host}/daily-rank/";

    public string SiteName         => "mtl-novel.com";
    public string Description      => "Chinese web novels · Translated";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    public string HomeUrl => $"{Host}/novel/";

    public static readonly IReadOnlyList<MtlNovelFilterOption> OrderByOptions =
    [
        new("date", "Date"),
        new("view", "Views"),
        new("name", "Name"),
    ];

    public static readonly IReadOnlyList<MtlNovelFilterOption> OrderOptions =
    [
        new("desc", "Descending"),
        new("asc",  "Ascending"),
    ];

    public static readonly IReadOnlyList<MtlNovelFilterOption> StatusOptions =
    [
        new("all",       "All"),
        new("completed", "Completed"),
        new("ongoing",   "Ongoing"),
        new("hiatus",    "Hiatus"),
        new("dropped",   "Dropped"),
    ];

    public static readonly IReadOnlyList<MtlNovelFilterOption> GenreOptions =
    [
        new("",              "All"),
        new("action",        "Action"),
        new("adult",         "Adult"),
        new("adventure",     "Adventure"),
        new("comedy",        "Comedy"),
        new("drama",         "Drama"),
        new("ecchi",         "Ecchi"),
        new("erciyuan",      "Erciyuan"),
        new("fan-fiction",   "Fan-Fiction"),
        new("fantasy",       "Fantasy"),
        new("game",          "Game"),
        new("gender-bender", "Gender-Bender"),
        new("harem",         "Harem"),
        new("historical",    "Historical"),
        new("horror",        "Horror"),
        new("josei",         "Josei"),
        new("martial-arts",  "Martial-Arts"),
        new("mature",        "Mature"),
        new("mecha",         "Mecha"),
        new("military",      "Military"),
        new("mystery",       "Mystery"),
        new("psychological", "Psychological"),
        new("romance",       "Romance"),
        new("school-life",   "School-Life"),
        new("sci-fi",        "Sci-Fi"),
        new("seinen",        "Seinen"),
        new("shoujo",        "Shoujo"),
        new("shoujo-ai",     "Shoujo-Ai"),
        new("shounen",       "Shounen"),
        new("shounen-ai",    "Shounen-Ai"),
        new("slice-of-life", "Slice-of-Life"),
        new("smut",          "Smut"),
        new("sports",        "Sports"),
        new("supernatural",  "Supernatural"),
        new("tragedy",       "Tragedy"),
        new("urban-life",    "Urban-Life"),
        new("wuxia",         "Wuxia"),
        new("xianxia",       "Xianxia"),
        new("xuanhuan",      "Xuanhuan"),
        new("yaoi",          "Yaoi"),
        new("yuri",          "Yuri"),
    ];

    public IReadOnlyList<SourceFilter>? Filters => _filters;

    private static readonly SourceFilter[] _filters = BuildPresetFilters();

    private static SourceFilter[] BuildPresetFilters()
    {
        var list = new List<SourceFilter>
        {
            new("Recent",     page => ListingUrl("/novel/", page)),
            new("Popular",    page => BuildFilterUrl(orderBy: "view", order: "desc", status: "all", genre: "", page: page)),
            new("Daily Rank", _ => DailyRankUrl),
            new("Completed",  page => BuildFilterUrl(orderBy: "date", order: "desc", status: "completed", genre: "", page: page)),
            new("Ongoing",    page => BuildFilterUrl(orderBy: "date", order: "desc", status: "ongoing", genre: "", page: page)),
            new("Hiatus",     page => BuildFilterUrl(orderBy: "date", order: "desc", status: "hiatus", genre: "", page: page)),
            new("Dropped",    page => BuildFilterUrl(orderBy: "date", order: "desc", status: "dropped", genre: "", page: page)),
        };

        foreach (var genre in GenreOptions)
        {
            if (string.IsNullOrEmpty(genre.Value)) continue;
            string slug = genre.Value;
            list.Add(new SourceFilter(
                genre.Label,
                page => BuildFilterUrl(orderBy: "date", order: "desc", status: "all", genre: slug, page: page)));
        }

        return list.ToArray();
    }

    public static string BuildFilterUrl(
        string orderBy = "date",
        string order = "desc",
        string status = "all",
        string genre = "",
        int page = 1)
    {
        string safeOrderBy = string.IsNullOrWhiteSpace(orderBy) ? "date" : orderBy.Trim();
        string safeOrder = string.IsNullOrWhiteSpace(order) ? "desc" : order.Trim();
        string safeStatus = string.IsNullOrWhiteSpace(status) ? "all" : status.Trim();
        string safeGenre = genre?.Trim() ?? "";

        string baseUrl = ListingUrl("/novel/", page);
        if (string.Equals(safeOrderBy, "date", StringComparison.Ordinal) &&
            string.Equals(safeOrder, "desc", StringComparison.Ordinal) &&
            string.Equals(safeStatus, "all", StringComparison.Ordinal) &&
            string.IsNullOrEmpty(safeGenre))
        {
            return baseUrl;
        }

        string qs = $"orderby={Uri.EscapeDataString(safeOrderBy)}" +
                    $"&order={Uri.EscapeDataString(safeOrder)}" +
                    $"&status={Uri.EscapeDataString(safeStatus)}";
        if (!string.IsNullOrEmpty(safeGenre))
            qs += $"&genre={Uri.EscapeDataString(safeGenre)}";

        return $"{baseUrl}?{qs}";
    }

    private static string ListingUrl(string path, int page)
    {
        if (page < 1) page = 1;
        return page <= 1 ? $"{Host}{path}" : $"{Host}{path}page/{page}/";
    }

    public string GetRecentUrl(int page = 1) => ListingUrl("/novel/", page);

    public string GetPopularUrl(int page = 1) =>
        BuildFilterUrl(orderBy: "view", order: "desc", status: "all", genre: "", page: page);

    public string GetSearchUrl(string query, int page = 1)
    {
        string q = Uri.EscapeDataString(query ?? "");
        if (page < 1) page = 1;
        return page <= 1
            ? $"{Host}/?s={q}&post_type=novel"
            : $"{Host}/page/{page}/?s={q}&post_type=novel";
    }

    private static readonly Regex CurrentPageRe = new(
        @"/page/(?<n>\d+)/",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex NextPageRe = new(
        @"<a\b[^>]*\bclass=[""'][^""']*\bnext\b[^""']*[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private const string CardPattern = @"<div\b[^>]*\bclass=[""'][^""']*\bbox\b[^""']*\bwide\b[^""']*[""'][^>]*>";

    private static readonly Regex CardTitleRe = new(
        @"<a\b[^>]*\bclass=[""'][^""']*\blist-title\b[^""']*[""'][^>]*\bhref=[""'](?<url>[^""']+)[""'][^>]*>(?<title>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex ListImgRe = new(
        @"<img\b[^>]*\bclass=[""'][^""']*\blist-img\b[^""']*[""'][^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex DataSrcRe = new(
        @"\bdata-src=[""'](?<u>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex SrcRe = new(
        @"\bsrc=[""'](?<u>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex DescMoreRe = new(
        @"<span\b[^>]*\bclass=[""'][^""']*\bdesc-more\b[^""']*[""'][^>]*>(?<inner>.*?)</span>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChaptersRe = new(
        @"<span\b[^>]*\bclass=[""']\s*ch\s*[""'][^>]*>(?<inner>.*?)</span>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private const string GenreRowPattern = @"<div\b[^>]*\bclass=[""'][^""']*\bgenre-row\b[^""']*[""'][^>]*>";

    private static readonly Regex AnchorTextRe = new(
        @"<a\b[^>]*>(?<t>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    // Ranking rows prefix the title with "#1. ".
    private static readonly Regex RankPrefixRe = new(
        @"^\s*#\d+\.\s*",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private static readonly Regex DigitsRe = new(
        @"\d+",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private static readonly Regex TagStripRe = new(
        @"<[^>]+>",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        int currentPage = ParseCurrentPage(pageUrl);

        if (string.IsNullOrWhiteSpace(html))
            return new ListingPage(novels, false, currentPage);

        foreach (string card in AdapterHelpers.ExtractAllBalancedTags(html, CardPattern, "div"))
        {
            var titleMatch = CardTitleRe.Match(card);
            if (!titleMatch.Success) continue;

            string url   = titleMatch.Groups["url"].Value.Trim();
            string title = RankPrefixRe.Replace(CleanText(titleMatch.Groups["title"].Value), "");
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(title)) continue;

            string? cover = ExtractCover(card);
            string? description = ExtractDescription(card);
            string? tags = ExtractGenres(card);

            int? chapterCount = null;
            var chMatch = ChaptersRe.Match(card);
            if (chMatch.Success)
            {
                var numMatch = DigitsRe.Match(chMatch.Groups["inner"].Value);
                if (numMatch.Success && int.TryParse(numMatch.Value, out int cc)) chapterCount = cc;
            }

            novels.Add(new NovelEntry(
                title,
                Author: null,
                url,
                cover,
                description,
                Tags: tags,
                ChapterCount: chapterCount,
                ChapterText: chapterCount.HasValue ? $"{chapterCount} ch" : null));
        }

        // /daily-rank/ renders pagination links in HTML, but /daily-rank/page/2/ returns 404 on the server.
        bool isDailyRank = !string.IsNullOrWhiteSpace(pageUrl) &&
            pageUrl.Contains("/daily-rank", StringComparison.OrdinalIgnoreCase);
        bool hasNext = !isDailyRank && novels.Count > 0 && NextPageRe.IsMatch(html);
        return new ListingPage(novels, hasNext, currentPage);
    }

    private static string? ExtractCover(string card)
    {
        var imgMatch = ListImgRe.Match(card);
        if (!imgMatch.Success) return null;

        var m = DataSrcRe.Match(imgMatch.Value);
        if (!m.Success) m = SrcRe.Match(imgMatch.Value);
        if (!m.Success) return null;

        string u = System.Net.WebUtility.HtmlDecode(m.Groups["u"].Value).Trim();
        return u.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? u : null;
    }

    private static string? ExtractDescription(string card)
    {
        var m = DescMoreRe.Match(card);
        if (!m.Success) return null;
        string text = CleanText(m.Groups["inner"].Value);
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string? ExtractGenres(string card)
    {
        string? inner = AdapterHelpers.ExtractBalancedTag(card, GenreRowPattern, "div");
        if (string.IsNullOrWhiteSpace(inner)) return null;

        var names = new List<string>();
        foreach (Match m in AnchorTextRe.Matches(inner))
        {
            string g = CleanText(m.Groups["t"].Value);
            if (!string.IsNullOrWhiteSpace(g)) names.Add(g);
        }

        return names.Count == 0 ? null : string.Join(", ", names);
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
