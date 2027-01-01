using System.Net;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Site adapter for mtl-novel.com — pre-translated (MTL) Chinese/Korean/Japanese web novels.
///
/// Accepted URL formats:
///   https://mtl-novel.com/novel/{slug}/                 (novel index)
///   https://mtl-novel.com/novel/{slug}/{chapter}/       (chapter → novel index)
///
/// A WordPress site served over plain HTTP (no Cloudflare challenge). The index page carries
/// metadata directly in the markup (<c>h1.entry-title</c>, the Details table, <c>img.main-tmb</c>)
/// and the full chapter list as <c>a.ch-link</c> anchors grouped under <c>details.ch-group</c>.
/// Chapter bodies sit in <c>&lt;div id="chapter-par"&gt;</c> as one <c>&lt;p&gt;</c> per line.
/// Content is already English, so <see cref="BookService.ShouldTranslate"/> skips Shuka's own
/// translation (<see cref="BookService.IsEnglishOnlySource"/>).
/// </summary>
public class MtlNovelAdapter : ISiteAdapter
{
    private const string Host = "https://mtl-novel.com";

    public string SiteName                 => "mtl-novel.com";
    public bool   RequiresCfBypass         => false;  // plain HTML over HTTP — no Cloudflare challenge
    public bool   StopOnFirstLockedChapter => false;

    public bool Matches(string url) => IsMtlNovelUrl(url);

    /// <summary>mtl-novel.com already serves English — skip Shuka translation.</summary>
    public static bool IsMtlNovelUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.Contains("mtl-novel.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the URL points to a mtl-novel.com chapter page (e.g. .../novel/{slug}/{chapter}/).</summary>
    public static bool IsMtlNovelChapterUrl(string url) =>
        IsMtlNovelUrl(url) && ChapterPathRe.IsMatch(url);

    private static readonly Regex NovelUrlRe = new(
        @"^https?://(?:www\.)?mtl-novel\.com/novel/(?<slug>[^/?#]+)(?:/.*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    // A chapter URL has a segment after the novel slug (e.g. /novel/{slug}/chapter-1-x/ or /novel/{slug}/the-next-morning/).
    private static readonly Regex ChapterPathRe = new(
        @"mtl-novel\.com/novel/[^/?#]+/[^/?#]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex TitleH1Re = new(
        @"<h1\b[^>]*\bclass=[""'][^""']*\bentry-title\b[^""']*[""'][^>]*>(?<t>.*?)</h1>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex TitleTagRe = new(
        @"<title>(?<t>.*?)</title>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex AuthorRowRe = new(
        @"<td\b[^>]*\bclass=[""'][^""']*\btbl-lbl\b[^""']*[""'][^>]*>\s*Author\s*</td>\s*<td\b[^>]*>(?<t>.*?)</td>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex CoverImgRe = new(
        @"<img\b[^>]*\bclass=[""'][^""']*\bmain-tmb\b[^""']*[""'][^>]*>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex DataSrcRe = new(
        @"\bdata-src=[""'](?<u>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex SrcRe = new(
        @"\bsrc=[""'](?<u>[^""']+)[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChLinkRe = new(
        @"<a\b[^>]*\bclass=[""'][^""']*\bch-link\b[^""']*[""'][^>]*\bhref=[""'](?<url>[^""']+)[""'][^>]*>(?<inner>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex StrongNumRe = new(
        @"<strong\b[^>]*>\s*#(?<n>\d+)\s*</strong>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex StrongTagRe = new(
        @"<strong\b[^>]*>.*?</strong>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex UrlChapterNumRe = new(
        @"/chapter-(\d+)(?:[-/?#]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    // Chapter body container and its line separators.
    private const string ChapterParPattern = @"<div\b[^>]*\bid=[""']chapter-par[""'][^>]*>";
    private const string PostContentPattern = @"<div\b[^>]*\bclass=[""'][^""']*\bpost-content\b[^""']*[""'][^>]*>";

    private static readonly Regex ParagraphRe = new(
        @"<p\b[^>]*>(?<body>[\s\S]*?)</p>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex BrRe = new(
        @"<br\s*/?>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ScriptStyleRe = new(
        @"<(script|style)\b[^>]*>[\s\S]*?</\1>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex TagStripRe = new(
        @"<[^>]+>",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    public string NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        url = url.Trim();
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;

        var m = NovelUrlRe.Match(url);
        if (!m.Success) return url;

        string slug = m.Groups["slug"].Value;
        return string.IsNullOrEmpty(slug) ? url : $"{Host}/novel/{slug}/";
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string title  = "Unknown";
        string author = "Unknown";
        string? cover = null;

        var tm = TitleH1Re.Match(html);
        if (tm.Success)
        {
            string t = CleanText(tm.Groups["t"].Value);
            if (!string.IsNullOrWhiteSpace(t)) title = t;
        }
        if (title == "Unknown")
        {
            var tt = TitleTagRe.Match(html);
            if (tt.Success)
            {
                string t = CleanText(tt.Groups["t"].Value);
                int sep = t.IndexOf(" – ", StringComparison.Ordinal);
                if (sep > 0) t = t[..sep].Trim();
                if (!string.IsNullOrWhiteSpace(t)) title = t;
            }
        }

        var am = AuthorRowRe.Match(html);
        if (am.Success)
        {
            string a = CleanText(am.Groups["t"].Value);
            if (!string.IsNullOrWhiteSpace(a)) author = a;
        }

        var cm = CoverImgRe.Match(html);
        if (cm.Success) cover = ExtractImageUrl(cm.Value);

        var chapters = ParseChapterList(html, indexUrl);
        return new IndexInfo(title, author, chapters, cover);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        var result = new List<ChapterRef>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        int index = 0;
        foreach (Match m in ChLinkRe.Matches(html))
        {
            string url = AdapterHelpers.ResolveUrl(listUrl, m.Groups["url"].Value.Trim());
            if (string.IsNullOrWhiteSpace(url)) continue;

            index++;
            string inner = m.Groups["inner"].Value;

            int order = 0;
            var numM = StrongNumRe.Match(inner);
            if (numM.Success && int.TryParse(numM.Groups["n"].Value, out int n))
                order = n;
            else
            {
                var urlM = UrlChapterNumRe.Match(url);
                if (urlM.Success && int.TryParse(urlM.Groups[1].Value, out int un))
                    order = un;
                else
                    order = index;
            }

            string title = CleanText(StrongTagRe.Replace(inner, ""));
            string display = string.IsNullOrWhiteSpace(title)
                ? $"Chapter {order}"
                : $"Chapter {order}: {title}";

            result.Add(new ChapterRef(url, display));
        }

        return result;
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        string? inner = AdapterHelpers.ExtractBalancedTag(html, ChapterParPattern, "div");
        inner ??= AdapterHelpers.ExtractBalancedTag(html, PostContentPattern, "div");
        if (string.IsNullOrWhiteSpace(inner)) return [];

        inner = ScriptStyleRe.Replace(inner, "");

        var lines = new List<string>();
        foreach (Match m in ParagraphRe.Matches(inner))
        {
            string body = BrRe.Replace(m.Groups["body"].Value, "\n");
            body = TagStripRe.Replace(body, "");
            body = WebUtility.HtmlDecode(body);

            foreach (string raw in body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length > 0) lines.Add(line);
            }
        }

        return lines;
    }

    private static string? ExtractImageUrl(string imgTag)
    {
        var m = DataSrcRe.Match(imgTag);
        if (!m.Success) m = SrcRe.Match(imgTag);
        if (!m.Success) return null;

        string u = WebUtility.HtmlDecode(m.Groups["u"].Value).Trim();
        return u.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? u : null;
    }

    private static string CleanText(string htmlFragment)
    {
        string plain = TagStripRe.Replace(htmlFragment, "");
        plain = WebUtility.HtmlDecode(plain);
        return plain.Replace("\r", "").Replace("\n", " ").Trim();
    }
}
