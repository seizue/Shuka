using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for quanben.io (全本小说网) — Simplified Chinese novel site.
///
/// Index URL formats accepted:
///   https://www.quanben.io/n/{bookId}/list.html   (chapter list page — redirected to AMP)
///   https://www.quanben.io/amp/n/{bookId}/list.html (AMP chapter list — fetched directly)
///   https://www.quanben.io/n/{bookId}/            (book info page)
///   https://www.quanben.io/n/{bookId}/{num}.html  (chapter page — redirected to AMP list)
///
/// The AMP list page is used for index fetching because the regular list page collapses
/// the full chapter list behind JavaScript (only showing ~24 at the start and end).
/// The AMP version contains all chapters in static HTML.
///
/// Chapter URL format (non-AMP, used for actual chapter downloads):
///   https://www.quanben.io/n/{bookId}/{chapterNum}.html
///
/// The site uses UTF-8 encoding. No Cloudflare protection.
/// </summary>
public class QuanbenAdapter : ISiteAdapter
{
    public string SiteName => "quanben.io";

    public bool Matches(string url) =>
        url.Contains("quanben.io", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http")) url = "https://" + url;

        // If user pastes a chapter URL (regular or AMP), redirect to the AMP list page
        var chapterM = Regex.Match(url,
            @"^https?://(?:www\.)?quanben\.io/(?:amp/)?n/([^/?#]+)/(\d+)\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success)
            return $"https://www.quanben.io/amp/n/{chapterM.Groups[1].Value}/list.html";

        // Normalise bare book URL → AMP list page
        var bookM = Regex.Match(url,
            @"^https?://(?:www\.)?quanben\.io/(?:amp/)?n/([^/?#]+)/?(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (bookM.Success)
            return $"https://www.quanben.io/amp/n/{bookM.Groups[1].Value}/list.html";

        // Already a list page (regular or AMP) — normalize to AMP version
        var listM = Regex.Match(url,
            @"^https?://(?:www\.)?quanben\.io/(?:amp/)?n/([^/?#]+)/list\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (listM.Success)
            return $"https://www.quanben.io/amp/n/{listM.Groups[1].Value}/list.html";

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        // Support both regular and AMP list URL formats
        string bookId = Regex.Match(indexUrl,
            @"/n/([^/?#]+)/list\.html", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value;

        // Strip scripts/styles to avoid false matches
        string cleanHtml = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // ── Title ─────────────────────────────────────────────────────────────
        // quanben.io puts the title in <h1> or og:title
        string title = "";
        var h1m = Regex.Match(cleanHtml, @"<h1[^>]*>\s*([^<]+?)\s*</h1>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (h1m.Success) title = h1m.Groups[1].Value.Trim();

        if (string.IsNullOrWhiteSpace(title))
        {
            var ogT = Regex.Match(cleanHtml,
                @"<meta[^>]+property=[""']og:title[""'][^>]+content=[""']([^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!ogT.Success)
                ogT = Regex.Match(cleanHtml,
                    @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']og:title[""']",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (ogT.Success) title = ogT.Groups[1].Value.Trim();
        }

        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(cleanHtml, @"<title[^>]*>([^<|_–\-]+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();

        // Strip common SEO suffixes
        title = Regex.Replace(title, @"\s*[-_|–]\s*.*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        title = Regex.Replace(title, @"\s*(最新章节|全文阅读|免费阅读|全本小说网).*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();

        if (string.IsNullOrWhiteSpace(title)) title = bookId;

        // ── Author ────────────────────────────────────────────────────────────
        string author = "Unknown";
        var am = Regex.Match(cleanHtml,
            @"作者[：:]\s*<[^>]+>([^<]+)</",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!am.Success)
            am = Regex.Match(cleanHtml, @"作者[：:]\s*([^\s<\n,，]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (am.Success) author = am.Groups[1].Value.Trim();

        // ── Chapter list ──────────────────────────────────────────────────────
        // AMP list page links: href="https://www.quanben.io/amp/n/{bookId}/{num}.html"
        // Regular list page links: href="/n/{bookId}/{num}.html"
        // We fetch the AMP list page (which has all chapters), so match both AMP and
        // non-AMP href styles. Chapter download URLs always use the non-AMP path.
        var chapterMatches = Regex.Matches(html,
            @"href=[""'](?:https?://(?:www\.)?quanben\.io)?/(?:amp/)?n/" + Regex.Escape(bookId) +
            @"/(\d+)\.html[""'][^>]*>(?:<span[^>]*>)?([^<]*)(?:</span>)?</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var chapters = chapterMatches
            .Cast<Match>()
            .Select(m => new
            {
                Num   = int.Parse(m.Groups[1].Value),
                Title = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim())
            })
            .DistinctBy(x => x.Num)
            .OrderBy(x => x.Num)
            .Select((x, i) => new ChapterRef(
                $"https://www.quanben.io/n/{bookId}/{x.Num}.html",
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {i + 1}" : x.Title))
            .ToList();

        // ── Cover ─────────────────────────────────────────────────────────────
        // The AMP list page rarely includes cover images. Try several strategies:
        string? cover = null;

        // Strategy 1: og:image meta tag (present on some AMP pages)
        cover = AdapterHelpers.ExtractMetaContent(html, "og:image");

        // Strategy 2: quanben.io CDN thumbnail — img.c0m.io/quanben.io/upload/...
        if (cover == null)
        {
            var cdnM = Regex.Match(html,
                @"src=[""'](https?://img\.c0m\.io/quanben\.io/[^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (cdnM.Success) cover = cdnM.Groups[1].Value.Trim();
        }

        // Strategy 3: Any img with cover/book/img in the URL
        if (cover == null)
        {
            var imgM = Regex.Match(html,
                @"<img[^>]+src=[""'](https?://[^""']*(?:cover|book|img)[^""']*)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (imgM.Success) cover = imgM.Groups[1].Value.Trim();
        }

        // Strategy 4: If no cover found in the AMP page, signal BookService to fetch
        // the non-AMP book info page (/n/{bookId}/) which contains the cover img.
        string? coverHintUrl = null;
        if (cover == null)
            coverHintUrl = $"https://www.quanben.io/n/{bookId}/";

        return new IndexInfo(title, author, chapters, cover, coverHintUrl);
    }

    public List<string> ExtractChapterText(string html)
    {
        // Remove noise blocks
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<nav[\s\S]*?</nav>",       "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<header[\s\S]*?</header>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<footer[\s\S]*?</footer>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // quanben.io chapter content is in <div class="content"> or <div id="content">
        string? content = null;
        foreach (var pattern in new[]
        {
            @"<div[^>]+class=[""'][^""']*\bcontent\b[^""']*[""'][^>]*>([\s\S]+?)</div>\s*</div>",
            @"<div[^>]+class=[""'][^""']*\bcontent\b[^""']*[""'][^>]*>([\s\S]+)",
            @"<div[^>]+id=[""']content[""'][^>]*>([\s\S]+?)</div>\s*</div>",
            @"<div[^>]+id=[""']content[""'][^>]*>([\s\S]+)",
            @"<article[^>]*>([\s\S]+?)</article>",
        })
        {
            var m = Regex.Match(html, pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (m.Success && m.Groups[1].Value.Length > 200)
            {
                content = m.Groups[1].Value;
                break;
            }
        }

        content ??= html;

        // Convert <br> and <p> to newlines, strip remaining tags
        content = Regex.Replace(content, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<p[^>]*>",  "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<[^>]+>",   "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = System.Net.WebUtility.HtmlDecode(content);

        var result = new List<string>();
        foreach (var line in content.Split('\n'))
        {
            string trimmed = line.Trim().TrimStart('\u3000').Trim();
            // Keep lines with CJK characters; skip watermarks/URLs
            if (trimmed.Length > 0 &&
                Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) &&
                !trimmed.Contains("quanben.io") &&
                !trimmed.Contains("全本小说网") &&
                !Regex.IsMatch(trimmed, @"https?://", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                result.Add(trimmed);
        }
        return result;
    }
}
