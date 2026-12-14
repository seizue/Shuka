using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Verifies that <see cref="BookService"/> pipelines chapter fetching and translation: while
/// one chapter is being translated, the next chapter's HTML is already being fetched. Chapters
/// must still be produced in order and translation must stay strictly serialized.
/// </summary>
public class BookServicePrefetchTests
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
        private readonly ConcurrentQueue<(string Kind, int Idx)> _events;
        public FakeFetcher(ConcurrentQueue<(string Kind, int Idx)> events) => _events = events;

        public async Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false)
        {
            int idx = ChapterIndex(url);
            _events.Enqueue(("fetch", idx));
            await Task.Delay(15, ct); // simulate network latency
            return $"第{idx + 1}章正文内容";
        }
    }

    private sealed class FakeTranslator : ITextTranslator
    {
        private readonly ConcurrentQueue<(string Kind, int Idx)> _events;
        public FakeTranslator(ConcurrentQueue<(string Kind, int Idx)> events) => _events = events;

        public async Task<string> Translate(string text, Action<string>? log = null,
            CancellationToken ct = default)
        {
            // Title/author translation (no chapter delimiter) — return non-Chinese so
            // ProcessBook keeps it as-is.
            if (!text.Contains("===TITLE==="))
                return "Meta";

            int idx = ChapterIndexFromTitle(text);
            _events.Enqueue(("translate", idx));
            await Task.Delay(15, ct); // simulate translation latency
            return $"Chapter {idx + 1}\n===TITLE===\nTranslated body of chapter {idx + 1}.";
        }
    }

    private static int ChapterIndex(string url) =>
        int.Parse(Regex.Match(url, @"ch(\d+)\.html").Groups[1].Value);

    private static int ChapterIndexFromTitle(string text) =>
        int.Parse(Regex.Match(text, @"第(\d+)章").Groups[1].Value) - 1;

    [Fact]
    public async Task ParseBook_PrefetchesNextChapterWhileTranslatingCurrent()
    {
        var events = new ConcurrentQueue<(string Kind, int Idx)>();
        var adapter = new FakeAdapter();
        using var service = new BookService(new FakeFetcher(events), new FakeTranslator(events));

        var chapterRefs = Enumerable.Range(0, 4)
            .Select(i => new ChapterRef($"https://fake.test/ch{i}.html", $"第{i + 1}章"))
            .ToList();
        var book = new BookInfo("https://fake.test/book", "测试书", "测试作者",
            chapterRefs, chapterRefs.Count, 0, null, adapter);

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-prefetch-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            await service.ProcessBook(book, outPath);

            var list = events.ToList();

            // Translation order must be preserved (strictly serialized, in chapter order).
            Assert.Equal(new[] { 0, 1, 2, 3 },
                list.Where(e => e.Kind == "translate").Select(e => e.Idx));

            // Chapters are still assembled in order with the translated bodies.
            Assert.NotNull(service.LastChapters);
            Assert.Equal(4, service.LastChapters!.Count);
            Assert.Equal("Translated body of chapter 1.", service.LastChapters[0].Text);
            Assert.Equal("Translated body of chapter 4.", service.LastChapters[3].Text);

            // The key assertion: chapter 1's fetch starts before chapter 0's translation,
            // proving the fetch overlaps the previous chapter's translation. Sequential
            // (pre-fix) behaviour would fetch chapter 1 only after chapter 0 was translated.
            int fetch1 = list.IndexOf(("fetch", 1));
            int translate0 = list.IndexOf(("translate", 0));
            Assert.True(fetch1 >= 0 && translate0 >= 0, "expected both events to occur");
            Assert.True(fetch1 < translate0,
                $"expected fetch(ch1) before translate(ch0); actual order: {string.Join(", ", list)}");
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }
}
