using System.Text.Json;

namespace Shuka.Core.Adapters;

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
