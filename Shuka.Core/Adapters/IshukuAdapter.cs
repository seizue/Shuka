using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Adapter for ishuku.net (爱书库) — Simplified Chinese novel site.
///
/// Index URL format: https://ishuku.net/books/{bookId}
/// Chapter list API: https://ishuku.net/api/books/{bookId}/chapters   (JSON array)
/// Chapter content API: https://ishuku.net/api/books/{bookId}/chapters/{chapterId}  (JSON)
/// No Cloudflare protection. UTF-8 encoding.
/// </summary>
public class IshukuAdapter : ISiteAdapter
{
    public string SiteName => "ishuku.net";
    public bool RequiresCfBypass => false;

    /// <summary>
    /// ishuku.net gates chapter content behind an anonymous reader session: the first chapter is
    /// served without one, but every later chapter returns 401 (chapter_session_required) until
    /// the client POSTs this endpoint, which replies 204 with a books_reader cookie. HttpFetcher
    /// performs the handshake on the first 401 and retries the GET.
    /// </summary>
    public string? ReaderSessionUrl => "https://ishuku.net/api/reader/session";

    public bool Matches(string url) =>
        url.Contains("ishuku.net", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http")) url = "https://" + url;
        var m = Regex.Match(url, @"^(https?://(?:www\.)?ishuku\.net/books/[^/?#]+)(?:[/?#].*)?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (m.Success) return m.Groups[1].Value;
        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string bookId = Regex.Match(indexUrl, @"/books/([^/?#]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value;

        string cleanHtml = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Title: try <h1> first
        string title = Regex.Match(cleanHtml, @"<h1[^>]*>\s*([^<]+?)\s*</h1>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(title))
            title = AdapterHelpers.ExtractMetaContent(html, "og:title") ?? title;
        if (string.IsNullOrWhiteSpace(title))
            title = bookId;

        // Author
        string author = "Unknown";
        var am = Regex.Match(cleanHtml, @"作者[：:]\s*<[^>]+>([^<]+)<", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!am.Success) am = Regex.Match(cleanHtml, @"作者[：:]\s*([^\s<\n,，]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (am.Success) author = am.Groups[1].Value.Trim();

        // Cover: construct directly from bookId — the SPA page has no server-rendered og:image
        string? cover = string.IsNullOrEmpty(bookId) ? null : $"https://ishuku.net/covers/{bookId}";

        // No chapters from HTML — API returns them
        string chapterListUrl = $"https://ishuku.net/api/books/{bookId}/chapters";
        return new IndexInfo(title, author, new List<ChapterRef>(), cover, ChapterListUrl: chapterListUrl);
    }

    public List<ChapterRef> ParseChapterList(string json, string listUrl)
    {
        string bookId = Regex.Match(listUrl, @"/api/books/([^/]+)/chapters", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var arr = doc.RootElement;
            if (arr.ValueKind != JsonValueKind.Array) return new List<ChapterRef>();

            var chapters = new List<ChapterRef>();
            foreach (var el in arr.EnumerateArray())
            {
                string chapterId = el.TryGetProperty("id", out var idProp)
                    ? (idProp.ValueKind == JsonValueKind.String ? idProp.GetString() ?? "" : idProp.GetRawText())
                    : "";
                string chTitle = el.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? "" : "";
                if (string.IsNullOrEmpty(chapterId)) continue;
                if (string.IsNullOrWhiteSpace(chTitle)) chTitle = $"Chapter {chapters.Count + 1}";
                string url = $"https://ishuku.net/api/books/{bookId}/chapters/{chapterId}";
                chapters.Add(new ChapterRef(url, chTitle));
            }
            return chapters;
        }
        catch (Exception ex)
        {
            ShukaDiagnostics.Swallowed("Ishuku.ParseChapterList", ex);
            return new List<ChapterRef>();
        }
    }

    public List<string> ExtractChapterText(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();

        string contentHtml;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("content_html", out var htmlProp))
                return new List<string>();
            contentHtml = htmlProp.GetString() ?? "";
        }
        catch (Exception ex)
        {
            ShukaDiagnostics.Swallowed("Ishuku.ExtractChapterText", ex);
            return new List<string>();
        }

        if (string.IsNullOrWhiteSpace(contentHtml)) return new List<string>();

        // Convert <p> and <br> to newlines, strip remaining tags, decode entities
        string text = Regex.Replace(contentHtml, @"<p[^>]*>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        text = Regex.Replace(text, @"</p>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        text = Regex.Replace(text, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        text = Regex.Replace(text, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        text = System.Net.WebUtility.HtmlDecode(text);

        var result = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            string trimmed = line.Trim('\r', ' ', '\t', '\u3000', '\u00A0', '\u2002', '\u2003', '\u2009', '\uFEFF');
            if (trimmed.Length == 0) continue;

            // Keep lines with CJK characters or Chinese dialogue/punctuation
            if (Regex.IsMatch(trimmed, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) ||
                (trimmed.Length >= 2 && Regex.IsMatch(trimmed, @"^[""""'''（(].*[""""'''）)…?!？！~]$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout)))
            {
                result.Add(trimmed);
            }
        }
        return result;
    }
}
