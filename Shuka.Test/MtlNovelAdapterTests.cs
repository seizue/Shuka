using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

public class MtlNovelAdapterTests
{
    private const string IndexUrl =
        "https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/";

    private const string ChapterUrl =
        "https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/chapter-1-konoha-year-51/";

    private static string IndexHtml =>
        """
        <!DOCTYPE html><html><body>
        <h1 class="entry-title">Naruto: My Defection Will Be Faster Than Their Destruction</h1>
        <div class="nov-head">
          <img data-lazyloaded="1" src="data:image/gif;base64,R0lGODdhAQABAPAAAMPDwwAAACwAAAAAAQABAAACAkQBADs=" width="225" height="300" data-src="https://mtl-novel.com/wp-content/uploads/2027/01/naruto-my-defection-will-be-faster-than-their-destruction-cover.png" class="main-tmb wp-post-image" alt="" />
        </div>
        <table class="info">
          <tr><td class="tbl-lbl">Status</td><td>Ongoing</td></tr>
          <tr class="odd"><td class="tbl-lbl">Author</td><td>
                放盐的雪糕                        </td></tr>
        </table>
        <h2 class="center">All Chapters</h2>
        <div class="ch-accordion">
          <details class="ch-group">
            <summary>Chapters 1 - 250</summary>
            <div class="ch-list">
              <a class="ch-link" href="https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/chapter-1-konoha-year-51/">
                <strong>#1</strong>
                Konoha Year 51                                    </a>
              <a class="ch-link" href="https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/chapter-2-three-years/">
                <strong>#2</strong>
                Three Years                                    </a>
              <a class="ch-link" href="https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/chapter-8/">
                <strong>#8</strong>
                                                    </a>
            </div>
          </details>
        </div>
        </body></html>
        """;

    [Fact]
    public void Matches_AcceptsIndexAndChapterUrls()
    {
        var adapter = new MtlNovelAdapter();

        Assert.True(adapter.Matches(IndexUrl));
        Assert.True(adapter.Matches(ChapterUrl));
        Assert.False(adapter.RequiresCfBypass);

        Assert.False(adapter.Matches("https://example.com/novel/some-slug/"));
        Assert.False(adapter.Matches(""));
    }

    [Fact]
    public void NormalizeUrl_StripsChapterSuffixQueryAndFragment()
    {
        var adapter = new MtlNovelAdapter();

        Assert.Equal(IndexUrl, adapter.NormalizeUrl(IndexUrl));
        Assert.Equal(IndexUrl, adapter.NormalizeUrl(ChapterUrl));
        Assert.Equal(IndexUrl, adapter.NormalizeUrl(IndexUrl + "?tab=chapters#top"));
        Assert.Equal(IndexUrl, adapter.NormalizeUrl("mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction"));
    }

    [Fact]
    public void IsMtlNovelChapterUrl_DistinguishesIndexFromChapter()
    {
        Assert.False(MtlNovelAdapter.IsMtlNovelChapterUrl(IndexUrl));
        Assert.True(MtlNovelAdapter.IsMtlNovelChapterUrl(ChapterUrl));
    }

    [Fact]
    public void ParseIndex_ExtractsMetadataAndChapters()
    {
        var adapter = new MtlNovelAdapter();
        var info = adapter.ParseIndex(IndexHtml, IndexUrl);

        Assert.Equal("Naruto: My Defection Will Be Faster Than Their Destruction", info.Title);
        Assert.Equal("放盐的雪糕", info.Author);
        Assert.Equal(
            "https://mtl-novel.com/wp-content/uploads/2027/01/naruto-my-defection-will-be-faster-than-their-destruction-cover.png",
            info.CoverUrl);

        Assert.Equal(3, info.ChapterUrls.Count);
        Assert.Equal("Chapter 1: Konoha Year 51", info.ChapterUrls[0].Title);
        Assert.Equal(
            "https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/chapter-1-konoha-year-51/",
            info.ChapterUrls[0].Url);
        Assert.Equal("Chapter 2: Three Years", info.ChapterUrls[1].Title);

        // A chapter anchor with no title text (empty <strong>#8</strong>) falls back to "Chapter 8".
        Assert.Equal("Chapter 8", info.ChapterUrls[2].Title);
        Assert.Equal(
            "https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/chapter-8/",
            info.ChapterUrls[2].Url);
    }

    [Fact]
    public void ParseIndex_WithoutMetadata_FallsBackToTitleTag()
    {
        const string html = """
            <html><head><title>Some Story – mtl-novel</title></head>
            <body><h1 class="main-title">Chapter 1: Konoha Year 51</h1></body></html>
            """;

        var info = new MtlNovelAdapter().ParseIndex(html, IndexUrl);

        Assert.Equal("Some Story", info.Title);
        Assert.Equal("Unknown", info.Author);
        Assert.Null(info.CoverUrl);
        Assert.Empty(info.ChapterUrls);
    }

    [Fact]
    public void ExtractChapterText_SplitsParagraphsDecodesEntitiesAndIgnoresAds()
    {
        const string html = """
            <html><body>
            <h1 class="main-title">Chapter 1: Konoha Year 51</h1>
            <div class="par" id="chapter-par">
              <p>&quot;Ah... Time for school again... So annoying.&quot;</p>
              <div class="widget_text chapter-ad widget widget_custom_html"><div class="textwidget custom-html-widget"><div id="frame"><iframe data-aa='2460937' src='//ad.a-ads.com/2460937/?size=300x250'></iframe></div></div></div>
              <p>They were the best of best bros, ironclad friends.</p>
              <script>var junk = "<p>leaked</p>";</script>
              <p>Right at this moment, the honking sound of a truck rang out.</p>
            </div>
            <div class="next-chapter">Ignore me.</div>
            </body></html>
            """;

        var lines = new MtlNovelAdapter().ExtractChapterText(html);

        Assert.Equal(
            [
                "\"Ah... Time for school again... So annoying.\"",
                "They were the best of best bros, ironclad friends.",
                "Right at this moment, the honking sound of a truck rang out.",
            ],
            lines);
        Assert.DoesNotContain(lines, l => l.Contains("leaked", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(lines, l => l.Contains("Ignore me", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExtractChapterText_FallsBackToPostContentContainer()
    {
        const string html = """
            <html><body>
            <div class="post-content">
              <p>First line.</p>
              <p>Second line.</p>
            </div>
            </body></html>
            """;

        var lines = new MtlNovelAdapter().ExtractChapterText(html);

        Assert.Equal(["First line.", "Second line."], lines);
    }

    [Fact]
    public void ExtractChapterText_Empty_WhenNoContentContainer()
    {
        Assert.Empty(new MtlNovelAdapter().ExtractChapterText("<html><body>No content here.</body></html>"));
        Assert.Empty(new MtlNovelAdapter().ExtractChapterText(""));
    }

    [Fact]
    public void MtlNovel_IsEnglishOnly_SoTranslationDefaultsOff()
    {
        Assert.True(BookService.IsEnglishOnlySource(IndexUrl));
        Assert.True(BookService.IsEnglishOnlySource(ChapterUrl));
        Assert.False(BookService.ShouldTranslate(IndexUrl, true));
        Assert.False(BookService.ShouldTranslate(ChapterUrl, true));
    }

    [Fact]
    public void MtlNovel_IsRegisteredInBookServiceAndDiscoverService()
    {
        var adapter = BookService.DetectAdapter(IndexUrl);
        Assert.IsType<MtlNovelAdapter>(adapter);
        Assert.Contains(DiscoverService.Sources, s => s is MtlNovelBrowse);
    }

    // ---- MtlNovelBrowse ------------------------------------------------------------------

    [Fact]
    public void BrowseUrls_ExposeRecentPopularAndSearch()
    {
        var browse = new MtlNovelBrowse();

        Assert.Equal("https://mtl-novel.com/novel/", browse.GetRecentUrl());
        Assert.Equal("https://mtl-novel.com/novel/page/3/", browse.GetRecentUrl(3));
        Assert.Equal("https://mtl-novel.com/novel/?orderby=view&order=desc&status=all", browse.GetPopularUrl());
        Assert.Equal("https://mtl-novel.com/novel/page/2/?orderby=view&order=desc&status=all", browse.GetPopularUrl(2));
        Assert.Equal("https://mtl-novel.com/?s=naruto&post_type=novel", browse.GetSearchUrl("naruto"));
        Assert.Equal("https://mtl-novel.com/page/2/?s=naruto&post_type=novel", browse.GetSearchUrl("naruto", 2));
        Assert.Equal("https://mtl-novel.com/novel/", browse.HomeUrl);
    }

    [Fact]
    public void BrowseFilters_IncludePresetsStatusesAndAllGenres()
    {
        var browse = new MtlNovelBrowse();
        var filters = browse.Filters;

        Assert.NotNull(filters);
        Assert.Contains(filters, f => f.Name == "Recent" && f.UrlGenerator(1) == "https://mtl-novel.com/novel/");
        Assert.Contains(filters, f => f.Name == "Popular" && f.UrlGenerator(2) == "https://mtl-novel.com/novel/page/2/?orderby=view&order=desc&status=all");
        Assert.Contains(filters, f => f.Name == "Daily Rank" && f.UrlGenerator(1) == "https://mtl-novel.com/daily-rank/");
        Assert.Contains(filters, f => f.Name == "Completed" && f.UrlGenerator(1) == "https://mtl-novel.com/novel/?orderby=date&order=desc&status=completed");
        Assert.Contains(filters, f => f.Name == "Fantasy" && f.UrlGenerator(2) == "https://mtl-novel.com/novel/page/2/?orderby=date&order=desc&status=all&genre=fantasy");
        Assert.Contains(filters, f => f.Name == "Xuanhuan" && f.UrlGenerator(1) == "https://mtl-novel.com/novel/?orderby=date&order=desc&status=all&genre=xuanhuan");
        Assert.Contains(filters, f => f.Name == "Yuri" && f.UrlGenerator(1) == "https://mtl-novel.com/novel/?orderby=date&order=desc&status=all&genre=yuri");
        Assert.Equal(47, filters.Count); // 7 presets + 40 genres
    }

    [Fact]
    public void FilterState_CombinesOrderByOrderStatusGenreAndPagination()
    {
        var state = new MtlNovelFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal(0, state.ActiveFilterCount);
        Assert.Equal("https://mtl-novel.com/novel/", state.BuildUrl(1));
        Assert.Equal("https://mtl-novel.com/novel/page/4/", state.BuildUrl(4));

        state.OrderBy = "view";
        state.Order = "asc";
        state.Status = "completed";
        state.Genre = "xianxia";

        Assert.False(state.IsDefault);
        Assert.Equal(3, state.ActiveFilterCount);
        Assert.Equal(
            "https://mtl-novel.com/novel/?orderby=view&order=asc&status=completed&genre=xianxia",
            state.BuildUrl(1));
        Assert.Equal(
            "https://mtl-novel.com/novel/page/3/?orderby=view&order=asc&status=completed&genre=xianxia",
            state.BuildUrl(3));

        state.IsDailyRank = true;
        Assert.Equal("https://mtl-novel.com/daily-rank/", state.BuildUrl(2));

        state.Reset();
        Assert.True(state.IsDefault);
        Assert.Equal("https://mtl-novel.com/novel/", state.BuildUrl(1));
    }

    private static string CardHtml =>
        """
        <div class="box wide">
          <div class="tmb-left">
            <a href="https://mtl-novel.com/novel/tao-yao-a-crossover-into-tv-dramas-and-movies/" class="list-a">
              <img data-src="https://mtl-novel.com/wp-content/uploads/2027/01/tao-yao-cover.png" class="list-img wp-post-image" alt="" />
              <div class="status-label"><span class="status ongoing">Ongoing</span><span class="ch">5 ch</span></div>
            </a>
          </div>
          <div class="data-r">
            <a class="list-title" href="https://mtl-novel.com/novel/tao-yao-a-crossover-into-tv-dramas-and-movies/">Tao Yao: A Crossover Into Tv Dramas and Movies</a>
            <div class="genre-row"><a href="https://mtl-novel.com/genre/fantasy/">Fantasy</a><a href="https://mtl-novel.com/genre/romance/">Romance</a></div>
            <p>Demons have no emotions. <span class="desc-more" id="desc-more-1">Demons have no emotions. Full synopsis here. [&hellip;]</span></p>
          </div>
          <div class="clear"></div>
        </div>
        <div class="box wide">
          <div class="tmb-left">
            <a href="https://mtl-novel.com/novel/demon-hunter-school-of-the-wolf/" class="list-a">
              <img data-src="https://mtl-novel.com/wp-content/uploads/2027/01/dh-cover.png" class="list-img" alt="" />
              <div class="status-label"><span class="ch">120 ch</span></div>
            </a>
          </div>
          <div class="data-r">
            <a class="list-title" href="https://mtl-novel.com/novel/demon-hunter-school-of-the-wolf/">#1. Demon Hunter: School of the Wolf</a>
          </div>
          <div class="clear"></div>
        </div>
        """;

    [Fact]
    public void ParseListing_ReadsCardsPagerAndRankPrefix()
    {
        var browse = new MtlNovelBrowse();
        string html = "<html><body>" + CardHtml +
            "<div id=\"pagination\"><span aria-current=\"page\" class=\"page-numbers current\">1</span>" +
            "<a class=\"page-numbers\" href=\"https://mtl-novel.com/novel/page/2/\">2</a>" +
            "<a class=\"next page-numbers\" href=\"https://mtl-novel.com/novel/page/2/\">&raquo;</a></div></body></html>";

        var page = browse.ParseListing(html, "https://mtl-novel.com/novel/page/2/");

        Assert.Equal(2, page.CurrentPage);
        Assert.True(page.HasNextPage);
        Assert.Equal(2, page.Novels.Count);

        var first = page.Novels[0];
        Assert.Equal("Tao Yao: A Crossover Into Tv Dramas and Movies", first.Title);
        Assert.Equal("https://mtl-novel.com/novel/tao-yao-a-crossover-into-tv-dramas-and-movies/", first.Url);
        Assert.Equal("https://mtl-novel.com/wp-content/uploads/2027/01/tao-yao-cover.png", first.CoverUrl);
        Assert.Equal("Fantasy, Romance", first.Tags);
        Assert.Equal(5, first.ChapterCount);
        Assert.Equal("5 ch", first.ChapterText);
        Assert.Equal("Demons have no emotions. Full synopsis here. […]", first.Description);

        var second = page.Novels[1];
        Assert.Equal("Demon Hunter: School of the Wolf", second.Title);
        Assert.Equal(120, second.ChapterCount);
    }

    [Fact]
    public void ParseListing_NoPager_MeansSinglePage()
    {
        var browse = new MtlNovelBrowse();
        string html = "<html><body>" + CardHtml + "</body></html>";

        var page = browse.ParseListing(html, "https://mtl-novel.com/novel/");

        Assert.Equal(1, page.CurrentPage);
        Assert.False(page.HasNextPage);
        Assert.Equal(2, page.Novels.Count);
    }

    [Fact]
    public void ParseListing_DailyRank_IgnoresBrokenPaginationLinks()
    {
        var browse = new MtlNovelBrowse();
        string html = "<html><body>" + CardHtml +
            "<div id=\"pagination\"><span aria-current=\"page\" class=\"page-numbers current\">1</span>" +
            "<a class=\"next page-numbers\" href=\"https://mtl-novel.com/daily-rank/page/2/\">&raquo;</a></div></body></html>";

        var page = browse.ParseListing(html, "https://mtl-novel.com/daily-rank/");

        Assert.Equal(1, page.CurrentPage);
        Assert.False(page.HasNextPage);
        Assert.Equal(2, page.Novels.Count);
    }
}
