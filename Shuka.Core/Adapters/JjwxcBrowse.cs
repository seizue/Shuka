using System.Net;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/search support for JJWXC (晋江文学城) via <c>bookbase.php</c>.
/// Defaults to <c>mainview3=3</c> (Seme / 主攻), supports multi-group checkable filters,
/// resolves cover URLs from <c>novelimage.php</c>, and translates tags/genres to English.
/// </summary>
public class JjwxcBrowse : IBrowsableAdapter
{
    private const string Host = "https://www.jjwxc.net";
    private const string CoverHost = "https://i9-static.jjwxc.net";

    private static readonly SemaphoreSlim LiveTagsLock = new(1, 1);
    private static volatile IReadOnlyList<JjwxcTagItem>? _cachedLiveTags;

    public string SiteName         => "jjwxc.net";
    public string Description      => "JJWXC novels · Seme (主攻) default & filters";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    public string HomeUrl => BuildBookbaseUrl(query: "", sortType: 2, page: 1);

    public string GetRecentUrl(int page = 1)  => BuildBookbaseUrl(query: "", sortType: 1, page: page);
    public string GetPopularUrl(int page = 1) => BuildBookbaseUrl(query: "", sortType: 2, page: page);
    public string GetSearchUrl(string query, int page = 1) => BuildBookbaseUrl(query, sortType: 2, page: page);

    public IReadOnlyList<SourceFilter>? Filters =>
    [
        new("Top Score",        page => BuildBookbaseUrl("", sortType: 2, page: page)),
        new("Collections",      page => BuildBookbaseUrl("", sortType: 4, page: page)),
        new("Recently Updated", page => BuildBookbaseUrl("", sortType: 1, page: page)),
        new("Newest",           page => BuildBookbaseUrl("", sortType: 3, page: page)),
        new("Completed Top",    page => BuildBookbaseUrl("", sortType: 10, page: page, isFinish: 2)),
        new("Word Count",       page => BuildBookbaseUrl("", sortType: 5, page: page)),
        new("Modern",           page => BuildBookbaseUrl("", sortType: 2, page: page, eraParam: "sd1=1")),
        new("Ancient",          page => BuildBookbaseUrl("", sortType: 2, page: page, eraParam: "sd2=2")),
        new("Historical",       page => BuildBookbaseUrl("", sortType: 2, page: page, eraParam: "sd4=4")),
        new("Future / Sci-Fi",  page => BuildBookbaseUrl("", sortType: 2, page: page, eraParam: "sd5=5")),
    ];

    public static string BuildFilterUrl(JjwxcFilterState filter, string? query = null, int page = 1)
        => filter.BuildUrl(query, page);

    public static string BuildCoverUrl(string novelId)
        => $"{CoverHost}/novelimage.php?novelid={novelId}";

    private static string BuildBookbaseUrl(
        string query,
        int sortType,
        int page,
        int isFinish = 0,
        string eraParam = "sd0=0")
    {
        int safePage = Math.Max(1, page);
        string trimmed = query?.Trim() ?? "";
        string encodedKw = string.IsNullOrEmpty(trimmed)
            ? ""
            : AdapterHelpers.EncodeGbkFormValue(trimmed);

        return $"{Host}/bookbase.php?fw0=0&fbsj=0&yc0=0&xx0=0&mainview3=3&{eraParam}&lx0=0&fg0=0" +
               $"&sortType={sortType}&collectiontypes=ors&isfinish={isFinish}&searchkeywords={encodedKw}&page={safePage}";
    }

    /// <summary>
    /// Fetches and caches JJWXC's official tag list from <c>getattrib.php</c> with English
    /// translations, falling back to <see cref="JjwxcTagCatalog.BuiltInTags"/> on network failure.
    /// </summary>
    public static async Task<IReadOnlyList<JjwxcTagItem>> FetchLiveTagsAsync(CancellationToken ct = default)
    {
        if (_cachedLiveTags is { Count: > 0 } cached)
            return cached;

        await LiveTagsLock.WaitAsync(ct);
        try
        {
            if (_cachedLiveTags is { Count: > 0 } cachedAfterLock)
                return cachedAfterLock;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Referer", $"{Host}/bookbase.php");

            string jsonp = await http.GetStringAsync(JjwxcTagCatalog.LiveTagsEndpoint, ct);
            var parsed = JjwxcTagCatalog.ParseLiveTagsJsonP(jsonp);
            if (parsed.Count > 0)
            {
                _cachedLiveTags = parsed;
                return parsed;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ShukaDiagnostics.Swallowed("JjwxcBrowse.FetchLiveTags", ex);
        }
        finally
        {
            LiveTagsLock.Release();
        }

        return JjwxcTagCatalog.BuiltInTags;
    }

    /// <summary>
    /// Cleans a JJWXC title for mirror-source searching by removing surrounding 《》 brackets
    /// and trailing/inline tag suffixes such as [快穿] or ［重生］, falling back to the
    /// original title if stripping would leave an empty string.
    /// </summary>
    public static string ExtractMirrorSearchTitle(string? jjwxcTitle)
    {
        if (string.IsNullOrWhiteSpace(jjwxcTitle))
            return "";

        string cleaned = WebUtility.HtmlDecode(jjwxcTitle).Trim();
        cleaned = Regex.Replace(cleaned, @"[《》]", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        cleaned = Regex.Replace(cleaned, @"\s*[\[［【][^\]］】]*[\]］】]\s*", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        cleaned = Regex.Replace(cleaned, @"\s+", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();

        return string.IsNullOrWhiteSpace(cleaned) ? jjwxcTitle.Trim() : cleaned;
    }

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        if (string.IsNullOrWhiteSpace(html))
            return new ListingPage(novels, false, 1);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var tableMatch = Regex.Match(
            html,
            @"<table[^>]*class=[""'][^""']*\bcytable\b[^""']*[""'][^>]*>([\s\S]*?)</table>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        string scopeHtml = tableMatch.Success ? tableMatch.Groups[1].Value : html;
        var rowMatches = Regex.Matches(
            scopeHtml,
            @"<tr[^>]*>([\s\S]*?)</tr>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        foreach (Match rowMatch in rowMatches)
        {
            string rowHtml = rowMatch.Groups[1].Value;
            if (rowHtml.Contains("class=\"sptd\"", StringComparison.OrdinalIgnoreCase) ||
                rowHtml.Contains("class='sptd'", StringComparison.OrdinalIgnoreCase))
                continue;

            var cells = Regex.Matches(
                rowHtml,
                @"<td\b[^>]*>([\s\S]*?)</td>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (cells.Count < 2)
                continue;

            string authorCell = cells[0].Groups[1].Value;
            string bookCell = cells[1].Groups[1].Value;

            var bookMatch = Regex.Match(
                bookCell,
                @"<a\b([^>]*)href=[""']([^""']*onebook\.php\?novelid=(\d+)[^""']*)[""']([^>]*)>([\s\S]*?)</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (!bookMatch.Success)
                continue;

            string novelId = bookMatch.Groups[3].Value;
            string novelUrl = $"{Host}/onebook.php?novelid={novelId}";
            if (!seen.Add(novelUrl))
                continue;

            string title = StripTagsAndDecode(bookMatch.Groups[5].Value);
            if (string.IsNullOrWhiteSpace(title))
                continue;

            string attrBlob = bookMatch.Groups[1].Value + " " + bookMatch.Groups[4].Value;
            string? titleAttr = ExtractAttr(attrBlob, "title");
            var (blurb, attrTags) = ParseTitleAttribute(titleAttr);

            string? author = null;
            var authorMatch = Regex.Match(
                authorCell,
                @"<a\b[^>]*>([\s\S]*?)</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (authorMatch.Success)
                author = StripTagsAndDecode(authorMatch.Groups[1].Value);
            else
                author = StripTagsAndDecode(authorCell);
            if (string.IsNullOrWhiteSpace(author))
                author = null;

            string? rawGenre = cells.Count > 2 ? StripTagsAndDecode(cells[2].Groups[1].Value) : null;
            string? rawStatus = cells.Count > 3 ? StripTagsAndDecode(cells[3].Groups[1].Value) : null;
            string? rawWords = cells.Count > 4 ? StripTagsAndDecode(cells[4].Groups[1].Value) : null;

            string? chapterText = FormatChapterSummary(JjwxcTagCatalog.TranslateStatus(rawStatus), rawWords);
            string? combinedTags = CombineEnglishTags(
                JjwxcTagCatalog.TranslateGenre(rawGenre),
                JjwxcTagCatalog.TranslateTags(attrTags));

            novels.Add(new NovelEntry(
                Title: title,
                Author: author,
                Url: novelUrl,
                CoverUrl: BuildCoverUrl(novelId),
                Description: blurb,
                Tags: combinedTags,
                ChapterText: chapterText));
        }

        int currentPage = ExtractCurrentPage(html, pageUrl);
        bool hasNext = DetectHasNextPage(html, currentPage);

        return new ListingPage(novels, hasNext, currentPage);
    }

    private static (string? Blurb, string? Tags) ParseTitleAttribute(string? rawTitleAttr)
    {
        if (string.IsNullOrWhiteSpace(rawTitleAttr))
            return (null, null);

        string decoded = WebUtility.HtmlDecode(rawTitleAttr)
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Trim();

        string? blurb = null;
        string? tags = null;

        foreach (string line in decoded.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("简介：", StringComparison.Ordinal) ||
                trimmed.StartsWith("简介:", StringComparison.Ordinal))
            {
                string val = trimmed[3..].Trim();
                if (!string.IsNullOrEmpty(val))
                    blurb = val;
            }
            else if (trimmed.StartsWith("标签：", StringComparison.Ordinal) ||
                     trimmed.StartsWith("标签:", StringComparison.Ordinal))
            {
                string val = trimmed[3..].Trim();
                if (!string.IsNullOrEmpty(val))
                    tags = val;
            }
        }

        return (blurb, tags);
    }

    private static string? CombineEnglishTags(string? genreEn, string? attrTagsEn)
    {
        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(genreEn))
            parts.Add(genreEn.Trim());
        if (!string.IsNullOrWhiteSpace(attrTagsEn))
            parts.Add(attrTagsEn.Trim());
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static string? FormatChapterSummary(string? statusEn, string? rawWords)
    {
        string? wordLabel = null;
        if (!string.IsNullOrWhiteSpace(rawWords) &&
            long.TryParse(rawWords.Replace(",", ""), out long words) &&
            words > 0)
        {
            wordLabel = words >= 1_000_000
                ? $"{words / 1_000_000.0:0.0}M chars"
                : words >= 1_000
                    ? $"{words / 1_000.0:0.#}k chars"
                    : $"{words} chars";
        }

        if (!string.IsNullOrWhiteSpace(statusEn) && !string.IsNullOrWhiteSpace(wordLabel))
            return $"{statusEn} · {wordLabel}";
        if (!string.IsNullOrWhiteSpace(statusEn))
            return statusEn;
        return wordLabel;
    }

    private static int ExtractCurrentPage(string html, string pageUrl)
    {
        var urlMatch = Regex.Match(pageUrl, @"[?&]page=(\d+)", RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (urlMatch.Success && int.TryParse(urlMatch.Groups[1].Value, out int fromUrl) && fromUrl > 0)
            return fromUrl;

        var pageAreaMatch = Regex.Match(
            html,
            @"当前为第\s*<font[^>]*>\s*(\d+)\s*</font>\s*页",
            RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (pageAreaMatch.Success && int.TryParse(pageAreaMatch.Groups[1].Value, out int fromHtml) && fromHtml > 0)
            return fromHtml;

        return 1;
    }

    private static bool DetectHasNextPage(string html, int currentPage)
    {
        var totalMatch = Regex.Match(
            html,
            @"共\s*<font[^>]*>\s*(\d+)\s*</font>\s*页",
            RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (totalMatch.Success && int.TryParse(totalMatch.Groups[1].Value, out int totalPages))
            return currentPage < totalPages;

        return html.Contains("下一页", StringComparison.Ordinal);
    }

    private static string? ExtractAttr(string attrs, string attrName)
    {
        var m = Regex.Match(
            attrs,
            $@"\b{Regex.Escape(attrName)}\s*=\s*(?:""([^""]*)""|'([^']*)')",
            RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (!m.Success) return null;
        return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
    }

    private static string StripTagsAndDecode(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        string stripped = Regex.Replace(input, @"<[^>]+>", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        stripped = WebUtility.HtmlDecode(stripped);
        return Regex.Replace(stripped, @"\s+", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
    }
}
