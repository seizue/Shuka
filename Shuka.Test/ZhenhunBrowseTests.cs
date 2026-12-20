using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Regression tests for <see cref="ZhenhunBrowse"/>.
///
/// zhenhunxiaoshuo.com retired its old browse landing pages (…/newbook/,
/// …/paihangbang/, …/search/) — they now return 404, which made the Discover
/// browse fail in the app. The only server-rendered listings still served are
/// the category pages, which is what these tests pin down.
/// </summary>
public class ZhenhunBrowseTests
{
    private const string CategoryPageHtml =
        "<html><body>" +
        "<div class=\"nav\">" +
        "<a href=\"/chunai/\">纯爱小说</a>" +
        "<a href=\"/yanqing/\">言情小说</a>" +
        "<a href=\"/baihexiaoshuo/\">百合小说</a>" +
        "<a href=\"/chaxun.html\">查询</a>" +
        "</div>" +
        "<div class=\"list\">" +
        "<td width=\"245\"><a href=\"/modaozushi/\"><strong>魔道祖师</strong></a></td>" +
        "<td width=\"245\"><a href=\"/tianguancifu/\"><strong>天官赐福</strong></a></td>" +
        "</div>" +
        "<div class=\"pager\">" +
        "<a href=\"/chunai/\" rel=\"nofollow\">上一页</a>" +
        "<a href=\"/chunai/\" rel=\"nofollow\">1</a>" +
        "<a href=\"/chunai2/\" rel=\"nofollow\">2</a>" +
        "<a href=\"/chunai2/\" rel=\"nofollow\">下一页</a>" +
        "</div>" +
        "</body></html>";

    [Fact]
    public void ParseListing_ExtractsBooks_AndSkipsCategoryAndPagerLinks()
    {
        var page = new ZhenhunBrowse().ParseListing(
            CategoryPageHtml, "https://www.zhenhunxiaoshuo.com/chunai/");

        Assert.Equal(2, page.Novels.Count);
        Assert.Equal("魔道祖师", page.Novels[0].Title);
        Assert.Equal("https://www.zhenhunxiaoshuo.com/modaozushi/", page.Novels[0].Url);
        Assert.Equal("天官赐福", page.Novels[1].Title);

        // Category listings and their paged variants must never surface as books.
        Assert.DoesNotContain(page.Novels, n => n.Url.Contains("/chunai/"));
        Assert.DoesNotContain(page.Novels, n => n.Url.Contains("/chunai2/"));
        Assert.DoesNotContain(page.Novels, n => n.Url.Contains("/baihexiaoshuo/"));
        Assert.DoesNotContain(page.Novels, n => n.Url.Contains("/chaxun"));
    }

    [Fact]
    public void ParseListing_FlagsNextPage_WhenNextLinkPointsElsewhere()
    {
        var page = new ZhenhunBrowse().ParseListing(
            CategoryPageHtml, "https://www.zhenhunxiaoshuo.com/chunai/");

        Assert.True(page.HasNextPage);
        Assert.Equal(1, page.CurrentPage);
    }

    [Fact]
    public void ParseListing_LastPage_HasNoNext_WhenNextLinkPointsToSelf()
    {
        // On the final page the pager's "下一页" links back to the current URL.
        string html = CategoryPageHtml.Replace("/chunai2/\" rel=\"nofollow\">下一页",
                                               "/chunai6/\" rel=\"nofollow\">下一页");

        var page = new ZhenhunBrowse().ParseListing(
            html, "https://www.zhenhunxiaoshuo.com/chunai6/");

        Assert.False(page.HasNextPage);
        Assert.Equal(6, page.CurrentPage);
        Assert.Equal(2, page.Novels.Count);
    }

    [Fact]
    public void Filters_ExposeWorkingCategoryUrls_WithPaging()
    {
        var filters = new ZhenhunBrowse().Filters;

        Assert.NotNull(filters);
        Assert.Equal(3, filters!.Count);
        Assert.Equal("https://www.zhenhunxiaoshuo.com/yanqing/", filters[0].UrlGenerator(1));
        Assert.Equal("https://www.zhenhunxiaoshuo.com/yanqing2/", filters[0].UrlGenerator(2));
        Assert.Equal("https://www.zhenhunxiaoshuo.com/chunai/", filters[1].UrlGenerator(1));
        Assert.Equal("https://www.zhenhunxiaoshuo.com/baihexiaoshuo/", filters[2].UrlGenerator(1));
    }

    [Fact]
    public void BrowseUrls_DoNotUseRetiredLandingPages()
    {
        var source = new ZhenhunBrowse();

        Assert.DoesNotContain("/newbook/", source.GetRecentUrl(1));
        Assert.DoesNotContain("/paihangbang/", source.GetPopularUrl(1));
        Assert.DoesNotContain("/search/", source.GetSearchUrl("魔道祖师"));
    }
}
