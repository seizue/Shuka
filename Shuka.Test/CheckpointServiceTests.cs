using System.Security.Cryptography;
using System.Text;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Round-trip and robustness tests for <see cref="CheckpointService"/>: chapter persistence,
/// resume-after-failure, range/mode scoped filenames and corrupt-file recovery.
/// </summary>
public class CheckpointServiceTests : IDisposable
{
    private const string Url = "https://example.com/book/1234";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "shuka-checkpoint-test-" + Guid.NewGuid().ToString("N"));

    public CheckpointServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private string PathFor(string url = Url, bool translate = true, int from = 0, int limit = 0) =>
        CheckpointService.GetCheckpointPath(_dir, url, translate, from, limit);

    private static SemaphoreSlim NewLock() => new(1, 1);

    // ── Round trips ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SaveThenLoad_RestoresChapterByIndex()
    {
        string path = PathFor();

        await CheckpointService.SaveChapterAsync(path, Url, 0, "Chapter 1", "你好，第一章。", NewLock());

        var loaded = await CheckpointService.LoadAsync(path, 3);
        Assert.Equal(3, loaded.Length);
        Assert.NotNull(loaded[0]);
        Assert.Equal("Chapter 1", loaded[0]!.Value.title);
        Assert.Equal("你好，第一章。", loaded[0]!.Value.text);
        Assert.Null(loaded[1]);
        Assert.Null(loaded[2]);
    }

    [Fact]
    public async Task Load_MissingFile_ReturnsAllNulls()
    {
        var loaded = await CheckpointService.LoadAsync(PathFor(), 4);

        Assert.Equal(4, loaded.Length);
        Assert.All(loaded, entry => Assert.Null(entry));
    }

    [Fact]
    public async Task SaveChapter_SameIndex_OverwritesInsteadOfDuplicating()
    {
        string path = PathFor();
        var gate = NewLock();

        await CheckpointService.SaveChapterAsync(path, Url, 0, "Old", "old text", gate);
        await CheckpointService.SaveChapterAsync(path, Url, 0, "New", "new text", gate);

        Assert.Equal(1, CheckpointService.CountSaved(path));
        var loaded = await CheckpointService.LoadAsync(path, 1);
        Assert.Equal("new text", loaded[0]!.Value.text);
    }

    [Fact]
    public async Task SaveChapter_AccumulatesDistinctChapters()
    {
        string path = PathFor();
        var gate = NewLock();

        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", gate);
        await CheckpointService.SaveChapterAsync(path, Url, 1, "Two", "two", gate);

        Assert.Equal(2, CheckpointService.CountSaved(path));
    }

    [Fact]
    public async Task SaveChapter_PreservesMultiLineUnicodeText()
    {
        string path = PathFor();
        const string text = "第一段。\n\n第二段 —— with a dash and emoji 😀.";

        await CheckpointService.SaveChapterAsync(path, Url, 2, "第三章", text, NewLock());

        var loaded = await CheckpointService.LoadAsync(path, 3);
        Assert.Equal(text, loaded[2]!.Value.text);
    }

    [Fact]
    public async Task LoadAllSavedChapters_ReturnsOneBasedIndicesInOrder()
    {
        string path = PathFor();
        var gate = NewLock();

        await CheckpointService.SaveChapterAsync(path, Url, 2, "Third", "3", gate);
        await CheckpointService.SaveChapterAsync(path, Url, 0, "First", "1", gate);

        var chapters = await CheckpointService.LoadAllSavedChaptersAsync(path);

        Assert.Equal(2, chapters.Count);
        Assert.Equal(1, chapters[0].Idx);
        Assert.Equal("First", chapters[0].Title);
        Assert.Equal(3, chapters[1].Idx);
        Assert.Equal("Third", chapters[1].Title);
    }

    [Fact]
    public async Task Load_SavedIndexBeyondTotalChapters_IsIgnored()
    {
        string path = PathFor();

        await CheckpointService.SaveChapterAsync(path, Url, 5, "Far", "text", NewLock());

        var loaded = await CheckpointService.LoadAsync(path, 3);
        Assert.All(loaded, entry => Assert.Null(entry));
    }

    [Fact]
    public async Task BookMeta_RoundTrips()
    {
        string path = PathFor();
        var meta = new CheckpointService.BookMeta("书名", "My Book", "作者", "The Author", "https://img/cover.jpg");

        await CheckpointService.SaveBookMetaAsync(path, Url, meta);

        var loaded = await CheckpointService.LoadBookMetaAsync(path);
        Assert.NotNull(loaded);
        Assert.Equal("书名", loaded!.Title);
        Assert.Equal("My Book", loaded.TitleEn);
        Assert.Equal("作者", loaded.Author);
        Assert.Equal("The Author", loaded.AuthorEn);
        Assert.Equal("https://img/cover.jpg", loaded.CoverUrl);
    }

    [Fact]
    public async Task BookMeta_AndChapters_CoexistInOneFile()
    {
        string path = PathFor();
        var meta = new CheckpointService.BookMeta("书名", "My Book", "作者", "The Author", null);

        await CheckpointService.SaveBookMetaAsync(path, Url, meta);
        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", NewLock());

        Assert.Equal("My Book", (await CheckpointService.LoadBookMetaAsync(path))!.TitleEn);
        Assert.Equal(1, CheckpointService.CountSaved(path));
    }

    [Fact]
    public async Task LoadBookMeta_MissingFile_ReturnsNull()
    {
        Assert.Null(await CheckpointService.LoadBookMetaAsync(PathFor()));
    }

    [Fact]
    public async Task LoadBookMeta_FileWithoutMeta_ReturnsNull()
    {
        string path = PathFor();
        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", NewLock());

        Assert.Null(await CheckpointService.LoadBookMetaAsync(path));
    }

    // ── Path scoping ────────────────────────────────────────────────────────

    [Fact]
    public void GetCheckpointPath_IsDeterministic()
    {
        Assert.Equal(PathFor(), PathFor());
    }

    [Fact]
    public void GetCheckpointPath_DiffersFromOtherRangesAndModes()
    {
        string full = PathFor();

        Assert.NotEqual(full, PathFor(from: 100));
        Assert.NotEqual(full, PathFor(limit: 50));
        Assert.NotEqual(full, PathFor(translate: false));
        Assert.NotEqual(PathFor(from: 100), PathFor(from: 200));
    }

    [Fact]
    public void GetCheckpointPath_ChapterFromOneIsTreatedAsFullBook()
    {
        // ChapterFrom <= 1 means "from the start", so it must map onto the legacy key
        // and stay resumable for downloads started before range scoping existed.
        Assert.Equal(PathFor(from: 0), PathFor(from: 1));
    }

    [Fact]
    public void GetCheckpointPath_FullTranslatedDownload_UsesLegacyMd5Key()
    {
        string expected = "_checkpoint_" +
            Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Url))) + ".json";

        Assert.Equal(expected, Path.GetFileName(PathFor()));
    }

    [Fact]
    public void GetCheckpointPath_NoveldexUrl_NeverUsesLegacyKey()
    {
        // noveldex.io content is already English, so translation is skipped and the
        // checkpoint must be scoped by mode rather than by the legacy md5(url) name.
        const string noveldex = "https://noveldex.io/book/1";
        string legacy = "_checkpoint_" +
            Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(noveldex))) + ".json";

        Assert.NotEqual(legacy, Path.GetFileName(PathFor(noveldex)));
    }

    [Fact]
    public void GetCheckpointPath_NegativeLimitIsIgnored()
    {
        Assert.Equal(PathFor(limit: 0), PathFor(limit: -5));
    }

    // ── Corrupt files & maintenance ──────────────────────────────────────────

    [Fact]
    public async Task CorruptFile_IsTreatedAsEmptyCheckpoint()
    {
        string path = PathFor();
        await File.WriteAllTextAsync(path, "{{{ this is not json");

        var loaded = await CheckpointService.LoadAsync(path, 2);
        Assert.All(loaded, entry => Assert.Null(entry));
        Assert.Equal(0, CheckpointService.CountSaved(path));
        Assert.Empty(await CheckpointService.LoadAllSavedChaptersAsync(path));
    }

    [Fact]
    public async Task CorruptFile_IsSkippedBySummaryScan()
    {
        string path = PathFor();
        await File.WriteAllTextAsync(path, "not json at all");

        Assert.Empty(CheckpointService.ListAllCheckpointSummaries(_dir));
    }

    [Fact]
    public async Task Delete_RemovesCheckpointFile()
    {
        string path = PathFor();
        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", NewLock());

        CheckpointService.Delete(path);

        Assert.False(File.Exists(path));
        Assert.Equal(0, CheckpointService.CountSaved(path));
    }

    [Fact]
    public async Task ClearAll_DeletesOnlyCheckpointFiles()
    {
        await CheckpointService.SaveChapterAsync(PathFor(), Url, 0, "One", "one", NewLock());
        await CheckpointService.SaveChapterAsync(PathFor(from: 10), Url, 9, "Ten", "ten", NewLock());
        string stray = Path.Combine(_dir, "notes.txt");
        await File.WriteAllTextAsync(stray, "keep me");

        int deleted = CheckpointService.ClearAll(_dir);

        Assert.Equal(2, deleted);
        Assert.True(File.Exists(stray));
        Assert.Empty(CheckpointService.ListAllCheckpointSummaries(_dir));
    }

    [Fact]
    public void ClearAll_MissingDirectory_ReturnsZero()
    {
        Assert.Equal(0, CheckpointService.ClearAll(Path.Combine(_dir, "no-such-dir")));
    }

    [Fact]
    public async Task ListAllCheckpointSummaries_ReportsUrlCountAndRange()
    {
        await CheckpointService.SaveChapterAsync(
            PathFor(translate: false, from: 5, limit: 10), Url, 4, "Five", "five", NewLock(),
            translate: false, chapterFrom: 5, chapterLimit: 10);

        var summary = Assert.Single(CheckpointService.ListAllCheckpointSummaries(_dir));
        Assert.Equal(Url, summary.Url);
        Assert.Equal(1, summary.Count);
        Assert.False(summary.Translate);
        Assert.Equal(5, summary.ChapterFrom);
        Assert.Equal(10, summary.ChapterLimit);
    }

    [Fact]
    public async Task ListAllCheckpoints_ProjectsFilePathUrlAndCount()
    {
        await CheckpointService.SaveChapterAsync(PathFor(), Url, 0, "One", "one", NewLock());

        var file = Assert.Single(CheckpointService.ListAllCheckpoints(_dir));
        Assert.Equal(Url, file.Url);
        Assert.Equal(1, file.Count);
        Assert.True(File.Exists(file.FilePath));
    }

    [Fact]
    public void ListAllCheckpointSummaries_MissingDirectory_IsEmpty()
    {
        Assert.Empty(CheckpointService.ListAllCheckpointSummaries(Path.Combine(_dir, "no-such-dir")));
    }
}
