using System.Text.Json;

namespace Shuka.Core;

/// <summary>
/// Saves and loads per-chapter translation checkpoints so downloads can
/// resume from where they left off after a failure or cancellation.
///
/// Each checkpoint is a directory (\c _checkpoint_{hash}/) holding one small
/// \c ch{index}.json per completed chapter plus a \c meta.json. Saving a chapter
/// only writes that chapter's file, so the cost stays O(1) per chapter instead of
/// rewriting the whole checkpoint on every save.
///
/// Checkpoint directories are deleted automatically when the download completes.
/// </summary>
public static class CheckpointService
{
    private record ChapterRecord(int Index, string Title, string Text);

    /// <summary>Book-level metadata cached alongside chapter data.</summary>
    public record BookMeta(
        string Title, string TitleEn,
        string Author, string AuthorEn,
        string? CoverUrl);

    /// <summary>Summary metadata for a saved checkpoint.</summary>
    public record CheckpointSummary(
        string FilePath,
        string Url,
        int Count,
        bool? Translate = null,
        int ChapterFrom = 0,
        int ChapterLimit = 0);

    /// <summary>On-disk metadata for a checkpoint directory: URL + book meta + range/mode.</summary>
    private record CheckpointMeta(
        string Url,
        BookMeta? Meta = null,
        bool? Translate = null,
        int ChapterFrom = 0,
        int ChapterLimit = 0);

    /// <summary>Legacy single-file checkpoint layout (pre per-chapter split). Read-only, for migration.</summary>
    private record LegacyCheckpointData(
        string Url,
        List<ChapterRecord> Chapters,
        BookMeta? Meta = null,
        bool? Translate = null,
        int ChapterFrom = 0,
        int ChapterLimit = 0);

    private const string MetaFileName = "meta.json";
    private const string ChapterFilePrefix = "ch";
    private const string CheckpointDirPrefix = "_checkpoint_";

    private static readonly JsonSerializerOptions _json = new() { WriteIndented = false };

    private static int NormalizeChapterFrom(int chapterFrom) =>
        chapterFrom <= 1 ? 0 : chapterFrom;

    // ── Paths ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns the checkpoint directory for a given download URL, translation mode, and chapter range.
    /// The path is deterministic so retries with the same parameters always find the same directory,
    /// while different ranges or translation modes never collide.
    /// </summary>
    public static string GetCheckpointPath(
        string cacheDir,
        string url,
        bool translate = true,
        int chapterFrom = 0,
        int chapterLimit = 0)
    {
        bool effectiveTranslate = BookService.ShouldTranslate(url, translate);
        int normFrom = NormalizeChapterFrom(chapterFrom);
        int normLimit = Math.Max(0, chapterLimit);
        // Keep the legacy MD5(url) key for the default full-book translated mode so
        // existing in-progress checkpoints created before range/mode scoping still resume.
        string key = effectiveTranslate && normFrom == 0 && normLimit == 0
            ? url
            : $"{url}|t={(effectiveTranslate ? 1 : 0)}|from={normFrom}|limit={normLimit}";
        // Use a stable MD5 hash as the directory name (GetHashCode is randomized per-run in .NET Core)
        byte[] hashBytes = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        string hex = Convert.ToHexString(hashBytes);
        return Path.Combine(cacheDir, $"{CheckpointDirPrefix}{hex}");
    }

    private static string MetaPath(string checkpointDir) =>
        Path.Combine(checkpointDir, MetaFileName);

    private static string ChapterPath(string checkpointDir, int index) =>
        Path.Combine(checkpointDir, $"{ChapterFilePrefix}{index}.json");

    // ── Chapter data ──────────────────────────────────────────────────────────

    /// <summary>
    /// Loads previously completed chapters from a checkpoint directory.
    /// Returns an empty array if the directory doesn't exist or is empty.
    /// </summary>
    public static Task<(string title, string text)?[]> LoadAsync(
        string checkpointPath, int totalChapters)
    {
        var results = new (string title, string text)?[totalChapters];
        foreach (var ch in ReadChapters(checkpointPath))
        {
            if (ch.Index >= 0 && ch.Index < totalChapters)
                results[ch.Index] = (ch.Title, ch.Text);
        }
        return Task.FromResult(results);
    }

    /// <summary>
    /// Writes a completed chapter to the checkpoint as its own file.
    /// Called after each chapter finishes so progress is never lost; the cost is O(1)
    /// regardless of how many chapters are already saved.
    /// </summary>
    public static async Task SaveChapterAsync(
        string checkpointPath, string url,
        int index, string title, string text,
        SemaphoreSlim writeLock,
        bool? translate = null,
        int chapterFrom = 0,
        int chapterLimit = 0)
    {
        await writeLock.WaitAsync();
        try
        {
            Directory.CreateDirectory(checkpointPath);
            // meta.json is tiny and only rewritten when it actually changes.
            await WriteMetaAsync(checkpointPath, url, meta: null, translate, chapterFrom, chapterLimit);
            await File.WriteAllTextAsync(
                ChapterPath(checkpointPath, index),
                JsonSerializer.Serialize(new ChapterRecord(index, title, text), _json));
        }
        finally { writeLock.Release(); }
    }

    /// <summary>
    /// Saves book-level metadata (title, author, cover URL) into the checkpoint directory.
    /// Called once after title/author translation so export can skip re-fetching.
    /// </summary>
    public static async Task SaveBookMetaAsync(
        string checkpointPath,
        string url,
        BookMeta meta,
        bool? translate = null,
        int chapterFrom = 0,
        int chapterLimit = 0)
    {
        Directory.CreateDirectory(checkpointPath);
        await WriteMetaAsync(checkpointPath, url, meta, translate, chapterFrom, chapterLimit);
    }

    /// <summary>
    /// Reads the cached book metadata from a checkpoint directory.
    /// Returns null if the directory doesn't exist, is corrupt, or has no metadata.
    /// </summary>
    public static Task<BookMeta?> LoadBookMetaAsync(string checkpointPath) =>
        Task.FromResult(ReadMeta(checkpointPath)?.Meta);

    /// <summary>Deletes the checkpoint directory after a successful download.</summary>
    public static void Delete(string checkpointPath)
    {
        try
        {
            if (Directory.Exists(checkpointPath))
                Directory.Delete(checkpointPath, recursive: true);
        }
        catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.Delete", ex); }
    }

    /// <summary>
    /// Deletes all checkpoints in the specified cache directory.
    /// Returns the number of checkpoints deleted.
    /// </summary>
    public static int ClearAll(string cacheDir)
    {
        if (!Directory.Exists(cacheDir)) return 0;
        int deleted = 0;

        foreach (string dir in Directory.GetDirectories(cacheDir, CheckpointDirPrefix + "*"))
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                deleted++;
            }
            catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.ClearAll(dir)", ex); }
        }

        // Legacy single-file checkpoints (pre per-chapter layout).
        foreach (string file in Directory.GetFiles(cacheDir, CheckpointDirPrefix + "*.json"))
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.ClearAll(file)", ex); }
        }

        return deleted;
    }

    /// <summary>Returns how many chapters are already saved in the checkpoint.</summary>
    public static int CountSaved(string checkpointPath) => ReadChapters(checkpointPath).Count;

    /// <summary>
    /// Loads all saved chapters from a checkpoint, ordered by chapter index.
    /// </summary>
    public static Task<List<(int Idx, string Title, string Text)>> LoadAllSavedChaptersAsync(string checkpointPath)
    {
        var list = ReadChapters(checkpointPath)
            .OrderBy(c => c.Index)
            .Select(c => (c.Index + 1, c.Title, c.Text))
            .ToList();
        return Task.FromResult(list);
    }

    /// <summary>
    /// Scans <paramref name="cacheDir"/> for all checkpoints and returns
    /// detailed summaries (including range and translation mode).
    /// Checkpoints that cannot be read or have no chapters are skipped.
    /// </summary>
    public static List<CheckpointSummary> ListAllCheckpointSummaries(string cacheDir)
    {
        var results = new List<CheckpointSummary>();
        if (!Directory.Exists(cacheDir)) return results;

        foreach (string dir in Directory.GetDirectories(cacheDir, CheckpointDirPrefix + "*"))
        {
            try
            {
                var meta = ReadMeta(dir);
                if (meta?.Url is null) continue;
                int count = CountChapterFiles(dir);
                if (count == 0) continue;
                results.Add(new CheckpointSummary(
                    dir, meta.Url, count, meta.Translate, meta.ChapterFrom, meta.ChapterLimit));
            }
            catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.List(unreadable)", ex); }
        }

        // Legacy single-file checkpoints (pre per-chapter layout).
        foreach (string file in Directory.GetFiles(cacheDir, CheckpointDirPrefix + "*.json"))
        {
            try
            {
                var data = JsonSerializer.Deserialize<LegacyCheckpointData>(File.ReadAllText(file), _json);
                if (data?.Url is not null && data.Chapters?.Count > 0)
                    results.Add(new CheckpointSummary(
                        file, data.Url, data.Chapters.Count, data.Translate, data.ChapterFrom, data.ChapterLimit));
            }
            catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.List(legacy)", ex); }
        }

        // Most-recently-modified first
        results.Sort((a, b) => LastWriteUtc(b.FilePath).CompareTo(LastWriteUtc(a.FilePath)));
        return results;
    }

    /// <summary>
    /// Scans <paramref name="cacheDir"/> for all checkpoints and returns
    /// a summary of each one: (FilePath, Url, ChapterCount).
    /// </summary>
    public static List<(string FilePath, string Url, int Count)> ListAllCheckpoints(string cacheDir) =>
        ListAllCheckpointSummaries(cacheDir)
            .Select(s => (s.FilePath, s.Url, s.Count))
            .ToList();

    /// <summary>
    /// One-time upgrade helper: converts legacy single-file checkpoints found in
    /// <paramref name="legacyDirs"/> into the current per-chapter layout under
    /// <paramref name="newCacheDir"/>. This lets an in-progress download resume after the
    /// checkpoint storage location/format changes (e.g. moving out of the OS temp dir).
    /// Safe to call on every launch: it is a no-op when there is nothing to migrate.
    /// </summary>
    public static void MigrateLegacyDirectory(string newCacheDir, params string[] legacyDirs)
    {
        try { Directory.CreateDirectory(newCacheDir); }
        catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.MigrateLegacyDirectory", ex); return; }

        foreach (string legacyDir in legacyDirs)
        {
            if (string.IsNullOrEmpty(legacyDir) || !Directory.Exists(legacyDir)) continue;

            string[] files;
            try { files = Directory.GetFiles(legacyDir, CheckpointDirPrefix + "*.json"); }
            catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.MigrateLegacy(ReadFiles)", ex); continue; }

            foreach (string file in files)
            {
                try
                {
                    string targetDir = Path.Combine(newCacheDir, Path.GetFileNameWithoutExtension(file));
                    if (Directory.Exists(targetDir))
                    {
                        // Already migrated (or a newer checkpoint exists) — drop the stale legacy file.
                        File.Delete(file);
                        continue;
                    }

                    var data = JsonSerializer.Deserialize<LegacyCheckpointData>(File.ReadAllText(file), _json);
                    if (data?.Url is null) continue;

                    Directory.CreateDirectory(targetDir);
                    File.WriteAllText(
                        MetaPath(targetDir),
                        JsonSerializer.Serialize(
                            new CheckpointMeta(data.Url, data.Meta, data.Translate, data.ChapterFrom, data.ChapterLimit),
                            _json));
                    foreach (var ch in data.Chapters ?? new())
                        File.WriteAllText(ChapterPath(targetDir, ch.Index), JsonSerializer.Serialize(ch, _json));

                    File.Delete(file);
                }
                catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.MigrateLegacy(Write)", ex); /* leave the legacy file untouched on failure */ }
            }
        }
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private static async Task WriteMetaAsync(
        string checkpointDir,
        string url,
        BookMeta? meta,
        bool? translate,
        int chapterFrom,
        int chapterLimit)
    {
        var existing = ReadMeta(checkpointDir);
        var updated = new CheckpointMeta(
            url,
            meta ?? existing?.Meta,
            translate ?? existing?.Translate,
            chapterFrom > 0 ? NormalizeChapterFrom(chapterFrom) : existing?.ChapterFrom ?? 0,
            chapterLimit > 0 ? chapterLimit : existing?.ChapterLimit ?? 0);

        if (existing is not null && existing == updated) return; // nothing changed — skip the write

        await File.WriteAllTextAsync(MetaPath(checkpointDir), JsonSerializer.Serialize(updated, _json));
    }

    private static List<ChapterRecord> ReadChapters(string checkpointDir)
    {
        var chapters = new List<ChapterRecord>();
        if (!Directory.Exists(checkpointDir)) return chapters;

        foreach (string file in Directory.GetFiles(checkpointDir, ChapterFilePrefix + "*.json"))
        {
            try
            {
                var record = JsonSerializer.Deserialize<ChapterRecord>(File.ReadAllText(file), _json);
                if (record is not null) chapters.Add(record);
            }
            catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.ReadChapters", ex); /* skip a single corrupt chapter file */ }
        }

        return chapters;
    }

    private static CheckpointMeta? ReadMeta(string checkpointDir)
    {
        try
        {
            string path = MetaPath(checkpointDir);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<CheckpointMeta>(File.ReadAllText(path), _json);
        }
        catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.ReadMeta", ex); return null; }
    }

    private static int CountChapterFiles(string checkpointDir)
    {
        try { return Directory.GetFiles(checkpointDir, ChapterFilePrefix + "*.json").Length; }
        catch (Exception ex) { ShukaDiagnostics.Swallowed("Checkpoint.CountChapterFiles", ex); return 0; }
    }

    private static DateTime LastWriteUtc(string path) =>
        Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : File.GetLastWriteTimeUtc(path);
}
