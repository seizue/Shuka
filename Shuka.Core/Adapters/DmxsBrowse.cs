using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for dmxs.org (耽美小说).
///
/// Recent:  https://www.dmxs.org/news_last/                    (page 1)
///          https://www.dmxs.org/news_last/index_{page}.html   (page 2+)
/// Popular: https://www.dmxs.org/  (homepage hot section — popular requires login, use homepage)
/// Search:  https://www.dmxs.org/e/search/indexsearch.php?keyboard={query}&amp;show=title&amp;classid=0&amp;page={page}  (ECMS, GBK-encoded)
///
/// Book URLs: https://www.dmxs.org/{category}/{id}.html
/// No Cloudflare protection.
/// </summary>
public class DmxsBrowse : IBrowsableAdapter
{
    public string SiteName => "dmxs.org";
    public string Description => "Chinese novels";
    public string IconGlyph => "\uE894"; // language (globe)
    public bool RequiresCfBypass => false;

    public string GetRecentUrl(int page = 1) =>
        page == 1
            ? "https://www.dmxs.org/news_last/"
            : $"https://www.dmxs.org/news_last/index_{page}.html";

    public string GetPopularUrl(int page = 1) =>
        // Homepage shows hot section; no paginated popular without login
        "https://www.dmxs.org/";

    public static readonly IReadOnlyList<BrowseFilterOption> BrowseOptions =
    [
        new("news_last",  "Recent Updates"),
        new("hot",        "Homepage Hot"),
        new("HighRating", "High Rating"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> CategoryOptions =
    [
        new("book", "Modern (近代现代)"),
        new("gdjk", "Ancient (古代架空)"),
        new("cycs", "Transmigration & Rebirth (穿越重生)"),
        new("xhly", "Fantasy & Supernatural (玄幻灵异)"),
        new("wyjj", "Gaming & Esports (网游竞技)"),
        new("tlxy", "Mystery & Suspense (推理悬疑)"),
        new("BLTR", "BL Fanfic (BL同人)"),
        new("GLBH", "GL / Baihe (GL百合)"),
        new("wucp", "No CP (无CP向)"),
    ];

    public static string BuildUrlForKey(string key, int page = 1)
    {
        if (page < 1) page = 1;
        string k = string.IsNullOrWhiteSpace(key) ? "news_last" : key.Trim().Trim('/');
        if (string.Equals(k, "hot", StringComparison.OrdinalIgnoreCase))
            return "https://www.dmxs.org/";

        return page == 1
            ? $"https://www.dmxs.org/{k}/"
            : $"https://www.dmxs.org/{k}/index_{page}.html";
    }

    public IReadOnlyList<SourceFilter>? Filters => _filters;
    private static readonly SourceFilter[] _filters =
    [
        new SourceFilter("Recent",      page => BuildUrlForKey("news_last", page)),
        new SourceFilter("Popular",     page => BuildUrlForKey("hot", page)),
        new SourceFilter("High Rating", page => BuildUrlForKey("HighRating", page)),
        new SourceFilter("Modern",      page => BuildUrlForKey("book", page)),
        new SourceFilter("Ancient",     page => BuildUrlForKey("gdjk", page)),
        new SourceFilter("Rebirth",     page => BuildUrlForKey("cycs", page)),
        new SourceFilter("Fantasy",     page => BuildUrlForKey("xhly", page)),
        new SourceFilter("Gaming",      page => BuildUrlForKey("wyjj", page)),
        new SourceFilter("Mystery",     page => BuildUrlForKey("tlxy", page)),
        new SourceFilter("BL",          page => BuildUrlForKey("BLTR", page)),
        new SourceFilter("GL",          page => BuildUrlForKey("GLBH", page)),
        new SourceFilter("No CP",       page => BuildUrlForKey("wucp", page)),
    ];

    public string GetSearchUrl(string query, int page = 1) =>
        $"https://www.dmxs.org/e/search/indexsearch.php?keyboard={AdapterHelpers.EncodeGbkFormValue(query)}&show=title&classid=0&page={page}";

    public (string postBody, string charset)? GetSearchPostBody(string query, int page = 1)
    {
        // dmxs.org uses ECMS which requires a GBK-encoded POST to its search endpoint.
        string encodedQuery = AdapterHelpers.EncodeGbkFormValue(query);
        string body = $"keyboard={encodedQuery}&show=title&classid=0";
        return (body, "gb2312");
    }

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // dmxs book URLs: /{category}/{numericId}.html
        // e.g. /book/23204.html  /cycs/23202.html  /gdjk/23200.html
        // The recent page wraps each entry in a block with title, author, size, date, description.
        // Pattern: href="/{category}/{id}.html" followed by title text

        // Try structured article/entry blocks first (recent page format)
        var blockPattern = new Regex(
            @"<a\s+href=[""']((?:https?://(?:www\.)?dmxs\.org)?/[a-zA-Z]+/(\d+)\.html)[""'][^>]*>([\s\S]*?)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        foreach (Match m in blockPattern.Matches(html))
        {
            string href = m.Groups[1].Value;
            string bookId = m.Groups[2].Value;
            string inner = m.Groups[3].Value;

            // Skip navigation/category links (no numeric ID)
            if (string.IsNullOrEmpty(bookId)) continue;
            // Skip pagination links
            if (href.Contains("index_")) continue;

            string url = href.StartsWith("http")
                ? href
                : "https://www.dmxs.org" + href;

            if (!seen.Add(bookId)) continue;

            // Title: strip HTML tags from link inner text
            string title = Regex.Replace(inner, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
            title = System.Net.WebUtility.HtmlDecode(title);

            // The recent page format is: "Title 作者：AuthorName [date]"
            // Extract author from title string if present
            string? author = null;
            var authInTitle = Regex.Match(title, @"\s+作者[：:]\s*([^\s\[【]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (authInTitle.Success)
            {
                author = authInTitle.Groups[1].Value.Trim();
                title = title[..authInTitle.Index].Trim();
            }

            // Strip trailing date/size noise like "[05-08]" or "2026-05-08"
            title = Regex.Replace(title, @"\s*[\[\(（【]\d{2,4}[-/]\d{2}[-/]?\d{0,2}[\]\)）】]?\s*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();

            if (title.Length < 2) continue;

            // Fallback: try author/chapter meta from nearby text in the source html.
            int winStart = Math.Max(0, m.Index - 400);
            int winLen = Math.Min(html.Length - winStart, 900);
            string window = html.Substring(winStart, winLen);

            if (string.IsNullOrWhiteSpace(author))
            {
                var authNearby = Regex.Match(window, @"作者[：:]\s*([^\s<,，\n]{1,30})", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (authNearby.Success) author = authNearby.Groups[1].Value.Trim();
            }

            var chapterMeta = ExtractChapterMeta(window);

            novels.Add(new NovelEntry(title, author, url, null, null, null, chapterMeta.count, chapterMeta.text));
        }

        // Fallback: scan for any /{category}/{id}.html links with adjacent text
        if (novels.Count == 0)
        {
            var linkPattern = new Regex(
                @"href=[""'](?:https?://(?:www\.)?dmxs\.org)?(/[a-zA-Z]+/(\d+)\.html)[""'][^>]*>\s*([^<]{2,80})\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            foreach (Match m in linkPattern.Matches(html))
            {
                string bookId = m.Groups[2].Value;
                if (!seen.Add(bookId)) continue;
                string title = System.Net.WebUtility.HtmlDecode(m.Groups[3].Value.Trim());
                if (title.Length < 2) continue;
                string url = "https://www.dmxs.org" + m.Groups[1].Value;
                novels.Add(new NovelEntry(title, null, url, null, null, null));
            }
        }

        // Pagination: recent pages use index_{page}.html
        bool hasNext = html.Contains("下一页") ||
                       Regex.IsMatch(html, @"index_\d+\.html", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"index_(\d+)\.html$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    private static (int? count, string? text) ExtractChapterMeta(string sample)
    {
        if (string.IsNullOrWhiteSpace(sample))
            return (null, null);

        var cn = Regex.Match(sample, @"(?:共|总)?\s*([0-9]{1,5})\s*章", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (cn.Success && int.TryParse(cn.Groups[1].Value, out int cnCount))
            return (cnCount, $"{cnCount} chapters");

        return (null, null);
    }
}
