using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Live smoke tests for the example URLs in README.md ("Supported Sites"). Each case runs the
/// real <see cref="BookService"/> pipeline from <c>Shuka.Core</c> (HttpFetcher) and downloads a
/// single chapter, so a site that changed its HTML — or an adapter that broke — is caught here.
///
/// These hit the public internet, so they are opt-in: without the
/// <c>SHUKA_LIVE_URL_TESTS=1</c> environment variable the network cases no-op and the default
/// <c>dotnet test</c> run stays offline and deterministic. The routing case is always offline.
///
/// Sites whose adapter sets <see cref="ISiteAdapter.RequiresCfBypass"/> (69shuba, czbooks,
/// shubaow, yamibo, uukanshu, xbanxia) cannot be fetched by the plain <see cref="HttpFetcher"/> and
/// require the Windows Playwright bypass; they assert adapter routing only.
/// </summary>
[Trait("Category", "Live")]
public class ReadmeExampleUrlsLiveTests
{
    // The README "Supported Sites" table, plus the adapter each URL must route to.
    public static IEnumerable<object[]> ExampleUrls()
    {
        yield return new object[] { "52shuku.net", "https://www.52shuku.net/bl/09_b/bkd7d.html" };
        yield return new object[] { "69shuba.com", "https://www.69shuba.com/book/90417.htm" };
        yield return new object[] { "arcis.fun", "https://arcis.fun/novel.html?id=3abcc237-5a28-45e9-9f87-87a3d3398e7a" };
        yield return new object[] { "biquge.tw", "https://www.biquge.tw/book/9002.html" };
        yield return new object[] { "czbooks.net", "https://czbooks.net/n/clgajm" };
        yield return new object[] { "danmei.com", "https://m.danmei.com/book/3000001002" };
        yield return new object[] { "dmxs.org", "https://www.dmxs.org/gdjk/22982.html" };
        yield return new object[] { "ishuku.net", "https://ishuku.net/books/jE2atSUSMoWh" };
        yield return new object[] { "jpxs123.com", "https://jpxs123.com/cyjk/11624.html" };
        yield return new object[] { "m.fushuw.org", "https://m.fushuw.org/xiandaidushi/32144.html" };
        yield return new object[] { "mtl-novel.com", "https://mtl-novel.com/novel/naruto-my-defection-will-be-faster-than-their-destruction/" };
        yield return new object[] { "mtlverse.com", "https://mtlverse.com/story/taoru-star-cup/" };
        yield return new object[] { "noveldex.io", "https://noveldex.io/series/novel/just-a-moment-like-this" };
        yield return new object[] { "quanben.io", "https://www.quanben.io/n/aoshidanshen/list.html" };
        yield return new object[] { "shubaow.net", "https://www.shubaow.net/book/1669.html" };
        yield return new object[] { "sto9.com", "https://sto9.com/book/12058.html" };
        yield return new object[] { "uukanshu.cc", "https://uukanshu.cc/book/27853/" };
        yield return new object[] { "wtr-lab.com", "https://wtr-lab.com/en/novel/128561/going-to-the-countryside-in-the-1970-s-after-emptying-the-family-home?tab=about" };
        yield return new object[] { "xbanxia.cc", "https://www.xbanxia.cc/books/108684.html" };
        yield return new object[] { "yamibo.com", "https://www.yamibo.com/novel/267137" };
        yield return new object[] { "zhenhunxiaoshuo.com", "https://www.zhenhunxiaoshuo.com/linshilanggu/" };
    }

    private static bool LiveEnabled =>
        Environment.GetEnvironmentVariable("SHUKA_LIVE_URL_TESTS") == "1";

    /// <summary>Offline guard: every README example URL must still route to a site adapter.</summary>
    [Theory]
    [MemberData(nameof(ExampleUrls))]
    public void ExampleUrl_RoutesToAnAdapter(string site, string url)
    {
        var adapter = BookService.DetectAdapter(url);

        Assert.NotNull(adapter);
        Assert.False(string.IsNullOrWhiteSpace(adapter.SiteName), $"[{site}] adapter has no SiteName");
    }

    /// <summary>
    /// Downloads exactly one chapter for the example URL and builds a valid 1-chapter EPUB.
    /// Translation is disabled so the check isolates the site fetch + adapter parsing.
    /// </summary>
    [Theory]
    [MemberData(nameof(ExampleUrls))]
    public async Task ExampleUrl_DownloadsOneChapter(string site, string url)
    {
        if (!LiveEnabled) return; // opt-in: stays offline unless SHUKA_LIVE_URL_TESTS=1

        var adapter = BookService.DetectAdapter(url);
        if (adapter.RequiresCfBypass) return; // needs the Windows Playwright bypass — not reachable from Core

        var log = new List<string>();
        using var svc = new BookService();

        BookInfo? book = null;
        try
        {
            book = await svc.GatherBookInfo(url, chapterLimit: 1, log: log.Add);
        }
        catch (Exception ex)
        {
            log.Add($"[EXCEPTION] {ex.GetType().Name}: {ex.Message}");
        }

        Assert.True(book is not null,
            $"[{site}] GatherBookInfo failed for {url}\n{string.Join("\n", log)}");
        Assert.True(book!.ChapterUrls.Count > 0,
            $"[{site}] no chapters parsed from {url}\n{string.Join("\n", log)}");

        // wtr-lab.com index + chapter list are plain HTTP (no CF), while ?service=web chapter
        // bodies are translated client-side in a browser — not reachable from plain HttpFetcher.
        if (adapter is Shuka.Core.Adapters.WtrLabAdapter) return;

        string outPath = Path.Combine(Path.GetTempPath(), $"shuka-live-{site}-{Guid.NewGuid():N}.epub");
        try
        {
            await svc.ProcessBook(book, outPath, log: log.Add, translate: false);

            Assert.True(File.Exists(outPath),
                $"[{site}] no EPUB produced\n{string.Join("\n", log)}");

            var validation = EpubValidator.Validate(outPath);
            Assert.True(validation.IsValid,
                $"[{site}] invalid EPUB: {string.Join(" | ", validation.Errors)}\n{string.Join("\n", log)}");
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    /// <summary>
    /// The sites that need a headless browser must at least be routed correctly; a full fetch
    /// from <c>Shuka.Core</c> alone is impossible (CLI/Android supply the bypass).
    /// </summary>
    [Theory]
    [InlineData("https://www.69shuba.com/book/90417.htm")]
    [InlineData("https://www.biquge.tw/book/9002.html")]
    [InlineData("https://czbooks.net/n/clgajm")]
    [InlineData("https://www.shubaow.net/book/1669.html")]
    [InlineData("https://uukanshu.cc/book/27853/")]
    [InlineData("https://www.yamibo.com/novel/267137")]
    [InlineData("https://www.xbanxia.cc/books/108684.html")]
    public void CfProtectedExampleUrl_RequiresBypass(string url)
    {
        Assert.True(BookService.DetectAdapter(url).RequiresCfBypass,
            $"{url} should require a Cloudflare bypass (fetched via Playwright, not HttpFetcher).");
    }
}
