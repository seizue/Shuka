using System.Text;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

internal static class AdapterHelpers
{
    /// <summary>
    /// Shared match timeout for regexes that run against untrusted remote HTML/URLs.
    /// Bounds worst-case backtracking (ReDoS) so a hostile page cannot hang a download thread.
    /// </summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    static AdapterHelpers()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// Encodes a query string using GBK and percent-encodes all non-unreserved bytes
    /// (including ASCII reserved characters such as &amp;, =, +, %, #, and spaces)
    /// for <c>application/x-www-form-urlencoded</c> POST bodies.
    /// </summary>
    public static string EncodeGbkFormValue(string value)
    {
        var gbk = Encoding.GetEncoding("gbk");
        var bytes = gbk.GetBytes(value);
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (byte b in bytes)
        {
            if (b == (byte)' ')
            {
                sb.Append('+');
            }
            else if ((b >= (byte)'a' && b <= (byte)'z') ||
                     (b >= (byte)'A' && b <= (byte)'Z') ||
                     (b >= (byte)'0' && b <= (byte)'9') ||
                     b is (byte)'-' or (byte)'_' or (byte)'.')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append($"%{b:X2}");
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Resolves a possibly-relative link (typically scraped from untrusted remote HTML) against a
    /// base URL. Never throws: when the link is already absolute or cannot be resolved to a valid
    /// absolute URI (for example <c>//</c> or a malformed port), the original link is returned
    /// unchanged so a hostile page cannot crash a download with a <see cref="UriFormatException"/>.
    /// </summary>
    public static string ResolveUrl(string baseUrl, string link)
    {
        if (string.IsNullOrEmpty(link) || link.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return link;

        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) &&
               Uri.TryCreate(baseUri, link, out var absolute)
            ? absolute.ToString()
            : link;
    }

    /// <summary>
    /// Returns the trimmed <c>content</c> of the meta tag identified by
    /// <paramref name="property"/> (for example <c>"og:image"</c> or <c>"og:title"</c>),
    /// trying both attribute orders (<c>property</c> before or after <c>content</c>).
    /// Returns <see langword="null"/> when the tag is absent. Callers keep applying any
    /// further normalisation (entity decoding, URL resolution, site-default filtering).
    /// </summary>
    public static string? ExtractMetaContent(string html, string property)
    {
        string p = Regex.Escape(property);
        var m = Regex.Match(html,
            $@"<meta[^>]+property=[""']{p}[""'][^>]+content=[""']([^""']+)[""']",
            RegexOptions.IgnoreCase, RegexTimeout);
        if (!m.Success)
            m = Regex.Match(html,
                $@"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']{p}[""']",
                RegexOptions.IgnoreCase, RegexTimeout);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    /// <summary>
    /// Returns <paramref name="html"/> with every balanced element whose opening tag matches
    /// <paramref name="openTagPattern"/> removed (including its content). Used to strip injected
    /// ad containers (for example <c>&lt;div id="bn-0"&gt;…&lt;/div&gt;</c>) which would otherwise
    /// leave the surrounding element div-unbalanced and leak their copy into the extracted text.
    /// </summary>
    public static string RemoveBalancedTags(string html, string openTagPattern, string tagName)
    {
        var openRe = new Regex(openTagPattern, RegexOptions.IgnoreCase, RegexTimeout);
        var tagRe = new Regex($@"<(/?){Regex.Escape(tagName)}\b([^>]*)>", RegexOptions.IgnoreCase, RegexTimeout);

        var spans = new List<(int Start, int End)>();
        int searchFrom = 0;
        while (searchFrom < html.Length)
        {
            var openMatch = openRe.Match(html, searchFrom);
            if (!openMatch.Success) break;

            if (openMatch.Value.TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                searchFrom = openMatch.Index + openMatch.Length;
                continue;
            }

            int contentStart = openMatch.Index + openMatch.Length;
            int depth = 1;
            int closeEnd = -1;

            for (var tm = tagRe.Match(html, contentStart); tm.Success; tm = tm.NextMatch())
            {
                if (tm.Groups[1].Length == 0)
                {
                    if (!tm.Groups[2].Value.TrimEnd().EndsWith('/'))
                        depth++;
                }
                else
                {
                    depth--;
                    if (depth == 0)
                    {
                        closeEnd = tm.Index + tm.Length;
                        break;
                    }
                }
            }

            if (closeEnd < 0)
            {
                searchFrom = contentStart;
                continue;
            }

            spans.Add((openMatch.Index, closeEnd));
            searchFrom = closeEnd;
        }

        if (spans.Count == 0) return html;

        var sb = new StringBuilder(html.Length);
        int pos = 0;
        foreach (var (start, end) in spans)
        {
            sb.Append(html, pos, start - pos);
            pos = end;
        }
        sb.Append(html, pos, html.Length - pos);
        return sb.ToString();
    }

    /// <summary>
    /// Extracts the balanced inner HTML of the first element whose opening tag matches
    /// <paramref name="openTagPattern"/> (for example, a &lt;div&gt; or &lt;li&gt;),
    /// properly tracking nested elements of the same <paramref name="tagName"/>.
    /// </summary>
    public static string? ExtractBalancedTag(string html, string openTagPattern, string tagName)
    {
        foreach (string inner in ExtractAllBalancedTags(html, openTagPattern, tagName))
            return inner;
        return null;
    }

    /// <summary>
    /// Yields the balanced inner HTML for every non-overlapping match of
    /// <paramref name="openTagPattern"/> in <paramref name="html"/>.
    /// </summary>
    public static IEnumerable<string> ExtractAllBalancedTags(
        string html, string openTagPattern, string tagName, bool advancePastMatch = true)
    {
        var openRe = new Regex(openTagPattern, RegexOptions.IgnoreCase, RegexTimeout);
        var tagRe = new Regex($@"<(/?){Regex.Escape(tagName)}\b([^>]*)>", RegexOptions.IgnoreCase, RegexTimeout);

        int searchFrom = 0;
        while (searchFrom < html.Length)
        {
            var openMatch = openRe.Match(html, searchFrom);
            if (!openMatch.Success)
                yield break;

            if (openMatch.Value.TrimEnd().EndsWith("/>", StringComparison.Ordinal))
            {
                searchFrom = openMatch.Index + openMatch.Length;
                continue;
            }

            int contentStart = openMatch.Index + openMatch.Length;
            int depth = 1;
            int closeStart = -1;
            int closeEnd = -1;

            for (var tm = tagRe.Match(html, contentStart); tm.Success; tm = tm.NextMatch())
            {
                if (tm.Groups[1].Length == 0)
                {
                    if (!tm.Groups[2].Value.TrimEnd().EndsWith('/'))
                        depth++;
                }
                else
                {
                    depth--;
                    if (depth == 0)
                    {
                        closeStart = tm.Index;
                        closeEnd = tm.Index + tm.Length;
                        break;
                    }
                }
            }

            if (closeStart < 0)
            {
                searchFrom = contentStart;
                continue;
            }

            yield return html[contentStart..closeStart];
            searchFrom = advancePastMatch ? closeEnd : contentStart;
        }
    }
}
