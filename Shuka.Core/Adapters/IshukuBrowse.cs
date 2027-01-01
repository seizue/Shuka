using System.Text.Json;

namespace Shuka.Core.Adapters;

/// <summary>
/// Combinable filter state matching <c>https://ishuku.net/api/books</c>.
/// </summary>
public sealed class IshukuFilterState
{
    public string Sort { get; set; } = "popularity";
    public string Status { get; set; } = "";
    public HashSet<string> Genres { get; } = new(StringComparer.Ordinal);

    public bool IsDefault =>
        string.Equals(Sort, "popularity", StringComparison.Ordinal) &&
        string.IsNullOrEmpty(Status) &&
        Genres.Count == 0;

    public int ActiveFilterCount
    {
        get
        {
            int count = Genres.Count;
            if (!string.Equals(Sort, "popularity", StringComparison.Ordinal)) count++;
            if (!string.IsNullOrEmpty(Status)) count++;
            return count;
        }
    }

    public IshukuFilterState Clone()
    {
        var copy = new IshukuFilterState
        {
            Sort = Sort,
            Status = Status,
        };
        foreach (var g in Genres) copy.Genres.Add(g);
        return copy;
    }

    public void CopyFrom(IshukuFilterState other)
    {
        Sort = other.Sort;
        Status = other.Status;
        Genres.Clear();
        foreach (var g in other.Genres) Genres.Add(g);
    }

    public void Reset()
    {
        Sort = "popularity";
        Status = "";
        Genres.Clear();
    }

    public string BuildUrl(string? query = null, int page = 1) =>
        IshukuBrowse.BuildFilterUrl(this, query, page);
}

/// <summary>
/// Browse/discover support for ishuku.net (爱书库) — Simplified Chinese novel site.
///
/// Home/Browse: https://ishuku.net/
/// API base:    https://ishuku.net/api/books?sort=updated&amp;page=N
/// Book URLs:   https://ishuku.net/books/{bookId}
/// </summary>
public class IshukuBrowse : IBrowsableAdapter
{
    public string SiteName         => "ishuku.net";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    public string HomeUrl => "https://ishuku.net/";

    public static readonly IReadOnlyList<BrowseFilterOption> SortOptions =
    [
        new("popularity", "Popular"),
        new("updated",    "Recently Updated"),
        new("words",      "Word Count"),
        new("rating",     "Top Rated"),
        new("newest",     "Newest"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> StatusOptions =
    [
        new("",          "Any"),
        new("ongoing",   "Ongoing"),
        new("completed", "Completed"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> GenreOptions =
    [
        new("gl",            "GL / Baihe (百合)"),
        new("danmei",        "BL / Danmei (耽美)"),
        new("xiandaidushi",  "Modern BL (现代耽美)"),
        new("chongsheng",    "Transmigration BL (穿越耽美)"),
        new("jiakong",       "Ancient BL (古代架空耽美)"),
        new("bltr",          "BL Fanfic (BL同人)"),
        new("bl",            "Anime Fanfic (综漫同人)"),
        new("yanqing",       "Romance (言情)"),
        new("nan",           "Male Lead (男频)"),
        new("xiandai",       "Modern Urban (现代都市)"),
        new("chuanyue",      "Transmigration (穿越重生)"),
        new("wuxia",         "Wuxia & Fantasy (武侠玄幻)"),
        new("fantasy",       "Fantasy"),
        new("adventure",     "Adventure"),
        new("kehuan",        "Sci-Fi (科幻)"),
        new("tuili",         "Mystery (侦探推理)"),
        new("kongbulingyi",  "Horror & Supernatural (恐怖灵异)"),
        new("wangyou",       "Gaming & Esports (网游竞技)"),
        new("jiakonglishi",  "Historical & Military (军事历史)"),
        new("主攻文",         "Seme (主攻文)"),
        new("主受文",         "Uke (主受文)"),
        new("互攻文",         "Switch (互攻文)"),
        new("abo",           "ABO"),
        new("甜宠文",         "Sweet Romance (甜宠文)"),
        new("爽文",           "Power Fantasy (爽文)"),
        new("快穿",           "Quick Transmigration (快穿)"),
        new("娱乐圈",         "Entertainment (娱乐圈)"),
        new("强强",           "Strong x Strong (强强)"),
        new("年下",           "Younger Top (年下)"),
        new("穿书",           "Transmigrated into Book (穿书)"),
        new("无限流",         "Infinite Flow (无限流)"),
        new("系统文",         "System (系统文)"),
        new("种田文",         "Farming / Slice of Life (种田文)"),
        new("修仙",           "Cultivation (修仙)"),
    ];

    public static string BuildFilterUrl(IshukuFilterState filter, string? query = null, int page = 1)
    {
        if (page < 1) page = 1;
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(query))
            parts.Add($"q={Uri.EscapeDataString(query.Trim())}");

        string safeSort = string.IsNullOrWhiteSpace(filter.Sort) ? "popularity" : filter.Sort.Trim();
        parts.Add($"sort={Uri.EscapeDataString(safeSort)}");

        if (!string.IsNullOrWhiteSpace(filter.Status))
            parts.Add($"status={Uri.EscapeDataString(filter.Status.Trim())}");

        foreach (string genre in filter.Genres.OrderBy(g => g, StringComparer.Ordinal))
            parts.Add($"genre={Uri.EscapeDataString(genre)}");

        parts.Add($"page={page}");
        return $"https://ishuku.net/api/books?{string.Join("&", parts)}";
    }

    public string GetRecentUrl(int page = 1) =>
        $"https://ishuku.net/api/books?sort=updated&page={page}";

    public string GetPopularUrl(int page = 1) =>
        $"https://ishuku.net/api/books?sort=popularity&page={page}";

    public string GetSearchUrl(string query, int page = 1) =>
        $"https://ishuku.net/api/books?q={Uri.EscapeDataString(query)}&page={page}";

    public IReadOnlyList<SourceFilter>? Filters => _filters;

    // BL genre slugs: the single "danmei" slug only has ~9 books tagged with it.
    // The actual BL catalogue is spread across chongsheng (穿越重生耽美), jiakong (古代架空耽美),
    // xiandaidushi (现代都市耽美), bltr (BL同人), and chuanyue (穿越重生).
    private const string BlGenres =
        "genre=danmei&genre=chongsheng&genre=jiakong&genre=xiandaidushi&genre=bltr&genre=chuanyue";

    private static readonly SourceFilter[] _filters =
    [
        new SourceFilter("Popular", page => $"https://ishuku.net/api/books?sort=popularity&page={page}"),
        new SourceFilter("Recent",  page => $"https://ishuku.net/api/books?sort=updated&page={page}"),
        new SourceFilter("GL",      page => $"https://ishuku.net/api/books?genre=gl&sort=popularity&page={page}"),
        new SourceFilter("BL",      page => $"https://ishuku.net/api/books?{BlGenres}&sort=popularity&page={page}"),
    ];

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();

        try
        {
            using var doc = JsonDocument.Parse(html);
            var root = doc.RootElement;

            if (!root.TryGetProperty("books", out var booksEl) || booksEl.ValueKind != JsonValueKind.Array)
                return new ListingPage(novels, false, 1);

            foreach (var el in booksEl.EnumerateArray())
            {
                string id = el.TryGetProperty("id", out var idProp)
                    ? idProp.ValueKind switch
                    {
                        JsonValueKind.String => idProp.GetString() ?? "",
                        JsonValueKind.Number => idProp.ToString(),
                        _ => ""
                    }
                    : "";
                if (string.IsNullOrEmpty(id)) continue;

                string title = GetStringOrNull(el, "title") ?? "";
                if (string.IsNullOrEmpty(title)) continue;

                string? author = null;
                if (el.TryGetProperty("author", out var ap))
                {
                    if (ap.ValueKind == JsonValueKind.Object)
                        author = GetStringOrNull(ap, "name");
                    else if (ap.ValueKind == JsonValueKind.String)
                        author = ap.GetString();
                }

                string? cover = null;
                string rawCover = GetStringOrNull(el, "cover_url") ?? "";
                if (!string.IsNullOrEmpty(rawCover))
                    cover = rawCover.StartsWith("/") ? "https://ishuku.net" + rawCover : rawCover;

                string? description = GetStringOrNull(el, "description");

                string bookUrl = $"https://ishuku.net/books/{id}";

                novels.Add(new NovelEntry(title, author, bookUrl, cover, description, null));
            }

            // Pagination
            int page     = GetIntOrDefault(root, "page",      1);
            int pageSize = GetIntOrDefault(root, "page_size", 20);
            int total    = GetIntOrDefault(root, "total",     0);

            bool hasNext = (pageSize > 0 && total > 0)
                ? page * pageSize < total
                : novels.Count >= 20;

            return new ListingPage(novels, hasNext, page);
        }
        catch (Exception ex)
        {
            ShukaDiagnostics.Swallowed("Ishuku.ParseListing", ex);
            return new ListingPage(novels, false, 1);
        }
    }

    private static string? GetStringOrNull(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int GetIntOrDefault(JsonElement obj, string name, int fallback) =>
        obj.TryGetProperty(name, out var prop) &&
        prop.ValueKind == JsonValueKind.Number &&
        prop.TryGetInt32(out int value)
            ? value
            : fallback;
}
