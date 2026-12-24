using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="DanmeiBrowse"/>. The fixtures mirror the SSR markup on the danmei.com
/// home grid (<c>bookCoverLink</c> cards) and the ranking list (<c>ds-book-row-button</c> rows).
/// </summary>
public class DanmeiBrowseTests
{
    private const string HomeHtml =
        "<html><body>" +
        "<div class=\"bookImage\"><a href=\"/book/2107554\" class=\"bookCoverLink\" data-v-2e07d4ad>" +
        "<img src=\"https://static.danmei.com/images/cover/1704633325426-coverImg2107554\" alt=\"金牌助理\" " +
        "loading=\"eager\" class=\"cover-image bookImage active\"></a>" +
        "<a href=\"/book/2527747\" class=\"bookCoverLink\" data-v-2e07d4ad>" +
        "<img src=\"https://static.danmei.com/images/cover/1704633325426-coverImg2527747\" alt=\"第二本书\" " +
        "loading=\"eager\" class=\"cover-image bookImage active\"></a></div>" +
        "</body></html>";

    private const string RankHtml =
        "<html><body><div class=\"van-list\">" +
        "<a href=\"/book/9338905\" class=\"buttonC ds-book-row-button\" data-v-79827522>" +
        "<div class=\"item-right\"><div class=\"item-right-top-title oneLine\">你的雪人能活多久</div>" +
        "<div class=\"item-right-top-author oneLine\">\n          稚楚\n        </div></div>" +
        "<div class=\"item-right-center twoLine\">祝知希26年來過着精彩紛呈的人生</div>" +
        "<div class=\"item-tags\">\n            純愛\n          </div>" +
        "<div class=\"item-tags\">\n            近代現代\n          </div>" +
        "<img src=\"https://static.danmei.com/images/w400/v1/cov/1737052277397-covImg9338905.jpg\" alt=\"你的雪人能活多久\">" +
        "</a></div></body></html>";

    [Fact]
    public void ParseListing_HomeCards_YieldTitleAndCover_FromImageAlt()
    {
        var page = new DanmeiBrowse().ParseListing(HomeHtml, "https://m.danmei.com/");

        Assert.Equal(2, page.Novels.Count);
        Assert.False(page.HasNextPage);
        Assert.Equal("金牌助理", page.Novels[0].Title);
        Assert.Equal("https://m.danmei.com/book/2107554", page.Novels[0].Url);
        Assert.Equal("https://static.danmei.com/images/cover/1704633325426-coverImg2107554", page.Novels[0].CoverUrl);
        Assert.Null(page.Novels[0].Author);
    }

    [Fact]
    public void ParseListing_RankRows_YieldAuthorDescriptionAndTags()
    {
        var page = new DanmeiBrowse().ParseListing(RankHtml, "https://m.danmei.com/rank");

        var novel = Assert.Single(page.Novels);
        Assert.Equal("你的雪人能活多久", novel.Title);
        Assert.Equal("https://m.danmei.com/book/9338905", novel.Url);
        Assert.Equal("稚楚", novel.Author);
        Assert.Contains("祝知希", novel.Description);
        Assert.Equal("純愛, 近代現代", novel.Tags);
        Assert.Equal("https://static.danmei.com/images/w400/v1/cov/1737052277397-covImg9338905.jpg", novel.CoverUrl);
    }

    [Fact]
    public void BrowseUrls_PointAtServerRenderedListings()
    {
        var source = new DanmeiBrowse();

        Assert.Equal("https://m.danmei.com/", source.GetRecentUrl(1));
        Assert.Equal("https://m.danmei.com/rank", source.GetPopularUrl(1));
        Assert.Equal("https://m.danmei.com/", source.HomeUrl);
        Assert.Contains("keyword=", source.GetSearchUrl("魔道祖师"));
    }

    [Fact]
    public void Filters_ExposeRecentAndRanking()
    {
        var filters = new DanmeiBrowse().Filters;

        Assert.NotNull(filters);
        Assert.Equal(2, filters!.Count);
        Assert.Equal("https://m.danmei.com/", filters[0].UrlGenerator(1));
        Assert.Equal("https://m.danmei.com/rank", filters[1].UrlGenerator(1));
    }
}
