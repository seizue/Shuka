using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Site adapter for wtr-lab.com — translated Chinese/Korean/Japanese web novels.
///
/// Accepted URL formats:
///   https://wtr-lab.com/en/novel/{rawId}/{slug}?tab=about          (novel index)
///   https://wtr-lab.com/en/novel/{rawId}/{slug}/chapter-{n}?service=web  (chapter → novel index)
///
/// The index page embeds novel metadata in Next.js <c>__NEXT_DATA__</c> and the full
/// chapter list is served by <c>/api/chapters/{rawId}</c>, both reachable over plain HTTP
/// (the site is not Cloudflare-protected). Chapter pages use <c>?service=web</c>, which runs
/// WTR-LAB's client-side browser translation into <c>.chapter-body .wtr-line</c> elements —
/// so <see cref="RequiresCfBypass"/> is <c>false</c>, and <see cref="FetchChapterBodyAsync"/>
/// requests browser JS rendering (<c>forceBypass: true</c>) only for chapters.
/// <see cref="BookService.ShouldTranslate"/> skips Shuka's own translation.
/// </summary>
public class WtrLabAdapter : ISiteAdapter
{
    private const string Host = "https://wtr-lab.com";

    public string SiteName                => "wtr-lab.com";
    public bool   RequiresCfBypass        => false;
    public bool   StopOnFirstLockedChapter => false;

    // wtr-lab rate-limits per request and answers with a Turnstile bot-check when chapters
    // are fetched back-to-back (measured: ~9/12 challenged unpaced vs ~1/8 paced at 3s).
    // English-only, so Shuka's translate-gated pacing is skipped — pace here instead.
    public int    ChapterFetchDelayMs     => 2500;

    public bool Matches(string url) => IsWtrLabUrl(url);

    /// <summary>wtr-lab.com (?service=web) already serves English in-browser — skip Shuka translation.</summary>
    public static bool IsWtrLabUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.Contains("wtr-lab.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the URL points to a wtr-lab.com chapter page (e.g. .../chapter-201?service=web).</summary>
    public static bool IsWtrLabChapterUrl(string url) =>
        IsWtrLabUrl(url) && ChapterPathRe.IsMatch(url);

    /// <summary>
    /// Parses the chapter order (the {n} in .../chapter-{n}) from a wtr-lab chapter URL.
    /// Returns -1 when the URL has no chapter segment. The reader wraps each chapter in
    /// &lt;div id="chapter-{order}"&gt;, so this value scopes DOM extraction to the requested
    /// chapter when the page (e.g. infinite-reader mode) has several chapters mounted.
    /// </summary>
    public static int GetChapterOrder(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return -1;
        var m = ChapterOrderRe.Match(url);
        return m.Success && int.TryParse(m.Groups[1].Value,
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int order)
            ? order
            : -1;
    }

    private static readonly Regex NovelUrlRe = new(
        @"^https?://(?:www\.)?wtr-lab\.com/(?:(?<locale>[a-z]{2}(?:-[a-z]{2})?)/)?novel/(?<rawId>\d+)(?:/(?<slug>[^/?#]+))?(?:/chapter-\d+)?/?(?:[?#].*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChapterPathRe = new(
        @"/novel/\d+(?:/[^/?#]+)?/chapter-\d+(?:[/?#]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChapterOrderRe = new(
        @"/chapter-(\d+)(?:[/?#]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex NextDataRe = new(
        @"<script\b[^>]*id=[""']__NEXT_DATA__[""'][^>]*>([\s\S]*?)</script>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex RawIdFromListUrlRe = new(
        @"/api/chapters/(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex SlugQueryRe = new(
        @"[?&]slug=([^&#]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex PreWrapRe = new(
        @"<pre\b[^>]*>([\s\S]*?)</pre>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ShukaExtractedRe = new(
        @"<div\b[^>]*id=[""']shuka-extracted[""'][^>]*>([\s\S]*?)</div>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex WtrLineRe = new(
        @"<div\b(?<attrs>[^>]*\bclass=[""'][^""']*\bwtr-line\b[^""']*[""'][^>]*)>(?<body>[\s\S]*?)</div>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex DataLineZeroRe = new(
        @"\bdata-line=[""']0[""']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChapterHeadingRe = new(
        @"^Chapter\s+\d+\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ParagraphRe = new(
        @"<p\b[^>]*>([\s\S]*?)</p>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex TagStripRe = new(
        @"<[^>]+>",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    private static readonly Regex TermMarkerRe = new(
        @"%\{([^|{}]+)\|[^}]*\}",
        RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    internal static string CleanTermMarkers(string text) =>
        string.IsNullOrEmpty(text) ? text : TermMarkerRe.Replace(text, "$1").Trim();

    public string NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        url = url.Trim();
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;

        var m = NovelUrlRe.Match(url);
        if (!m.Success) return url;

        string locale = m.Groups["locale"].Success && !string.IsNullOrWhiteSpace(m.Groups["locale"].Value)
            ? m.Groups["locale"].Value.ToLowerInvariant()
            : "en";
        string rawId = m.Groups["rawId"].Value;
        string slug  = m.Groups["slug"].Value;

        return string.IsNullOrEmpty(slug)
            ? $"{Host}/{locale}/novel/{rawId}"
            : $"{Host}/{locale}/novel/{rawId}/{slug}";
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string title  = "Unknown";
        string author = "Unknown";
        string? cover = null;
        string rawId  = "";
        string slug   = "";

        var urlMatch = NovelUrlRe.Match(indexUrl ?? "");
        if (urlMatch.Success)
        {
            rawId = urlMatch.Groups["rawId"].Value;
            slug  = urlMatch.Groups["slug"].Value;
        }

        if (TryExtractNextData(html, out var root) &&
            root.TryGetProperty("props", out var props) &&
            props.TryGetProperty("pageProps", out var pageProps) &&
            pageProps.TryGetProperty("serie", out var serie) &&
            serie.TryGetProperty("serie_data", out var sd) &&
            sd.ValueKind == JsonValueKind.Object)
        {
            if (sd.TryGetProperty("raw_id", out var rid) && rid.ValueKind == JsonValueKind.Number && rid.TryGetInt64(out long ridVal))
                rawId = ridVal.ToString();
            string jsonSlug = GetString(sd, "slug", "");
            if (!string.IsNullOrWhiteSpace(jsonSlug))
                slug = jsonSlug;

            if (sd.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                string t = CleanTermMarkers(GetString(data, "title", ""));
                if (!string.IsNullOrWhiteSpace(t)) title = t;

                string a = CleanTermMarkers(GetString(data, "author", ""));
                if (!string.IsNullOrWhiteSpace(a)) author = a;

                string img = GetString(data, "image", "");
                if (img.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    cover = img;
            }

            if (author == "Unknown")
            {
                string topAuthor = GetString(sd, "author", "");
                if (!string.IsNullOrWhiteSpace(topAuthor)) author = topAuthor.Trim();
            }
        }

        string? chapterListUrl = string.IsNullOrEmpty(rawId)
            ? null
            : string.IsNullOrEmpty(slug)
                ? $"{Host}/api/chapters/{rawId}"
                : $"{Host}/api/chapters/{rawId}?slug={Uri.EscapeDataString(slug)}";

        return new IndexInfo(title, author, [], cover, ChapterListUrl: chapterListUrl);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        var result = new List<ChapterRef>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        string rawId = "";
        var idM = RawIdFromListUrlRe.Match(listUrl ?? "");
        if (idM.Success) rawId = idM.Groups[1].Value;

        string slug = "";
        var slugM = SlugQueryRe.Match(listUrl ?? "");
        if (slugM.Success) slug = Uri.UnescapeDataString(slugM.Groups[1].Value);

        string json = UnwrapJsonPayload(html);
        if (!TryParseJson(json, out var root)) return result;

        if (!root.TryGetProperty("chapters", out var chapters) || chapters.ValueKind != JsonValueKind.Array)
            return result;

        var parsed = new List<(int Order, string Title)>();
        foreach (var ch in chapters.EnumerateArray())
        {
            if (ch.ValueKind != JsonValueKind.Object) continue;
            int order = ch.TryGetProperty("order", out var ord) &&
                        ord.ValueKind == JsonValueKind.Number &&
                        ord.TryGetInt32(out int ordVal)
                ? ordVal
                : parsed.Count + 1;

            string chTitle = GetString(ch, "title", "").Trim();
            if (string.IsNullOrWhiteSpace(chTitle))
                chTitle = $"Chapter {order}";

            parsed.Add((order, chTitle));
        }

        foreach (var (order, chTitle) in parsed.OrderBy(c => c.Order))
        {
            string url = string.IsNullOrEmpty(slug)
                ? $"{Host}/en/novel/{rawId}/chapter-{order}?service=web"
                : $"{Host}/en/novel/{rawId}/{slug}/chapter-{order}?service=web";
            result.Add(new ChapterRef(url, chTitle));
        }

        return result;
    }

    public async Task<string?> FetchChapterBodyAsync(IBrowserFetcher fetcher, ChapterRef chapter,
        Action<string>? log, CancellationToken ct) =>
        await fetcher.FetchAsync(chapter.Url, log: log, ct: ct, forceBypass: true);

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        // 1. Pre-extracted synthetic container produced by PlaywrightFetcher / WebViewCloudflareBypass
        var extracted = ShukaExtractedRe.Match(html);
        if (extracted.Success)
        {
            var paras = ExtractParagraphs(extracted.Groups[1].Value);
            if (paras.Count > 0) return paras;
        }

        // 2. Live DOM .wtr-line elements rendered by ?service=web
        var lineMatches = WtrLineRe.Matches(html);
        if (lineMatches.Count > 0)
        {
            var lines = new List<string>(lineMatches.Count);
            foreach (Match m in lineMatches)
            {
                string text = CleanText(m.Groups["body"].Value);
                if (string.IsNullOrWhiteSpace(text)) continue;

                // WTR-LAB prepends the chapter title as data-line="0"; skip it so the EPUB
                // heading isn't duplicated right beneath <h1>.
                if (lines.Count == 0 &&
                    DataLineZeroRe.IsMatch(m.Groups["attrs"].Value) &&
                    ChapterHeadingRe.IsMatch(text))
                    continue;

                lines.Add(text);
            }
            if (lines.Count > 0) return lines;
        }

        // 3. Fallback <p> tags inside .chapter-body
        int bodyIdx = html.IndexOf("chapter-body", StringComparison.OrdinalIgnoreCase);
        if (bodyIdx >= 0)
        {
            var paras = ExtractParagraphs(html[bodyIdx..]);
            if (paras.Count > 0) return paras;
        }

        return [];
    }

    private static List<string> ExtractParagraphs(string fragment)
    {
        var paras = new List<string>();
        foreach (Match m in ParagraphRe.Matches(fragment))
        {
            string text = CleanText(m.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(text))
                paras.Add(text);
        }
        return paras;
    }

    private static string CleanText(string htmlFragment)
    {
        string plain = TagStripRe.Replace(htmlFragment, "");
        plain = WebUtility.HtmlDecode(plain);
        return plain.Replace("\r", "").Replace("\n", " ").Trim();
    }

    internal static bool TryExtractNextData(string html, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(html)) return false;
        var m = NextDataRe.Match(html);
        if (!m.Success) return false;
        return TryParseJson(m.Groups[1].Value, out root);
    }

    internal static string UnwrapJsonPayload(string payload)
    {
        string trimmed = payload.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            return trimmed;

        var preM = PreWrapRe.Match(trimmed);
        if (preM.Success)
            return WebUtility.HtmlDecode(preM.Groups[1].Value).Trim();

        int firstBrace = trimmed.IndexOf('{');
        int lastBrace  = trimmed.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
            return trimmed[firstBrace..(lastBrace + 1)];

        return trimmed;
    }

    internal static bool TryParseJson(string json, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string GetString(JsonElement obj, string name, string fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? fallback
            : fallback;
}
