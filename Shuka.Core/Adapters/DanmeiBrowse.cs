using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for danmei.com (耽美.com).
///
/// The Nuxt SPA renders its listings server-side, which is what this adapter parses:
///   Recent:  https://m.danmei.com/       → card grid (href="/book/{id}", class="bookCoverLink")
///   Popular: https://m.danmei.com/rank   → ranked rows (class="buttonC ds-book-row-button")
///
/// Search is client-side only (/search?keyword= renders no server-side book links), so the search
/// URL yields no parseable results rather than 404-ing. No Cloudflare protection.
/// </summary>
public class DanmeiBrowse : IBrowsableAdapter
{
    private const string Host = "https://m.danmei.com";

    public string SiteName         => "danmei.com";
    public string Description      => "Chinese BL novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    public string HomeUrl => $"{Host}/";

    // The home grid and the ranking list are both single server-rendered pages (infinite scroll
    // beyond the first batch is client-side), so paging collapses to page 1.
    public string GetRecentUrl(int page = 1)  => $"{Host}/";
    public string GetPopularUrl(int page = 1) => $"{Host}/rank";

    public string GetSearchUrl(string query, int page = 1) =>
        $"{Host}/search?keyword={Uri.EscapeDataString(query)}";

    public IReadOnlyList<SourceFilter>? Filters =>
    [
        new("Recently Updated", _ => $"{Host}/"),
        new("Ranking",          _ => $"{Host}/rank"),
    ];

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var linkRe = new Regex(
            @"<a\b[^>]*href=[""'](?:https?://m\.danmei\.com)?/book/(\d+)[""'][^>]*>([\s\S]*?)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        foreach (Match m in linkRe.Matches(html))
        {
            string bookId   = m.Groups[1].Value;
            string inner    = m.Groups[2].Value;
            if (!seen.Add(bookId)) continue;

            // Title: ranked rows carry a title div; home cards only carry it in the img alt.
            string title = FirstGroup(inner, @"class=[""'][^""']*item-right-top-title[^""']*[""'][^>]*>([^<]+)<");
            if (string.IsNullOrWhiteSpace(title))
                title = FirstGroup(inner, @"<img[^>]*\balt=[""']([^""']+)[""']");
            title = System.Net.WebUtility.HtmlDecode(title.Trim());
            if (string.IsNullOrWhiteSpace(title)) continue;

            string? author = FirstGroup(inner, @"class=[""'][^""']*item-right-top-author[^""']*[""'][^>]*>([^<]+)<").Trim();
            if (author.Length == 0) author = null;

            string? desc = FirstGroup(inner, @"class=[""'][^""']*item-right-center[^""']*[""'][^>]*>([^<]+)<").Trim();
            if (desc.Length == 0) desc = null;

            string? cover = FirstGroup(inner, @"<img[^>]*\bsrc=[""']([^""']+)[""']");
            if (cover.Length > 0) cover = AdapterHelpers.ResolveUrl($"{Host}/", cover);
            else cover = null;

            var tags = Regex.Matches(inner, @"class=[""'][^""']*item-tags[^""']*[""'][^>]*>([^<]+)<",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            string? tagText = tags.Count == 0
                ? null
                : string.Join(", ", tags.Select(t => System.Net.WebUtility.HtmlDecode(t.Groups[1].Value.Trim()))
                                        .Where(t => t.Length > 0));

            novels.Add(new NovelEntry(
                Title:        title,
                Author:       author,
                Url:          $"{Host}/book/{bookId}",
                CoverUrl:     cover,
                Description:  desc,
                Tags:         tagText));
        }

        // Both listings are single pages — no server-side pagination.
        return new ListingPage(novels, false, 1);
    }

    private static string FirstGroup(string input, string pattern)
    {
        var m = Regex.Match(input, pattern, RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return m.Success ? m.Groups[1].Value : "";
    }
}
