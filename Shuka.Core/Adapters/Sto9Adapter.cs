using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for sto9.com (思兔閱讀) — popular Simplified/Traditional Chinese novel site.
///
/// Index URL formats accepted:
///   https://sto9.com/book/{bookId}.html         (main book info page)
///   https://sto9.com/book/{bookId}/index.html   (chapter list page)
///   https://sto9.com/txt/{bookId}/{chapterId}.html (chapter URL)
///   https://sto9.com/ajax_novels/chapterlist/{bookId}.html (complete chapter list endpoint)
///
/// Chapter URL format:
///   https://sto9.com/txt/{bookId}/{chapterId}.html
/// </summary>
public class Sto9Adapter : ISiteAdapter
{
    public string SiteName => "sto9.com";
    public bool RequiresCfBypass => false;

    public bool Matches(string url) =>
        url.Contains("sto9.com", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http")) url = "https://" + url;

        // If user pastes chapter URL (/txt/{bookId}/{chapterId}.html)
        var chapterM = Regex.Match(url, @"^https?://(?:www\.)?sto9\.com/txt/(\d+)/\d+\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success)
            return $"https://sto9.com/book/{chapterM.Groups[1].Value}.html";

        // If user pastes chapterlist URL (/ajax_novels/chapterlist/{bookId}.html)
        var ajaxM = Regex.Match(url, @"^https?://(?:www\.)?sto9\.com/ajax_novels/chapterlist/(\d+)\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (ajaxM.Success)
            return $"https://sto9.com/book/{ajaxM.Groups[1].Value}.html";

        // If user pastes index / table of contents URL (/book/{bookId}/index.html)
        var indexM = Regex.Match(url, @"^https?://(?:www\.)?sto9\.com/book/(\d+)/index\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (indexM.Success)
            return $"https://sto9.com/book/{indexM.Groups[1].Value}.html";

        // If user pastes book URL (/book/{bookId}.html or /book/{bookId}/)
        var bookM = Regex.Match(url, @"^https?://(?:www\.)?sto9\.com/book/(\d+)(?:\.html?|/)?(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (bookM.Success)
            return $"https://sto9.com/book/{bookM.Groups[1].Value}.html";

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string bookId = Regex.Match(indexUrl, @"/book/(\d+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value;

        string cleanHtml = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // ── Title ─────────────────────────────────────────────────────────────
        string title = "";
        var ogT = Regex.Match(cleanHtml, @"<meta[^>]+property=[""']og:title[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!ogT.Success)
            ogT = Regex.Match(cleanHtml, @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']og:title[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (ogT.Success) title = ogT.Groups[1].Value.Trim();

        if (string.IsNullOrWhiteSpace(title))
        {
            var h1m = Regex.Match(cleanHtml, @"<h1[^>]*>\s*<a[^>]*>([^<]+)</a>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (h1m.Success) title = h1m.Groups[1].Value.Trim();
        }

        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(cleanHtml, @"<title[^>]*>([^<|_–\-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();

        title = Regex.Replace(title, @"\s*[,，]\s*.*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        title = Regex.Replace(title, @"\s*[-_|–]\s*.*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        title = Regex.Replace(title, @"\s*(最新章节|无弹窗|全文阅读|免费阅读|思兔sto9|思兔阅读).*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();

        // ── Author ────────────────────────────────────────────────────────────
        string author = "Unknown";
        var ogA = Regex.Match(cleanHtml, @"<meta[^>]+property=[""']og:novel:author[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (ogA.Success) author = ogA.Groups[1].Value.Trim();

        if (author == "Unknown")
        {
            var am = Regex.Match(cleanHtml, @"作者[：:]\s*<a[^>]*>([^<]+)</a>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!am.Success) am = Regex.Match(cleanHtml, @"作者[：:]\s*([^\s<\n,，]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (am.Success) author = am.Groups[1].Value.Trim();
        }

        // ── Cover ─────────────────────────────────────────────────────────────
        string? cover = null;
        var ogI = Regex.Match(cleanHtml, @"<meta[^>]+property=[""']og:image[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (ogI.Success) cover = ogI.Groups[1].Value.Trim();

        if (cover == null && int.TryParse(bookId, out int bid))
        {
            int prefix = bid / 1000;
            cover = $"https://sto9.com/files/article/image/{prefix}/{bookId}/{bookId}s.jpg";
        }

        // ── Chapters (initial chapters from the index page) ───────────────────
        var chapters = ParseChapterList(html, indexUrl);

        // sto9.com loads the complete chapter list dynamically via /ajax_novels/chapterlist/{bookId}.html
        string chapterListUrl = $"https://sto9.com/ajax_novels/chapterlist/{bookId}.html";

        return new IndexInfo(title, author, chapters, cover, ChapterListUrl: chapterListUrl);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        var bookIdMatch = Regex.Match(listUrl, @"(?:book|chapterlist|txt)/(\d+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        string bookId = bookIdMatch.Success ? bookIdMatch.Groups[1].Value : "";

        string pattern = string.IsNullOrEmpty(bookId)
            ? @"href=[""'](?:https?://(?:www\.)?sto9\.com)?/txt/\d+/(\d+)\.html[""'][^>]*>([^<]*)</a>"
            : @"href=[""'](?:https?://(?:www\.)?sto9\.com)?/txt/" + Regex.Escape(bookId) + @"/(\d+)\.html[""'][^>]*>([^<]*)</a>";

        var matches = Regex.Matches(html, pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        return matches
            .Cast<Match>()
            .Select(m => new
            {
                ChapterId = m.Groups[1].Value,
                Title     = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim())
            })
            .DistinctBy(x => x.ChapterId)
            .OrderBy(x => long.TryParse(x.ChapterId, out long id) ? id : 0L)
            .Select((x, i) => new ChapterRef(
                $"https://sto9.com/txt/{bookId}/{x.ChapterId}.html",
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {i + 1}" : x.Title))
            .ToList();
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return new List<string>();

        if (CloudflareHelper.IsChallenge(html))
            throw new CloudflareExpiredException("sto9.com");

        // Remove noise blocks first
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<nav[\s\S]*?</nav>",       "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<header[\s\S]*?</header>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<footer[\s\S]*?</footer>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        string? content = null;

        var txtNavMatch = Regex.Match(html, @"<div[^>]+class=""[^""]*txtnav[^""]*""[^>]*>([\s\S]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (txtNavMatch.Success)
        {
            string? balanced = AdapterHelpers.ExtractBalancedTag(
                html,
                @"<div[^>]+class=[""'][^""']*\btxtnav\b[^""']*[""'][^>]*>",
                "div");
            string raw = balanced ?? txtNavMatch.Groups[1].Value;

            // Strip chapter heading/header prefix before scanning for trailing cutoffs
            int h1End = raw.IndexOf("</h1>", StringComparison.OrdinalIgnoreCase);
            if (h1End >= 0 && (raw.Length - h1End) > 200)
                raw = raw[(h1End + 5)..];

            // Cut off at the bottom pagination / tools / footer
            var endMatch = Regex.Match(raw, @"<div[^>]+class=[""'][^""']*(?:page1|bottom-ad|txtbottom|bottom_tools)[^""']*[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (endMatch.Success)
            {
                raw = raw[..endMatch.Index];
            }
            else if (balanced == null)
            {
                var closeMatch = Regex.Match(raw, @"</div>\s*</div>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (closeMatch.Success && closeMatch.Index > 200)
                    raw = raw[..closeMatch.Index];
            }

            content = raw;
        }

        // Secondary / fallback containers
        if (content == null)
        {
            foreach (var pattern in new[]
            {
                @"<div[^>]+id=""content""[^>]*>([\s\S]+?)</div>\s*</div>",
                @"<div[^>]+id=""content""[^>]*>([\s\S]+)",
                @"<div[^>]+class=""[^""]*\bcontent\b[^""]*""[^>]*>([\s\S]+)",
                @"<div[^>]+class=""[^""]*read_content[^""]*""[^>]*>([\s\S]+)",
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
        }

        content ??= html;

        // Clean out embedded UI/ad containers
        for (int pass = 0; pass < 3; pass++)
        {
            content = Regex.Replace(content, @"<div[^>]+class=""[^""]*(?:txtright|txtad|contentadv|bottom-ad|err_tips|page1|txtbottom|bottom_tools)[^""]*""[^>]*>[\s\S]*?</div>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            content = Regex.Replace(content, @"<ins[^>]*>[\s\S]*?</ins>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        }
        content = Regex.Replace(content, @"<h1[^>]*>[\s\S]*?</h1>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Convert <br> and <p> to newlines, strip remaining tags
        content = Regex.Replace(content, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"</?p[^>]*>",  "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"</?div[^>]*>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<[^>]+>",   "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = System.Net.WebUtility.HtmlDecode(content);

        var result = new List<string>();
        foreach (var line in content.Split('\n'))
        {
            string trimmed = line.Trim('\r', ' ', '\t', '\u3000', '\u00A0', '\u2002', '\u2003', '\u2009', '\uFEFF');
            if (trimmed.Length == 0) continue;

            // Filter out common site watermarks and URLs
            if (trimmed.Contains("sto9", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("思兔", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(trimmed, @"https?://", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            {
                continue;
            }

            // Keep lines with CJK characters or Chinese dialogue/punctuation
            if (Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) ||
                (trimmed.Length >= 2 && Regex.IsMatch(trimmed, @"^[""“”'‘’（(].*[""“”'‘’）)…?!？！~]$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout)))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}

