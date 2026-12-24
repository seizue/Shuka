using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for arcis.fun — a translated English web-novel site.
///
/// Like <see cref="ArcisAdapter"/>, the listing comes from the site's Sanity.io backend
/// rather than HTML: each URL below is the GROQ query the site itself runs in
/// <c>index.html</c>, wrapped as a Sanity API request. <see cref="ParseListing"/> parses
/// the JSON response.
/// </summary>
public class ArcisBrowse : IBrowsableAdapter
{
    public string SiteName         => "arcis.fun";
    public string Description      => "English web novels · Translated";
    public string IconGlyph        => "\uE894"; // language
    public bool   RequiresCfBypass => false;

    private const int PageSize = 20;

    // Common projection: the fields shown on a listing card, plus the newest chapter number.
    private const string Projection =
        "{_id,title,genre,author,\"coverImage\":coverImage,\"description\":description," +
        "\"latestChapter\":*[_type == \"chapter\" && novel._ref == ^._id]|order(chapterNumber desc)[0].chapterNumber," +
        "\"updatedAt\":*[_type == \"chapter\" && novel._ref == ^._id]|order(_updatedAt desc)[0]._updatedAt}";

    public string HomeUrl => "https://arcis.fun/index.html";

    public string GetRecentUrl(int page = 1) =>
        ArcisAdapter.BuildQueryUrl($"{ListQuery()} | order(updatedAt desc) {Slice(page)}");

    public string GetPopularUrl(int page = 1) =>
        ArcisAdapter.BuildQueryUrl($"{ListQuery()} | order(latestChapter desc) {Slice(page)}");

    public string GetSearchUrl(string query, int page = 1) =>
        ArcisAdapter.BuildQueryUrl(
            $"{SearchQuery()} | order(_createdAt desc) {Slice(page)}",
            ("$q", $"*{query}*"));

    private static string ListQuery()   => $"*[_type == \"novel\"] {Projection}";
    private static string SearchQuery() => $"*[_type == \"novel\" && title match $q] {Projection}";

    private static string Slice(int page)
    {
        if (page < 1) page = 1;
        int start = (page - 1) * PageSize;
        return $"[{start}...{start + PageSize}]";
    }

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        int currentPage = ParseCurrentPage(pageUrl);

        if (!ArcisAdapter.TryParseJson(html, out var root) ||
            !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return new ListingPage(novels, false, currentPage);

        foreach (var novel in result.EnumerateArray())
        {
            if (novel.ValueKind != JsonValueKind.Object) continue;

            string id    = ArcisAdapter.GetString(novel, "_id", "");
            string title = ArcisAdapter.GetString(novel, "title", "");
            if (string.IsNullOrEmpty(id) || string.IsNullOrWhiteSpace(title)) continue;

            string author      = ArcisAdapter.GetString(novel, "author", "");
            string genre       = ArcisAdapter.GetString(novel, "genre", "");
            string description = ArcisAdapter.GetString(novel, "description", "");

            int? chapterCount = novel.TryGetProperty("latestChapter", out var lc) &&
                                lc.ValueKind == JsonValueKind.Number &&
                                lc.TryGetInt32(out int n)
                ? n
                : null;

            novels.Add(new NovelEntry(
                title,
                string.IsNullOrWhiteSpace(author)      ? null : author,
                ArcisAdapter.NovelPageUrl(id),
                ArcisAdapter.BuildCoverUrl(novel),
                string.IsNullOrWhiteSpace(description) ? null : description,
                string.IsNullOrWhiteSpace(genre)       ? null : genre,
                chapterCount,
                chapterCount.HasValue ? $"{chapterCount} ch" : null));
        }

        return new ListingPage(novels, novels.Count >= PageSize, currentPage);
    }

    /// <summary>Recovers the requested page from the <c>[start...end]</c> slice embedded in the query URL.</summary>
    private static int ParseCurrentPage(string pageUrl)
    {
        var m = Regex.Match(Uri.UnescapeDataString(pageUrl), @"\[(\d+)\.\.\.\d+\]",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (m.Success && int.TryParse(m.Groups[1].Value, out int start) && start > 0)
            return start / PageSize + 1;
        return 1;
    }
}
