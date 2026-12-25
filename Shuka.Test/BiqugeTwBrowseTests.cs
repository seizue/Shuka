using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="BiqugeTwBrowse"/>. Category listings use
/// <c>&lt;div class="item"&gt; … &lt;dl&gt;</c>; site-wide search uses the newer
/// <c>&lt;div class="result-card"&gt;</c> template with <c>class="page-current"</c> pagination.
/// </summary>
public class BiqugeTwBrowseTests
{
    private const string CategoryPageHtml =
        "<html><body>" +
        "<div class=\"item\">" +
        "<div class=\"cover\"><a href=\"/book/29640.html\" title=\"都市修仙\">" +
        "<img class=\"lazy\" src=\"https://img.biquge.tw/1/29640/29640s.jpg\"></a><span>玄幻 / 全本</span></div>" +
        "<dl>" +
        "<dt><a href=\"/book/29640.html\" title=\"都市修仙\">都市修仙</a></dt>" +
        "<dd class=\"author\">某某某</dd>" +
        "<dd class=\"intro\">这是一段简介。</dd>" +
        "<dd class=\"more\">阅读</dd>" +
        "</dl></div>" +
        "<div class=\"item\">" +
        "<div class=\"cover\"><a href=\"/book/31002.html\" title=\"玄幻战记\">" +
        "<img class=\"lazy\" src=\"https://img.biquge.tw/3/31002/31002s.jpg\"></a><span>玄幻 / 连载</span></div>" +
        "<dl>" +
        "<dt><a href=\"/book/31002.html\" title=\"玄幻战记\">玄幻战记</a></dt>" +
        "<dd class=\"author\">另一个人</dd>" +
        "<dd class=\"intro\">另一段简介。</dd>" +
        "<dd class=\"more\">阅读</dd>" +
        "</dl></div>" +
        "<ul class=\"pagination\" id=\"pagelink\">" +
        "<li class=\"next\"><a href=\"/sort/xuanhuan/2.html\">下一页</a></li>" +
        "</ul>" +
        "</body></html>";

    [Fact]
    public void ParseListing_ReadsCategoryItems()
    {
        var page = new BiqugeTwBrowse().ParseListing(
            CategoryPageHtml, "https://www.biquge.tw/sort/xuanhuan/");

        Assert.Equal(2, page.Novels.Count);
        Assert.Equal("都市修仙", page.Novels[0].Title);
        Assert.Equal("某某某", page.Novels[0].Author);
        Assert.Equal("https://www.biquge.tw/book/29640.html", page.Novels[0].Url);
        Assert.Equal("这是一段简介。", page.Novels[0].Description);
        Assert.Equal("玄幻 / 全本", page.Novels[0].Tags);
        Assert.Equal("https://img.biquge.tw/1/29640/29640s.jpg", page.Novels[0].CoverUrl);
    }

    [Fact]
    public void ParseListing_FlagsNextPage_WhenPagerPointsElsewhere()
    {
        var page = new BiqugeTwBrowse().ParseListing(
            CategoryPageHtml, "https://www.biquge.tw/sort/xuanhuan/");

        Assert.True(page.HasNextPage);
        Assert.Equal(1, page.CurrentPage);
    }

    [Fact]
    public void ParseListing_LastPage_HasNoNext_WhenPagerPointsToSelf()
    {
        string html = CategoryPageHtml.Replace("/sort/xuanhuan/2.html", "/sort/xuanhuan/20.html");

        var page = new BiqugeTwBrowse().ParseListing(html, "https://www.biquge.tw/sort/xuanhuan/20.html");

        Assert.False(page.HasNextPage);
        Assert.Equal(20, page.CurrentPage);
        Assert.Equal(2, page.Novels.Count);
    }

    [Fact]
    public void ParseListing_ParsesTheSearchTemplate()
    {
        const string searchHtml =
            "<html><body>" +
            "<div class=\"result-meta\">共找到 <strong>500</strong> 本相關小說，第 <strong>1</strong> 頁</div>" +
            "<div class=\"result-card\">" +
            "<div class=\"book-cover\"><a href=\"/book/245072.html\">" +
            "<img src=\"https://img.biquge.tw/2/245072/245072s.jpg\"></a></div>" +
            "<div class=\"book-info\">" +
            "<a href=\"/book/245072.html\" class=\"book-title\">龍</a>" +
            "<div class=\"book-meta\"><span class=\"author\">隱為者</span>" +
            "<span class=\"badge badge-done\">完結</span></div>" +
            "<div class=\"book-intro\">這是簡介。</div>" +
            "<div class=\"latest\">最新章節：<a href=\"/book/245072/76828852.html\">第一章</a></div>" +
            "</div></div>" +
            "<div class=\"pagination\"><span class=\"page-current\">1 / 25</span>" +
            "<a href=\"?searchkey=%E9%BE%8D&page=2\" class=\"page-btn\">下一頁 →</a></div>" +
            "</body></html>";

        var page = new BiqugeTwBrowse().ParseListing(
            searchHtml, "https://www.biquge.tw/search/?searchkey=%E9%BE%8D");

        Assert.Single(page.Novels);
        Assert.Equal("龍", page.Novels[0].Title);
        Assert.Equal("隱為者", page.Novels[0].Author);
        Assert.Equal("https://www.biquge.tw/book/245072.html", page.Novels[0].Url);
        Assert.Equal("完結", page.Novels[0].Tags);
        Assert.Equal("這是簡介。", page.Novels[0].Description);
        Assert.Equal("https://img.biquge.tw/2/245072/245072s.jpg", page.Novels[0].CoverUrl);
        Assert.True(page.HasNextPage);
        Assert.Equal(1, page.CurrentPage);
    }

    [Fact]
    public void ParseListing_SearchLastPage_HasNoNext_WhenCurrentEqualsTotal()
    {
        const string searchHtml =
            "<html><body>" +
            "<div class=\"result-card\">" +
            "<a href=\"/book/245072.html\" class=\"book-title\">龍</a>" +
            "</div>" +
            "<div class=\"pagination\"><span class=\"page-current\">25 / 25</span></div>" +
            "</body></html>";

        var page = new BiqugeTwBrowse().ParseListing(
            searchHtml, "https://www.biquge.tw/search/?searchkey=%E9%BE%8D&page=25");

        Assert.False(page.HasNextPage);
        Assert.Equal(25, page.CurrentPage);
    }

    [Fact]
    public void Filters_ExposeAllCategories_WithPaging()
    {
        var filters = new BiqugeTwBrowse().Filters;

        Assert.NotNull(filters);
        Assert.Equal(9, filters!.Count);

        Assert.Equal("https://www.biquge.tw/sort/", filters[0].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/2.html", filters[0].UrlGenerator(2));
        Assert.Equal("https://www.biquge.tw/sort/xuanhuan/", filters[1].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/xuanhuan/3.html", filters[1].UrlGenerator(3));
        Assert.Equal("https://www.biquge.tw/sort/wuxia/", filters[2].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/dushi/", filters[3].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/lishi/", filters[4].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/kehuan/", filters[5].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/youxi/", filters[6].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/nvsheng/", filters[7].UrlGenerator(1));
        Assert.Equal("https://www.biquge.tw/sort/qita/", filters[8].UrlGenerator(1));
    }

    [Fact]
    public void GetSearchUrl_EncodesQuery_AndPagesCorrectly()
    {
        var source = new BiqugeTwBrowse();

        Assert.Equal("https://www.biquge.tw/search/?searchkey=%E9%BE%8D", source.GetSearchUrl("龍"));
        Assert.Equal("https://www.biquge.tw/search/?searchkey=%E9%BE%8D&page=2", source.GetSearchUrl("龍", 2));
    }

    [Fact]
    public void RequiresCfBypass_IsTrue_ForTheCloudflareFrontedSite()
    {
        Assert.True(new BiqugeTwBrowse().RequiresCfBypass);
    }
}
