using System.Text;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

internal static class AdapterHelpers
{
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
        var openRe = new Regex(openTagPattern, RegexOptions.IgnoreCase);
        var tagRe = new Regex($@"<(/?){Regex.Escape(tagName)}\b([^>]*)>", RegexOptions.IgnoreCase);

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
