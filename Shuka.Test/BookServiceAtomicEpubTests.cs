using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Verifies that <see cref="BookService"/> never leaves a partially written EPUB at the final
/// output path: the archive is built to a sibling <c>.tmp</c> file and only moved into place
/// once it validates. An interrupted build therefore cannot masquerade as a finished download,
/// which <c>IsEpubAlreadyDownloaded</c> would otherwise treat as "done" on batch resume.
/// </summary>
public class BookServiceAtomicEpubTests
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
    public async Task ProcessBook_FinalPathIsOnlyPopulatedAfterValidation()
    {
        using var service = new BookService(new FakeFetcher(), new FakeTranslator());

        var chapters = new List<ChapterRef> { new("https://fake.test/ch0.html", "第1章") };
        var book = new BookInfo("https://fake.test/book", "测试书", "测试作者",
            chapters, chapters.Count, 0, null, new FakeAdapter());

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-atomic-test-" + Guid.NewGuid().ToString("N") + ".epub");

        // Sampled while the book is being validated — the moment the build is committed.
        bool? finalPathExistedDuringValidation = null;
        void Log(string msg)
        {
            if (msg.Contains("Validating", StringComparison.OrdinalIgnoreCase))
                finalPathExistedDuringValidation = File.Exists(outPath);
        }

        try
        {
            string result = await service.ProcessBook(book, outPath, log: Log);

            Assert.Equal(outPath, result);
            Assert.True(File.Exists(outPath), "the finished EPUB must exist at the final path");
            Assert.NotNull(finalPathExistedDuringValidation);
            Assert.False(finalPathExistedDuringValidation!.Value,
                "the EPUB must not appear at the final path until it has been fully built and validated");
            Assert.False(File.Exists(outPath + ".tmp"),
                "the temporary build file must be cleaned up");
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
        }
    }
}
