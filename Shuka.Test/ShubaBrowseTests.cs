using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Regression tests for <see cref="ShubaBrowse"/>.
///
/// 69shuba.com's ranking pages (/novels/monthvisit_{cat}_0_{page}.htm) render no
/// "下一页"/pager markup, so the old pagination check always produced
/// HasNextPage = false and the browse list could never load page 2+. Pagination
/// now relies on a full results page (50 entries) signalling a next page.
/// </summary>
public class ShubaBrowseTests
{
    private static string BuildListingHtml(int bookCount)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("<html><body><ul id=\"article_list_content\">");
        for (int i = 0; i < bookCount; i++)
        {
            int id = 10000 + i;
            sb.Append($@"
<li>
  <a href=""https://www.69shuba.com/book/{id}.htm"" class=""imgbox"">
    <img src=""https://cdn.cdnshu.com/files/article/image/{id / 1000}/{id}/{id}s.jpg"" alt=""1"">
  </a>
  <div class=""newnav"">
    <h3><a href=""https://www.69shuba.com/book/{id}.htm"">书名{id}</a></h3>
    <div class=""labelbox""><label>作者{id}</label><label>连载</label></div>
    <ol class=""ellipsis_2"">简介内容简介内容简介内容简介内容</ol>
  </div>
  <div class=""newright"">
    <a class=""btn btn-tp"" href=""https://www.69shuba.com/book/{id}.htm"">点击阅读</a>
    <a class=""btn btn-jrsj"" href=""javascript:;"" onclick=""addbookcase({id},0);"">加入书架</a>
  </div>
</li>");
        }
        sb.Append("</ul></body></html>");
        return sb.ToString();
    }

    [Fact]
    public void ParseListing_FullPage_ReportsNextPageAndParsesAllBooks()
    {
        var page = new ShubaBrowse().ParseListing(
            BuildListingHtml(50), "https://www.69shuba.com/novels/monthvisit_0_0_1.htm");

        Assert.Equal(50, page.Novels.Count);
        Assert.True(page.HasNextPage);
        Assert.Contains(page.Novels, n => n.Url == "https://www.69shuba.com/book/10000.htm");
    }

    [Fact]
    public void ParseListing_ShortPage_IsLastPage()
    {
        var page = new ShubaBrowse().ParseListing(
            BuildListingHtml(12), "https://www.69shuba.com/novels/monthvisit_0_0_3.htm");

        Assert.Equal(12, page.Novels.Count);
        Assert.False(page.HasNextPage);
    }

    [Fact]
    public void Filters_UseCorrectCategoryCodes()
    {
        var filters = new ShubaBrowse().Filters!;

        string Url(string name) => filters.Single(f => f.Name == name).UrlGenerator(2);

        Assert.Equal("https://www.69shuba.com/novels/monthvisit_0_0_2.htm", Url("Monthly Rankings"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_1_0_2.htm", Url("Fantasy"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_2_0_2.htm", Url("Cultivation & Wuxia"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_3_0_2.htm", Url("Romance"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_4_0_2.htm", Url("History & Military"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_5_0_2.htm", Url("Gaming & Sports"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_6_0_2.htm", Url("Sci-Fi"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_7_0_2.htm", Url("Mystery & Horror"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_8_0_2.htm", Url("Fanfiction"));
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_9_0_2.htm", Url("Urban"));
    }
}
