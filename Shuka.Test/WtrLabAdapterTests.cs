using System.Text.Json;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

public class WtrLabAdapterTests
{
    private const string NovelUrl =
        "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home?tab=about";

    private const string ChapterUrl =
        "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home/chapter-201?service=web";

    private const string IndexHtml = """
        <!DOCTYPE html>
        <html><body>
        <script id="__NEXT_DATA__" type="application/json">
        {
          "props": {
            "pageProps": {
              "serie": {
                "serie_data": {
                  "id": 122483,
                  "raw_id": 128561,
                  "slug": "going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home",
                  "author": "暴躁拖拉机",
                  "data": {
                    "title": "Going to the Countryside in the 1970s After Emptying the Family Home",
                    "author": "Bao Zao Tuo La Ji",
                    "image": "https://img.wtr-lab.com/cdn/series/abc.png?w=600&h=799"
                  }
                }
              }
            }
          }
        }
        </script>
        </body></html>
        """;

    private const string ChaptersJson = """
        {
          "chapters": [
            { "id": 64167440, "order": 201, "title": "Chapter 201 Liu Tiezhu's Wedding", "locked": false },
            { "id": 64167240, "order": 1, "title": "Chapter 1 The Unlucky Transmigrated Boy", "locked": false },
            { "id": 64167241, "order": 2, "title": "", "locked": false }
          ]
        }
        """;

    [Fact]
    public void Matches_AcceptsNovelAndChapterUrls()
    {
        var adapter = new WtrLabAdapter();

        Assert.True(adapter.Matches(NovelUrl));
        Assert.True(adapter.Matches(ChapterUrl));
        Assert.False(adapter.RequiresCfBypass);

        Assert.False(adapter.Matches("https://example.com/en/novel/128561/test"));
        Assert.False(adapter.Matches(""));
    }

    [Fact]
    public void NormalizeUrl_StripsTabAndChapterSuffix()
    {
        var adapter = new WtrLabAdapter();
        const string expected =
            "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home";

        Assert.Equal(expected, adapter.NormalizeUrl(NovelUrl));
        Assert.Equal(expected, adapter.NormalizeUrl(ChapterUrl));
        Assert.Equal(expected, adapter.NormalizeUrl(
            "wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home"));
    }

    [Fact]
    public void IsWtrLabChapterUrl_DistinguishesIndexFromChapter()
    {
        Assert.False(WtrLabAdapter.IsWtrLabChapterUrl(NovelUrl));
        Assert.True(WtrLabAdapter.IsWtrLabChapterUrl(ChapterUrl));
    }

    [Fact]
    public void GetChapterOrder_ScopesExtractionToTheRequestedChapter()
    {
        // The reader (single_page prefetch / infinite reader_mode) mounts several chapters, each
        // wrapped in <div id="chapter-{order}">. Extraction must scope to the requested order so
        // chapter N doesn't absorb chapter N+1's lines.
        Assert.Equal(201, WtrLabAdapter.GetChapterOrder(ChapterUrl));
        Assert.Equal(209, WtrLabAdapter.GetChapterOrder(
            "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home/chapter-209?service=web"));
        Assert.Equal(1, WtrLabAdapter.GetChapterOrder(
            "https://wtr-lab.com/en/novel/128561/slug-name/chapter-1"));
        Assert.Equal(12, WtrLabAdapter.GetChapterOrder("https://wtr-lab.com/en/novel/5/chapter-12#top"));

        // Novel/index URLs carry no chapter segment.
        Assert.Equal(-1, WtrLabAdapter.GetChapterOrder(NovelUrl));
        Assert.Equal(-1, WtrLabAdapter.GetChapterOrder(""));
    }

    [Fact]
    public void ParseIndex_ExtractsMetadataAndChapterListUrl()
    {
        var adapter = new WtrLabAdapter();
        var info = adapter.ParseIndex(IndexHtml, adapter.NormalizeUrl(NovelUrl));

        Assert.Equal("Going to the Countryside in the 1970s After Emptying the Family Home", info.Title);
        Assert.Equal("Bao Zao Tuo La Ji", info.Author);
        Assert.Equal("https://img.wtr-lab.com/cdn/series/abc.png?w=600&h=799", info.CoverUrl);
        Assert.Equal(
            "https://wtr-lab.com/api/chapters/128561?slug=going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home",
            info.ChapterListUrl);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParseChapterList_OrdersChapters_AndUsesWebServiceUrl(bool wrappedInPre)
    {
        var adapter = new WtrLabAdapter();
        string payload = wrappedInPre
            ? $"<html><body><pre>{System.Net.WebUtility.HtmlEncode(ChaptersJson)}</pre></body></html>"
            : ChaptersJson;

        var chapters = adapter.ParseChapterList(
            payload,
            "https://wtr-lab.com/api/chapters/128561?slug=going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home");

        Assert.Equal(3, chapters.Count);
        Assert.Equal("Chapter 1 The Unlucky Transmigrated Boy", chapters[0].Title);
        Assert.Equal(
            "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home/chapter-1?service=web",
            chapters[0].Url);

        Assert.Equal("Chapter 2", chapters[1].Title);
        Assert.Equal(
            "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home/chapter-201?service=web",
            chapters[2].Url);
    }

    [Fact]
    public void ExtractChapterText_ReadsShukaExtracted_AndWtrLinesSkippingHeading()
    {
        var adapter = new WtrLabAdapter();

        const string synthetic =
            "<html><body><div id=\"shuka-extracted\"><p>Para one.</p><p>Para two.</p></div></body></html>";
        Assert.Equal(["Para one.", "Para two."], adapter.ExtractChapterText(synthetic));

        const string rawDom = """
            <div class="chapter-body">
              <div data-line="0" class="wtr-line pr-line-text">Chapter 201 Liu Tiezhu&#39;s Wedding</div>
              <div data-line="1" class="wtr-line pr-line-text">First <span class="text-patch">story</span> line.</div>
              <div data-line="2" class="wtr-line pr-line-text">Second story line.</div>
            </div>
            """;
        Assert.Equal(["First story line.", "Second story line."], adapter.ExtractChapterText(rawDom));
    }

    [Fact]
    public void WtrLab_IsEnglishOnly_SoTranslationDefaultsOff()
    {
        Assert.True(BookService.IsEnglishOnlySource(NovelUrl));
        Assert.True(BookService.IsEnglishOnlySource(ChapterUrl));
        Assert.False(BookService.ShouldTranslate(NovelUrl, true));
        Assert.False(BookService.ShouldTranslate(ChapterUrl, true));
    }

    [Fact]
    public void WtrLab_IsRegisteredInBookServiceAndDiscoverService()
    {
        var adapter = BookService.DetectAdapter(NovelUrl);
        Assert.IsType<WtrLabAdapter>(adapter);
        Assert.Contains(DiscoverService.Sources, s => s is WtrLabBrowse);
    }

    private sealed class RecordingFetcher : IBrowserFetcher
    {
        public string? LastUrl { get; private set; }
        public bool LastForceBypass { get; private set; }

        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false)
        {
            LastUrl = url;
            LastForceBypass = forceBypass;
            return Task.FromResult("<div id=\"shuka-extracted\"><p>Line 1</p></div>");
        }
    }

    [Fact]
    public async Task FetchChapterBodyAsync_RequestsBrowserRenderingForChapterUrl()
    {
        var adapter = new WtrLabAdapter();
        var fetcher = new RecordingFetcher();
        var chapter = new ChapterRef(ChapterUrl, "Chapter 201");

        string? html = await adapter.FetchChapterBodyAsync(fetcher, chapter, null, CancellationToken.None);

        Assert.Equal(ChapterUrl, fetcher.LastUrl);
        Assert.True(fetcher.LastForceBypass);
        Assert.Equal(["Line 1"], adapter.ExtractChapterText(html!));
    }

    [Fact]
    public void CloudflareHelper_DetectsWtrLabTurnstileCard()
    {
        string padding = new string('x', 2200);
        string turnstileHtml = $$"""
            <html><body>
            <h1>Chapter 201</h1>
            <div class="chapter-body">
              <div class="turnstile-challenge">
                <div>Security Check Required</div>
                <h5>Please complete the security check</h5>
                <input type="hidden" name="cf-turnstile-response" id="cf-chl-widget-abc_response" />
              </div>
            </div>
            <!-- {{padding}} -->
            </body></html>
            """;

        Assert.True(CloudflareHelper.IsChallenge(turnstileHtml));
    }

    // ---- WtrLabBrowse --------------------------------------------------------------------

    [Fact]
    public void BrowseFilters_ExposeAllPopularAndGenreUrls()
    {
        var browse = new WtrLabBrowse();

        Assert.NotNull(browse.Filters);
        Assert.Equal(42, browse.Filters!.Count);
        Assert.Equal("All", browse.Filters[0].Name);
        Assert.Equal("Popular", browse.Filters[1].Name);
        Assert.Equal("Action", browse.Filters[2].Name);
        Assert.Equal("Fantasy", browse.Filters[10].Name);
        Assert.Equal("Yuri", browse.Filters[^1].Name);

        Assert.Equal("https://wtr-lab.com/en/novel-list", browse.Filters[0].UrlGenerator(1));
        Assert.Equal("https://wtr-lab.com/en/novel-list?page=3", browse.Filters[0].UrlGenerator(3));
        Assert.Equal("https://wtr-lab.com/en/ranking/all_time", browse.Filters[1].UrlGenerator(1));
        Assert.Equal("https://wtr-lab.com/en/ranking/all_time?page=2", browse.Filters[1].UrlGenerator(2));
        Assert.Equal("https://wtr-lab.com/en/novel-list?genre=1", browse.Filters[2].UrlGenerator(1));
        Assert.Equal("https://wtr-lab.com/en/novel-list?genre=9&page=2", browse.Filters[10].UrlGenerator(2));
        Assert.Equal("https://wtr-lab.com/en/novel-list?genre=40", browse.Filters[^1].UrlGenerator(1));
    }

    [Fact]
    public void BrowseFilters_HaveUniqueNamesAndParseGenreListingPageNumber()
    {
        var browse = new WtrLabBrowse();
        var names = browse.Filters!.Select(f => f.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());

        var html = """
            <html><body>
            <script id="__NEXT_DATA__" type="application/json">{
              "props": { "pageProps": {
                "count": 79140,
                "series": [
                  { "raw_id": 128561, "slug": "going-to-the-countryside", "data": { "title": "Going to the Countryside", "image": null, "author": "Author A" } }
                ]
              } }
            }</script>
            </body></html>
            """;

        var listing = browse.ParseListing(html, "https://wtr-lab.com/en/novel-list?genre=9&page=2");
        Assert.Equal(2, listing.CurrentPage);
        Assert.True(listing.HasNextPage);
        Assert.Single(listing.Novels);
        Assert.Equal("Going to the Countryside", listing.Novels[0].Title);
    }

    [Fact]
    public void BrowseSearch_PostsJsonTextPayload()
    {
        var browse = new WtrLabBrowse();

        Assert.Equal("https://wtr-lab.com/api/search", browse.GetSearchUrl("countryside"));
        var post = browse.GetSearchPostBody("countryside");
        Assert.NotNull(post);
        Assert.Equal("application/json", post!.Value.charset);

        using var doc = JsonDocument.Parse(post.Value.postBody);
        Assert.Equal("countryside", doc.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public void ParseListing_HandlesNovelList_Ranking_AndSearchJson()
    {
        var browse = new WtrLabBrowse();

        const string itemJson = """
            {
              "raw_id": 128561,
              "slug": "going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home",
              "chapter_count": 201,
              "data": {
                "title": "%{Soul Land|RG91bHVvIERhbHU}: Going to the Countryside in the 1970s",
                "author": "Bao Zao Tuo La Ji",
                "description": "In %{Soul Land|RG91bHVv} world.",
                "image": "https://img.wtr-lab.com/cdn/series/abc.png"
              }
            }
            """;

        string listHtml =
            "<script id=\"__NEXT_DATA__\" type=\"application/json\">" +
            $"{{\"props\":{{\"pageProps\":{{\"count\":25,\"series\":[{itemJson}]}}}}}}" +
            "</script>";
        var listPage = browse.ParseListing(listHtml, "https://wtr-lab.com/en/novel-list?page=2");
        Assert.Equal(2, listPage.CurrentPage);
        Assert.True(listPage.HasNextPage);
        Assert.Single(listPage.Novels);
        Assert.Equal("Soul Land: Going to the Countryside in the 1970s", listPage.Novels[0].Title);
        Assert.Equal("In Soul Land world.", listPage.Novels[0].Description);
        Assert.Equal(201, listPage.Novels[0].ChapterCount);
        Assert.Equal("201 ch", listPage.Novels[0].ChapterText);
        Assert.Equal(
            "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home",
            listPage.Novels[0].Url);

        string rankHtml =
            "<script id=\"__NEXT_DATA__\" type=\"application/json\">" +
            $"{{\"props\":{{\"pageProps\":{{\"page\":2,\"count\":20,\"list\":[{itemJson}]}}}}}}" +
            "</script>";
        var rankPage = browse.ParseListing(rankHtml, "https://wtr-lab.com/en/ranking/all_time?page=2");
        Assert.Equal(2, rankPage.CurrentPage);
        Assert.False(rankPage.HasNextPage);
        Assert.Single(rankPage.Novels);

        string searchJson = $"{{\"success\":true,\"data\":[{itemJson}]}}";
        var searchPage = browse.ParseListing(searchJson, "https://wtr-lab.com/api/search");
        Assert.Equal(1, searchPage.CurrentPage);
        Assert.False(searchPage.HasNextPage);
        Assert.Single(searchPage.Novels);
    }

    [Fact]
    public void FilterState_CombinesOrderByOrderStatusGenreAndRanking()
    {
        var state = new WtrLabFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal(0, state.ActiveFilterCount);
        Assert.Equal("https://wtr-lab.com/en/novel-list", state.BuildUrl(1));
        Assert.Equal("https://wtr-lab.com/en/novel-list?page=3", state.BuildUrl(3));

        state.OrderBy = "view";
        state.Order = "asc";
        state.Status = "completed";
        state.Genre = "9";

        Assert.False(state.IsDefault);
        Assert.Equal(3, state.ActiveFilterCount);
        Assert.Equal(
            "https://wtr-lab.com/en/novel-list?orderBy=view&order=asc&status=completed&genre=9",
            state.BuildUrl(1));
        Assert.Equal(
            "https://wtr-lab.com/en/novel-list?orderBy=view&order=asc&status=completed&genre=9&page=2",
            state.BuildUrl(2));

        state.IsAllTimeRanking = true;
        Assert.Equal("https://wtr-lab.com/en/ranking/all_time", state.BuildUrl(1));
        Assert.Equal("https://wtr-lab.com/en/ranking/all_time?page=2", state.BuildUrl(2));

        state.Reset();
        Assert.True(state.IsDefault);
        Assert.Equal("https://wtr-lab.com/en/novel-list", state.BuildUrl(1));
    }
}
