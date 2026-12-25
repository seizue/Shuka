using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for biquge.tw (笔趣阁).
///
/// Accepted URL formats:
///   https://www.biquge.tw/book/{bookId}.html          (book info page — title/author/cover)
///   https://www.biquge.tw/book/{bookId}/              (chapter list / TOC page)
///   https://www.biquge.tw/book/{bookId}/{chapterId}.html (chapter page)
///
/// Book info page:  <c>&lt;h1&gt;&lt;a&gt;</c> title, <c>og:novel:author</c>, <c>div.cover img</c>;
/// only the latest ~12 chapters are listed there, so the full list is fetched from the TOC page
/// (/book/{id}/) via <see cref="IndexInfo.ChapterListUrl"/>.
///
/// Chapter page: body lives in <c>&lt;div class="read-content" id="chaptercontent"&gt;</c> split
/// into <c>&lt;p&gt;</c> paragraphs.
///
/// biquge.tw is fronted by Cloudflare, so every fetch goes through the headless-browser bypass.
/// </summary>
public class BiqugeTwAdapter : ISiteAdapter
{
    private const string Host = "https://www.biquge.tw";

    public string SiteName => "biquge.tw";

    public bool RequiresCfBypass => true;

    public bool Matches(string url) =>
        url.Contains("biquge.tw", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (url.StartsWith("http://")) url = "https://" + url[7..];
        if (!url.StartsWith("http"))   url = "https://" + url;

        // Chapter URL (/book/{id}/{chId}.html or /book/{id}/{chId}_{n}.html) → book info page.
        var chapterM = Regex.Match(url,
            @"^https?://(?:www\.|m\.)?biquge\.tw/book/(\d+)/\d+(?:_\d+)?\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success)
            return $"{Host}/book/{chapterM.Groups[1].Value}.html";

        // TOC URL (/book/{id}/) → book info page.
        var tocM = Regex.Match(url,
            @"^https?://(?:www\.|m\.)?biquge\.tw/book/(\d+)/?(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (tocM.Success)
            return $"{Host}/book/{tocM.Groups[1].Value}.html";

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string bookId = Regex.Match(indexUrl, @"/book/(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value;

        string clean = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        clean = Regex.Replace(clean, @"<style[\s\S]*?</style>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // ── Title ─────────────────────────────────────────────────────────────
        string title = "";
        var h1 = Regex.Match(clean, @"<h1[^>]*>\s*(?:<a[^>]*>)?([^<]+?)(?:</a>)?\s*</h1>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (h1.Success) title = System.Net.WebUtility.HtmlDecode(h1.Groups[1].Value.Trim());

        if (string.IsNullOrWhiteSpace(title))
            title = AdapterHelpers.ExtractMetaContent(clean, "og:title") ?? "";

        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(clean, @"<title[^>]*>([^<|_–\-<]+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();

        title = Regex.Replace(title, @"\s*(最新章节|无弹窗|全文免费阅读|免费阅读|在线阅读|全文阅读).*$", "",
            RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();

        // ── Author ────────────────────────────────────────────────────────────
        string author = "Unknown";
        var ogA = AdapterHelpers.ExtractMetaContent(clean, "og:novel:author");
        if (!string.IsNullOrWhiteSpace(ogA))
        {
            author = System.Net.WebUtility.HtmlDecode(ogA);
        }
        else
        {
            var am = Regex.Match(clean, @"<i>作者[：:]</i>\s*<a[^>]*>([^<]+)</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!am.Success)
                am = Regex.Match(clean, @"作者[：:]\s*(?:<a[^>]*>)?([^\s<,，\n]{1,30})",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (am.Success) author = System.Net.WebUtility.HtmlDecode(am.Groups[1].Value.Trim());
        }

        // ── Cover ─────────────────────────────────────────────────────────────
        // The book page carries no og:image; the cover lives in <div class="cover"><img src=…>.
        string? cover = AdapterHelpers.ExtractMetaContent(html, "og:image");
        if (string.IsNullOrWhiteSpace(cover))
        {
            var cm = Regex.Match(clean,
                @"<div[^>]+class=[""']cover[""'][^>]*>\s*<img[^>]+src=[""']([^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (cm.Success) cover = cm.Groups[1].Value.Trim();
        }
        cover = NormalizeCover(cover, indexUrl);

        // ── Initial chapters (book page lists only the latest ~12) ────────────
        var chapters = ParseChapterList(html, indexUrl);

        // ── Full chapter list URL (TOC page) ──────────────────────────────────
        string? chapterListUrl = string.IsNullOrEmpty(bookId) ? null : $"{Host}/book/{bookId}/";

        return new IndexInfo(title, author, chapters, cover, ChapterListUrl: chapterListUrl);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        string bookId = Regex.Match(listUrl, @"/book/(\d+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value;

        string pattern = string.IsNullOrEmpty(bookId)
            ? @"href=[""'](?:https?://(?:www\.|m\.)?biquge\.tw)?/book/\d+/(\d+)\.html[""'][^>]*>\s*([^<]*?)\s*</a>"
            : @"href=[""'](?:https?://(?:www\.|m\.)?biquge\.tw)?/book/" + Regex.Escape(bookId) + @"/(\d+)\.html[""'][^>]*>\s*([^<]*?)\s*</a>";

        // Chapter ids are not in chapter order, so keep document order (DistinctBy preserves first).
        return Regex.Matches(html, pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout)
            .Cast<Match>()
            .Select(m => new
            {
                ChId  = m.Groups[1].Value,
                Title = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim())
            })
            .DistinctBy(x => x.ChId)
            .Select((x, i) => new ChapterRef(
                $"{Host}/book/{bookId}/{x.ChId}.html",
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {i + 1}" : x.Title))
            .ToList();
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return new List<string>();

        if (CloudflareHelper.IsChallenge(html))
            throw new CloudflareExpiredException("biquge.tw");

        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<nav[\s\S]*?</nav>",       "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<header[\s\S]*?</header>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<footer[\s\S]*?</footer>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Body: <div class="read-content" id="chaptercontent">…<p>…</p>…</div>
        string? content = AdapterHelpers.ExtractBalancedTag(html,
            @"<div[^>]+id=[""']chaptercontent[""'][^>]*>", "div");
        if (string.IsNullOrWhiteSpace(content))
            content = AdapterHelpers.ExtractBalancedTag(html,
                @"<div[^>]+class=[""'][^""']*\bread-content\b[^""']*[""'][^>]*>", "div");
        content ??= html;

        content = Regex.Replace(content, @"<br\s*/?>",   "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"</?p[^>]*>",  "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<[^>]+>",     "",   RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = System.Net.WebUtility.HtmlDecode(content);

        var result = new List<string>();
        foreach (var line in content.Split('\n'))
        {
            string trimmed = line.Trim().TrimStart('\u3000').Trim();
            if (trimmed.Length == 0) continue;
            if (IsNoiseLine(trimmed)) continue;
            if (Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                result.Add(trimmed);
        }

        return result;
    }

    private static string? NormalizeCover(string? src, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        if (src.Contains("nocover", StringComparison.OrdinalIgnoreCase)) return null;
        if (src.StartsWith("//")) return "https:" + src;
        return AdapterHelpers.ResolveUrl(baseUrl, src);
    }

    private static bool IsNoiseLine(string t) =>
        t.Contains("biquge.tw", StringComparison.OrdinalIgnoreCase) ||
        t.Contains("笔趣阁", StringComparison.Ordinal) ||
        t.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
        t.Contains("http",  StringComparison.OrdinalIgnoreCase) ||
        Regex.IsMatch(t, @"(上一章|下一章|返回目录|章节目录|章节列表|目录|推荐阅读|加入书架|继续阅读|手机阅读|Copyright)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
}
