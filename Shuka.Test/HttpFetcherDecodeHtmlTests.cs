using System.Text;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="HttpFetcher.DecodeHtml"/> — the charset auto-detection used for every
/// fetched page. Encoding regressions here silently corrupt chapter text, so each branch
/// (CJK meta tag, alias normalization, forced GBK host, Content-Type fallback, UTF-8→GBK
/// rescue) is pinned down with a round-trip fixture.
/// </summary>
public class HttpFetcherDecodeHtmlTests
{
    static HttpFetcherDecodeHtmlTests()
    {
        // HttpFetcher's own static ctor registers the provider, but the fixtures below
        // also need GBK/Big5 available for Encoding.GetEncoding in the test process.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static string Decode(byte[] bytes, string url, string? contentTypeCharset = null) =>
        HttpFetcher.DecodeHtml(bytes, Encoding.Latin1.GetString(bytes), url, contentTypeCharset);

    private static byte[] Gbk(string s) => Encoding.GetEncoding("gbk").GetBytes(s);
    private static byte[] Big5(string s) => Encoding.GetEncoding("big5").GetBytes(s);

    [Fact]
    public void DecodesUtf8DeclaredByMetaTag()
    {
        const string html = "<html><head><meta charset=\"utf-8\"/></head><body>你好世界</body></html>";
        Assert.Equal(html, Decode(Encoding.UTF8.GetBytes(html), "https://example.com/book/1"));
    }

    [Fact]
    public void DecodesGbkDeclaredByContentTypeMeta()
    {
        const string html =
            "<html><head><meta http-equiv=\"Content-Type\" content=\"text/html; charset=gbk\"/></head>" +
            "<body>你好世界，这是一段中文正文。</body></html>";
        Assert.Equal(html, Decode(Gbk(html), "https://example.com/book/1"));
    }

    [Fact]
    public void DecodesGbkWhenMetaCharsetIsSingleQuoted()
    {
        const string html = "<meta charset='gbk'/><body>镕 你好世界</body>";
        Assert.Equal(html, Decode(Gbk(html), "https://example.com/book/1"));
    }

    [Fact]
    public void DecodesBig5WhenMetaCharsetIsDoubleQuoted()
    {
        const string html = "<meta charset=\"big5\"/><body>你好，這是繁體中文測試。</body>";
        Assert.Equal(html, Decode(Big5(html), "https://example.com/book/1"));
    }

    [Theory]
    [InlineData("gb2312")]
    [InlineData("gb_2312")]
    [InlineData("csgb2312")]
    [InlineData("x-gbk")]
    [InlineData("chinese")]
    public void NormalizesGbkAliases(string declaredCharset)
    {
        string html = $"<meta charset={declaredCharset}/><body>你好世界，中文测试。</body>";
        Assert.Equal(html, Decode(Gbk(html), "https://example.com/book/1"));
    }

    [Theory]
    [InlineData("big5")]
    [InlineData("csbig5")]
    [InlineData("x-x-big5")]
    public void NormalizesBig5Aliases(string declaredCharset)
    {
        string html = $"<meta charset={declaredCharset}/><body>你好，繁體中文測試。</body>";
        Assert.Equal(html, Decode(Big5(html), "https://example.com/book/1"));
    }

    [Fact]
    public void CjkMetaCharsetWinsOverContentTypeHeader()
    {
        // Cloudflare and similar CDNs often advertise a bogus utf-8 Content-Type on GBK pages.
        const string html = "<meta charset=gbk/><body>你好世界</body>";
        Assert.Equal(html, Decode(Gbk(html), "https://example.com/book/1", "utf-8"));
    }

    [Fact]
    public void KnownGbkHostForcesGbkWithoutAnyDeclaredCharset()
    {
        const string html = "<html><head></head><body>你好世界，这是六九书吧。</body></html>";
        // No charset meta tag at all, and a misleading utf-8 header.
        Assert.Equal(html, Decode(Gbk(html), "https://www.69shuba.com/book/12345.htm", "utf-8"));
    }

    [Fact]
    public void FallsBackToContentTypeCharsetWhenNoMetaTag()
    {
        const string html = "<html><body>你好世界</body></html>";
        Assert.Equal(html, Decode(Gbk(html), "https://example.com/book/1", "gbk"));
    }

    [Fact]
    public void TrimsQuotesAroundContentTypeCharset()
    {
        const string html = "<html><body>你好世界</body></html>";
        Assert.Equal(html, Decode(Gbk(html), "https://example.com/book/1", "\"gbk\""));
    }

    [Fact]
    public void DefaultsToUtf8WhenNothingIsDeclared()
    {
        const string html = "<html><body>plain ascii, no charset declared</body></html>";
        Assert.Equal(html, Decode(Encoding.ASCII.GetBytes(html), "https://example.com/book/1"));
    }

    [Fact]
    public void UnrecognizedCharsetNameFallsBackToUtf8()
    {
        const string html = "<meta charset=bogus-charset/><body>hello</body>";
        Assert.Equal(html, Decode(Encoding.UTF8.GetBytes(html), "https://example.com/book/1"));
    }

    [Fact]
    public void RescuesGbkBytesThatWereDecodedAsUtf8ReplacementChars()
    {
        // Nothing declares the charset, so it defaults to utf-8 — which produces U+FFFD for
        // GBK bytes. DecodeHtml must notice and retry with GBK.
        const string html = "<html><body>你好世界，这是一段中文正文。</body></html>";
        string decoded = Decode(Gbk(html), "https://example.com/book/1");

        Assert.Equal(html, decoded);
        Assert.DoesNotContain('\uFFFD', decoded);
    }

    [Fact]
    public void KeepsUtf8WhenItDecodesCleanly()
    {
        const string html = "<html><body>你好世界</body></html>";
        string decoded = Decode(Encoding.UTF8.GetBytes(html), "https://example.com/book/1");

        Assert.Equal(html, decoded);
        Assert.DoesNotContain('\uFFFD', decoded);
    }

    [Fact]
    public void AsciiOnlyPageIsReturnedUnchanged()
    {
        const string html = "<html><head><title>Book</title></head><body>Chapter 1</body></html>";
        Assert.Equal(html, Decode(Encoding.ASCII.GetBytes(html), "https://example.com/book/1"));
    }
}
