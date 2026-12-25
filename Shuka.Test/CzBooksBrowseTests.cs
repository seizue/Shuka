using Shuka.Core.Adapters;

namespace Shuka.Test;

public class CzBooksBrowseTests
{
    [Fact]
    public void Filters_AreEnglishUniqueAndGenerateExpectedCategoryUrls()
    {
        var browse = new CzBooksBrowse();
        var filters = browse.Filters;

        Assert.NotNull(filters);
        Assert.Equal(25, filters!.Count);
        Assert.Equal("Popular", filters[0].Name);

        // No CJK characters in filter labels — all filters are English.
        Assert.All(filters, f => Assert.DoesNotMatch(@"[\u4e00-\u9fff]", f.Name));

        // Filter names are unique.
        var names = filters.Select(f => f.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());

        // Spot-check rankings and non-obvious czbooks.net slugs for page 1 and page > 1.
        Assert.Equal("https://czbooks.net/c/all", filters[0].UrlGenerator(1));
        Assert.Equal("https://czbooks.net/c/all/2", filters[0].UrlGenerator(2));

        var sciFi = filters.Single(f => f.Name == "Sci-Fi");
        Assert.Equal("https://czbooks.net/c/wangyou", sciFi.UrlGenerator(1));
        Assert.Equal("https://czbooks.net/c/wangyou/3", sciFi.UrlGenerator(3));

        var adv = filters.Single(f => f.Name == "Fantasy Adventure");
        Assert.Equal("https://czbooks.net/c/fanatsy", adv.UrlGenerator(1));

        var romance = filters.Single(f => f.Name == "Romance");
        Assert.Equal("https://czbooks.net/c/yanqing", romance.UrlGenerator(1));

        var blAdult = filters.Single(f => f.Name == "BL Adult");
        Assert.Equal("https://czbooks.net/c/blerotic", blAdult.UrlGenerator(1));
        Assert.Equal("https://czbooks.net/c/blerotic/4", blAdult.UrlGenerator(4));
    }

    [Fact]
    public void ParseListing_ParsesCategoryPaginationUrl()
    {
        var html = """
            <html><body>
            <li class="novel-item-wrapper">
              <div class="novel-item-cover-wrapper">
                <a href="//czbooks.net/n/abc123">
                  <img src="https://img.czbooks.net/abc123.jpg" alt="Test Novel">
                </a>
              </div>
              <div class="novel-item-title">Test Novel</div>
              <div class="novel-item-author"><a href="/a/1">Author Name</a></div>
            </li>
            <a href="/c/yanqing/3">下一頁</a>
            </body></html>
            """;

        var listing = new CzBooksBrowse().ParseListing(html, "https://czbooks.net/c/yanqing/2");
        Assert.Equal(2, listing.CurrentPage);
        Assert.True(listing.HasNextPage);
        var novel = Assert.Single(listing.Novels);
        Assert.Equal("Test Novel", novel.Title);
        Assert.Equal("Author Name", novel.Author);
        Assert.Equal("https://czbooks.net/n/abc123", novel.Url);
    }
}
