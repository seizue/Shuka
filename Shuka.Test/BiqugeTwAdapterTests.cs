using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="BiqugeTwAdapter"/>. The fixtures mirror the real markup on biquge.tw:
/// a book info page (<c>&lt;h1&gt;&lt;a&gt;</c> title, <c>og:novel:author</c>, <c>div.cover</c>
/// cover, only the latest ~12 chapters), a TOC page (<c>div.booklist ul &gt; li &gt; a</c> whose
/// chapter ids are NOT in order) and a chapter page (<c>div id="chaptercontent"</c> paragraphs).
/// </summary>
public class BiqugeTwAdapterTests
{
    private const string BookPageHtml =
        "<html><head>" +
        "<title>异界龙神,异界龙神最新章节 - 笔趣阁</title>" +
        "<meta property=\"og:novel:author\" content=\"干鱼\">" +
        "<meta property=\"og:novel:category\" content=\"历史军事\">" +
        "<meta property=\"og:novel:status\" content=\"连载中\">" +
        "</head><body>" +
        "<h1><a href=\"/book/9002.html\">异界龙神</a></h1>" +
        "<h2><span><i>作者：</i><a href=\"/author/ganyu.html\">干鱼</a></span></h2>" +
        "<div class=\"cover\"><img src=\"https://img.biquge.tw/1/1112/1112s.jpg\"><span>历史军事</span></div>" +
        "<div class=\"booklist\"><ul>" +
        "<li><a href=\"/book/9002/286409.html\" title=\"异界龙神 第一章 异界重生\">第一章 异界重生</a></li>" +
        "<li><a href=\"/book/9002/286410.html\" title=\"异界龙神 第二章 血脉觉醒\">第二章 血脉觉醒</a></li>" +
        "</ul></div>" +
        "</body></html>";

    // Chapter ids are deliberately out of numeric order (286401 sits between 286500 and 286409)
    // to prove the parser keeps document order instead of sorting by id.
    private const string TocPageHtml =
        "<html><body><div class=\"list-chapter\">" +
        "<h1><a href=\"/book/9002.html\">异界龙神</a></h1>" +
        "<div class=\"booklist\">" +
        "<div class=\"title\"><h3>异界龙神 章节目录</h3><span>共1869章</span></div>" +
        "<ul>" +
        "<li><a href=\"/book/9002/286409.html\" title=\"异界龙神 第一章 异界重生\">第一章 异界重生</a></li>" +
        "<li><a href=\"/book/9002/286500.html\" title=\"异界龙神 第二章 血脉觉醒\">第二章 血脉觉醒</a></li>" +
        "<li><a href=\"/book/9002/286401.html\" title=\"异界龙神 第三章 初入异界\">第三章 初入异界</a></li>" +
        "</ul></div></div></body></html>";

    private const string ChapterHtml =
        "<html><body>" +
        "<h1>第一章 异界重生（1 / 1）</h1>" +
        "<div class=\"read-content\" id=\"chaptercontent\">" +
        "<p>第一段正文内容。</p>" +
        "<p>　　第二段正文内容。</p>" +
        "<p>第三段正文内容。</p>" +
        "<p>笔趣阁 www.biquge.tw 上一章 返回目录 下一章</p>" +
        "</div>" +
        "</body></html>";

    [Fact]
    public void Matches_And_NormalizeUrl_HandleBookTocAndChapterUrls()
    {
        var adapter = new BiqugeTwAdapter();

        Assert.True(adapter.Matches("https://www.biquge.tw/book/9002.html"));
        Assert.True(adapter.Matches("biquge.tw"));

        // Chapter URL and TOC URL both normalise to the canonical book info page.
        Assert.Equal("https://www.biquge.tw/book/9002.html",
            adapter.NormalizeUrl("https://www.biquge.tw/book/9002/286409.html"));
        Assert.Equal("https://www.biquge.tw/book/9002.html",
            adapter.NormalizeUrl("https://www.biquge.tw/book/9002/"));
        // http scheme is upgraded; a plain book URL is left on the canonical host.
        Assert.Equal("https://www.biquge.tw/book/9002.html",
            adapter.NormalizeUrl("http://www.biquge.tw/book/9002.html"));
    }

    [Fact]
    public void ParseIndex_ReadsTitleAuthorCover_AndSetsTocChapterListUrl()
    {
        var info = new BiqugeTwAdapter().ParseIndex(BookPageHtml, "https://www.biquge.tw/book/9002.html");

        Assert.Equal("异界龙神", info.Title);
        Assert.Equal("干鱼", info.Author);
        Assert.Equal("https://img.biquge.tw/1/1112/1112s.jpg", info.CoverUrl);

        // The book page lists only the latest chapters, so the full list comes from the TOC page.
        Assert.Equal("https://www.biquge.tw/book/9002/", info.ChapterListUrl);

        Assert.Equal(2, info.ChapterUrls.Count);
        Assert.Equal("https://www.biquge.tw/book/9002/286409.html", info.ChapterUrls[0].Url);
        Assert.Equal("第一章 异界重生", info.ChapterUrls[0].Title);
    }

    [Fact]
    public void ParseChapterList_KeepsDocumentOrder_NotNumericIdOrder()
    {
        var chapters = new BiqugeTwAdapter().ParseChapterList(
            TocPageHtml, "https://www.biquge.tw/book/9002/");

        Assert.Equal(3, chapters.Count);
        Assert.Equal("https://www.biquge.tw/book/9002/286409.html", chapters[0].Url);
        Assert.Equal("https://www.biquge.tw/book/9002/286500.html", chapters[1].Url);
        Assert.Equal("https://www.biquge.tw/book/9002/286401.html", chapters[2].Url);
        Assert.Equal("第三章 初入异界", chapters[2].Title);
    }

    [Fact]
    public void ParseChapterList_DeduplicatesRepeatedLinks()
    {
        string html = TocPageHtml.Replace(
            "<li><a href=\"/book/9002/286401.html\" title=\"异界龙神 第三章 初入异界\">第三章 初入异界</a></li>",
            "<li><a href=\"/book/9002/286409.html\" title=\"异界龙神 第一章 异界重生\">第一章 异界重生</a></li>");

        var chapters = new BiqugeTwAdapter().ParseChapterList(html, "https://www.biquge.tw/book/9002/");

        Assert.Equal(2, chapters.Count);
        Assert.Equal("https://www.biquge.tw/book/9002/286409.html", chapters[0].Url);
    }

    [Fact]
    public void ExtractChapterText_SplitsChapterContent_AndDropsFooterNoise()
    {
        var paras = new BiqugeTwAdapter().ExtractChapterText(ChapterHtml);

        Assert.Equal(new[] { "第一段正文内容。", "第二段正文内容。", "第三段正文内容。" }, paras);
        Assert.DoesNotContain(paras, p => p.Contains("biquge.tw", StringComparison.Ordinal));
        Assert.DoesNotContain(paras, p => p.Contains("上一章", StringComparison.Ordinal));
    }

    [Fact]
    public void ExtractChapterText_FallsBackToReadContentClass_WithoutChapterContentId()
    {
        string html =
            "<html><body><div class=\"read-content\"><p>唯一一段内容。</p></div></body></html>";

        var paras = new BiqugeTwAdapter().ExtractChapterText(html);

        Assert.Equal(new[] { "唯一一段内容。" }, paras);
    }

    [Fact]
    public void ExtractChapterText_Throws_OnCloudflareChallenge()
    {
        string challenge = "<html><head><title>Just a moment...</title></head><body></body></html>";

        Assert.Throws<CloudflareExpiredException>(() => new BiqugeTwAdapter().ExtractChapterText(challenge));
    }

    [Fact]
    public void RequiresCfBypass_IsTrue_ForTheCloudflareFrontedSite()
    {
        Assert.True(new BiqugeTwAdapter().RequiresCfBypass);
    }
}
