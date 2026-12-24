using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="XbanxiaBrowse"/>. The fixtures mirror the real markup on xbanxia.cc:
/// the category/search <c>pop-book2</c> cards and the home-page section links (<c>pop-tit</c> /
/// <c>pop-intro</c>).
/// </summary>
public class XbanxiaBrowseTests
{
    private const string ListingHtml =
        "<html><body>" +
        "<div class=\"pagelink\" id=\"pagelink\"><em id=\"pagestats\">1/4867</em>" +
        "<a href=\"http://www.xbanxia.cc/list/1_1.html\" class=\"first\">首頁</a>" +
        "<a href=\"http://www.xbanxia.cc/list/1_1.html\" class=\"pgroup\">上一頁</a>" +
        "<strong>1</strong>" +
        "<a href=\"http://www.xbanxia.cc/list/1_2.html\">2</a>" +
        "<a href=\"http://www.xbanxia.cc/list/1_3.html\">3</a>" +
        "<a href=\"http://www.xbanxia.cc/list/1_2.html\" class=\"next\">&gt;</a>" +
        "<a href=\"http://www.xbanxia.cc/list/1_4867.html\" class=\"nlast\">末頁</a></div>" +
        "<div class=\"content\"><ul>" +
        "<li class=\"pop-book2\"><a href=\"http://www.xbanxia.cc/books/432403.html\" target=\"_blank\" title=\"輪回信标\">" +
        "<img class=\"lazy\" alt=\"輪回信标\" src=\"https://image.xbanxia.cc/files/article/image/432/432403/432403s.jpg\" data-original=\"https://image.xbanxia.cc/files/article/image/432/432403/432403s.jpg\"></a>" +
        "<a href=\"http://www.xbanxia.cc/books/432403.html\"><h2 class=\"pop-tit\">輪回信标</h2></a>" +
        "<span class=\"pop-intro\" title=\"萌萌呓雨\">萌萌呓雨</span></li>" +
        "<li class=\"pop-book2\"><a href=\"http://www.xbanxia.cc/books/432404.html\" target=\"_blank\" title=\"第二本\">" +
        "<img class=\"lazy\" alt=\"第二本\" src=\"https://image.xbanxia.cc/files/article/image/432/432404/432404s.jpg\" data-original=\"x\"></a>" +
        "<a href=\"http://www.xbanxia.cc/books/432404.html\"><h2 class=\"pop-tit\">第二本</h2></a>" +
        "<span class=\"pop-intro\" title=\"第二作者\">第二作者</span></li>" +
        "</ul></div></body></html>";

    // Home-page section link: the whole card is one anchor.
    private const string HomeSectionHtml =
        "<html><body><div class=\"pop-book\">" +
        "<a href=\"http://www.xbanxia.cc/books/108684.html\" target=\"_blank\" title=\"重生之XXXX\">" +
        "<h2 class=\"pop-tit\">重生之XXXX</h2><span class=\"pop-intro\">某某</span></a>" +
        "</div></body></html>";

    [Fact]
    public void ParseListing_CategoryCards_YieldTitleAuthorCoverAndUrl()
    {
        var page = new XbanxiaBrowse().ParseListing(ListingHtml, "https://www.xbanxia.cc/list/1_1.html");

        Assert.Equal(2, page.Novels.Count);
        Assert.Equal(1, page.CurrentPage);
        Assert.True(page.HasNextPage);

        Assert.Equal("輪回信标", page.Novels[0].Title);
        Assert.Equal("萌萌呓雨", page.Novels[0].Author);
        Assert.Equal("https://www.xbanxia.cc/books/432403.html", page.Novels[0].Url);
        Assert.Equal("https://image.xbanxia.cc/files/article/image/432/432403/432403s.jpg", page.Novels[0].CoverUrl);

        Assert.Equal("第二本", page.Novels[1].Title);
        Assert.Equal("第二作者", page.Novels[1].Author);
    }

    [Fact]
    public void ParseListing_LazyCoverAndHttpCover_UseRealHttpsCoverUrl()
    {
        const string html =
            "<div class=\"content\"><ul>" +
            "<li class=\"pop-book2\"><a href=\"http://www.xbanxia.cc/books/108684.html\" title=\"Book A\">" +
            "<img class=\"lazy\" src=\"/images/loading.gif\" data-original=\"http://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg\"></a>" +
            "<a href=\"http://www.xbanxia.cc/books/108684.html\"><h2 class=\"pop-tit\">Book A</h2></a></li>" +
            "<li class=\"pop-book2\"><a href=\"http://www.xbanxia.cc/books/108685.html\" title=\"Book B\">" +
            "<img class=\"lazy\" src=\"http://image.xbanxia.cc/files/article/image/108/108685/108685s.jpg\"></a>" +
            "<a href=\"http://www.xbanxia.cc/books/108685.html\"><h2 class=\"pop-tit\">Book B</h2></a></li>" +
            "</ul></div>";

        var page = new XbanxiaBrowse().ParseListing(html, "https://www.xbanxia.cc/list/1_1.html");

        Assert.Equal(2, page.Novels.Count);
        Assert.Equal("https://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg", page.Novels[0].CoverUrl);
        Assert.Equal("https://image.xbanxia.cc/files/article/image/108/108685/108685s.jpg", page.Novels[1].CoverUrl);
    }

    [Fact]
    public void ParseListing_HomeSectionLinks_YieldTitleAndAuthor()
    {
        var page = new XbanxiaBrowse().ParseListing(HomeSectionHtml, "https://www.xbanxia.cc/");

        var novel = Assert.Single(page.Novels);
        Assert.Equal("重生之XXXX", novel.Title);
        Assert.Equal("某某", novel.Author);
        Assert.Equal("https://www.xbanxia.cc/books/108684.html", novel.Url);
        // No <img> on this markup → cover falls back to the CDN formula.
        Assert.Equal("https://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg", novel.CoverUrl);
    }

    [Fact]
    public void ParseListing_NoNextPageLink_ReportsHasNextFalse()
    {
        // A last-page / search page has no link to page+1 (search pages have none at all).
        string html = HomeSectionHtml;
        var page = new XbanxiaBrowse().ParseListing(html, "https://www.xbanxia.cc/modules/article/search_t.php?searchkey=%E7%A9%BF%E8%B6%8A");

        Assert.False(page.HasNextPage);
    }

    [Fact]
    public void BrowseUrls_AndFilters_PointAtCategoryListings()
    {
        var source = new XbanxiaBrowse();

        Assert.Equal("https://www.xbanxia.cc/", source.HomeUrl);
        Assert.Equal("https://www.xbanxia.cc/list/1_2.html", source.GetRecentUrl(2));
        Assert.Equal("https://www.xbanxia.cc/list/2_1.html", source.GetPopularUrl(1));
        Assert.Contains("searchkey=", source.GetSearchUrl("穿越"));
        Assert.True(source.RequiresCfBypass);

        var filters = source.Filters;
        Assert.NotNull(filters);
        Assert.Equal(12, filters!.Count);
        Assert.Equal("BL / Fanfic", filters[0].Name);
        Assert.Equal("https://www.xbanxia.cc/list/1_3.html", filters[0].UrlGenerator(3));
        Assert.All(filters, f => Assert.DoesNotMatch(@"[\u4e00-\u9fff]", f.Name));
    }
}
