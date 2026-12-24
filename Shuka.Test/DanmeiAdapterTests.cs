using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="DanmeiAdapter"/>. The fixtures mirror the real markup observed on
/// danmei.com: the Nuxt <c>bookDetail</c> payload, the <c>chapterMenu</c> SSR anchors, and the
/// JSON returned by the <c>api.danmei.com/h5/book/getChapter</c> chapter-text API.
/// </summary>
public class DanmeiAdapterTests
{
    private const string BookPageHtml =
        "<html><head>" +
        "<meta data-n-head=\"ssr\" property=\"og:title\" content=\"《How Long Will Your Snowman Last》Zhi Chu_Modern Fantasy BL_已完結_線上看\">" +
        "<meta data-n-head=\"ssr\" property=\"og:image\" content=\"https://m.danmei.com/brand/danmei/logo.png\">" +
        "<link data-n-head=\"ssr\" rel=\"preload\" as=\"image\" href=\"https://static.danmei.com/images/w400/v1/cov/1737052277397-covImg9338905.jpg\" fetchpriority=\"high\">" +
        "</head><body>" +
        "<script>window.__NUXT__=(function(a,b,c){return {data:[{bookDetail:{novelId:B,bookId:C," +
        "name:\"How Long Will Your Snowman Last\",authorId:j,author:\"Zhi Chu\",coverImgUrl:D," +
        "coverColor:\"#4B4D7A\"}}]}}());</script>" +
        "<div class=\"chapterPreview\"><a href=\"/book/3000001002/1\" class=\"chapterPreviewItem\">" +
        "<span class=\"chapterNo\">1</span> <span class=\"chapterName text-overflow_1\">Countdown</span></a></div>" +
        "</body></html>";

    private const string ChapterMenuHtml =
        "<div class=\"directory\">" +
        "<a href=\"/book/3000001002/1\" class=\"listItem\" data-v-11519e54>" +
        "<div class=\"itemleft\"><div class=\"itemtitle active\"><div class=\"chapter-name\" data-v-11519e54>1. Countdown</div></div></div></a>" +
        "<a href=\"/book/3000001002/2\" class=\"listItem\" data-v-11519e54>" +
        "<div class=\"itemleft\"><div class=\"itemtitle\"><div class=\"chapter-name\" data-v-11519e54>2. Forced Blind Date</div></div></div></a>" +
        "<a href=\"/book/3000001002/3\" class=\"listItem\" data-v-11519e54>" +
        "<div class=\"itemleft\"><div class=\"itemtitle\"><div class=\"chapter-name\" data-v-11519e54>3. Chapter Three</div></div></div></a>" +
        "</div>";

    [Fact]
    public void Matches_And_NormalizeUrl_HandleBookAndChapterUrls()
    {
        var adapter = new DanmeiAdapter();

        Assert.True(adapter.Matches("https://m.danmei.com/book/3000001002"));
        Assert.True(adapter.Matches("m.danmei.com/book/3000001002"));

        Assert.Equal("https://m.danmei.com/book/3000001002",
            adapter.NormalizeUrl("https://m.danmei.com/book/3000001002/7"));
        Assert.Equal("https://m.danmei.com/book/3000001002",
            adapter.NormalizeUrl("m.danmei.com/book/3000001002"));
    }

    [Fact]
    public void ParseIndex_ReadsBookDetail_PreloadCover_AndChapterListUrl()
    {
        var info = new DanmeiAdapter().ParseIndex(BookPageHtml, "https://m.danmei.com/book/3000001002");

        Assert.Equal("How Long Will Your Snowman Last", info.Title);
        Assert.Equal("Zhi Chu", info.Author);
        Assert.Equal("https://static.danmei.com/images/w400/v1/cov/1737052277397-covImg9338905.jpg", info.CoverUrl);
        Assert.Equal("https://m.danmei.com/chapterMenu?id=3000001002", info.ChapterListUrl);

        // The book page previews a chapter, which is available as a fallback list.
        var chapter = Assert.Single(info.ChapterUrls);
        Assert.Equal("https://m.danmei.com/book/3000001002/1", chapter.Url);
        Assert.Equal("Countdown", chapter.Title);
    }

    [Fact]
    public void ParseIndex_IgnoresLogoOgImage_AndFallsBackToOgTitle()
    {
        // No bookDetail payload: title/author must come from og:title, and the logo must not be
        // taken as the cover.
        string html = BookPageHtml.Replace("window.__NUXT__", "window.__NOT_NUXT__");
        var info = new DanmeiAdapter().ParseIndex(html, "https://m.danmei.com/book/3000001002");

        Assert.Equal("How Long Will Your Snowman Last", info.Title);
        Assert.Equal("Zhi Chu", info.Author);
        Assert.NotEqual("https://m.danmei.com/brand/danmei/logo.png", info.CoverUrl);
    }

    [Fact]
    public void ParseChapterList_ExtractsOrderedChapters()
    {
        var chapters = new DanmeiAdapter().ParseChapterList(
            ChapterMenuHtml, "https://m.danmei.com/chapterMenu?id=3000001002");

        Assert.Equal(3, chapters.Count);
        Assert.Equal("https://m.danmei.com/book/3000001002/1", chapters[0].Url);
        Assert.Equal("1. Countdown", chapters[0].Title);
        Assert.Equal("https://m.danmei.com/book/3000001002/3", chapters[2].Url);
        Assert.Equal("3. Chapter Three", chapters[2].Title);
    }

    [Fact]
    public void ExtractChapterText_SplitsFreeChapterContent_IntoParagraphs()
    {
        string json = "{\"code\":200,\"message\":\"操作成功\",\"data\":{\"isVip\":false,\"hasAuth\":true," +
                      "\"content\":\"Line one.\\r\\n\\r\\nLine two.\\nLine three.\"}}";

        var paras = new DanmeiAdapter().ExtractChapterText(json);

        Assert.Equal(new[] { "Line one.", "Line two.", "Line three." }, paras);
    }

    [Fact]
    public void ExtractChapterText_ReturnsEmpty_ForVipAndUnauthedChapters()
    {
        var adapter = new DanmeiAdapter();

        // VIP chapter: content stripped, isVip=true.
        Assert.Empty(adapter.ExtractChapterText(
            "{\"code\":200,\"data\":{\"isVip\":true,\"hasAuth\":false,\"content\":\"\"}}"));

        // No auth flag at all (e.g. a chapter that does not exist).
        Assert.Empty(adapter.ExtractChapterText("{\"code\":200,\"data\":{\"content\":\"x\"}}"));

        // Not JSON at all (e.g. the SEO excerpt page from the GET fallback).
        Assert.Empty(adapter.ExtractChapterText("<html><body>excerpt</body></html>"));
    }

    [Fact]
    public async Task FetchChapterBodyAsync_PostsJsonToGetChapterApi()
    {
        var fetcher = new RecordingPostFetcher("{\"code\":200,\"data\":{\"isVip\":false,\"hasAuth\":true,\"content\":\"hi\"}}");
        var chapter = new ChapterRef("https://m.danmei.com/book/3000001002/5", "5. Title");

        string? body = await new DanmeiAdapter().FetchChapterBodyAsync(fetcher, chapter, null, default);

        Assert.Equal("https://api.danmei.com/h5/book/getChapter", fetcher.LastUrl);
        Assert.Equal("{\"bookId\":\"3000001002\",\"chapterId\":\"5\"}", fetcher.LastBody);
        Assert.Equal("application/json", fetcher.LastContentType);
        Assert.NotNull(body);
        Assert.Equal(new[] { "hi" }, new DanmeiAdapter().ExtractChapterText(body!));
    }

    [Fact]
    public async Task FetchChapterBodyAsync_ReturnsNull_WhenFetcherCannotPost()
    {
        var fetcher = new GetOnlyFetcher();
        var chapter = new ChapterRef("https://m.danmei.com/book/3000001002/5", "5. Title");

        Assert.Null(await new DanmeiAdapter().FetchChapterBodyAsync(fetcher, chapter, null, default));
    }

    [Fact]
    public void Adapter_StopsAtFirstLockedChapter()
    {
        Assert.True(new DanmeiAdapter().StopOnFirstLockedChapter);
    }

    private sealed class RecordingPostFetcher : IBrowserFetcher, IPostFetcher
    {
        private readonly string _response;
        public RecordingPostFetcher(string response) => _response = response;

        public string? LastUrl;
        public string? LastBody;
        public string? LastContentType;

        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            Task.FromResult("");

        public Task<string> FetchPostAsync(string url, string body, string contentType,
            Action<string>? log = null, CancellationToken ct = default)
        {
            LastUrl = url;
            LastBody = body;
            LastContentType = contentType;
            return Task.FromResult(_response);
        }
    }

    private sealed class GetOnlyFetcher : IBrowserFetcher
    {
        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            Task.FromResult("<html></html>");
    }
}
