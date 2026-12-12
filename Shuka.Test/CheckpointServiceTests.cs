using System.Security.Cryptography;
using System.Text;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Round-trip and robustness tests for <see cref="CheckpointService"/>: per-chapter persistence,
/// resume-after-failure, range/mode scoped paths, migration of the legacy single-file layout,
/// and corrupt-data recovery.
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

    private static string Md5Hex(string value) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(value)));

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
    public async Task Load_MissingCheckpoint_ReturnsAllNulls()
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
    public async Task SaveChapter_DoesNotRewriteOtherChapterFiles()
    {
        // The bug this guards against: each save rewrote the whole checkpoint (O(n²)).
        // Saving a new chapter must leave every existing chapter file untouched.
        string path = PathFor();
        var gate = NewLock();

        for (int i = 0; i < 5; i++)
            await CheckpointService.SaveChapterAsync(path, Url, i, $"Ch{i}", $"text{i}", gate);

        string ch0 = Path.Combine(path, "ch0.json");
        var sentinel = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(ch0, sentinel);
        string before = await File.ReadAllTextAsync(ch0);

        await CheckpointService.SaveChapterAsync(path, Url, 99, "New", "new", gate);

        Assert.Equal(sentinel, File.GetLastWriteTimeUtc(ch0));
        Assert.Equal(before, await File.ReadAllTextAsync(ch0));
        Assert.Equal(6, CheckpointService.CountSaved(path));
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
    public async Task BookMeta_AndChapters_CoexistInOneCheckpoint()
    {
        string path = PathFor();
        var meta = new CheckpointService.BookMeta("书名", "My Book", "作者", "The Author", null);

        await CheckpointService.SaveBookMetaAsync(path, Url, meta);
        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", NewLock());

        Assert.Equal("My Book", (await CheckpointService.LoadBookMetaAsync(path))!.TitleEn);
        Assert.Equal(1, CheckpointService.CountSaved(path));
    }

    [Fact]
    public async Task SaveChapter_PreservesExistingBookMeta()
    {
        // A per-chapter save must not clobber the book metadata written before the loop.
        string path = PathFor();
        await CheckpointService.SaveBookMetaAsync(path, Url, new CheckpointService.BookMeta("书名", "My Book", "作者", "The Author", null));

        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", NewLock());

        Assert.Equal("My Book", (await CheckpointService.LoadBookMetaAsync(path))!.TitleEn);
    }

    [Fact]
    public async Task LoadBookMeta_MissingCheckpoint_ReturnsNull()
    {
        Assert.Null(await CheckpointService.LoadBookMetaAsync(PathFor()));
    }

    [Fact]
    public async Task LoadBookMeta_CheckpointWithoutMeta_ReturnsNull()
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
        string expected = "_checkpoint_" + Md5Hex(Url);

        Assert.Equal(expected, Path.GetFileName(PathFor()));
    }

    [Fact]
    public void GetCheckpointPath_NoveldexUrl_NeverUsesLegacyKey()
    {
        // noveldex.io content is already English, so translation is skipped and the
        // checkpoint must be scoped by mode rather than by the legacy md5(url) name.
        const string noveldex = "https://noveldex.io/book/1";
        string legacy = "_checkpoint_" + Md5Hex(noveldex);

        Assert.NotEqual(legacy, Path.GetFileName(PathFor(noveldex)));
    }

    [Fact]
    public void GetCheckpointPath_NegativeLimitIsIgnored()
    {
        Assert.Equal(PathFor(limit: 0), PathFor(limit: -5));
    }

    // ── Legacy migration ──────────────────────────────────────────────────────

    [Fact]
    public async Task MigrateLegacyDirectory_ConvertsSingleFileIntoPerChapterLayout()
    {
        const string url = "https://example.com/legacy-book";
        string legacyDir = Path.Combine(_dir, "legacy-temp");
        Directory.CreateDirectory(legacyDir);

        string chapters = "[" + string.Join(",", Enumerable.Range(0, 3).Select(i =>
            $"{{\"Index\":{i},\"Title\":\"C{i}\",\"Text\":\"t{i}\"}}")) + "]";
        string legacyJson =
            $"{{\"Url\":\"{url}\",\"Chapters\":{chapters},\"Translate\":true,\"ChapterFrom\":0,\"ChapterLimit\":0}}";
        string legacyFile = Path.Combine(legacyDir, "_checkpoint_" + Md5Hex(url) + ".json");
        await File.WriteAllTextAsync(legacyFile, legacyJson);

        string newDir = Path.Combine(_dir, "new-location");
        CheckpointService.MigrateLegacyDirectory(newDir, legacyDir);

        Assert.False(File.Exists(legacyFile)); // legacy file consumed

        string cpDir = CheckpointService.GetCheckpointPath(newDir, url);
        Assert.Equal(3, CheckpointService.CountSaved(cpDir));

        var loaded = await CheckpointService.LoadAsync(cpDir, 3);
        Assert.Equal("t0", loaded[0]!.Value.text);
        Assert.Equal("C2", loaded[2]!.Value.title);

        var summary = Assert.Single(CheckpointService.ListAllCheckpointSummaries(newDir));
        Assert.Equal(url, summary.Url);
        Assert.Equal(3, summary.Count);
    }

    [Fact]
    public async Task MigrateLegacyDirectory_KeepsLegacyFileWhenTargetAlreadyExists()
    {
        // If a checkpoint for the same URL already exists in the new location, the stale
        // legacy file must not overwrite it.
        string cpDir = PathFor();
        await CheckpointService.SaveChapterAsync(cpDir, Url, 0, "Current", "current", NewLock());

        string legacyDir = Path.Combine(_dir, "legacy-temp2");
        Directory.CreateDirectory(legacyDir);
        string legacyFile = Path.Combine(legacyDir, Path.GetFileName(cpDir) + ".json");
        await File.WriteAllTextAsync(legacyFile,
            $"{{\"Url\":\"{Url}\",\"Chapters\":[{{\"Index\":0,\"Title\":\"Stale\",\"Text\":\"stale\"}}]}}");

        CheckpointService.MigrateLegacyDirectory(_dir, legacyDir);

        Assert.False(File.Exists(legacyFile));
        var loaded = await CheckpointService.LoadAsync(cpDir, 1);
        Assert.Equal("current", loaded[0]!.Value.text);
    }

    // ── Corrupt data & maintenance ────────────────────────────────────────────

    [Fact]
    public async Task CorruptChapterFile_IsTreatedAsMissing()
    {
        string path = PathFor();
        Directory.CreateDirectory(path);
        await File.WriteAllTextAsync(Path.Combine(path, "ch0.json"), "{{{ this is not json");
        await CheckpointService.SaveChapterAsync(path, Url, 1, "Two", "two", NewLock());

        var loaded = await CheckpointService.LoadAsync(path, 2);
        Assert.Null(loaded[0]);
        Assert.Equal("two", loaded[1]!.Value.text);
        Assert.Equal(1, CheckpointService.CountSaved(path));
    }

    [Fact]
    public async Task CheckpointWithCorruptMeta_IsSkippedBySummaryScan()
    {
        string path = PathFor();
        Directory.CreateDirectory(path);
        await File.WriteAllTextAsync(Path.Combine(path, "meta.json"), "not json at all");
        await File.WriteAllTextAsync(Path.Combine(path, "ch0.json"),
            "{\"Index\":0,\"Title\":\"x\",\"Text\":\"y\"}");

        Assert.Empty(CheckpointService.ListAllCheckpointSummaries(_dir));
    }

    [Fact]
    public async Task CorruptLegacyFile_IsSkippedBySummaryScan()
    {
        string legacyFile = Path.Combine(_dir, "_checkpoint_" + Md5Hex("corrupt") + ".json");
        await File.WriteAllTextAsync(legacyFile, "not json at all");

        Assert.Empty(CheckpointService.ListAllCheckpointSummaries(_dir));
    }

    [Fact]
    public async Task Delete_RemovesCheckpointDirectory()
    {
        string path = PathFor();
        await CheckpointService.SaveChapterAsync(path, Url, 0, "One", "one", NewLock());

        CheckpointService.Delete(path);

        Assert.False(Directory.Exists(path));
        Assert.Equal(0, CheckpointService.CountSaved(path));
    }

    [Fact]
    public async Task ClearAll_DeletesOnlyCheckpoints()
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
    public async Task ClearAll_RemovesLegacySingleFileCheckpoints()
    {
        string legacyFile = Path.Combine(_dir, "_checkpoint_" + Md5Hex("legacy") + ".json");
        await File.WriteAllTextAsync(legacyFile, "{}");

        int deleted = CheckpointService.ClearAll(_dir);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(legacyFile));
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

        var entry = Assert.Single(CheckpointService.ListAllCheckpoints(_dir));
        Assert.Equal(Url, entry.Url);
        Assert.Equal(1, entry.Count);
        Assert.True(Directory.Exists(entry.FilePath));
    }

    [Fact]
    public void ListAllCheckpointSummaries_MissingDirectory_IsEmpty()
    {
        Assert.Empty(CheckpointService.ListAllCheckpointSummaries(Path.Combine(_dir, "no-such-dir")));
    }
}
