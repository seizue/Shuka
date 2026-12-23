using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for dmxs.org (耽美/GL Chinese novel site).
///
/// Index URL formats accepted:
///   https://www.dmxs.org/{category}/{bookId}.html
///   e.g. https://www.dmxs.org/GLBH/1840.html
///
/// Chapter URL format:
///   https://www.dmxs.org/view/{classId}-{bookId}-{chapterNum}.html
///   e.g. https://www.dmxs.org/view/11-1840-1.html
///
/// The site uses GBK encoding — handled automatically by HttpFetcher's
/// charset auto-detection from the HTML meta tag.
/// No Cloudflare, no paywall, no obfuscation.
/// </summary>
public class DmxsAdapter : ISiteAdapter
{
    public string SiteName => "dmxs.org";

    public bool Matches(string url) =>
        url.Contains("dmxs.org", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http")) url = "https://" + url;

        // If user pastes a chapter URL, redirect to the index page.
        // Chapter: /view/{classId}-{bookId}-{num}.html
        var chapterM = Regex.Match(url,
            @"^https?://(?:www\.)?dmxs\.org/view/(\d+)-(\d+)-\d+\.html(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (chapterM.Success)
        {
            // We need the category slug — fall back to a generic lookup via the
            // chapter page's breadcrumb. For now just return the URL as-is and
            // let ParseIndex handle it if it's already an index page.
            // The user should paste the index URL, but we handle this gracefully.
            return url;
        }

        // Strip query/fragment from index URL
        var indexM = Regex.Match(url,
            @"^(https?://(?:www\.)?dmxs\.org/[^/?#]+/\d+\.html)(?:[?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return indexM.Success ? indexM.Groups[1].Value : url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        // ── Title ─────────────────────────────────────────────────────────────
        // <h1> or <title> before the first pipe/dash
        string title = Regex.Match(html, @"<h1[^>]*>\s*([^<]+?)\s*</h1>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(html, @"<title[^>]*>([^<|_–-]+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();

        // ── Author ────────────────────────────────────────────────────────────
        // Pattern: 作者：<a ...>name</a>  or  作者：name
        string author = "Unknown";
        var am = Regex.Match(html,
            @"作者[：:]\s*<a[^>]*>([^<]+)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (!am.Success)
            am = Regex.Match(html, @"作者[：:]\s*([^\s<\n,，]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (am.Success) author = am.Groups[1].Value.Trim();

        // ── Chapter list ──────────────────────────────────────────────────────
        // Links look like: href="https://www.dmxs.org/view/11-1840-5.html"
        // or relative:     href="/view/11-1840-5.html"
        var chapterMatches = Regex.Matches(html,
            @"href=[""'](?:https?://(?:www\.)?dmxs\.org)?/view/(\d+)-(\d+)-(\d+)\.html[""'][^>]*>([^<]*)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        var chapters = chapterMatches
            .Cast<Match>()
            .Select(m => new
            {
                ClassId = m.Groups[1].Value,
                BookId  = m.Groups[2].Value,
                Num     = int.TryParse(m.Groups[3].Value, out int num) ? num : 0,
                Title   = System.Net.WebUtility.HtmlDecode(m.Groups[4].Value.Trim()),
                Url     = $"https://www.dmxs.org/view/{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}.html"
            })
            .DistinctBy(x => x.Num)
            .OrderBy(x => x.Num)
            .Select(x => new ChapterRef(x.Url,
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {x.Num}" : x.Title))
            .ToList();

        // ── Cover ─────────────────────────────────────────────────────────────
        // dmxs.org doesn't typically have cover images on the index page,
        // but check og:image and any img with the book ID in the src just in case.
        string? cover = AdapterHelpers.ExtractMetaContent(html, "og:image");

        return new IndexInfo(title, author, chapters, cover);
    }

    public List<string> ExtractChapterText(string html)
    {
        // Remove noise blocks (scripts/styles and global chrome — body text still lives in read_chapterDetail)
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<nav[\s\S]*?</nav>",       "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<header[\s\S]*?</header>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<footer[\s\S]*?</footer>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Current dmxs layout: prose is only inside .read_chapterDetail (between title/tags/nav and 推荐阅读).
        // Prefer a match that ends at the paging block so we never swallow .hotlist / .newpageNav.
        string? content = TryExtractReadChapterDetail(html);
        if (content == null)
        {
            foreach (var pattern in new[]
            {
                @"<div[^>]+id=[""']content[""'][^>]*>([\s\S]*?)</div>",
                @"<div[^>]+class=[""'][^""']*\bcontent\b[^""']*[""'][^>]*>([\s\S]*?)</div>",
                @"<article[^>]*>([\s\S]*?)</article>",
            })
            {
                var m = Regex.Match(html, pattern, RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (m.Success && m.Groups[1].Value.Length > 100)
                {
                    content = m.Groups[1].Value;
                    break;
                }
            }
        }

        content ??= html;

        var result = new List<string>();
        foreach (var para in SplitParagraphs(content))
        {
            string trimmed = para.Trim().TrimStart('\u3000').Trim();
            if (trimmed.Length == 0 || IsDmxsNoiseLine(trimmed))
                continue;
            // Novel body: keep CJK lines (translator joins with \n in BookService).
            if (Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                result.Add(trimmed);
        }

        return result;
    }

    /// <summary>
    /// Isolates <c>div.read_chapterDetail</c> inner HTML. Anchors to the following page-nav div when present
    /// so nested <c>div</c>s inside the chapter cannot truncate the match early.
    /// </summary>
    private static string? TryExtractReadChapterDetail(string html)
    {
        const string open = @"<div[^>]+class\s*=\s*[""'][^""']*\bread_chapterDetail\b[^""']*[""'][^>]*>";

        var anchored = Regex.Match(html,
            open + @"([\s\S]*?)</div>\s*<div[^>]+class\s*=\s*[""'][^""']*\b(?:pageNav|newpageNav)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (anchored.Success && anchored.Groups[1].Length > 20)
            return anchored.Groups[1].Value;

        var loose = Regex.Match(html, open + @"([\s\S]*?)</div>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (loose.Success && loose.Groups[1].Length > 20)
            return loose.Groups[1].Value;

        return null;
    }

    /// <summary>
    /// Pull plain text from <c>&lt;p&gt;</c> blocks; fall back to legacy br/tag stripping if there are no paragraphs.
    /// </summary>
    private static IEnumerable<string> SplitParagraphs(string htmlFragment)
    {
        var matches = Regex.Matches(htmlFragment, @"<p[^>]*>([\s\S]*?)</p>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (matches.Count > 0)
        {
            foreach (Match m in matches)
            {
                string chunk = m.Groups[1].Value;
                chunk = Regex.Replace(chunk, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                chunk = Regex.Replace(chunk, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                chunk = System.Net.WebUtility.HtmlDecode(chunk);
                foreach (var line in chunk.Split('\n'))
                {
                    var t = line.Trim();
                    if (t.Length > 0)
                        yield return t;
                }
            }
            yield break;
        }

        string legacy = Regex.Replace(htmlFragment, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        legacy = Regex.Replace(legacy, @"<p[^>]*>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        legacy = Regex.Replace(legacy, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        legacy = System.Net.WebUtility.HtmlDecode(legacy);
        foreach (var line in legacy.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length > 0)
                yield return t;
        }
    }

    /// <summary>
    /// Drops nav / UI strings that sometimes appear inside the content area on mobile or older templates.
    /// </summary>
    private static bool IsDmxsNoiseLine(string t)
    {
        string withoutRepl = t.Replace("\uFFFD", "", StringComparison.Ordinal).Trim();
        if (withoutRepl.Length == 0)
            return true;

        // Chapter pager, TOC, site promos (English strings help when UI was translated with the body)
        if (Regex.IsMatch(t,
                @"(返回目录|下一章|尾章|回目录|章节目录|推荐阅读|Sign\s*up\s*to\s*log\s*in|Danmei\s+novel|Back\s+to\s+Table\s+of\s+Contents|Next\s+Chapter|End\s+Table)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout))
            return true;

        if (Regex.IsMatch(t, @"^\d+/\d+$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
            return true;

        return false;
    }
}
