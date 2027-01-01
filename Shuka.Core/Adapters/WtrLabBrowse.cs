using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Combinable filter state matching the filter bar on <c>https://wtr-lab.com/en/novel-list</c>.
/// </summary>
public sealed class WtrLabFilterState
{
    public string OrderBy { get; set; } = "date";
    public string Order { get; set; } = "desc";
    public string Status { get; set; } = "all";
    public string Genre { get; set; } = "";
    public bool IsAllTimeRanking { get; set; }

    public bool IsDefault =>
        !IsAllTimeRanking &&
        string.Equals(OrderBy, "date", StringComparison.Ordinal) &&
        string.Equals(Order, "desc", StringComparison.Ordinal) &&
        string.Equals(Status, "all", StringComparison.Ordinal) &&
        string.IsNullOrEmpty(Genre);

    public int ActiveFilterCount
    {
        get
        {
            if (IsAllTimeRanking) return 1;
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

    public WtrLabFilterState Clone() => new()
    {
        OrderBy = OrderBy,
        Order = Order,
        Status = Status,
        Genre = Genre,
        IsAllTimeRanking = IsAllTimeRanking,
    };

    public void CopyFrom(WtrLabFilterState other)
    {
        OrderBy = other.OrderBy;
        Order = other.Order;
        Status = other.Status;
        Genre = other.Genre;
        IsAllTimeRanking = other.IsAllTimeRanking;
    }

    public void Reset()
    {
        OrderBy = "date";
        Order = "desc";
        Status = "all";
        Genre = "";
        IsAllTimeRanking = false;
    }

    public string BuildUrl(int page = 1)
    {
        if (IsAllTimeRanking)
            return page <= 1
                ? "https://wtr-lab.com/en/ranking/all_time"
                : $"https://wtr-lab.com/en/ranking/all_time?page={page}";

        return WtrLabBrowse.BuildFilterUrl(OrderBy, Order, Status, Genre, page);
    }
}

/// <summary>
/// Browse/discover support for wtr-lab.com.
///
/// Listings come directly from Next.js <c>__NEXT_DATA__</c> SSR payloads over plain HTTP:
///   All:     https://wtr-lab.com/en/novel-list?page={page}               (<c>pageProps.series</c>)
///   Popular: https://wtr-lab.com/en/ranking/all_time?page={page}         (<c>pageProps.list</c>)
///   Genre:   https://wtr-lab.com/en/novel-list?genre={id}&amp;page={page} (<c>pageProps.series</c>)
/// Search posts JSON <c>{"text":"..."}</c> to <c>https://wtr-lab.com/api/search</c>.
/// </summary>
public class WtrLabBrowse : IBrowsableAdapter
{
    private const string Host     = "https://wtr-lab.com";
    private const int    PageSize = 10;

    public string SiteName         => "wtr-lab.com";
    public string Description      => "Chinese & Korean novels · Translated";
    public string IconGlyph        => "\uE894"; // language
    public bool   RequiresCfBypass => false;

    public string HomeUrl => $"{Host}/en/novel-list";

    public static readonly IReadOnlyList<BrowseFilterOption> OrderByOptions =
    [
        new("date",    "Addition Date"),
        new("update",  "Updated"),
        new("view",    "Views"),
        new("reader",  "Readers"),
        new("chapter", "Chapters"),
        new("name",    "Name"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> OrderOptions =
    [
        new("desc", "Descending"),
        new("asc",  "Ascending"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> StatusOptions =
    [
        new("all",       "All"),
        new("ongoing",   "Ongoing"),
        new("completed", "Completed"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> GenreOptions =
    [
        new("",   "All"),
        new("1",  "Action"),
        new("2",  "Adult"),
        new("3",  "Adventure"),
        new("4",  "Comedy"),
        new("5",  "Drama"),
        new("6",  "Ecchi"),
        new("7",  "Erciyuan"),
        new("8",  "Fan-Fiction"),
        new("9",  "Fantasy"),
        new("10", "Game"),
        new("11", "Gender Bender"),
        new("12", "Harem"),
        new("13", "Historical"),
        new("14", "Horror"),
        new("15", "Josei"),
        new("16", "Martial Arts"),
        new("17", "Mature"),
        new("18", "Mecha"),
        new("19", "Military"),
        new("20", "Mystery"),
        new("21", "Psychological"),
        new("22", "Romance"),
        new("23", "School Life"),
        new("24", "Sci-Fi"),
        new("25", "Seinen"),
        new("26", "Shoujo"),
        new("27", "Shoujo Ai"),
        new("28", "Shounen"),
        new("29", "Shounen Ai"),
        new("30", "Slice of Life"),
        new("31", "Smut"),
        new("32", "Sports"),
        new("33", "Supernatural"),
        new("34", "Tragedy"),
        new("35", "Urban Life"),
        new("36", "Wuxia"),
        new("37", "Xianxia"),
        new("38", "Xuanhuan"),
        new("39", "Yaoi"),
        new("40", "Yuri"),
    ];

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

        var query = new List<string>();
        bool hasNonDefault =
            !string.Equals(safeOrderBy, "date", StringComparison.Ordinal) ||
            !string.Equals(safeOrder, "desc", StringComparison.Ordinal) ||
            !string.Equals(safeStatus, "all", StringComparison.Ordinal);

        if (hasNonDefault)
        {
            query.Add($"orderBy={Uri.EscapeDataString(safeOrderBy)}");
            query.Add($"order={Uri.EscapeDataString(safeOrder)}");
            query.Add($"status={Uri.EscapeDataString(safeStatus)}");
        }

        if (!string.IsNullOrEmpty(safeGenre))
            query.Add($"genre={Uri.EscapeDataString(safeGenre)}");

        if (page > 1)
            query.Add($"page={page}");

        return query.Count == 0
            ? $"{Host}/en/novel-list"
            : $"{Host}/en/novel-list?{string.Join("&", query)}";
    }

    public IReadOnlyList<SourceFilter>? Filters => _filters;

    private static readonly SourceFilter[] _filters =
    [
        new("All",     page => page <= 1 ? $"{Host}/en/novel-list" : $"{Host}/en/novel-list?page={page}"),
        new("Popular", page => page <= 1 ? $"{Host}/en/ranking/all_time" : $"{Host}/en/ranking/all_time?page={page}"),
        GenreFilter("Action",        1),
        GenreFilter("Adult",         2),
        GenreFilter("Adventure",     3),
        GenreFilter("Comedy",        4),
        GenreFilter("Drama",         5),
        GenreFilter("Ecchi",         6),
        GenreFilter("Erciyuan",      7),
        GenreFilter("Fan-Fiction",   8),
        GenreFilter("Fantasy",       9),
        GenreFilter("Game",          10),
        GenreFilter("Gender Bender", 11),
        GenreFilter("Harem",         12),
        GenreFilter("Historical",    13),
        GenreFilter("Horror",        14),
        GenreFilter("Josei",         15),
        GenreFilter("Martial Arts",  16),
        GenreFilter("Mature",        17),
        GenreFilter("Mecha",         18),
        GenreFilter("Military",      19),
        GenreFilter("Mystery",       20),
        GenreFilter("Psychological", 21),
        GenreFilter("Romance",       22),
        GenreFilter("School Life",   23),
        GenreFilter("Sci-Fi",        24),
        GenreFilter("Seinen",        25),
        GenreFilter("Shoujo",        26),
        GenreFilter("Shoujo Ai",     27),
        GenreFilter("Shounen",       28),
        GenreFilter("Shounen Ai",    29),
        GenreFilter("Slice of Life", 30),
        GenreFilter("Smut",          31),
        GenreFilter("Sports",        32),
        GenreFilter("Supernatural",  33),
        GenreFilter("Tragedy",       34),
        GenreFilter("Urban Life",    35),
        GenreFilter("Wuxia",         36),
        GenreFilter("Xianxia",       37),
        GenreFilter("Xuanhuan",      38),
        GenreFilter("Yaoi",          39),
        GenreFilter("Yuri",          40),
    ];

    private static SourceFilter GenreFilter(string name, int genreId) =>
        new(name, page => page <= 1
            ? $"{Host}/en/novel-list?genre={genreId}"
            : $"{Host}/en/novel-list?genre={genreId}&page={page}");

    public string GetRecentUrl(int page = 1) =>
        page <= 1 ? $"{Host}/en/novel-list" : $"{Host}/en/novel-list?page={page}";

    public string GetPopularUrl(int page = 1) =>
        page <= 1 ? $"{Host}/en/ranking/all_time" : $"{Host}/en/ranking/all_time?page={page}";

    public string GetSearchUrl(string query, int page = 1) => $"{Host}/api/search";

    public (string postBody, string charset)? GetSearchPostBody(string query, int page = 1) =>
        (JsonSerializer.Serialize(new { text = query ?? "" }), "application/json");

    private static readonly Regex PageQueryRe = new(
        @"[?&]page=(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        int currentPage = ParsePageFromUrl(pageUrl);

        if (string.IsNullOrWhiteSpace(html))
            return new ListingPage(novels, false, currentPage);

        string trimmed = html.TrimStart();

        // 1. Search JSON response: { "success": true, "data": [ ... ] }
        if (trimmed.StartsWith('{') && WtrLabAdapter.TryParseJson(trimmed, out var searchRoot))
        {
            if (searchRoot.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                ParseSeriesArray(dataArr, novels);

            return new ListingPage(novels, false, 1);
        }

        // 2. SSR HTML __NEXT_DATA__ response: pageProps.series (novel-list) or pageProps.list (ranking)
        if (!WtrLabAdapter.TryExtractNextData(html, out var root) ||
            !root.TryGetProperty("props", out var props) ||
            !props.TryGetProperty("pageProps", out var pageProps))
        {
            return new ListingPage(novels, false, currentPage);
        }

        if (pageProps.TryGetProperty("page", out var pageEl) &&
            pageEl.ValueKind == JsonValueKind.Number &&
            pageEl.TryGetInt32(out int jsonPage) && jsonPage > 0)
        {
            currentPage = jsonPage;
        }

        JsonElement listEl = default;
        if (pageProps.TryGetProperty("series", out var seriesEl) && seriesEl.ValueKind == JsonValueKind.Array)
            listEl = seriesEl;
        else if (pageProps.TryGetProperty("list", out var rankEl) && rankEl.ValueKind == JsonValueKind.Array)
            listEl = rankEl;

        if (listEl.ValueKind == JsonValueKind.Array)
            ParseSeriesArray(listEl, novels);

        bool hasNext = novels.Count >= PageSize;
        if (pageProps.TryGetProperty("count", out var countEl) &&
            countEl.ValueKind == JsonValueKind.Number &&
            countEl.TryGetInt32(out int totalCount))
        {
            hasNext = currentPage * PageSize < totalCount && novels.Count > 0;
        }

        return new ListingPage(novels, hasNext, currentPage);
    }

    private static void ParseSeriesArray(JsonElement array, List<NovelEntry> novels)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            if (!item.TryGetProperty("raw_id", out var ridEl) ||
                ridEl.ValueKind != JsonValueKind.Number ||
                !ridEl.TryGetInt64(out long rawId))
                continue;

            string slug = WtrLabAdapter.GetString(item, "slug", "");
            string url  = string.IsNullOrWhiteSpace(slug)
                ? $"{Host}/en/novel/{rawId}"
                : $"{Host}/en/novel/{rawId}/{slug}";

            string title = "";
            string? author = null;
            string? cover = null;
            string? description = null;

            if (item.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                title = WtrLabAdapter.CleanTermMarkers(WtrLabAdapter.GetString(data, "title", ""));

                string a = WtrLabAdapter.CleanTermMarkers(WtrLabAdapter.GetString(data, "author", ""));
                if (!string.IsNullOrWhiteSpace(a)) author = a;

                string desc = WtrLabAdapter.CleanTermMarkers(WtrLabAdapter.GetString(data, "description", ""));
                if (!string.IsNullOrWhiteSpace(desc)) description = desc;

                string img = WtrLabAdapter.GetString(data, "image", "").Trim();
                if (img.StartsWith("http", StringComparison.OrdinalIgnoreCase)) cover = img;
            }

            if (string.IsNullOrWhiteSpace(title)) continue;

            if (author == null)
            {
                string topAuthor = WtrLabAdapter.GetString(item, "author", "").Trim();
                if (!string.IsNullOrWhiteSpace(topAuthor)) author = topAuthor;
            }

            int? chapterCount = item.TryGetProperty("chapter_count", out var ccEl) &&
                                ccEl.ValueKind == JsonValueKind.Number &&
                                ccEl.TryGetInt32(out int cc)
                ? cc
                : null;

            novels.Add(new NovelEntry(
                title,
                author,
                url,
                cover,
                description,
                Tags: null,
                ChapterCount: chapterCount,
                ChapterText: chapterCount.HasValue ? $"{chapterCount} ch" : null));
        }
    }

    private static int ParsePageFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return 1;
        var m = PageQueryRe.Match(url);
        return m.Success && int.TryParse(m.Groups[1].Value, out int p) && p > 0 ? p : 1;
    }
}
