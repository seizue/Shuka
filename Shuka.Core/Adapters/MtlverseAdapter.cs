using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Site adapter for mtlverse.com — pre-translated Chinese/anime web-novel fan-fiction.
///
/// Accepted URL formats:
///   https://mtlverse.com/story/{slug}/                          (novel index)
///   https://mtlverse.com/story/{slug}/chapter-0001-{token}/     (chapter → novel index)
///
/// A WordPress + Fictioneer site served over plain HTTP (Cloudflare-fronted but no JS
/// challenge). The index page carries metadata in JSON-LD (<c>application/ld+json</c>) and
/// the full chapter list as <c>.chapter-group__list-item-link</c> anchors; chapter bodies sit
/// in <c>&lt;section id="chapter-content"&gt;</c> as <c>&lt;br&gt;</c>-separated lines.
/// Content is already English, so <see cref="BookService.ShouldTranslate"/> skips Shuka's own
/// translation (<see cref="BookService.IsEnglishOnlySource"/>).
/// </summary>
public class MtlverseAdapter : ISiteAdapter
{
    private const string Host = "https://mtlverse.com";

    public string SiteName                 => "mtlverse.com";
    public bool   RequiresCfBypass         => false;  // plain HTML over HTTP — no Cloudflare challenge
    public bool   StopOnFirstLockedChapter => false;

    public bool Matches(string url) => IsMtlverseUrl(url);

    /// <summary>mtlverse.com already serves English — skip Shuka translation.</summary>
    public static bool IsMtlverseUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.Contains("mtlverse.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the URL points to a mtlverse.com chapter page (e.g. .../story/{slug}/chapter-0001-x/).</summary>
    public static bool IsMtlverseChapterUrl(string url) =>
        IsMtlverseUrl(url) && ChapterPathRe.IsMatch(url);

    private static readonly Regex NovelUrlRe = new(
        @"^https?://(?:www\.)?mtlverse\.com/story/(?<slug>[^/?#]+)(?:/.*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChapterPathRe = new(
        @"/story/[^/?#]+/chapter-[^/?#]+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex LdJsonRe = new(
        @"<script\b[^>]*\btype=[""']application/ld\+json[""'][^>]*>([\s\S]*?)</script>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ChapterLinkRe = new(
        @"<a\b[^>]*\bhref=[""'](?<url>https?://(?:www\.)?mtlverse\.com/story/[^""']*?/chapter-[^""']*)[""'][^>]*\bclass=[""'][^""']*\bchapter-group__list-item-link\b[^""']*[""'][^>]*>(?<title>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex StoryTitleRe = new(
        @"<h1\b[^>]*\bclass=[""'][^""']*\bstory__identity-title\b[^""']*[""'][^>]*>(?<t>.*?)</h1>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex AuthorAnchorRe = new(
        @"<a\b[^>]*\bclass=[""'][^""']*\bauthor\b[^""']*[""'][^>]*>(?<t>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    private static readonly Regex TitleTagRe = new(
        @"<title>(?<t>.*?)</title>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);

    // Chapter body container and its line separators.
    // Quote-aware: a '>' inside a quoted attribute value must not terminate the tag. Fictioneer
    // emits Stimulus-style actions such as data-action="mouseup->fictioneer-suggestion#toggleFloatingButton",
    // where a naive [^>]*> would stop at the '>' inside "mouseup->" and leak the attribute tail into the text.
    private const string ContentSectionPattern =
        @"<section\b(?:[^>""']|""[^""]*""|'[^']*')*?\bid=[""']chapter-content[""'](?:[^>""']|""[^""]*""|'[^']*')*?>";

    private static readonly Regex BrRe = new(
        @"<br\s*/?>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex BlockEndRe = new(
        @"</(?:p|div|h[1-6]|li)>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    private static readonly Regex ScriptStyleRe = new(
        @"<(script|style)\b[^>]*>[\s\S]*?</\1>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    // Quote-aware tag matcher. A '>' inside a quoted attribute value (e.g. the Fictioneer
    // data-action="mousedown->fictioneer-chapter#fastClick" attribute) is part of the tag, not its
    // end; a naive <[^>]+> stops there and leaves "fictioneer-chapter#fastClick\">" in the text.
    private static readonly Regex TagStripRe = new(
        @"<(?:[^>""']|""[^""]*""|'[^']*')*>",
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
        return string.IsNullOrEmpty(slug) ? url : $"{Host}/story/{slug}/";
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string title  = "Unknown";
        string author = "Unknown";
        string? cover = null;

        if (TryExtractGraph(html, out var graph))
        {
            foreach (var node in graph.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object) continue;

                if (IsType(node, "Article"))
                {
                    string headline = GetString(node, "headline", "");
                    if (!string.IsNullOrWhiteSpace(headline)) title = headline.Trim();

                    if (node.TryGetProperty("author", out var authorEl))
                    {
                        if (authorEl.ValueKind == JsonValueKind.Object)
                        {
                            string name = GetString(authorEl, "name", "");
                            if (!string.IsNullOrWhiteSpace(name)) author = name.Trim();
                        }
                        else if (authorEl.ValueKind == JsonValueKind.String)
                        {
                            string name = authorEl.GetString() ?? "";
                            if (!string.IsNullOrWhiteSpace(name)) author = name.Trim();
                        }
                    }

                    string thumb = GetString(node, "thumbnailUrl", "");
                    if (cover is null && thumb.StartsWith("http", StringComparison.OrdinalIgnoreCase)) cover = thumb;
                }
                else if (IsType(node, "ImageObject"))
                {
                    string u = GetString(node, "url", "");
                    if (cover is null && u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) cover = u;
                }
            }
        }

        if (title == "Unknown")
        {
            var tm = StoryTitleRe.Match(html);
            if (tm.Success)
            {
                string t = CleanText(tm.Groups["t"].Value);
                if (!string.IsNullOrWhiteSpace(t)) title = t;
            }
        }
        if (title == "Unknown")
        {
            string? og = AdapterHelpers.ExtractMetaContent(html, "og:title");
            if (!string.IsNullOrWhiteSpace(og))
            {
                string t = WebUtility.HtmlDecode(og).Trim();
                int suffix = t.LastIndexOf(" - MTL Verse", StringComparison.OrdinalIgnoreCase);
                if (suffix > 0) t = t[..suffix].Trim();
                if (!string.IsNullOrWhiteSpace(t)) title = t;
            }
        }
        if (title == "Unknown")
        {
            var tm = TitleTagRe.Match(html);
            if (tm.Success)
            {
                string t = CleanText(tm.Groups["t"].Value);
                int suffix = t.LastIndexOf(" - MTL Verse", StringComparison.OrdinalIgnoreCase);
                if (suffix > 0) t = t[..suffix].Trim();
                if (!string.IsNullOrWhiteSpace(t)) title = t;
            }
        }

        if (author == "Unknown")
        {
            var am = AuthorAnchorRe.Match(html);
            if (am.Success)
            {
                string a = CleanText(am.Groups["t"].Value);
                if (!string.IsNullOrWhiteSpace(a)) author = a;
            }
        }

        if (cover is null)
        {
            string? og = AdapterHelpers.ExtractMetaContent(html, "og:image");
            if (!string.IsNullOrWhiteSpace(og)) cover = WebUtility.HtmlDecode(og).Trim();
        }

        var chapters = ParseChapterList(html, indexUrl);
        return new IndexInfo(title, author, chapters, cover);
    }

    public List<ChapterRef> ParseChapterList(string html, string listUrl)
    {
        var result = new List<ChapterRef>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        foreach (Match m in ChapterLinkRe.Matches(html))
        {
            string url = m.Groups["url"].Value.Trim();
            if (string.IsNullOrWhiteSpace(url)) continue;

            string title = CleanText(m.Groups["title"].Value);
            if (string.IsNullOrWhiteSpace(title)) title = $"Chapter {result.Count + 1}";

            result.Add(new ChapterRef(url, title));
        }

        if (result.Count > 0) return result;

        // Fallback: JSON-LD ItemList carries the chapter URLs (titles are not included).
        if (TryExtractGraph(html, out var graph))
        {
            foreach (var node in graph.EnumerateArray())
            {
                if (!IsType(node, "ItemList")) continue;
                if (!node.TryGetProperty("itemListElement", out var items) || items.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;

                    string url = GetString(item, "url", "").Trim();
                    if (string.IsNullOrWhiteSpace(url)) continue;

                    int pos = item.TryGetProperty("position", out var p) &&
                              p.ValueKind == JsonValueKind.Number &&
                              p.TryGetInt32(out int pi)
                        ? pi
                        : result.Count + 1;

                    result.Add(new ChapterRef(url, $"Chapter {pos}"));
                }
                break;
            }
        }

        return result;
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];

        string? inner = AdapterHelpers.ExtractBalancedTag(html, ContentSectionPattern, "section");
        if (inner is null)
        {
            int idx = html.IndexOf("chapter-content", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return [];
            inner = html[idx..];
        }
        if (string.IsNullOrWhiteSpace(inner)) return [];

        string text = ScriptStyleRe.Replace(inner, "");
        text = BrRe.Replace(text, "\n");
        text = BlockEndRe.Replace(text, "\n");
        text = TagStripRe.Replace(text, "");
        text = WebUtility.HtmlDecode(text);

        return text
            .Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
    }

    private static string CleanText(string htmlFragment)
    {
        string plain = TagStripRe.Replace(htmlFragment, "");
        plain = WebUtility.HtmlDecode(plain);
        return plain.Replace("\r", "").Replace("\n", " ").Trim();
    }

    internal static bool TryExtractGraph(string html, out JsonElement graph)
    {
        graph = default;
        if (string.IsNullOrWhiteSpace(html)) return false;

        foreach (Match m in LdJsonRe.Matches(html))
        {
            if (!TryParseJson(m.Groups[1].Value, out var root)) continue;

            JsonElement g;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("@graph", out var ge) && ge.ValueKind == JsonValueKind.Array)
            {
                g = ge;
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                g = root;
            }
            else
            {
                continue;
            }

            if (g.GetArrayLength() == 0) continue;
            graph = g;
            return true;
        }

        return false;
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

    private static string GetTypeName(JsonElement node)
    {
        if (!node.TryGetProperty("@type", out var t)) return "";
        if (t.ValueKind == JsonValueKind.String) return t.GetString() ?? "";
        if (t.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in t.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String) return e.GetString() ?? "";
        }
        return "";
    }

    private static bool IsType(JsonElement node, string type) =>
        GetTypeName(node).Equals(type, StringComparison.OrdinalIgnoreCase);
}
