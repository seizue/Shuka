using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for danmei.com (耽美.com) — a Nuxt SSR/SPA Chinese web-novel site.
///
/// Accepted index URL formats:
///   https://m.danmei.com/book/{bookId}        (book page)
///   https://m.danmei.com/book/{bookId}/{n}    (chapter page → normalised to the book page)
///
/// Chapter list: https://m.danmei.com/chapterMenu?id={bookId}
///   SSR anchors <c>href="/book/{bookId}/{n}"</c> wrapping a
///   <c>&lt;div class="chapter-name"&gt;N. Title&lt;/div&gt;</c>.
///
/// The chapter page itself only carries an SEO excerpt, not the full text. The text comes from a
/// JSON POST to https://api.danmei.com/h5/book/getChapter with
/// <c>{"bookId":"…","chapterId":"…"}</c>. Only free chapters return content; VIP chapters are
/// device-DRM protected and come back empty (isVip=true, hasAuth=false), so the download stops at
/// the first locked chapter (<see cref="StopOnFirstLockedChapter"/>).
/// </summary>
public class DanmeiAdapter : ISiteAdapter
{
    private const string Host    = "https://m.danmei.com";
    private const string ApiHost = "https://api.danmei.com";

    // og:image is the site's own logo, not the book cover — never use it.
    private const string SiteLogo = "https://m.danmei.com/brand/danmei/logo.png";

    public string SiteName               => "danmei.com";
    public bool   RequiresCfBypass       => false;
    public bool   StopOnFirstLockedChapter => true;

    public bool Matches(string url) =>
        url.Contains("danmei.com", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;

        // Chapter page /book/{bookId}/{n} → book page /book/{bookId}
        var chapterM = Regex.Match(url, @"^https?://m\.danmei\.com/book/(\d+)/\d+(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success) return $"{Host}/book/{chapterM.Groups[1].Value}";

        // Canonical book page
        var bookM = Regex.Match(url, @"^https?://m\.danmei\.com/book/(\d+)(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (bookM.Success) return $"{Host}/book/{bookM.Groups[1].Value}";

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string bookId = Regex.Match(indexUrl, @"/book/(\d+)",
            RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value;

        // Title/author live in the Nuxt payload's bookDetail: {…,name:"…",authorId:…,author:"…",…}
        string title  = FirstGroup(html, @"\bbookDetail:\{[^{}]*?\bname:""([^""]+)""");
        string author = FirstGroup(html, @"\bbookDetail:\{[^{}]*?\bauthor:""([^""]+)""");

        // Fallback: og:title is 《Title》Author_category_status_線上看
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(author))
        {
            var og = Regex.Match(AdapterHelpers.ExtractMetaContent(html, "og:title") ?? "",
                @"^《([^》]+)》([^_]+)_",
                RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (og.Success)
            {
                if (string.IsNullOrWhiteSpace(title))  title  = og.Groups[1].Value.Trim();
                if (string.IsNullOrWhiteSpace(author)) author = og.Groups[2].Value.Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(title))  title  = "Unknown";
        if (string.IsNullOrWhiteSpace(author)) author = "Unknown";

        // Cover: the <link rel="preload" as="image"> points at the book cover (og:image is the logo).
        string? cover = ExtractPreloadImage(html);
        if (cover == SiteLogo || string.IsNullOrWhiteSpace(cover)) cover = null;

        // The book page only previews a handful of chapters; the full list is served by chapterMenu.
        var chapters = ParseChapterList(html, indexUrl);
        string chapterListUrl = string.IsNullOrEmpty(bookId) ? "" : $"{Host}/chapterMenu?id={bookId}";

        return new IndexInfo(title, author, chapters, cover,
            ChapterListUrl: string.IsNullOrEmpty(chapterListUrl) ? null : chapterListUrl);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        string bookId = FirstGroup(listUrl, @"[?&]id=(\d+)");
        if (string.IsNullOrEmpty(bookId)) bookId = FirstGroup(listUrl, @"/book/(\d+)");

        var anchors = Regex.Matches(html,
            @"<a\b[^>]*href=[""'](?:https?://m\.danmei\.com)?/book/(\d+)/(\d+)[""'][^>]*>([\s\S]*?)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var list = new List<(string BookId, int N, string Title)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match m in anchors)
        {
            string aBookId = m.Groups[1].Value;
            if (!int.TryParse(m.Groups[2].Value, out int n)) continue;
            if (!seen.Add($"{aBookId}:{n}")) continue;

            string inner = m.Groups[3].Value;
            // chapterMenu uses <div class="chapter-name">; the book-page preview uses
            // <span class="chapterName">. Try both before falling back to the anchor's own text.
            string name = FirstGroup(inner, @"class=[""'][^""']*chapter-name[^""']*[""'][^>]*>([^<]*)<");
            if (string.IsNullOrWhiteSpace(name))
                name = FirstGroup(inner, @"class=[""'][^""']*chapterName[^""']*[""'][^>]*>([^<]*)<");
            if (string.IsNullOrWhiteSpace(name))
                name = StripTags(inner);
            name = System.Net.WebUtility.HtmlDecode(name.Trim());

            list.Add((string.IsNullOrEmpty(bookId) ? aBookId : bookId, n, name));
        }

        return list
            .OrderBy(x => x.N)
            .Select(x => new ChapterRef(
                $"{Host}/book/{x.BookId}/{x.N}",
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {x.N}" : x.Title))
            .ToList();
    }

    public async Task<string?> FetchChapterBodyAsync(IBrowserFetcher fetcher, ChapterRef chapter,
        Action<string>? log, CancellationToken ct)
    {
        // Only fetchers that can POST a JSON body can reach the chapter-text API. When the
        // fetcher cannot, fall back to the default GET (which only yields the SEO excerpt).
        if (fetcher is not IPostFetcher post) return null;

        var m = Regex.Match(chapter.Url, @"/book/(\d+)/(\d+)",
            RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (!m.Success) return null;

        string body = $"{{\"bookId\":\"{m.Groups[1].Value}\",\"chapterId\":\"{m.Groups[2].Value}\"}}";
        return await post.FetchPostAsync($"{ApiHost}/h5/book/getChapter", body, "application/json", log, ct);
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        JsonDocument doc;
        try { doc = JsonDocument.Parse(html); }
        catch (JsonException) { return []; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object)
                return [];

            // VIP chapters come back with content stripped and isVip/hasAuth flags set — treat
            // them as locked (empty) so the download stops at the paywall.
            bool isVip   = data.TryGetProperty("isVip",   out var vip)  && vip.ValueKind  == JsonValueKind.True;
            bool hasAuth = data.TryGetProperty("hasAuth", out var auth) && auth.ValueKind == JsonValueKind.True;
            if (isVip || !hasAuth) return [];

            if (!data.TryGetProperty("content", out var contentEl) || contentEl.ValueKind != JsonValueKind.String)
                return [];

            string content = contentEl.GetString() ?? "";
            if (string.IsNullOrWhiteSpace(content)) return [];

            return content
                .Replace("\r\n", "\n").Replace('\r', '\n')
                .Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .ToList();
        }
    }

    private static string ExtractPreloadImage(string html)
    {
        var m = Regex.Match(html, @"<link[^>]*\bas=[""']image[""'][^>]*\bhref=[""']([^""']+)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!m.Success)
            m = Regex.Match(html, @"<link[^>]*\bhref=[""']([^""']+)[""'][^>]*\bas=[""']image[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static string FirstGroup(string input, string pattern)
    {
        var m = Regex.Match(input, pattern, RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return m.Success ? m.Groups[1].Value : "";
    }

    private static string StripTags(string html) =>
        Regex.Replace(html, @"<[^>]+>", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
}
