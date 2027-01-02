using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Verifies that a cover problem can never abort a book download: <see cref="BookService"/>
/// retries the cover, then falls back to the generated cover, and <c>ProcessBook</c> still
/// produces the EPUB.
/// </summary>
public class BookServiceCoverFailureTests
{
    private sealed class FakeAdapter : ISiteAdapter
    {
        public string SiteName => "Fake";
        public bool Matches(string url) => url.Contains("fake.test");
        public string NormalizeUrl(string url) => url;
        public IndexInfo ParseIndex(string html, string indexUrl) => new("T", "A", [], null);
        public List<string> ExtractChapterText(string html) =>
            html.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private sealed class FakeFetcher : IBrowserFetcher
    {
        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            Task.FromResult("第1章正文内容");
    }

    /// <summary>Fetcher that can also return raw bytes, like the Windows Playwright fetcher.</summary>
    private sealed class BypassFetcher : IBrowserFetcher, IBinaryFetcher
    {
        private readonly byte[] _cover;
        public string? BinaryUrl { get; private set; }
        public BypassFetcher(byte[] cover) => _cover = cover;

        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            Task.FromResult("第1章正文内容");

        public Task<byte[]?> FetchBinaryAsync(string url, string? referer = null,
            Action<string>? log = null, CancellationToken ct = default)
        {
            BinaryUrl = url;
            return Task.FromResult<byte[]?>(_cover);
        }
    }

    private sealed class FakeTranslator : ITextTranslator
    {
        public Task<string> Translate(string text, Action<string>? log = null,
            CancellationToken ct = default) =>
            Task.FromResult(text.Contains("第")
                ? "Chapter One\n===TITLE===\nTranslated body of chapter 1."
                : "Meta");
    }

    [Fact]
    public async Task ProcessBook_UnusableCoverUrl_StillProducesTheBook()
    {
        using var service = new BookService(new FakeFetcher(), new FakeTranslator());

        // A cover URL no HttpClient can use: every attempt fails immediately, three times.
        var chapters = new List<ChapterRef> { new("https://fake.test/ch0.html", "第1章") };
        var book = new BookInfo("https://fake.test/book", "测试书", "测试作者",
            chapters, chapters.Count, 0, "http://[bad", new FakeAdapter());

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-cover-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            string result = await service.ProcessBook(book, outPath);

            Assert.Equal(outPath, result);
            Assert.True(File.Exists(outPath),
                "a failing cover must not prevent the EPUB from being built");
            Assert.Null(service.LastCoverBytes); // fell back to the generated cover
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    [Fact]
    public async Task DownloadCover_PlainHttpFails_FallsBackToBrowserBypass()
    {
        // JPEG magic bytes so the fallback bytes are recognised as image/jpeg.
        byte[] cover = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        var fetcher = new BypassFetcher(cover);
        using var service = new BookService(fetcher, new FakeTranslator());

        // A cover URL the plain HttpClient cannot use (Cloudflare-fronted CDNs like
        // image.xbanxia.cc behave the same via 403). Every HTTP attempt fails, so the
        // browser-bypass fallback must run and supply the cover bytes.
        await service.DownloadCoverAsync("http://[bad");

        Assert.Equal(cover, service.LastCoverBytes);
        Assert.Equal("image/jpeg", service.LastCoverMime);
        Assert.Equal("http://[bad", fetcher.BinaryUrl);
    }

    private sealed class BinaryBypass : ICloudflareBypass, IBinaryFetcher
    {
        private readonly byte[] _bytes;
        public string? LastUrl { get; private set; }
        public string? LastReferer { get; private set; }
        public BinaryBypass(byte[] bytes) => _bytes = bytes;

        public Task<string> FetchAsync(string url, Action<string>? log = null, CancellationToken ct = default) => Task.FromResult("");
        public Task<string?> GetCookiesAsync(string host, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<byte[]?> FetchBinaryAsync(string url, string? referer = null,
            Action<string>? log = null, CancellationToken ct = default)
        {
            LastUrl = url;
            LastReferer = referer;
            return Task.FromResult<byte[]?>(_bytes);
        }
    }

    [Fact]
    public async Task HttpFetcher_ForwardsFetchBinaryAsync_ToBinaryBypass()
    {
        byte[] cover = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        var bypass = new BinaryBypass(cover);
        using var fetcher = new HttpFetcher(bypass);

        byte[]? result = await ((IBinaryFetcher)fetcher).FetchBinaryAsync(
            "https://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg",
            "https://www.xbanxia.cc/");

        Assert.Equal(cover, result);
        Assert.Equal("https://image.xbanxia.cc/files/article/image/108/108684/108684s.jpg", bypass.LastUrl);
        Assert.Equal("https://www.xbanxia.cc/", bypass.LastReferer);
    }
}
