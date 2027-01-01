using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

public class MtlverseAdapterTests
{
    private const string IndexUrl = "https://mtlverse.com/story/taoru-star-cup/";

    private const string ChapterUrl =
        "https://mtlverse.com/story/taoru-star-cup/chapter-0001-taorustarcup/";

    private const string SchemJsonLd = """
        {
          "@context": "https://schema.org/",
          "@graph": [
            { "@type": "ImageObject", "@id": "#primaryimage",
              "url": "https://mtlverse.com/wp-content/uploads/2025/06/Zongman-I-opened-a-treasure-chest-in-Magical-Index.jpg" },
            { "@type": ["WebPage", "CollectionPage"], "@id": "#webpage",
              "name": "Zongman: I opened a treasure chest in Magical Index" },
            { "@type": "Article", "@id": "#article",
              "headline": "Zongman: I opened a treasure chest in Magical Index",
              "author": { "@type": "Person", "url": "https://mtlverse.com", "name": "ReD" },
              "thumbnailUrl": "https://mtlverse.com/wp-content/uploads/2025/06/Zongman-I-opened-a-treasure-chest-in-Magical-Index.jpg" },
            { "@type": "ItemList", "name": "Chapters",
              "itemListElement": [
                { "@type": "ListItem", "position": 1, "url": "https://mtlverse.com/story/taoru-star-cup/chapter-0001-taorustarcup/" },
                { "@type": "ListItem", "position": 2, "url": "https://mtlverse.com/story/taoru-star-cup/chapter-0002-taorustarcup/" }
              ] }
          ]
        }
        """;

    private static string IndexHtml =>
        "<!DOCTYPE html><html><body>" +
        $"<title>Zongman: I opened a treasure chest in Magical Index - MTL Verse</title>" +
        "<meta property=\"og:title\" content=\"Zongman: I opened a treasure chest in Magical Index - MTL Verse\">" +
        "<meta property=\"og:image\" content=\"https://mtlverse.com/wp-content/uploads/2025/06/Zongman-I-opened-a-treasure-chest-in-Magical-Index.jpg\">" +
        $"<script data-no-defer=\"1\" id=\"fictioneer-schema-json\" type=\"application/ld+json\">{SchemJsonLd}</script>" +
        "<h1 class=\"story__identity-title\">Zongman: I opened a treasure chest in Magical Index</h1>" +
        "<ul class=\"chapter-group__list\">" +
        "<li class=\"chapter-group__list-item\" style=\"order: 1\">" +
        "<a href='https://mtlverse.com/story/taoru-star-cup/chapter-0001-taorustarcup/' class=\"chapter-group__list-item-link truncate _1-1 \" >Chapter 0001 &#8211; TAORUSTARCUP</a></li>" +
        "<li class=\"chapter-group__list-item\" style=\"order: 2\">" +
        "<a href='https://mtlverse.com/story/taoru-star-cup/chapter-0002-taorustarcup/' class=\"chapter-group__list-item-link truncate _1-1 \" >Chapter 0002 &#8211; TAORUSTARCUP</a></li>" +
        "</ul></body></html>";

    [Fact]
    public void Matches_AcceptsIndexAndChapterUrls()
    {
        var adapter = new MtlverseAdapter();

        Assert.True(adapter.Matches(IndexUrl));
        Assert.True(adapter.Matches(ChapterUrl));
        Assert.False(adapter.RequiresCfBypass);

        Assert.False(adapter.Matches("https://example.com/story/taoru-star-cup/"));
        Assert.False(adapter.Matches(""));
    }

    [Fact]
    public void NormalizeUrl_StripsChapterSuffixQueryAndFragment()
    {
        var adapter = new MtlverseAdapter();

        Assert.Equal(IndexUrl, adapter.NormalizeUrl(IndexUrl));
        Assert.Equal(IndexUrl, adapter.NormalizeUrl(ChapterUrl));
        Assert.Equal(IndexUrl, adapter.NormalizeUrl(IndexUrl + "?tab=chapters#top"));
        Assert.Equal(IndexUrl, adapter.NormalizeUrl("mtlverse.com/story/taoru-star-cup"));
    }

    [Fact]
    public void IsMtlverseChapterUrl_DistinguishesIndexFromChapter()
    {
        Assert.False(MtlverseAdapter.IsMtlverseChapterUrl(IndexUrl));
        Assert.True(MtlverseAdapter.IsMtlverseChapterUrl(ChapterUrl));
    }

    [Fact]
    public void ParseIndex_ExtractsMetadataAndChaptersFromHtmlLinks()
    {
        var adapter = new MtlverseAdapter();
        var info = adapter.ParseIndex(IndexHtml, IndexUrl);

        Assert.Equal("Zongman: I opened a treasure chest in Magical Index", info.Title);
        Assert.Equal("ReD", info.Author);
        Assert.Equal(
            "https://mtlverse.com/wp-content/uploads/2025/06/Zongman-I-opened-a-treasure-chest-in-Magical-Index.jpg",
            info.CoverUrl);
        Assert.Null(info.ChapterListUrl);

        Assert.Equal(2, info.ChapterUrls.Count);
        Assert.Equal("Chapter 0001 – TAORUSTARCUP", info.ChapterUrls[0].Title);
        Assert.Equal(
            "https://mtlverse.com/story/taoru-star-cup/chapter-0001-taorustarcup/",
            info.ChapterUrls[0].Url);
        Assert.Equal("Chapter 0002 – TAORUSTARCUP", info.ChapterUrls[1].Title);
    }

    [Fact]
    public void ParseChapterList_FallsBackToJsonLdItemListWhenNoAnchors()
    {
        var adapter = new MtlverseAdapter();
        string html = $"<html><body><script type=\"application/ld+json\">{SchemJsonLd}</script></body></html>";

        var chapters = adapter.ParseChapterList(html, IndexUrl);

        Assert.Equal(2, chapters.Count);
        Assert.Equal("Chapter 1", chapters[0].Title);
        Assert.Equal(
            "https://mtlverse.com/story/taoru-star-cup/chapter-0001-taorustarcup/",
            chapters[0].Url);
        Assert.Equal("Chapter 2", chapters[1].Title);
    }

    [Fact]
    public void ParseIndex_WithoutSchema_FallsBackToTitleTagAndAuthorAnchor()
    {
        const string html = """
            <html><head><title>Some Story - MTL Verse</title></head>
            <body>
              <h1 class="chapter__title">X</h1>
              <a href='https://mtlverse.com/author/red/' class='author '>ReD</a>
            </body></html>
            """;

        var info = new MtlverseAdapter().ParseIndex(html, IndexUrl);

        Assert.Equal("Some Story", info.Title);
        Assert.Equal("ReD", info.Author);
        Assert.Null(info.CoverUrl);
        Assert.Empty(info.ChapterUrls);
    }

    [Fact]
    public void ExtractChapterText_SplitsBrAndParagraphsAndDecodesEntities()
    {
        const string html = """
            <html><body>
            <header class="chapter__headline"><h1 class="chapter__title">Chapter 0001 &#8211; TAORUSTARCUP</h1></header>
            <section id="chapter-content" class="chapter__content content-section">
              <div class="resize-font chapter-formatting"><p id='paragraph-0' data-paragraph-id='0' >Chapter 1<br />
            &#8220;Phew~ It&#8217;s so hot.&#8221;<br />
            Second line.<br /></p>
              <script>var x = 1;</script>
              </div>
            </section>
            <section id="anything-else">Ignored paragraph.</section>
            </body></html>
            """;

        var paras = new MtlverseAdapter().ExtractChapterText(html);

        Assert.Equal(
            ["Chapter 1", "“Phew~ It’s so hot.”", "Second line."],
            paras);
    }

    [Fact]
    public void ExtractChapterText_IgnoresAttributeTextContainingGt_FromStimulusActions()
    {
        // Real mtlverse/Fictioneer markup: the container's Stimulus data-action values contain '>'
        // ("mouseup->fictioneer-suggestion#toggleFloatingButton"). A naive [^>]* / <[^>]+> truncates
        // at those inner '>' and leaks "fictioneer-suggestion#toggleFloatingButton">" /
        // "fictioneer-chapter#fastClick">" into the extracted first line.
        const string html = """
            <html><body>
            <section id="chapter-content" class="chapter__content content-section" data-fictioneer-chapter-target="content" data-action="mouseup->fictioneer-suggestion#toggleFloatingButton"><div class="resize-font chapter-formatting tools-wrapper chapter-font-color chapter-font-family" data-fictioneer-chapter-target="contentWrapper" data-action="mousedown->fictioneer-chapter#fastClick"><p id='paragraph-0' data-paragraph-id='0' >Chapter 22<br />
            Misaka sister was having her cheek pinched gently.<br />
            Second line.</p>
            </div>
            </section>
            </body></html>
            """;

        var paras = new MtlverseAdapter().ExtractChapterText(html);

        Assert.Equal(["Chapter 22", "Misaka sister was having her cheek pinched gently.", "Second line."], paras);
        Assert.DoesNotContain(paras, p => p.Contains("fictioneer", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExtractChapterText_Empty_WhenNoContentSection()
    {
        Assert.Empty(new MtlverseAdapter().ExtractChapterText("<html><body>No content here.</body></html>"));
        Assert.Empty(new MtlverseAdapter().ExtractChapterText(""));
    }

    [Fact]
    public void Mtlverse_IsEnglishOnly_SoTranslationDefaultsOff()
    {
        Assert.True(BookService.IsEnglishOnlySource(IndexUrl));
        Assert.True(BookService.IsEnglishOnlySource(ChapterUrl));
        Assert.False(BookService.ShouldTranslate(IndexUrl, true));
        Assert.False(BookService.ShouldTranslate(ChapterUrl, true));
    }

    [Fact]
    public void Mtlverse_IsRegisteredInBookServiceAndDiscoverService()
    {
        var adapter = BookService.DetectAdapter(IndexUrl);
        Assert.IsType<MtlverseAdapter>(adapter);
        Assert.Contains(DiscoverService.Sources, s => s is MtlverseBrowse);
    }

    // ---- MtlverseBrowse ------------------------------------------------------------------

    [Fact]
    public void BrowseUrls_ExposeRecentPopularGenreAndSearch()
    {
        var browse = new MtlverseBrowse();

        Assert.Equal("https://mtlverse.com/stories/", browse.GetRecentUrl());
        Assert.Equal("https://mtlverse.com/stories/page/3/", browse.GetRecentUrl(3));
        Assert.Equal("https://mtlverse.com/stories/?orderby=comment_count&order=desc", browse.GetPopularUrl());
        Assert.Equal(
            "https://mtlverse.com/?s=treasure&post_type=fcn_story",
            browse.GetSearchUrl("treasure"));
        Assert.Equal(
            "https://mtlverse.com/page/2/?s=treasure&post_type=fcn_story",
            browse.GetSearchUrl("treasure", 2));

        Assert.NotNull(browse.Filters);
        Assert.Equal("All", browse.Filters![0].Name);
        Assert.Equal("Popular", browse.Filters[1].Name);
        Assert.Equal("https://mtlverse.com/stories/", browse.Filters[0].UrlGenerator(1));
        Assert.Equal("https://mtlverse.com/stories/page/2/", browse.Filters[0].UrlGenerator(2));
        Assert.Equal("https://mtlverse.com/genre/fantasy/", browse.Filters[2].UrlGenerator(1));
        Assert.Equal("https://mtlverse.com/genre/fantasy/page/2/", browse.Filters[2].UrlGenerator(2));

        var names = browse.Filters.Select(f => f.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    private static string CardHtml =>
        """
        <li id="story-card-30488" class="post-30488 card _large _story " data-controller="fictioneer-large-card">
          <div class="card__body polygon">
            <div class="card__main _grid _large">
              <div class="card__header _large">
                <h3 class="card__title"><a href="https://mtlverse.com/story/douluo-wuhun/" class="truncate _1-1">Douluo: Wuhun Ten Halls of Hell</a></h3>
              </div>
              <a href="https://mtlverse.com/wp-content/uploads/2025/10/cover.jpg" class="card__image cell-img"><picture><img width="214" height="285" src="https://mtlverse.com/wp-content/uploads/2025/10/cover.jpg" class="no-auto-lightbox wp-post-image webpexpress-processed" alt="Cover"></picture></a>
              <div class="card__content cell-desc"><div class="truncate _3-4"><span class="card__by-author cq-show-below-640">by <a href='https://mtlverse.com/author/red/' class='author '>ReD</a> —</span> <span>Ning Qiuyang traveled to the Douluo Continent and became a direct disciple.</span></div></div>
              <div class="card__footer cell-footer">
                <span class="card__footer-chapters"><i class="card-footer-icon fa-solid fa-list" title="Chapters"></i> 243</span>
              </div>
            </div>
          </div>
        </li>
        <li id="story-card-2" class="post-2 card _large _story ">
          <div class="card__main _grid _large">
            <h3 class="card__title"><a href="https://mtlverse.com/story/other/" class="truncate _1-1">Other Story</a></h3>
          </div>
        </li>
        """;

    [Fact]
    public void ParseListing_ReadsCards_PagerAndCollapsesBlankFields()
    {
        var browse = new MtlverseBrowse();
        string html = "<html><body><ul id=\"list-of-stories\">" + CardHtml +
            "</ul><a class=\"next page-numbers\" href=\"https://mtlverse.com/stories/page/2/#list-of-stories\"><span>Next</span></a></body></html>";

        var page = browse.ParseListing(html, "https://mtlverse.com/stories/page/2/");

        Assert.Equal(2, page.CurrentPage);
        Assert.True(page.HasNextPage);
        Assert.Equal(2, page.Novels.Count);

        var first = page.Novels[0];
        Assert.Equal("Douluo: Wuhun Ten Halls of Hell", first.Title);
        Assert.Equal("https://mtlverse.com/story/douluo-wuhun/", first.Url);
        Assert.Equal("https://mtlverse.com/wp-content/uploads/2025/10/cover.jpg", first.CoverUrl);
        Assert.Equal("ReD", first.Author);
        Assert.Equal("Ning Qiuyang traveled to the Douluo Continent and became a direct disciple.", first.Description);
        Assert.Equal(243, first.ChapterCount);
        Assert.Equal("243 ch", first.ChapterText);

        var second = page.Novels[1];
        Assert.Equal("Other Story", second.Title);
        Assert.Null(second.Author);
        Assert.Null(second.CoverUrl);
        Assert.Null(second.ChapterCount);
        Assert.Null(second.ChapterText);
    }

    [Fact]
    public void ParseListing_NoPager_MeansSinglePage()
    {
        var browse = new MtlverseBrowse();
        string html = "<html><body><ul id=\"list-of-stories\">" + CardHtml + "</ul></body></html>";

        var page = browse.ParseListing(html, "https://mtlverse.com/stories/");

        Assert.Equal(1, page.CurrentPage);
        Assert.False(page.HasNextPage);
        Assert.Equal(2, page.Novels.Count);
    }

    [Fact]
    public void FilterState_CombinesCollectionFandomOrderByOrderAndPagination()
    {
        var state = new MtlverseFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal(0, state.ActiveFilterCount);
        Assert.Equal("https://mtlverse.com/stories/", state.BuildUrl(1));
        Assert.Equal("https://mtlverse.com/stories/page/2/", state.BuildUrl(2));

        state.Collection = "/genre/fantasy/";
        state.OrderBy = "comment_count";
        state.Order = "asc";
        Assert.Equal(2, state.ActiveFilterCount);
        Assert.Equal(
            "https://mtlverse.com/genre/fantasy/page/2/?orderby=comment_count&order=asc",
            state.BuildUrl(2));

        state.Collection = "";
        state.Fandom = "anime";
        Assert.Equal(
            "https://mtlverse.com/fandom/anime/?orderby=comment_count&order=asc",
            state.BuildUrl(1));

        state.Reset();
        Assert.True(state.IsDefault);
        Assert.Equal("https://mtlverse.com/stories/", state.BuildUrl(1));
    }
}
