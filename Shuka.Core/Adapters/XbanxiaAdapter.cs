using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for xbanxia.cc (半夏小說) — a Traditional Chinese novel site behind Cloudflare.
///
/// Accepted index URL formats:
///   https://www.xbanxia.cc/books/{id}.html          (book index page with full chapter list)
///   https://www.xbanxia.cc/books/{id}/{chapId}.html (chapter page → normalised to the book page)
///
/// The book page carries the whole chapter list (no separate list URL needed):
///   <c>&lt;div class="book-list clearfix"&gt;&lt;ul&gt;&lt;li&gt;&lt;a href="/books/{id}/{chapId}.html"&gt;…&lt;/a&gt;&lt;/li&gt;…</c>
///
/// Chapter text lives in <c>&lt;div id="nr1"&gt;…&lt;/div&gt;</c> with paragraphs separated by
/// <c>&lt;br&gt;</c>. Cloudflare fronts the site (Turnstile managed challenge), so every fetch
/// goes through the headless-browser bypass.
/// </summary>
public class XbanxiaAdapter : ISiteAdapter
{
    private const string Host = "https://www.xbanxia.cc";
    private const string ImageHost = "https://image.xbanxia.cc";

    // Chapter body container and the injected ad-banner containers that sit inside it.
    private const string Nr1Pattern    = @"<div[^>]*id=[""']nr1[""'][^>]*>";
    private const string NrBodyPattern = @"<div[^>]*id=[""']nr_body[""'][^>]*>";
    private const string AdBannerPattern = @"<div[^>]*id=[""']bn-\d+[""'][^>]*>";

    // Markers that always follow the last paragraph of a chapter. The chapter body is truncated at
    // the earliest of these so the page footer (complaint form, prev/next navigation, 每日推薦
    // recommendations and its push list) never reaches the EPUB.
    private static readonly string[] EndSentinels =
    [
        "半夏小說，快樂很多",          // site watermark appended after every chapter
        "<div class=\"outbt\"",        // 錯誤提交 (wrong-submission) widget
        "id=\"complaint-button\"",
        "id=\"comments\"",             // 每日推薦 recommendations + push list
        "id=\"comment\"",
        "recommend-wrap",
        "每日推薦",
        "<nav",                        // 上一章 / 下一章 navigation
    ];

    public string SiteName         => "xbanxia.cc";
    public bool   RequiresCfBypass => true;

    public bool Matches(string url) =>
        url.Contains("xbanxia.cc", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;

        // Chapter page /books/{id}/{chapId}.html → book page /books/{id}.html
        var chapterM = Regex.Match(url, @"^https?://(?:www\.)?xbanxia\.cc/books/(\d+)/\d+\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success) return $"{Host}/books/{chapterM.Groups[1].Value}.html";

        // Canonical book page /books/{id}.html (or bare /books/{id})
        var bookM = Regex.Match(url, @"^https?://(?:www\.)?xbanxia\.cc/books/(\d+)(?:\.html)?/?(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (bookM.Success) return $"{Host}/books/{bookM.Groups[1].Value}.html";

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        // ── Title ─────────────────────────────────────────────────────────────
        string title = FirstGroup(html, @"<h1[^>]*>\s*([^<]+?)\s*</h1>");
        if (string.IsNullOrWhiteSpace(title))
        {
            // <title>{Title}, {Title}小說全文在線閱讀 - 半夏小說</title>
            string pageTitle = FirstGroup(html, @"<title[^>]*>([^<]+)</title>");
            var m = Regex.Match(pageTitle, @"^\s*([^,，]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (m.Success) title = m.Groups[1].Value.Trim();
        }
        title = System.Net.WebUtility.HtmlDecode(title.Trim());
        if (string.IsNullOrWhiteSpace(title)) title = "Unknown";

        // ── Author ────────────────────────────────────────────────────────────
        // <p>作者︰<a href="/author/{name}/" target="_blank">{Author}</a></p>
        string author = FirstGroup(html, @"作者[︰:]\s*<a[^>]*>([^<]+)</a>");
        if (string.IsNullOrWhiteSpace(author))
            author = FirstGroup(html, @"作者[︰:]\s*([^\s<，,【】]{1,30})");
        author = System.Net.WebUtility.HtmlDecode(author.Trim());
        if (string.IsNullOrWhiteSpace(author)) author = "Unknown";

        // ── Cover ─────────────────────────────────────────────────────────────
        // og:image points at the book cover CDN (image.xbanxia.cc). Prefer https.
        string? cover = AdapterHelpers.ExtractMetaContent(html, "og:image")?.Trim();
        if (string.IsNullOrWhiteSpace(cover)) cover = null;
        else cover = cover.Replace("http://image.xbanxia.cc", ImageHost, StringComparison.OrdinalIgnoreCase);

        // ── Chapters (full list lives on the book page) ───────────────────────
        var chapters = ParseChapterList(html, indexUrl);

        return new IndexInfo(title, author, chapters, cover);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        // Restrict to the 章節列表 block so the "最新章節" teaser (which duplicates the latest
        // chapter and sits above the list) cannot be picked up first and corrupt the order.
        string block = AdapterHelpers.ExtractBalancedTag(
            html, @"<div[^>]*class=[""'][^""']*book-list[^""']*[""'][^>]*>", "div") ?? html;

        var anchors = Regex.Matches(block,
            @"<a\b[^>]*\bhref=[""'](?:https?://(?:www\.)?xbanxia\.cc)?/books/(\d+)/(\d+)\.html[""'][^>]*>([\s\S]*?)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var list = new List<ChapterRef>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match m in anchors)
        {
            string bookId = m.Groups[1].Value;
            string chapId = m.Groups[2].Value;
            if (!seen.Add(chapId)) continue;

            string name = StripTags(m.Groups[3].Value).Trim();
            name = System.Net.WebUtility.HtmlDecode(name);

            list.Add(new ChapterRef(
                $"{Host}/books/{bookId}/{chapId}.html",
                string.IsNullOrWhiteSpace(name) ? $"Chapter {list.Count + 1}" : name));
        }

        return list;
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Injected ad banners (<div id="bn-0">…</div>) sit inside the chapter body and leave the
        // surrounding <div id="nr1"> div-unbalanced, so a balanced-tag scan for #nr1 runs past its
        // real close and swallows the page footer (the 錯誤提交 form, 上一章/下一章 navigation and
        // the 每日推薦 recommendations). Strip the banners first, then bound the body explicitly.
        html = AdapterHelpers.RemoveBalancedTags(html, AdBannerPattern, "div");

        string content = ExtractChapterBody(html);
        if (string.IsNullOrWhiteSpace(content)) return [];

        // Paragraphs are separated by <br> (usually <br>\n<br>).
        content = Regex.Replace(content, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"</p>",      "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<p[^>]*>",  "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<!--[\s\S]*?-->", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<[^>]+>",   "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = System.Net.WebUtility.HtmlDecode(content);

        var result = new List<string>();
        foreach (var line in content.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            // Drop the site watermark / footer noise that can leak in via the nr_body fallback.
            if (trimmed.Contains("半夏小說", StringComparison.Ordinal) ||
                Regex.IsMatch(trimmed, @"https?://", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                continue;

            result.Add(trimmed);
        }

        return result;
    }

    /// <summary>
    /// Extracts the raw HTML of the chapter body. The body's own markup is div-unbalanced (see
    /// <see cref="ExtractChapterText"/>), so the inner HTML is taken up to the first end-of-story
    /// sentinel instead of by div balance; the balanced value is only a last-resort fallback when
    /// no sentinel is present.
    /// </summary>
    private static string ExtractChapterBody(string html)
    {
        foreach (string pattern in new[] { Nr1Pattern, NrBodyPattern })
        {
            var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!m.Success) continue;

            string rest = html[(m.Index + m.Length)..];
            int cut = rest.Length;
            foreach (string sentinel in EndSentinels)
            {
                int i = rest.IndexOf(sentinel, StringComparison.Ordinal);
                if (i >= 0 && i < cut) cut = i;
            }
            if (cut < rest.Length) return rest[..cut];

            string inner = AdapterHelpers.ExtractBalancedTag(html, pattern, "div") ?? "";
            if (!string.IsNullOrWhiteSpace(inner)) return inner;
        }
        return "";
    }

    private static string FirstGroup(string input, string pattern)
    {
        var m = Regex.Match(input, pattern, RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return m.Success ? m.Groups[1].Value : "";
    }

    private static string StripTags(string html) =>
        Regex.Replace(html, @"<[^>]+>", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
}
