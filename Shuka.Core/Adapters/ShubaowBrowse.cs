using System.Text;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for shubaow.net (书宝网).
///
/// Browse listings use tables:
///   Rankings:   /top/{type}/    and /top/{type}/{page}.html
///   Categories: /list/{id}.html and /list/{id}/{page}.html
/// Search:      /modules/article/search.php via GBK-encoded POST/GET
/// </summary>
public class ShubaowBrowse : IBrowsableAdapter
{
    public string SiteName => "shubaow.net";
    public string Description => "Chinese novels";
    public string IconGlyph => "\uE894"; // globe icon
    public bool RequiresCfBypass => true;

    public string HomeUrl => "https://www.shubaow.net/top/monthvisit/";

    public string GetRecentUrl(int page = 1) =>
        page == 1
            ? "https://www.shubaow.net/top/postdate/"
            : $"https://www.shubaow.net/top/postdate/{page}.html";

    public string GetPopularUrl(int page = 1) =>
        page == 1
            ? "https://www.shubaow.net/top/monthvisit/"
            : $"https://www.shubaow.net/top/monthvisit/{page}.html";

    public string GetSearchUrl(string query, int page = 1) =>
        $"https://www.shubaow.net/modules/article/search.php?searchkey={UrlEncodeGbk(query)}&page={page}";

    public (string postBody, string charset)? GetSearchPostBody(string query, int page = 1)
    {
        string encoded = UrlEncodeGbk(query);
        return ($"searchkey={encoded}", "gbk");
    }

    public static readonly IReadOnlyList<BrowseFilterOption> RankingOptions =
    [
        new("top/monthvisit", "Monthly Views"),
        new("top/monthvote",  "Monthly Recs"),
        new("top/weekvisit",  "Weekly Views"),
        new("top/weekvote",   "Weekly Recs"),
        new("top/allvisit",   "All-Time Views"),
        new("top/allvote",    "All-Time Recs"),
        new("top/goodnum",    "Top Favorites"),
        new("top/toptime",    "Site Recs"),
        new("top/size",       "Word Count"),
        new("top/lastupdate", "Recent Updates"),
        new("top/postdate",   "New Releases"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> CategoryOptions =
    [
        new("list/1", "Romance"),
        new("list/2", "BL / Danmei"),
        new("list/3", "GL / Baihe"),
        new("list/4", "Others"),
    ];

    public static string BuildUrlForKey(string key, int page = 1)
    {
        if (page < 1) page = 1;
        string k = string.IsNullOrWhiteSpace(key) ? "top/postdate" : key.Trim().Trim('/');
        if (k.StartsWith("list/", StringComparison.OrdinalIgnoreCase))
        {
            return page == 1
                ? $"https://www.shubaow.net/{k}.html"
                : $"https://www.shubaow.net/{k}/{page}.html";
        }

        return page == 1
            ? $"https://www.shubaow.net/{k}/"
            : $"https://www.shubaow.net/{k}/{page}.html";
    }

    public IReadOnlyList<SourceFilter>? Filters => new SourceFilter[]
    {
        new("Monthly Views",  page => BuildUrlForKey("top/monthvisit", page)),
        new("Monthly Recs",   page => BuildUrlForKey("top/monthvote", page)),
        new("Weekly Views",   page => BuildUrlForKey("top/weekvisit", page)),
        new("Weekly Recs",    page => BuildUrlForKey("top/weekvote", page)),
        new("All-Time Views", page => BuildUrlForKey("top/allvisit", page)),
        new("All-Time Recs",  page => BuildUrlForKey("top/allvote", page)),
        new("Top Favorites",  page => BuildUrlForKey("top/goodnum", page)),
        new("Site Recs",      page => BuildUrlForKey("top/toptime", page)),
        new("Word Count",     page => BuildUrlForKey("top/size", page)),
        new("Recent Updates", page => BuildUrlForKey("top/lastupdate", page)),
        new("New Releases",   page => BuildUrlForKey("top/postdate", page)),
        new("Romance",        page => BuildUrlForKey("list/1", page)),
        new("BL / Danmei",    page => BuildUrlForKey("list/2", page)),
        new("GL / Baihe",     page => BuildUrlForKey("list/3", page)),
        new("Others",         page => BuildUrlForKey("list/4", page)),
    };

    public ListingPage ParseListing(string html, string pageUrl)
    {
        if (CloudflareHelper.IsChallenge(html))
            throw new CloudflareExpiredException("shubaow.net");

        var novels = new List<NovelEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Pattern 1: Table row listings (ranking, category lists, search results)
        var rowPattern = new Regex(
            @"<tr[^>]*>([\s\S]*?)</tr>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        foreach (Match row in rowPattern.Matches(html))
        {
            string content = row.Groups[1].Value;

            var linkM = Regex.Match(content,
                @"href=[""'](?:https?://(?:www\.)?shubaow\.net)?/book/(\d+)\.html[""'][^>]*>\s*([^<]{2,120})\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!linkM.Success) continue;

            string bookId = linkM.Groups[1].Value;
            if (!seen.Add(bookId)) continue;

            string title = System.Net.WebUtility.HtmlDecode(linkM.Groups[2].Value.Trim());
            if (string.IsNullOrWhiteSpace(title) || title.Length < 2) continue;

            string url = $"https://www.shubaow.net/book/{bookId}.html";

            // Author
            string? author = null;
            var authM = Regex.Match(content, @"<td[^>]*class=[""'][^""']*text-muted[^""']*[""'][^>]*>\s*([^<]{1,40})\s*</td>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!authM.Success)
                authM = Regex.Match(content, @"作者[：:]\s*([^\s<,\n]{1,30})", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (authM.Success) author = authM.Groups[1].Value.Trim();

            // Latest chapter
            string? latestCh = null;
            var chM = Regex.Match(content, @"href=[""'][^""']*/book/\d+/\d+\.html[""'][^>]*>\s*([^<]+)\s*</a>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (chM.Success) latestCh = System.Net.WebUtility.HtmlDecode(chM.Groups[1].Value.Trim());

            novels.Add(new NovelEntry(title, author, url, null, null, null, null, latestCh));
        }

        // Fallback: Direct book link scan
        if (novels.Count == 0)
        {
            var linkFallback = new Regex(
                @"href=[""'](?:https?://(?:www\.)?shubaow\.net)?/book/(\d+)\.html[""'][^>]*>\s*([^<]{2,120})\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            foreach (Match m in linkFallback.Matches(html))
            {
                string bookId = m.Groups[1].Value;
                if (!seen.Add(bookId)) continue;

                string title = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim());
                if (title.Length < 2) continue;

                novels.Add(new NovelEntry(title, null, $"https://www.shubaow.net/book/{bookId}.html", null, null, null));
            }
        }

        // Determine current page and hasNext
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"/(\d+)\.html$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        bool hasNext = html.Contains("下一页") || html.Contains("next", StringComparison.OrdinalIgnoreCase) ||
                       Regex.IsMatch(html, @"href=[""'][^""']*/" + (currentPage + 1) + @"\.html[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    private static string UrlEncodeGbk(string text)
    {
        byte[] bytes = Encoding.GetEncoding("gbk").GetBytes(text);
        return string.Concat(bytes.Select(b => $"%{b:X2}"));
    }
}
