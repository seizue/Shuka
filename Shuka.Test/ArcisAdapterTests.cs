using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="ArcisAdapter"/> and <see cref="ArcisBrowse"/>. arcis.fun serves static
/// HTML shells and fetches all data from a Sanity.io headless CMS, so the adapter rewrites page
/// URLs into Sanity GROQ query URLs and parses the JSON responses. The fixtures below mirror the
/// real API payloads (<c>{"result": …}</c>, image refs like <c>image-…-WxH-ext</c>).
/// </summary>
public class ArcisAdapterTests
{
    private const string NovelId = "3abcc237-5a28-45e9-9f87-87a3d3398e7a";

    private const string NovelJson =
        "{\"result\":{" +
        "\"title\":\"Venomous\"," +
        "\"author\":\"Serpentine\"," +
        "\"genre\":\"Fantasy\"," +
        "\"coverImage\":{\"asset\":{\"_ref\":\"image-abc123def456-300x450-jpg\"}}," +
        "\"chapters\":[" +
        "{\"_id\":\"chapter-1\",\"title\":\"The Beginning\",\"chapterNumber\":1}," +
        "{\"_id\":\"chapter-2\",\"title\":\"\",\"chapterNumber\":2}" +
        "]},\"ms\":7}";

    private const string ChapterJson =
        "{\"result\":{\"title\":\"The Beginning\",\"chapterNumber\":1," +
        "\"content\":\"First line.\\n\\nSecond line.\\r\\nThird line.\"},\"ms\":3}";

    [Fact]
    public void Matches_AcceptsSiteAndApiUrls()
    {
        var adapter = new ArcisAdapter();

        Assert.True(adapter.Matches($"https://arcis.fun/novel.html?id={NovelId}"));
        Assert.True(adapter.Matches($"https://arcis.fun/read.html?id={NovelId}"));
        Assert.True(adapter.Matches($"https://501rn5d3.api.sanity.io/v2021-10-21/data/query/production?query=*"));

        Assert.False(adapter.Matches("https://example.com/novel.html?id=1"));
        Assert.False(adapter.Matches(""));
    }

    [Fact]
    public void NormalizeUrl_RewritesNovelPage_IntoSanityQueryUrl()
    {
        string normalized = new ArcisAdapter().NormalizeUrl($"https://arcis.fun/novel.html?id={NovelId}");

        Assert.StartsWith("https://501rn5d3.api.sanity.io/v2021-10-21/data/query/production?query=", normalized);
        // The novel id is passed as a JSON-quoted GROQ string parameter.
        Assert.Contains($"&$id=%22{NovelId}%22", normalized);

        string decoded = Uri.UnescapeDataString(normalized);
        Assert.Contains("_type == \"novel\"", decoded);
        Assert.Contains("_type == \"chapter\"", decoded);
        Assert.DoesNotContain(".novel->", decoded);
    }

    [Fact]
    public void NormalizeUrl_RewritesReadPage_ByResolvingItsNovel()
    {
        string normalized = new ArcisAdapter().NormalizeUrl($"https://arcis.fun/read.html?id={NovelId}");

        Assert.StartsWith("https://501rn5d3.api.sanity.io/v2021-10-21/data/query/production?query=", normalized);

        string decoded = Uri.UnescapeDataString(normalized);
        // read.html starts from a chapter document and dereferences to its novel.
        Assert.Contains("_type == \"chapter\"", decoded);
        Assert.Contains(".novel->", decoded);
    }

    [Fact]
    public void NormalizeUrl_LeavesApiUrlUntouched()
    {
        string api = $"https://501rn5d3.api.sanity.io/v2021-10-21/data/query/production?query=*%5B%5D&$id=%22{NovelId}%22";

        Assert.Equal(api, new ArcisAdapter().NormalizeUrl(api));
    }

    [Fact]
    public void ParseIndex_ReadsTitleAuthorCover_AndBuildsChapterRefs()
    {
        var info = new ArcisAdapter().ParseIndex(NovelJson, "https://arcis.fun/novel.html?id=" + NovelId);

        Assert.Equal("Venomous", info.Title);
        Assert.Equal("Serpentine", info.Author);
        Assert.Equal(
            "https://cdn.sanity.io/images/501rn5d3/production/abc123def456-300x450.jpg?auto=format&q=75",
            info.CoverUrl);

        Assert.Equal(2, info.ChapterUrls.Count);
        Assert.Equal("Chapter 1: The Beginning", info.ChapterUrls[0].Title);
        // Blank chapter title → display falls back to just the number.
        Assert.Equal("Chapter 2", info.ChapterUrls[1].Title);

        // Each chapter ref points at its own chapter-content query.
        string decoded = Uri.UnescapeDataString(info.ChapterUrls[0].Url);
        Assert.Contains("_type == \"chapter\"", decoded);
        Assert.Contains("&$id=%22chapter-1%22", info.ChapterUrls[0].Url);
    }

    [Fact]
    public void BuildCoverUrl_ExpandsSanityImageRef()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(NovelJson);
        var novel = doc.RootElement.GetProperty("result");

        Assert.Equal(
            "https://cdn.sanity.io/images/501rn5d3/production/abc123def456-300x450.jpg?auto=format&q=75",
            ArcisAdapter.BuildCoverUrl(novel));
    }

    [Fact]
    public void ExtractChapterText_SplitsContent_IntoParagraphs()
    {
        var paras = new ArcisAdapter().ExtractChapterText(ChapterJson);

        Assert.Equal(new[] { "First line.", "Second line.", "Third line." }, paras);
    }

    [Fact]
    public void ParseIndex_MalformedJson_ReturnsEmptyIndex()
    {
        var info = new ArcisAdapter().ParseIndex("<html>not json</html>", "https://arcis.fun/novel.html?id=1");

        Assert.Equal("Unknown", info.Title);
        Assert.Empty(info.ChapterUrls);
        Assert.Null(info.CoverUrl);
    }

    [Fact]
    public void ParseIndex_NullChapterNumber_AndBlankMetadata_FallsBackSafely()
    {
        const string json =
            "{\"result\":{" +
            "\"title\":\"\"," +
            "\"author\":null," +
            "\"chapters\":[{\"_id\":\"ch-x\",\"title\":\"Prologue\",\"chapterNumber\":null}]" +
            "}}";

        var info = new ArcisAdapter().ParseIndex(json, $"https://arcis.fun/novel.html?id={NovelId}");

        Assert.Equal("Unknown", info.Title);
        Assert.Equal("Unknown", info.Author);
        Assert.Single(info.ChapterUrls);
        Assert.Equal("Chapter 1: Prologue", info.ChapterUrls[0].Title);
    }

    [Fact]
    public void Arcis_IsRegisteredInBookServiceAndDiscoverService()
    {
        var adapter = BookService.DetectAdapter($"https://arcis.fun/novel.html?id={NovelId}");
        Assert.IsType<ArcisAdapter>(adapter);
        Assert.Contains(DiscoverService.Sources, s => s is ArcisBrowse);
    }

    // ---- ArcisBrowse ---------------------------------------------------------------------

    private const string ListingJson =
        "{\"result\":[" +
        "{\"_id\":\"novel-a\",\"title\":\"Venomous\",\"genre\":\"Fantasy\",\"author\":\"Serpentine\"," +
        "\"coverImage\":{\"asset\":{\"_ref\":\"image-abc123def456-300x450-jpg\"}}," +
        "\"description\":\"A snake's tale.\",\"latestChapter\":42," +
        "\"updatedAt\":\"2026-01-02T00:00:00Z\"}," +
        "{\"_id\":\"novel-b\",\"title\":\"Second Wind\",\"genre\":\"\",\"author\":\"\"," +
        "\"latestChapter\":null}" +
        "],\"ms\":5}";

    [Fact]
    public void ParseListing_ReadsNovels_AndDerivesPage()
    {
        var browse = new ArcisBrowse();
        string url = browse.GetRecentUrl(1);

        var page = browse.ParseListing(ListingJson, url);

        Assert.Equal(2, page.Novels.Count);
        Assert.Equal(1, page.CurrentPage);
        // Fewer than a full page → no next page.
        Assert.False(page.HasNextPage);

        var first = page.Novels[0];
        Assert.Equal("Venomous", first.Title);
        Assert.Equal("Serpentine", first.Author);
        Assert.Equal($"https://arcis.fun/novel.html?id=novel-a", first.Url);
        Assert.Equal(
            "https://cdn.sanity.io/images/501rn5d3/production/abc123def456-300x450.jpg?auto=format&q=75",
            first.CoverUrl);
        Assert.Equal(42, first.ChapterCount);
        Assert.Equal("42 ch", first.ChapterText);

        // Blank optional fields collapse to null.
        Assert.Null(page.Novels[1].Author);
        Assert.Null(page.Novels[1].ChapterCount);
    }

    [Fact]
    public void GetSearchUrl_QuotesTheGroqStringParameter()
    {
        string url = new ArcisBrowse().GetSearchUrl("venom", 1);

        Assert.Contains("&$q=%22%2Avenom%2A%22", url);
        string decoded = Uri.UnescapeDataString(url);
        Assert.Contains("title match $q", decoded);
    }

    [Fact]
    public void GetRecentUrl_EncodesSlice_AndParseCurrentPage_RecoversIt()
    {
        var browse = new ArcisBrowse();

        string page3 = browse.GetRecentUrl(3);
        string decoded = Uri.UnescapeDataString(page3);
        Assert.Contains("[40...60]", decoded);
        Assert.Contains("order(updatedAt desc)", decoded);

        Assert.Equal(3, browse.ParseListing(ListingJson, page3).CurrentPage);
    }

    // ---- English-only / translation gate --------------------------------------------------

    [Fact]
    public void Arcis_IsEnglishOnly_SoTranslationDefaultsOff()
    {
        string url = $"https://arcis.fun/novel.html?id={NovelId}";

        Assert.True(BookService.IsEnglishOnlySource(url));
        // Even when the caller requests translation, arcis.fun is skipped.
        Assert.False(BookService.ShouldTranslate(url, true));
        Assert.False(BookService.ShouldTranslate(url, false));

        // A non-English site is unaffected.
        Assert.False(BookService.IsEnglishOnlySource("https://www.zhenhunxiaoshuo.com/1/"));
        Assert.True(BookService.ShouldTranslate("https://www.zhenhunxiaoshuo.com/1/", true));
    }
}
