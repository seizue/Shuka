using System.Text;
using System.Text.RegularExpressions;
using Shuka.Core.Adapters;

namespace Shuka.Core;

/// <summary>
/// Shared HTML charset detection and decoding. Centralises the
/// "meta tag → Content-Type → GBK fallback" dance so the Windows fetchers
/// (<see cref="HttpFetcher"/>, PlaywrightFetcher) and the Android WebView bypass
/// all decode pages the same way — an encoding fix here applies everywhere at once.
/// </summary>
public static class HtmlCharset
{
    static HtmlCharset()
    {
        // GBK / GB2312 / Big5 etc. are code pages, not built into .NET Core.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Regex MetaCharset = new(
        @"charset\s*=\s*[""']?\s*([\w-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        AdapterHelpers.RegexTimeout);

    /// <summary>
    /// Resolves the encoding name to decode <paramref name="rawBytes"/> with. A CJK meta-tag
    /// declaration wins over the (often bogus) Content-Type header; known GBK hosts are forced
    /// to GBK; common aliases are normalised to names .NET recognises.
    /// </summary>
    public static string DetectCharset(byte[] rawBytes, string url, string? contentTypeCharSet)
    {
        // Latin-1 maps all 256 byte values 1:1, so ASCII-range charset declarations stay
        // intact even inside GBK/Big5 content. Only the head is needed for the scan.
        int headLen = Math.Min(rawBytes.Length, 4096);
        string head = Encoding.Latin1.GetString(rawBytes, 0, headLen);
        var cm = MetaCharset.Match(head);

        string charset;
        if (cm.Success && IsCjkCharset(cm.Groups[1].Value))
        {
            charset = cm.Groups[1].Value.Trim();
        }
        else if (url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase))
        {
            charset = "gbk";
        }
        else if (!string.IsNullOrWhiteSpace(contentTypeCharSet))
        {
            charset = contentTypeCharSet.Trim().Trim('"');
        }
        else if (cm.Success)
        {
            charset = cm.Groups[1].Value.Trim();
        }
        else
        {
            charset = "utf-8";
        }

        return NormalizeCharsetAlias(charset);
    }

    /// <summary>
    /// Decodes <paramref name="rawBytes"/> using <see cref="DetectCharset"/>, with a UTF-8 → GBK
    /// rescue when a page presumed to be UTF-8 actually contains replacement characters.
    /// </summary>
    public static string Decode(byte[] rawBytes, string url, string? contentTypeCharSet = null)
    {
        string charset = DetectCharset(rawBytes, url, contentTypeCharSet);

        Encoding enc;
        try { enc = Encoding.GetEncoding(charset); }
        catch { enc = Encoding.UTF8; }

        string decoded = enc.GetString(rawBytes);

        // If decoded as UTF-8 but contains replacement character markers, retry with GBK
        if (enc.CodePage == Encoding.UTF8.CodePage && decoded.Contains('\uFFFD'))
        {
            try
            {
                string gbkDecoded = Encoding.GetEncoding("gbk").GetString(rawBytes);
                if (!gbkDecoded.Contains('\uFFFD'))
                    decoded = gbkDecoded;
            }
            catch { }
        }

        return decoded;
    }

    private static bool IsCjkCharset(string charset) =>
        charset.Equals("gbk", StringComparison.OrdinalIgnoreCase) ||
        charset.Equals("gb2312", StringComparison.OrdinalIgnoreCase) ||
        charset.Equals("big5", StringComparison.OrdinalIgnoreCase) ||
        charset.Equals("gb18030", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeCharsetAlias(string charset) => charset.ToLowerInvariant() switch
    {
        "gb2312" or "gb_2312" or "csgb2312" or "x-gbk" or "chinese" => "gbk",
        "big5" or "csbig5" or "x-x-big5" => "big5",
        _ => charset
    };
}
