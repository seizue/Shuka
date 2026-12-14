using System.Net;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for situu.cc (思兔阅读) — a popular Chinese novel reader site.
/// </summary>
public class SituuAdapter : ISiteAdapter
{
    public string SiteName => "situu.cc";

    public bool Matches(string url) =>
        url.Contains("situu.cc", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (url.StartsWith("http://")) url = "https://" + url[7..];
        if (!url.StartsWith("http")) url = "https://" + url;

        // Strip chapter suffix: e.g. https://www.situu.cc/85_85861/22864833.html -> https://www.situu.cc/85_85861/
        // Scoped to situu book IDs (digits_digits) so listing pages such as /danmei/index_2.html are left intact.
        url = Regex.Replace(url, @"^(https?://(?:www\.)?situu\.cc)/(\d+_\d+)/\d+\.html$", "$1/$2/",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Ensure a trailing slash for directory-style book URLs, but never mutate file URLs.
        if (!url.EndsWith("/") && !url.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            url += "/";
        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        // Extract book ID (e.g. 85_85861)
        var idM = Regex.Match(indexUrl, @"/(\d+_\d+)(?:/|$)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        string bookId = idM.Success ? idM.Groups[1].Value : "";

        // Extract Title
        string title = "";
        var titleM = Regex.Match(html, @"<div class=""book-describe"">[\s\S]*?<h1>([\s\S]*?)</h1>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (titleM.Success) title = titleM.Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            var ogT = Regex.Match(html, @"<meta[^>]+property=""og:title""[^>]+content=""([^""]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!ogT.Success) ogT = Regex.Match(html, @"<meta[^>]+content=""([^""]+)""[^>]+property=""og:title""", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (ogT.Success) title = ogT.Groups[1].Value.Trim();
        }
        if (string.IsNullOrWhiteSpace(title))
        {
            title = Regex.Match(html, @"<title[^>]*>([^<|_–\-]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();
        }
        title = Regex.Replace(title, @"\s*(最新章节|无弹窗|全文阅读|免费阅读).*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();

        // Extract Author
        string author = "Unknown";
        var am = Regex.Match(html, @"作者[：:]\s*<a[^>]*>([^<]+)</a>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!am.Success) am = Regex.Match(html, @"作者[：:]\s*([^\s【\n】<&]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (am.Success) author = am.Groups[1].Value.Trim();

        // Extract Chapters
        string listHtml = AdapterHelpers.ExtractBalancedTag(
            html,
            @"<div[^>]+class=[""'][^""']*\bbook-list\b[^""']*[""'][^>]*>",
            "div") ?? html;

        var chapterMatches = Regex.Matches(listHtml,
            @"href=[""']([^""']*/" + Regex.Escape(bookId) + @"/\d+\.html)[""'][^>]*>([^<]*)</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var chapters = chapterMatches
            .Cast<Match>()
            .Select(m => new
            {
                Url = m.Groups[1].Value.Trim(),
                Title = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim())
            })
            .DistinctBy(x => x.Url)
            // Sort by the numeric chapter index in the URL (/{bookId}/{num}.html) so that
            // sites listing chapters newest-first don't download in reverse order.
            .OrderBy(x =>
            {
                var nm = Regex.Match(x.Url, @"/(\d+)\.html$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                return nm.Success && int.TryParse(nm.Groups[1].Value, out int n) ? n : int.MaxValue;
            })
            .Select(x => new ChapterRef(
                x.Url.StartsWith("http") ? x.Url : new Uri(new Uri(indexUrl), x.Url).ToString(),
                string.IsNullOrWhiteSpace(x.Title) ? "Chapter" : x.Title
            ))
            .ToList();

        // Extract Cover
        string? cover = null;
        var imgM = Regex.Match(html, @"<div class=""book-img"">[\s\S]*?<img[^>]+src=""([^""]+)""", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (imgM.Success) cover = imgM.Groups[1].Value.Trim();
        if (cover == null)
            cover = AdapterHelpers.ExtractMetaContent(html, "og:image");
        if (cover != null && !cover.StartsWith("http"))
        {
            cover = new Uri(new Uri(indexUrl), cover).ToString();
        }
        if (cover == null && !string.IsNullOrEmpty(bookId))
        {
            var parts = bookId.Split('_');
            if (parts.Length == 2)
            {
                cover = $"https://www.situu.cc/files/article/image/{parts[0]}/{parts[1]}/{parts[1]}s.jpg";
            }
        }

        return new IndexInfo(title, author, chapters, cover);
    }

    public List<string> ExtractChapterText(string html)
    {
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Body text is inside <div id="nr1"> or fallback to <div id="content">
        string? fragment = AdapterHelpers.ExtractBalancedTag(html, @"<div[^>]+id=[""']nr1[""'][^>]*>", "div");
        if (string.IsNullOrWhiteSpace(fragment))
            fragment = AdapterHelpers.ExtractBalancedTag(html, @"<div[^>]+id=[""']content[""'][^>]*>", "div");
        if (string.IsNullOrWhiteSpace(fragment)) fragment = html;

        // Convert breaks/paragraphs to newlines
        fragment = Regex.Replace(fragment, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        fragment = Regex.Replace(fragment, @"<p[^>]*>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        fragment = Regex.Replace(fragment, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

        string text = System.Net.WebUtility.HtmlDecode(fragment);

        var result = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            string trimmed = line.Trim().TrimStart('\u3000').Trim();
            if (trimmed.Length == 0) continue;

            // Situu specific noise lines
            if (trimmed.Contains("chuxianovel.com") ||
                trimmed.Contains("situu") ||
                trimmed.Contains("初夏小说") ||
                trimmed.Contains("支持书架") ||
                trimmed.Contains("www.") ||
                trimmed.Contains("http") ||
                trimmed.Contains("目录") ||
                trimmed.Contains("上一章") ||
                trimmed.Contains("下一章"))
            {
                continue;
            }

            // Keep lines containing CJK characters
            if (Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
            {
                result.Add(trimmed);
            }
        }

        return result;
    }
}
