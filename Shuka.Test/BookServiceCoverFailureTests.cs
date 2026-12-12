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
}
