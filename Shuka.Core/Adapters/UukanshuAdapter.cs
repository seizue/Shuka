using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for uukanshu.cc (UU看書) — Traditional Chinese novel site.
///
/// Index URL formats accepted:
///   https://uukanshu.cc/book/{bookId}/         (book index page with full chapter list)
///   https://uukanshu.cc/book/{bookId}/{chId}.html  (chapter page — redirected to book index)
///
/// Chapter URL format:
///   https://uukanshu.cc/book/{bookId}/{chapterId}.html
///
/// The site uses UTF-8 encoding. Cloudflare now fronts the site (403/503 + cf-ray on plain
/// HTTP), so it is fetched through the headless-browser bypass like the other CF sites.
/// Cover images are hosted on image.uukanshu.cc CDN.
/// </summary>
public class UukanshuAdapter : ISiteAdapter
{
    public string SiteName => "uukanshu.cc";

    public bool RequiresCfBypass => true;

    public bool Matches(string url) =>
        url.Contains("uukanshu.cc", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http")) url = "https://" + url;

        // If user pastes a chapter URL, redirect to the book index page
        var chapterM = Regex.Match(url,
            @"^https?://(?:www\.)?uukanshu\.cc/book/(\d+)/\d+\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success)
            return $"https://uukanshu.cc/book/{chapterM.Groups[1].Value}/";

        // Normalize bare book URL
        var bookM = Regex.Match(url,
            @"^https?://(?:www\.)?uukanshu\.cc/book/(\d+)/?(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (bookM.Success)
            return $"https://uukanshu.cc/book/{bookM.Groups[1].Value}/";

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        // Extract book ID from URL
        string bookId = Regex.Match(indexUrl,
            @"/book/(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value;

        // Strip scripts/styles to avoid false matches
        string cleanHtml = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // ── Title ─────────────────────────────────────────────────────────────
        string title = "";
        
        // Try <h1> tag first
        var h1m = Regex.Match(cleanHtml, @"<h1[^>]*>\s*([^<]+?)\s*</h1>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (h1m.Success) title = h1m.Groups[1].Value.Trim();

        // Try og:title meta tag
        if (string.IsNullOrWhiteSpace(title))
        {
            var ogT = Regex.Match(cleanHtml,
                @"<meta[^>]+property=[""']og:title[""'][^>]+content=[""']([^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (!ogT.Success)
                ogT = Regex.Match(cleanHtml,
                    @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']og:title[""']",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase,
                    AdapterHelpers.RegexTimeout);
            if (ogT.Success) title = ogT.Groups[1].Value.Trim();
        }

        // Fallback to <title> tag
        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(cleanHtml, @"<title[^>]*>([^<]+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();

        // Clean up title (remove common suffixes)
        title = System.Net.WebUtility.HtmlDecode(title);
        if (string.IsNullOrWhiteSpace(title)) title = bookId;

        // ── Author ────────────────────────────────────────────────────────────
        string author = "Unknown";

        // The author link on uukanshu.cc: <a href="...authorarticle.php?author=...">AuthorName</a>
        // Also handle plain text pattern 作者：Name near the title area
        var authorM = Regex.Match(cleanHtml,
            @"<a[^>]+authorarticle[^>]*>([^<]+)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (!authorM.Success)
            authorM = Regex.Match(cleanHtml,
                @"作者[：:]\s*([^\s<,，\n]{1,30})",
                RegexOptions.Compiled,
                AdapterHelpers.RegexTimeout);
        if (authorM.Success)
            author = System.Net.WebUtility.HtmlDecode(authorM.Groups[1].Value.Trim());

        // ── Chapter list ──────────────────────────────────────────────────────
        // The full chapter list is inside a <dl>...</dl> block.
        // Restrict scanning to that block so the "最新章節" (latest chapter) teaser
        // link that appears above it doesn't get captured first and corrupt the order.
        string chapterHtml = html;
        var dlM = Regex.Match(html, @"<dl[^>]*>([\s\S]+?)</dl>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (dlM.Success) chapterHtml = dlM.Groups[1].Value;

        var chapterMatches = Regex.Matches(chapterHtml,
            @"href=[""'](?:https?://(?:www\.)?uukanshu\.cc)?/book/" + Regex.Escape(bookId) +
            @"/(\d+)\.html[""'][^>]*>\s*([^<]+?)\s*</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        var chapters = chapterMatches
            .Cast<Match>()
            .Select(m => new
            {
                ChId  = m.Groups[1].Value,
                Title = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim())
            })
            .DistinctBy(x => x.ChId)
            .OrderBy(x => long.TryParse(x.ChId, out long id) ? id : 0L)
            .Select((x, i) => new ChapterRef(
                $"https://uukanshu.cc/book/{bookId}/{x.ChId}.html",
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {i + 1}" : x.Title))
            .ToList();

        // ── Cover ─────────────────────────────────────────────────────────────
        string? cover = null;

        // Try og:image meta tag
        var ogM = Regex.Match(html,
            @"<meta[^>]+property=[""']og:image[""'][^>]+content=[""']([^""']+)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (!ogM.Success)
            ogM = Regex.Match(html,
                @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']og:image[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
        if (ogM.Success) cover = ogM.Groups[1].Value.Trim();

        // Try direct img src with book ID pattern
        if (cover == null)
        {
            var imgM = Regex.Match(html,
                @"<img[^>]+src=[""'](https?://image\.uukanshu\.cc/[^""']+)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (imgM.Success) cover = imgM.Groups[1].Value.Trim();
        }

        // Ensure HTTPS
        if (cover != null && cover.StartsWith("//"))
            cover = "https:" + cover;

        return new IndexInfo(title, author, chapters, cover);
    }

    public List<string> ExtractChapterText(string html)
    {
        // Remove scripts and styles
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // uukanshu.cc chapter page structure (Playwright-rendered):
        //   <h1>Chapter Title</h1>
        //   投票推薦 加入書籤 [小說報錯] 關燈 字體- 字體+   ← toolbar noise
        //   [上一章] [目錄] [下一章]                          ← top nav
        //   &emsp;&emsp;Story paragraph one...               ← STORY STARTS HERE
        //   ...
        //   [上一章] [章節目錄] [下一章]                      ← bottom nav
        //   溫馨提示：...                                    ← footer noise
        //
        // Anchor strategy:
        //   START: everything after </h1>, then skip forward to first line
        //          that begins with an ideographic-space indent (\u3000 / &emsp;)
        //   END:   cut at the bottom nav (上一章 / 章節目錄 anchor)

        string? content = null;

        int h1End = html.IndexOf("</h1>", StringComparison.OrdinalIgnoreCase);
        if (h1End >= 0)
        {
            string after = html[(h1End + 5)..];

            // Skip past the top navigation block (上一章 / 目錄 / 下一章).
            // The top nav always contains a 下一章 link; advance past it so we
            // don't accidentally cut on the top nav's 上一章 link.
            var topNavEnd = Regex.Match(after,
                @"<a[^>]*>\s*下一章\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (topNavEnd.Success)
                after = after[(topNavEnd.Index + topNavEnd.Length)..];

            // Now cut at the bottom navigation (上一章 or 章節目錄 anchor)
            var cutM = Regex.Match(after,
                @"<a[^>]*>\s*(?:上一章|章節目錄)\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (cutM.Success) after = after[..cutM.Index];

            content = after;
        }

        content ??= html;

        // Convert HTML line breaks and paragraphs to newlines, strip tags
        content = Regex.Replace(content, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<p[^>]*>",  "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"</p>",      "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<[^>]+>",   "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = System.Net.WebUtility.HtmlDecode(content);

        var result = new List<string>();
        foreach (var line in content.Split('\n'))
        {
            // Strip leading ideographic spaces (\u3000) used as paragraph indent
            string trimmed = line.Trim().TrimStart('\u3000').Trim();

            if (trimmed.Length == 0) continue;

            // Skip toolbar / UI noise lines that contain no CJK story content
            // These are short lines with known UI keywords
            if (Regex.IsMatch(trimmed, @"^(?:投票推薦|加入書籤|小說報錯|關燈|字體|上一章|下一章|章節目錄|目\s*錄|溫馨提示|按\s*回車|書友|收藏|版權|Copyright)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                continue;

            // Skip lines with no CJK characters (pure nav/punctuation residue)
            if (!Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                continue;

            // Skip watermarks and URLs
            if (trimmed.Contains("uukanshu.cc", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("UU看書", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(trimmed, @"https?://", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) ||
                Regex.IsMatch(trimmed, @"Copyright\s*©", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                continue;

            result.Add(trimmed);
        }

        return result;
    }
}
