using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for 69shuba.com (69书吧) — a popular Simplified Chinese novel site.
///
/// Index URL formats accepted:
///   https://www.69shuba.com/book/{bookId}.htm   (info page, only shows last 5 chapters)
///   https://www.69shuba.com/book/{bookId}/       (full chapter list page)
///
/// Chapter URL format:
///   https://www.69shuba.com/txt/{bookId}/{chapterId}
///
/// The site uses GBK encoding — handled automatically by HttpFetcher's
/// charset auto-detection from the HTML meta tag.
/// The site returns 403 on direct HTTP requests; the HttpFetcher Cloudflare/
/// Playwright bypass handles this transparently.
/// </summary>
public class ShubaAdapter : ISiteAdapter
{
    public string SiteName => "69shuba.com";
    public bool RequiresCfBypass => true;

    public bool Matches(string url) =>
        url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;

        // If user pastes a chapter URL (/txt/{bookId}/{chapterId}), redirect to full catalog
        var chapterM = Regex.Match(url,
            @"https?://(?:[a-z0-9-]+\.)?69shuba\.com/txt/(\d+)/\d+",
            RegexOptions.IgnoreCase);
        if (chapterM.Success)
            return $"https://www.69shuba.com/book/{chapterM.Groups[1].Value}/";

        // Normalise info page (/book/{id}.htm / .html), index page (/book/{id}/index.html),
        // or bare /book/{id} (with or without trailing slash) -> full chapter list page /book/{id}/
        var bookM = Regex.Match(url,
            @"https?://(?:[a-z0-9-]+\.)?69shuba\.com/book/(\d+)(?:\.html?|/index\.html?|/)?(?:[?#].*)?$",
            RegexOptions.IgnoreCase);
        if (bookM.Success)
            return $"https://www.69shuba.com/book/{bookM.Groups[1].Value}/";

        // Fallback: normalise any /book/{id}/... URL
        var listM = Regex.Match(url,
            @"https?://(?:[a-z0-9-]+\.)?69shuba\.com/book/(\d+)/",
            RegexOptions.IgnoreCase);
        return listM.Success ? $"https://www.69shuba.com/book/{listM.Groups[1].Value}/" : url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        if (CloudflareHelper.IsChallenge(html))
            throw new CloudflareExpiredException("69shuba.com");

        // ── Book ID ───────────────────────────────────────────────────────────
        string bookId = Regex.Match(indexUrl, @"/(?:book|txt)/(\d+)").Groups[1].Value;

        // Strip scripts/styles to avoid matching nav/ad text
        string cleanHtml = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.IgnoreCase);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "", RegexOptions.IgnoreCase);

        // ── Title ─────────────────────────────────────────────────────────────
        // Prefer <h1 class="bookname"> — take only direct text before any child tag
        string title = "";
        var h1m = Regex.Match(cleanHtml, @"<h1[^>]*class=""[^""]*bookname[^""]*""[^>]*>\s*([^<]+)", RegexOptions.IgnoreCase);
        if (h1m.Success) title = h1m.Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            h1m = Regex.Match(cleanHtml, @"<h1[^>]*>\s*([^<]+)", RegexOptions.IgnoreCase);
            if (h1m.Success) title = h1m.Groups[1].Value.Trim();
        }
        // Try og:title (most reliable — contains just the book name)
        if (string.IsNullOrWhiteSpace(title))
        {
            var ogT = Regex.Match(cleanHtml, @"<meta[^>]+property=""og:title""[^>]+content=""([^""]+)""", RegexOptions.IgnoreCase);
            if (!ogT.Success) ogT = Regex.Match(cleanHtml, @"<meta[^>]+content=""([^""]+)""[^>]+property=""og:title""", RegexOptions.IgnoreCase);
            if (ogT.Success) title = ogT.Groups[1].Value.Trim();
        }
        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(cleanHtml, @"<title[^>]*>([^<|_–\-]+)", RegexOptions.IgnoreCase).Groups[1].Value.Trim();
        // Strip common site suffixes appended to titles (SEO junk)
        title = Regex.Replace(title, @"\s*[,，]\s*.*$", "").Trim();
        title = Regex.Replace(title, @"\s*[-_|–]\s*.*$", "").Trim();
        title = Regex.Replace(title, @"\s*(最新章节|无弹窗|全文阅读|免费阅读).*$", "").Trim();

        // ── Author ────────────────────────────────────────────────────────────
        // 作者：<a ...>name</a>  or  作者：name
        string author = "Unknown";
        var am = Regex.Match(html,
            @"作者[：:]\s*<a[^>]*>([^<]+)</a>",
            RegexOptions.IgnoreCase);
        if (!am.Success)
            am = Regex.Match(html, @"作者[：:]\s*([^\s<\n,，]+)");
        if (am.Success) author = am.Groups[1].Value.Trim();

        // ── Chapter list ──────────────────────────────────────────────────────
        bool hasCatalogContainer = ExtractCatalogContainer(html) != null;
        var chapterRefs = ParseChapterList(html, indexUrl);

        if (chapterRefs.Count == 0 && (string.IsNullOrWhiteSpace(html) || html.Length < 500))
        {
            throw new InvalidOperationException($"Empty or truncated HTML received from {indexUrl}");
        }

        // If we only received the .htm info page (no #catalog and at most the 5 preview chapters),
        // point BookService to the full catalog page link if available.
        string? chapterListUrl = (!hasCatalogContainer && chapterRefs.Count <= 5)
            ? FindFullCatalogUrl(html, indexUrl, bookId)
            : null;

        // ── Cover ─────────────────────────────────────────────────────────────
        // Try og:image / img tag in the chapter list page first
        string? cover = null;
        var imgM = Regex.Match(html,
            @"<img[^>]+src=[""'](https?://[^""']*/" + Regex.Escape(bookId) + @"[^""']*\.(jpg|png|webp))[""']",
            RegexOptions.IgnoreCase);
        if (imgM.Success) cover = imgM.Groups[1].Value.Trim();

        if (cover == null)
        {
            var ogM = Regex.Match(html,
                @"<meta[^>]+property=[""']og:image[""'][^>]+content=[""']([^""']+)[""']",
                RegexOptions.IgnoreCase);
            if (!ogM.Success)
                ogM = Regex.Match(html,
                    @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']og:image[""']",
                    RegexOptions.IgnoreCase);
            if (ogM.Success) cover = ogM.Groups[1].Value.Trim();
        }

        // Fallback: construct the CDN cover URL directly from the book ID.
        // 69shuba stores covers at cdn.cdnshu.com/files/article/image/{prefix}/{bookId}/{bookId}s.jpg
        // where prefix = floor(bookId / 1000).
        if (cover == null && int.TryParse(bookId, out int bid))
        {
            int prefix = bid / 1000;
            cover = $"https://cdn.cdnshu.com/files/article/image/{prefix}/{bookId}/{bookId}s.jpg";
        }

        return new IndexInfo(title, author, chapterRefs, cover, ChapterListUrl: chapterListUrl);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        string bookId = Regex.Match(listUrl, @"/(?:book|txt)/(\d+)").Groups[1].Value;
        string? catalogHtml = ExtractCatalogContainer(html);
        string searchHtml = catalogHtml ?? html;

        // When falling back outside a dedicated catalog container, strip any "latest 5 chapters"
        // preview block (.quik / .newlist) provided chapter links also exist elsewhere in the HTML.
        if (catalogHtml == null)
        {
            string withoutPreview = Regex.Replace(searchHtml,
                @"<(?:div|ul)\b[^>]*\bclass\s*=\s*[""'][^""']*\b(?:quik|newlist|lastupdate)\b[^""']*[""'][^>]*>[\s\S]*?</(?:div|ul)>",
                "", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(withoutPreview, @"/(?:txt|book)/\d+/\d+", RegexOptions.IgnoreCase))
                searchHtml = withoutPreview;
        }

        string idPattern = string.IsNullOrEmpty(bookId) ? @"\d+" : Regex.Escape(bookId);
        string hrefUrlPattern = string.IsNullOrEmpty(bookId)
            ? @"^(?:https?://[^/""']+)?/(?:txt|book)/(\d+)/(\d+)(?:\.html?)?(?:[?#].*)?$"
            : @"^(?:https?://[^/""']+)?/(?:txt|book)/(" + idPattern + @")/(\d+)(?:\.html?)?(?:[?#].*)?$";

        var extracted = ExtractChapterEntries(searchHtml, hrefUrlPattern);
        if (extracted.Count == 0 && catalogHtml != null && !string.IsNullOrEmpty(bookId))
        {
            extracted = ExtractChapterEntries(searchHtml,
                @"^(?:https?://[^/""']+)?/(?:txt|book)/(\d+)/(\d+)(?:\.html?)?(?:[?#].*)?$");
        }

        // Deduplicate by ChapterId, preferring entries with an explicit data-num attribute
        var deduped = extracted
            .GroupBy(x => x.ChapterId)
            .Select(g => g.OrderByDescending(x => x.DataNum.HasValue).ThenBy(x => x.Order).First())
            .ToList();

        // Sort ascending into true reading order (Chapter 1 at index 0).
        // 69shuba often renders #catalog newest-first and includes a "latest 5 chapters" block;
        // sorting by <li data-num="N"> first (and 64-bit chapter ID fallback) prevents the last
        // 5 chapters from appearing first.
        bool hasDataNum = deduped.Count > 0 && deduped.Count(x => x.DataNum.HasValue) > deduped.Count / 2;
        var sorted = hasDataNum
            ? deduped.OrderBy(x => x.DataNum ?? int.MaxValue).ThenBy(x => x.ChapterIdLong).ThenBy(x => x.Order).ToList()
            : deduped.OrderBy(x => x.ChapterIdLong).ThenBy(x => x.Order).ToList();

        return sorted
            .Select((x, i) => new ChapterRef(
                x.Url,
                string.IsNullOrWhiteSpace(x.Title) ? $"Chapter {i + 1}" : x.Title))
            .ToList();
    }

    private static List<(string ChapterId, long ChapterIdLong, int? DataNum, int Order, string Url, string Title)>
        ExtractChapterEntries(string searchHtml, string hrefUrlPattern)
    {
        var extracted = new List<(string ChapterId, long ChapterIdLong, int? DataNum, int Order, string Url, string Title)>();
        var liRegex = new Regex(@"<li\b([^>]*)>([\s\S]*?)</li>", RegexOptions.IgnoreCase);
        var anchorRegex = new Regex(@"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""'][^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase);
        var dataNumRegex = new Regex(@"\bdata-num\s*=\s*[""']?(\d+)[""']?", RegexOptions.IgnoreCase);
        var urlRegex = new Regex(hrefUrlPattern, RegexOptions.IgnoreCase);

        void TryAddAnchor(Match anchor, int? dataNum)
        {
            string href = anchor.Groups[1].Value.Trim();
            var urlM = urlRegex.Match(href);
            if (!urlM.Success) return;

            string matchedBookId = urlM.Groups[1].Value;
            string chapterId = urlM.Groups[2].Value;
            long chapterIdLong = long.TryParse(chapterId, out long cid) ? cid : 0;

            string rawTitle = Regex.Replace(anchor.Groups[2].Value, @"<[^>]+>", "");
            string title = System.Net.WebUtility.HtmlDecode(rawTitle.Trim());
            string chapterUrl = BuildChapterUrl(href, matchedBookId, chapterId);

            extracted.Add((chapterId, chapterIdLong, dataNum, extracted.Count, chapterUrl, title));
        }

        foreach (Match li in liRegex.Matches(searchHtml))
        {
            var anchor = anchorRegex.Match(li.Groups[2].Value);
            if (!anchor.Success) continue;

            int? dataNum = null;
            var dnM = dataNumRegex.Match(li.Groups[1].Value);
            if (dnM.Success && int.TryParse(dnM.Groups[1].Value, out int dn) && dn > 0)
                dataNum = dn;

            TryAddAnchor(anchor, dataNum);
        }

        if (extracted.Count == 0)
        {
            foreach (Match anchor in anchorRegex.Matches(searchHtml))
                TryAddAnchor(anchor, null);
        }

        return extracted;
    }

    private static string BuildChapterUrl(string href, string bookId, string chapterId)
    {
        if (Uri.TryCreate(href, UriKind.Absolute, out var absUri))
            return $"https://www.69shuba.com{absUri.AbsolutePath}";
        if (href.StartsWith('/'))
            return $"https://www.69shuba.com{href.Split('?', '#')[0]}";
        return $"https://www.69shuba.com/txt/{bookId}/{chapterId}";
    }

    private static string? ExtractCatalogContainer(string html)
    {
        foreach (var openPattern in new[]
        {
            @"<div\b[^>]*\bid\s*=\s*[""']catalog[""'][^>]*>",
            @"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bcatalog\b[^""']*[""'][^>]*>",
            @"<div\b[^>]*\bclass\s*=\s*[""'][^""']*\bmu_contain\b[^""']*[""'][^>]*>",
            @"<div\b[^>]*\bid\s*=\s*[""']list[""'][^>]*>",
        })
        {
            var m = Regex.Match(html, openPattern, RegexOptions.IgnoreCase);
            if (!m.Success) continue;

            int start = m.Index + m.Length;
            int depth = 1;
            int pos = start;
            var tagRegex = new Regex(@"</?div\b[^>]*>", RegexOptions.IgnoreCase);
            foreach (Match tag in tagRegex.Matches(html, start))
            {
                if (tag.Value.StartsWith("</", StringComparison.Ordinal))
                    depth--;
                else if (!tag.Value.EndsWith("/>", StringComparison.Ordinal))
                    depth++;

                if (depth == 0)
                {
                    pos = tag.Index;
                    break;
                }
            }

            string inner = depth == 0 ? html[start..pos] : html[start..];
            if (Regex.IsMatch(inner, @"/(?:txt|book)/\d+/\d+", RegexOptions.IgnoreCase))
                return inner;
        }
        return null;
    }

    private static string? FindFullCatalogUrl(string html, string indexUrl, string bookId)
    {
        var linkM = Regex.Match(html,
            @"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""'][^>]*>[^<]*(?:完整目录|全部章节|查看目录)[^<]*</a>",
            RegexOptions.IgnoreCase);
        if (!linkM.Success)
        {
            linkM = Regex.Match(html,
                @"<a\b[^>]*\bclass\s*=\s*[""'][^""']*\bmore-btn\b[^""']*[""'][^>]*\bhref\s*=\s*[""']([^""']+)[""']",
                RegexOptions.IgnoreCase);
        }
        if (!linkM.Success)
        {
            linkM = Regex.Match(html,
                @"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""'][^>]*\bclass\s*=\s*[""'][^""']*\bmore-btn\b[^""']*[""']",
                RegexOptions.IgnoreCase);
        }

        string? candidate = null;
        if (linkM.Success)
        {
            string rawHref = linkM.Groups[1].Value.Trim();
            if (Uri.TryCreate(indexUrl, UriKind.Absolute, out var baseUri) &&
                Uri.TryCreate(baseUri, rawHref, out var resolved))
            {
                candidate = resolved.ToString();
            }
        }
        else if (!string.IsNullOrEmpty(bookId))
        {
            candidate = $"https://www.69shuba.com/book/{bookId}/";
        }

        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        if (string.Equals(candidate, indexUrl, StringComparison.OrdinalIgnoreCase))
            return null;

        return candidate;
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return new List<string>();

        if (CloudflareHelper.IsChallenge(html))
            throw new CloudflareExpiredException("69shuba.com");

        // Remove noise blocks first
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<nav[\s\S]*?</nav>",       "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<header[\s\S]*?</header>", "", RegexOptions.IgnoreCase);
        html = Regex.Replace(html, @"<footer[\s\S]*?</footer>", "", RegexOptions.IgnoreCase);

        // 69shuba chapter content:
        // Main container is <div class="txtnav">.
        // Inside .txtnav, the layout is:
        //   1. <div class="txtinfo hide720">...</div> (breadcrumb navigation)
        //   2. <div class="txtright" id="txtright">...</div> (font/bookmark buttons)
        //   3. <h1>Chapter Title</h1>
        //   4. <div class="contentadv">...</div> (ad banner)
        //   5. [Novel paragraphs separated by <br><br> or <p>]
        //   6. <div class="page1">...</div> (bottom prev/next chapter navigation)
        string? content = null;

        var txtNavMatch = Regex.Match(html, @"<div[^>]+class=""[^""]*txtnav[^""]*""[^>]*>([\s\S]+)", RegexOptions.IgnoreCase);
        if (txtNavMatch.Success)
        {
            string raw = txtNavMatch.Groups[1].Value;

            // In 69shuba, <h1> is placed directly above the story text (below txtinfo and txtright).
            // Taking everything after </h1> eliminates all header and navigation noise cleanly.
            int h1End = raw.IndexOf("</h1>", StringComparison.OrdinalIgnoreCase);
            if (h1End >= 0 && (raw.Length - h1End) > 50)
            {
                raw = raw[(h1End + 5)..];
            }

            // Cut off at the bottom pagination / tools / footer
            var endMatch = Regex.Match(raw, @"<div[^>]+class=""[^""]*(?:page1|bottom-ad|txtbottom|bottom_tools|page_bottom)[^""]*""", RegexOptions.IgnoreCase);
            if (endMatch.Success)
            {
                raw = raw[..endMatch.Index];
            }
            else
            {
                int lastDiv = raw.LastIndexOf("</div>", StringComparison.OrdinalIgnoreCase);
                if (lastDiv > 200)
                    raw = raw[..lastDiv];
            }

            content = raw;
        }

        // Secondary / fallback containers if .txtnav was not matched
        if (content == null)
        {
            foreach (var pattern in new[]
            {
                @"<div[^>]+id=""content""[^>]*>([\s\S]+?)</div>\s*</div>",
                @"<div[^>]+id=""content""[^>]*>([\s\S]+)",
                @"<div[^>]+class=""[^""]*\bcontent\b[^""]*""[^>]*>([\s\S]+)",
                @"<div[^>]+class=""[^""]*read_content[^""]*""[^>]*>([\s\S]+)",
                @"<div[^>]+id=""htmlContent""[^>]*>([\s\S]+)",
                @"<div[^>]+id=""txt""[^>]*>([\s\S]+)",
                @"<article[^>]*>([\s\S]+?)</article>",
            })
            {
                var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
                if (m.Success && m.Groups[1].Value.Length > 200)
                {
                    content = m.Groups[1].Value;
                    break;
                }
            }
        }

        content ??= html;

        // Clean out any embedded UI/ad containers (run multiple passes to collapse nested divs)
        for (int pass = 0; pass < 3; pass++)
        {
            content = Regex.Replace(content, @"<div[^>]+class=""[^""]*txtinfo[^""]*""[^>]*>[\s\S]*?</div>", "", RegexOptions.IgnoreCase);
            content = Regex.Replace(content, @"<div[^>]+class=""[^""]*hide720[^""]*""[^>]*>[\s\S]*?</div>", "", RegexOptions.IgnoreCase);
            content = Regex.Replace(content, @"<div[^>]+(?:class=""[^""]*txtright[^""]*""|id=""txtright"")[^>]*>[\s\S]*?</div>", "", RegexOptions.IgnoreCase);
            content = Regex.Replace(content, @"<div[^>]+class=""[^""]*(?:contentadv|bottom-ad|err_tips|page1|txtbottom|bottom_tools)[^""]*""[^>]*>[\s\S]*?</div>", "", RegexOptions.IgnoreCase);
        }
        content = Regex.Replace(content, @"<h1[^>]*>[\s\S]*?</h1>", "", RegexOptions.IgnoreCase);

        // Convert <br> and <p> to newlines, strip remaining tags
        content = Regex.Replace(content, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        content = Regex.Replace(content, @"</?p[^>]*>",  "\n", RegexOptions.IgnoreCase);
        content = Regex.Replace(content, @"</?div[^>]*>", "\n", RegexOptions.IgnoreCase);
        content = Regex.Replace(content, @"<[^>]+>",   "");
        content = System.Net.WebUtility.HtmlDecode(content);

        var result = new List<string>();
        foreach (var line in content.Split('\n'))
        {
            string trimmed = line.Trim('\r', ' ', '\t', '\u3000', '\u00A0', '\u2002', '\u2003', '\u2009', '\uFEFF');
            if (trimmed.Length == 0) continue;

            // Filter out common site watermarks and URLs
            if (trimmed.Contains("69shuba", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("69shu", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(trimmed, @"https?://", RegexOptions.IgnoreCase))
            {
                continue;
            }

            // Keep lines with CJK characters or Chinese dialogue/punctuation
            if (Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]") ||
                (trimmed.Length >= 2 && Regex.IsMatch(trimmed, @"^[""“”'‘’（(].*[""“”'‘’）)…?!？！~]$")))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}
