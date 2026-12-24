using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="XbanxiaAdapter"/>. The fixtures mirror the real markup on xbanxia.cc:
/// the book page (og:image cover, <c>作者︰</c> author, <c>div.book-list</c> chapter list) and the
/// chapter page (<c>div id="nr1"</c> body with &lt;br&gt;-separated paragraphs).
/// </summary>
public class XbanxiaAdapterTests
{
    private const string BookPageHtml =
        "<html><head>" +
        "<title>重生之XXXX, 重生之XXXX小說全文在線閱讀 - 半夏小說</title>" +
        "<meta property=\"og:image\" content=\"http://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg\">" +
        "</head><body>" +
        "<h1>重生之XXXX</h1>" +
        "<p>作者︰<a href=\"/author/moumou/\" target=\"_blank\">某某</a></p>" +
        "<p>類型︰現代情感</p>" +
        "<p>最新章節︰<a href=\"/books/108684/23006374.html\" target=\"_blank\">第1章 出身</a></p>" +
        "<div class=\"describe-html\">這是簡介內容。</div>" +
        "<h2 class=\"ac clearfix\" id=\"tithook\">章節列表</h2>" +
        "<div class=\"book-list clearfix\"><ul>" +
        "<li><a target=\"_blank\" title=\"作品相關 (1)\" href=\"/books/108684/23006300.html\" data-ap-protect=\"content\">作品相關 (1)</a></li>" +
        "<li><a target=\"_blank\" title=\"作品相關 (2)\" href=\"/books/108684/23006301.html\" data-ap-protect=\"content\">作品相關 (2)</a></li>" +
        "<li><a target=\"_blank\" title=\"第1章 出身\" href=\"/books/108684/23006374.html\" data-ap-protect=\"content\">第1章 出身</a></li>" +
        "<li><a target=\"_blank\" title=\"第2章 再來一次\" href=\"/books/108684/23006375.html\" data-ap-protect=\"content\">第2章 再來一次</a></li>" +
        "</ul></div>" +
        "</body></html>";

    private const string ChapterHtml =
        "<html><body>" +
        "<h1 id=\"nr_title\" class=\"post-title\">第1章 出身</h1>" +
        "<div id=\"nr_body\" class=\"lx\">" +
        "<div id=\"nr1\" style=\"font-size: 18px;\">" +
        "　　第一段內容。<br>\n<br>\n　　第二段內容。<br>\n<br>\n　　第三段內容。" +
        "</div>" +
        "<span>半夏小說，快樂很多</span>" +
        "<div id=\"bn-1\">廣告</div>" +
        "</div>" +
        "</body></html>";

    [Fact]
    public void Matches_And_NormalizeUrl_HandleBookAndChapterUrls()
    {
        var adapter = new XbanxiaAdapter();

        Assert.True(adapter.Matches("https://www.xbanxia.cc/books/108684.html"));
        Assert.True(adapter.Matches("www.xbanxia.cc/books/108684.html"));

        // Chapter page → book page.
        Assert.Equal("https://www.xbanxia.cc/books/108684.html",
            adapter.NormalizeUrl("https://www.xbanxia.cc/books/108684/23006374.html"));
        // Bare book URL → canonical .html form.
        Assert.Equal("https://www.xbanxia.cc/books/108684.html",
            adapter.NormalizeUrl("https://www.xbanxia.cc/books/108684"));
    }

    [Fact]
    public void ParseIndex_ReadsTitleAuthor_OgCover_AndFullChapterList()
    {
        var info = new XbanxiaAdapter().ParseIndex(BookPageHtml, "https://www.xbanxia.cc/books/108684.html");

        Assert.Equal("重生之XXXX", info.Title);
        Assert.Equal("某某", info.Author);
        // og:image is http:// — normalised to the https image CDN.
        Assert.Equal("https://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg", info.CoverUrl);

        Assert.Equal(4, info.ChapterUrls.Count);
        Assert.Equal("https://www.xbanxia.cc/books/108684/23006300.html", info.ChapterUrls[0].Url);
        Assert.Equal("作品相關 (1)", info.ChapterUrls[0].Title);
        Assert.Equal("https://www.xbanxia.cc/books/108684/23006374.html", info.ChapterUrls[2].Url);
        Assert.Equal("第1章 出身", info.ChapterUrls[2].Title);
    }

    [Fact]
    public void ParseChapterList_IgnoresLatestChapterTeaser_AboveTheList()
    {
        // The 最新章節 teaser duplicates 第1章 (and appears before the list); it must not be
        // captured first, otherwise the list order is corrupted.
        var chapters = new XbanxiaAdapter().ParseChapterList(
            BookPageHtml, "https://www.xbanxia.cc/books/108684.html");

        Assert.Equal(4, chapters.Count);
        Assert.Equal("https://www.xbanxia.cc/books/108684/23006300.html", chapters[0].Url);
        Assert.Equal("作品相關 (1)", chapters[0].Title);
    }

    [Fact]
    public void ExtractChapterText_SplitsNr1Content_IntoParagraphs()
    {
        var paras = new XbanxiaAdapter().ExtractChapterText(ChapterHtml);

        Assert.Equal(new[] { "第一段內容。", "第二段內容。", "第三段內容。" }, paras);
        Assert.DoesNotContain(paras, p => p.Contains("半夏小說"));
    }

    // Mirrors the live chapter page: an injected ad banner inside #nr1 whose surrounding markup
    // leaves the div unbalanced, followed by the page footer (wrong-submission form, prev/next
    // navigation, 每日推薦 recommendations). A plain balanced scan for #nr1 runs past its real
    // close and used to sweep all of that into the EPUB.
    private const string ChapterHtmlWithAdsAndFooter =
        "<html><body id=\"nr_body\" class=\"lx\">" +
        "<h1 id=\"nr_title\">第1章 出身</h1>" +
        "<div id=\"nr1\" style=\"font-size: 18px;\"><div style=\"height: 0px;\"></div>" +
        "　　第一段內容。<br>\n<br>\n　　第二段內容。<br>\n<br>" +
        "<div id=\"bn-0\"><div id=\"gn_delivery\">You May Like</div></div>" +
        "<div id=\"gn_delivery-slot\">" +
        "　　第三段內容。<br>\n<br><br><br><span>半夏小說，快樂很多</span><br><br>" +
        "</div>" +
        "<div class=\"outbt\"><span class=\"supportbt\"><a href=\"#\" id=\"complaint-button\">錯誤提交</a></span>" +
        "<div id=\"complaint-form-container\"><div class=\"issue-type\">章節錯誤，缺章少章</div>" +
        "<div id=\"font_num\">還可以輸入100個字</div>郵箱:<input id=\"email\">提交</div></div>" +
        "<nav class=\"nav2 bbn mb4 clearfix\"><ul>" +
        "<li class=\"prev\">上一章︰<a href=\"/books/108684/1.html\">作品相關</a></li>" +
        "<li class=\"next\">下一章︰<a href=\"/books/108684/3.html\">第2章 掐架</a></li></ul></nav>" +
        "<div id=\"comment\" class=\"comments-area\"><h1>每日推薦</h1>" +
        "<p>每當你翻開一本書…</p><div class=\"recommend-item\">推</div></div>" +
        "</body></html>";

    [Fact]
    public void ExtractChapterText_DropsInjectedAdsAndFooter_NotJustTheChapterBody()
    {
        var paras = new XbanxiaAdapter().ExtractChapterText(ChapterHtmlWithAdsAndFooter);

        Assert.Equal(new[] { "第一段內容。", "第二段內容。", "第三段內容。" }, paras);

        string[] forbidden =
        [
            "You May Like", "錯誤提交", "問題", "郵箱", "提交", "關閉",
            "上一章", "下一章", "每日推薦", "推薦", "閱讀全文", "半夏小說", "-->",
        ];
        Assert.DoesNotContain(paras, p => forbidden.Any(f => p.Contains(f, StringComparison.Ordinal)));
    }

    [Fact]
    public void RequiresCfBypass_IsTrue_ForTheCloudflareFrontedSite()
    {
        Assert.True(new XbanxiaAdapter().RequiresCfBypass);
    }
}
