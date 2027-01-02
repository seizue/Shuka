using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers the retranslate reliability fixes: the shared "needs retranslation" predicate, the
/// retry-set union that stops a partial miss from reporting "all retranslated", the retry
/// policy that lets retranslation survive a weak/intermittent connection, and the per-chapter
/// Cloudflare retry on the download path.
/// </summary>
public class RetranslateFailedChaptersTests
{
    private static readonly string Notice = BookService.TranslationUnavailableNotice;
    private static readonly string Placeholder = BookService.ChapterDownloadFailedPlaceholder;
    private static readonly string RawChinese = "这是第一章的正文内容，还没有被翻译。";

    // ── NeedsRetranslation ──────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A fully translated english chapter body with no Han characters.")]
    public void NeedsRetranslation_NoNoticeNoChinese_IsFalse(string text)
    {
        Assert.False(BookService.NeedsRetranslation(text, translate: true));
    }

    [Fact]
    public void NeedsRetranslation_NoticePrefix_IsTrue()
    {
        Assert.True(BookService.NeedsRetranslation(Notice + "\n" + RawChinese, translate: true));
    }

    [Fact]
    public void NeedsRetranslation_LeftoverChineseWithoutNotice_IsTrue()
    {
        // The exact case the old notice-only detection missed: a chapter that still holds
        // untranslated Chinese but carries no visible notice.
        Assert.True(BookService.NeedsRetranslation("Some English 中文中文中文中文中文 leftover.", translate: true));
    }

    [Fact]
    public void NeedsRetranslation_ChineseButTranslateOff_IsFalse()
    {
        Assert.False(BookService.NeedsRetranslation("中文中文中文中文中文", translate: false));
    }

    [Fact]
    public void NeedsRetranslation_DownloadFailurePlaceholder_IsTrue()
    {
        Assert.True(BookService.NeedsRetranslation(Placeholder, translate: true));
    }

    // ── ExtractSourceTextForRetranslation ───────────────────────────────────

    [Fact]
    public void ExtractSourceText_RemovesNoticePrefixAndNewline()
    {
        Assert.Equal(RawChinese, BookService.ExtractSourceTextForRetranslation(Notice + "\n" + RawChinese));
    }

    [Fact]
    public void ExtractSourceText_DownloadFailurePlaceholder_IsEmptyToForceRefetch()
    {
        Assert.Equal(string.Empty, BookService.ExtractSourceTextForRetranslation(Placeholder));
    }

    [Fact]
    public void ExtractSourceText_NoNotice_ReturnsUnchanged()
    {
        Assert.Equal(RawChinese, BookService.ExtractSourceTextForRetranslation(RawChinese));
    }

    [Fact]
    public void IsDownloadFailurePlaceholder_DetectsOnlyThePlaceholder()
    {
        Assert.True(BookService.IsDownloadFailurePlaceholder(Placeholder));
        Assert.False(BookService.IsDownloadFailurePlaceholder(RawChinese));
        Assert.False(BookService.IsDownloadFailurePlaceholder(Notice + "\n" + RawChinese));
        Assert.False(BookService.IsDownloadFailurePlaceholder(null));
    }

    // ── CollectRetranslationFailures (the union that fixed the false "done") ─

    [Fact]
    public void CollectRetranslationFailures_IncludesChineseOnlyChapterFromCheckpoint()
    {
        var saved = new (string, string)?[]
        {
            ("ch1", "Translated english body."),
            ("ch2", "Some English 中文中文中文中文中文 leftover."), // Chinese but no notice
        };

        var failures = BookService.CollectRetranslationFailures(saved, Array.Empty<int>());

        Assert.Equal(new[] { 2 }, failures);
    }

    [Fact]
    public void CollectRetranslationFailures_PartialMissStillRetriesTheRest()
    {
        // Regression: the download flagged chapters 5 and 9. A retranslate whose checkpoint scan
        // only noticed the notice-carrying chapter 5 used to drop 9 and report "all retranslated".
        var saved = new (string, string)?[]
        {
            ("ch1", "ok"), ("ch2", "ok"), ("ch3", "ok"), ("ch4", "ok"),
            ("ch5", Notice + "\n" + RawChinese),           // notice-carrying failure
            ("ch6", "ok"), ("ch7", "ok"), ("ch8", "ok"),
            ("ch9", "English 中文中文中文中文中文 text."),   // Chinese-only failure, no notice
        };

        var failures = BookService.CollectRetranslationFailures(saved, new[] { 5, 9 });

        Assert.Equal(new[] { 5, 9 }, failures);
    }

    [Fact]
    public void CollectRetranslationFailures_SkipsAlreadyTranslatedAndMissingEntries()
    {
        var saved = new (string, string)?[]
        {
            ("ch1", "Already translated."),
            (null), // never checkpointed
            ("ch3", "Still 中文中文中文中文中文 here."),
        };

        var failures = BookService.CollectRetranslationFailures(saved, new[] { 1, 2, 3 });

        // 1 is already translated (stale item entry), 2 is not in the checkpoint → only 3 remains.
        Assert.Equal(new[] { 3 }, failures);
    }

    [Fact]
    public void CollectRetranslationFailures_EmptyCheckpointWithItemFailures_IsEmpty()
    {
        var saved = new (string, string)?[] { null, null };

        var failures = BookService.CollectRetranslationFailures(saved, new[] { 1 });

        Assert.Empty(failures);
    }

    [Fact]
    public void CollectRetranslationFailures_IncludesDownloadFailurePlaceholder()
    {
        var saved = new (string, string)?[]
        {
            ("ch1", "Translated english body."),
            ("ch2", Placeholder), // could not be downloaded — must be re-fetched
        };

        var failures = BookService.CollectRetranslationFailures(saved, Array.Empty<int>());

        Assert.Equal(new[] { 2 }, failures);
    }

    // ── RetranslateFailedChaptersAsync ──────────────────────────────────────

    private sealed class FakeAdapter : ISiteAdapter
    {
        public string SiteName => "Fake";
        public bool Matches(string url) => url.Contains("fake.test");
        public string NormalizeUrl(string url) => url;
        public IndexInfo ParseIndex(string html, string indexUrl) => new("T", "A", [], null);
        public List<string> ExtractChapterText(string html) =>
            html.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private sealed class ThrowingFetcher : IBrowserFetcher
    {
        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            throw new InvalidOperationException("fetch should not be needed when raw text is present");
    }

    /// <summary>Fetcher that serves canned HTML and records every URL it was asked for.</summary>
    private sealed class StubFetcher : IBrowserFetcher
    {
        private readonly Func<string, string> _respond;
        private readonly ConcurrentQueue<string> _fetched;
        public StubFetcher(Func<string, string> respond, ConcurrentQueue<string> fetched)
        {
            _respond = respond;
            _fetched = fetched;
        }

        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false)
        {
            _fetched.Enqueue(url);
            return Task.FromResult(_respond(url));
        }
    }

    /// <summary>Handles both meta (no delimiter) and chapter translations for a full ProcessBook run.</summary>
    private sealed class ResumeTranslator : ITextTranslator
    {
        public Task<string> Translate(string text, Action<string>? log = null,
            CancellationToken ct = default)
        {
            if (!text.Contains("===TITLE===")) return Task.FromResult("Meta");
            int n = int.Parse(Regex.Match(text, @"第(\d+)章").Groups[1].Value);
            return Task.FromResult($"Chapter {n}\n===TITLE===\nTranslated body of chapter {n}.");
        }
    }

    private static string ResumeHtml(string url)
    {
        int n = int.Parse(Regex.Match(url, @"ch(\d+)\.html").Groups[1].Value);
        return $"第{n}章正文中文内容";
    }

    /// <summary>
    /// Throws a Cloudflare challenge for the first <c>failures</c> requests of each URL, then
    /// serves HTML — models a challenge that clears on a fresh attempt.
    /// </summary>
    private sealed class CfOnceFetcher : IBrowserFetcher
    {
        private readonly int _failures;
        private readonly ConcurrentDictionary<string, int> _calls = new();
        private readonly ConcurrentQueue<string> _fetched = new();
        public CfOnceFetcher(int failures) => _failures = failures;

        public List<string> Fetched => _fetched.ToList();

        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false)
        {
            _fetched.Enqueue(url);
            int n = _calls.AddOrUpdate(url, 1, (_, c) => c + 1);
            if (n <= _failures)
                throw new CloudflareExpiredException("fake.test", url, userDismissed: false);
            return Task.FromResult(ResumeHtml(url));
        }
    }

    /// <summary>Translates via a scripted responder keyed on the 1-based call number.</summary>
    private sealed class ScriptedTranslator : ITextTranslator
    {
        private readonly Func<int, string> _respond;
        private int _calls;
        public ScriptedTranslator(Func<int, string> respond) => _respond = respond;

        public Task<string> Translate(string text, Action<string>? log = null,
            CancellationToken ct = default) =>
            Task.FromResult(_respond(Interlocked.Increment(ref _calls)));
    }

    private static BookInfo MakeBook(int chapterCount)
    {
        var adapter = new FakeAdapter();
        var refs = Enumerable.Range(1, chapterCount)
            .Select(i => new ChapterRef($"https://fake.test/ch{i}.html", $"第{i}章"))
            .ToList();
        return new BookInfo("https://fake.test/book", "测试书", "测试作者", refs, refs.Count, 0, null, adapter)
        {
            TitleEn = "Test Book",
            AuthorEn = "Test Author",
        };
    }

    [Fact]
    public async Task Retranslate_RetriesTransientFailure_ThenResolvesChapter()
    {
        // First translation attempt fails, the retry succeeds. Without the retry loop the chapter
        // would be reported as still untranslated even though the network recovered immediately.
        var translator = new ScriptedTranslator(n =>
            n == 1
                ? throw new TranslationFailedException("transient network failure")
                : "Chapter One\n===TITLE===\nEnglish body of chapter one.");
        using var service = new BookService(new ThrowingFetcher(), translator);

        var book = MakeBook(1);
        var chapters = new List<(int Idx, string Title, string Text)>
        {
            (1, "第1章", Notice + "\n" + RawChinese),
        };
        service.LastTranslationFailures.Add(1);

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-retranslate-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            var (resolved, remaining) = await service.RetranslateFailedChaptersAsync(
                book, chapters, outPath, checkpointPath: null);

            Assert.Equal(1, resolved);
            Assert.Equal(0, remaining);
            Assert.Empty(service.LastTranslationFailures);
            Assert.Equal("English body of chapter one.", chapters[0].Text);
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
        }
    }

    [Fact]
    public async Task Retranslate_ChapterMissingFromList_StaysReportedAsFailed()
    {
        // Regression: a chapter flagged for retranslation but unreachable from the saved chapter
        // list used to be silently dropped, so the run reported zero remaining failures ("done").
        var translator = new ScriptedTranslator(_ => "Chapter\n===TITLE===\nEnglish.");
        using var service = new BookService(new ThrowingFetcher(), translator);

        var book = MakeBook(3);
        var chapters = new List<(int Idx, string Title, string Text)>
        {
            (1, "第1章", "English already."),
            (2, "第2章", "English already."),
        };
        service.LastTranslationFailures.Add(3);

        var (resolved, remaining) = await service.RetranslateFailedChaptersAsync(
            book, chapters, outputPath: null, checkpointPath: null);

        Assert.Equal(0, resolved);
        Assert.Equal(1, remaining);
        Assert.Equal(new[] { 3 }, service.LastTranslationFailures);
    }

    [Fact]
    public async Task Retranslate_DownloadPlaceholderChapter_IsRefetchedAndTranslated()
    {
        // A chapter recorded only as a download-failure placeholder carries no source text.
        // Retranslation must re-fetch it instead of giving up, so it does not stay a permanent
        // placeholder page. A pure text extractor would leave rawChinese empty and skip it.
        var fetched = new ConcurrentQueue<string>();
        using var service = new BookService(new StubFetcher(ResumeHtml, fetched), new ResumeTranslator());

        var book = MakeBook(1);
        var chapters = new List<(int Idx, string Title, string Text)>
        {
            (1, "第1章", Placeholder),
        };
        service.LastTranslationFailures.Add(1);

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-retranslate-placeholder-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            var (resolved, remaining) = await service.RetranslateFailedChaptersAsync(
                book, chapters, outPath, checkpointPath: null);

            Assert.Equal(1, resolved);
            Assert.Equal(0, remaining);
            Assert.Equal("Translated body of chapter 1.", chapters[0].Text);
            Assert.Contains("https://fake.test/ch1.html", fetched.ToList());
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
        }
    }

    [Fact]
    public async Task ProcessBook_ResumeRefetchesCheckpointedDownloadPlaceholder()
    {
        // Regression: a chapter checkpointed as a download-failure placeholder used to count as
        // "already done" on resume, so the chapter was never fetched again and stayed lost. The
        // placeholder must not be treated as completed — the chapter has to be downloaded afresh.
        string cacheDir = Path.Combine(Path.GetTempPath(),
            "shuka-resume-test-" + Guid.NewGuid().ToString("N"));
        var book = MakeBook(3);
        string checkpointPath = CheckpointService.GetCheckpointPath(cacheDir, book.IndexUrl);

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-resume-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            // Pre-seed the checkpoint: ch1 finished, ch2 is the download-failure placeholder.
            var seeded = new SemaphoreSlim(1, 1);
            await CheckpointService.SaveChapterAsync(checkpointPath, book.IndexUrl, 0,
                "第1章", "Translated body of chapter 1.", seeded);
            await CheckpointService.SaveChapterAsync(checkpointPath, book.IndexUrl, 1,
                "第2章", Placeholder, seeded);

            var fetched = new ConcurrentQueue<string>();
            using var service = new BookService(new StubFetcher(ResumeHtml, fetched), new ResumeTranslator());

            await service.ProcessBook(book, outPath, checkpointPath: checkpointPath);

            var urls = fetched.ToList();
            Assert.DoesNotContain("https://fake.test/ch1.html", urls); // saved chapter not re-fetched
            Assert.Contains("https://fake.test/ch2.html", urls);       // placeholder re-fetched
            Assert.NotNull(service.LastChapters);
            Assert.Equal("Translated body of chapter 2.", service.LastChapters![1].Text);
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
            CheckpointService.Delete(checkpointPath);
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);
        }
    }

    // ── Cloudflare per-chapter retry (download path) ────────────────────────

    [Fact]
    public async Task ProcessBook_CloudflareChallengeOnChapter_IsRetriedAndBookCompletes()
    {
        // Regression: a single Cloudflare hit used to propagate immediately and abort the whole
        // book. It is now a retryable per-chapter condition, so a challenge that clears on the
        // next attempt must not cost the chapters already downloaded.
        var fetcher = new CfOnceFetcher(failures: 1);
        using var service = new BookService(fetcher, new ResumeTranslator());

        var book = MakeBook(2);
        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-cf-retry-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            await service.ProcessBook(book, outPath);

            Assert.NotNull(service.LastChapters);
            Assert.Equal(2, service.LastChapters!.Count);
            Assert.Equal("Translated body of chapter 1.", service.LastChapters[0].Text);
            Assert.Equal("Translated body of chapter 2.", service.LastChapters[1].Text);

            // The challenged chapter was requested twice: once blocked, once after the retry.
            Assert.Equal(2, fetcher.Fetched.Count(u => u == "https://fake.test/ch1.html"));
            Assert.Empty(service.LastTranslationFailures);
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
        }
    }

    // ── English-only sources (wtr-lab, noveldex, …) ─────────────────────────

    /// <summary>Throws for one URL (simulated network failure), serves HTML for the rest.</summary>
    private sealed class FailOneFetcher : IBrowserFetcher
    {
        private readonly string _failUrl;
        public FailOneFetcher(string failUrl) => _failUrl = failUrl;

        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            url == _failUrl
                ? throw new InvalidOperationException("simulated network failure")
                : Task.FromResult($"English body of chapter {url}.");
    }

    private static BookInfo MakeEnglishOnlyBook(int chapterCount)
    {
        var adapter = new FakeAdapter();
        var refs = Enumerable.Range(1, chapterCount)
            .Select(i => new ChapterRef($"https://wtr-lab.com/en/serie/1/ch{i}", $"Chapter {i}"))
            .ToList();
        return new BookInfo("https://wtr-lab.com/en/serie/1/test", "Test Novel", "Test Author",
            refs, refs.Count, 0, null, adapter)
        {
            TitleEn = "Test Novel",
            AuthorEn = "Test Author",
        };
    }

    private static string EnglishChapterHtml(string url)
    {
        int n = int.Parse(Regex.Match(url, @"ch(\d+)").Groups[1].Value);
        return $"English body of chapter {n}.";
    }

    [Fact]
    public async Task ProcessBook_EnglishOnlySource_FetchFailureIsRecordedAndCheckpointed()
    {
        // Regression: for English-only sources (which force translate=false) a chapter that
        // failed to download was neither recorded nor checkpointed, so the checkpoint was
        // deleted on completion and the only way to recover the chapter was a full re-download
        // from chapter 1. The miss must now be recorded and kept so it can be retried alone.
        string cacheDir = Path.Combine(Path.GetTempPath(),
            "shuka-english-checkpoint-" + Guid.NewGuid().ToString("N"));
        var book = MakeEnglishOnlyBook(3);
        string checkpointPath = CheckpointService.GetCheckpointPath(cacheDir, book.IndexUrl);
        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-english-checkpoint-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            var fetcher = new FailOneFetcher("https://wtr-lab.com/en/serie/1/ch2");
            using var service = new BookService(fetcher, new ResumeTranslator());

            await service.ProcessBook(book, outPath, checkpointPath: checkpointPath);

            Assert.Contains(2, service.LastTranslationFailures);
            Assert.NotNull(service.LastChapters);
            Assert.Equal(3, service.LastChapters!.Count);
            Assert.Equal(Placeholder, service.LastChapters[1].Text);

            // The checkpoint must survive completion (it holds the placeholder) so the failed
            // chapter can be re-fetched on its own instead of re-downloading the whole book.
            var saved = await CheckpointService.LoadAsync(checkpointPath, 3);
            Assert.NotNull(saved[1]);
            Assert.True(BookService.IsDownloadFailurePlaceholder(saved[1]!.Value.text));
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
            CheckpointService.Delete(checkpointPath);
            if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true);
        }
    }

    [Fact]
    public async Task Retranslate_EnglishOnlySource_RefetchesWithoutTranslating()
    {
        // For an English-only source the "retry" is a re-download, not a re-translation: the
        // failed chapter is re-fetched and kept verbatim. The translator must never be called.
        var fetched = new ConcurrentQueue<string>();
        var translator = new ScriptedTranslator(_ =>
            throw new InvalidOperationException("English-only source must not be translated"));
        using var service = new BookService(new StubFetcher(EnglishChapterHtml, fetched), translator);

        var book = MakeEnglishOnlyBook(2);
        var chapters = new List<(int Idx, string Title, string Text)>
        {
            (1, "Chapter 1", "English body of chapter 1."),
            (2, "Chapter 2", Placeholder),
        };
        service.LastTranslationFailures.Add(2);

        string outPath = Path.Combine(Path.GetTempPath(),
            "shuka-english-retry-test-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            var (resolved, remaining) = await service.RetranslateFailedChaptersAsync(
                book, chapters, outPath, checkpointPath: null);

            Assert.Equal(1, resolved);
            Assert.Equal(0, remaining);
            Assert.Empty(service.LastTranslationFailures);
            Assert.Contains("https://wtr-lab.com/en/serie/1/ch2", fetched);
            Assert.Equal("English body of chapter 2.", chapters[1].Text);
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
            if (File.Exists(outPath + ".tmp")) File.Delete(outPath + ".tmp");
        }
    }
}
