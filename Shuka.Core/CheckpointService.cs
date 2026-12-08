using System.Text.Json;

namespace Shuka.Core;

/// <summary>
/// Saves and loads per-chapter translation checkpoints so downloads can
/// resume from where they left off after a failure or cancellation.
///
/// Checkpoint files are stored alongside the temp EPUB in the cache directory.
/// They are deleted automatically when the download completes successfully.
/// </summary>
public static class CheckpointService
{
    private record ChapterRecord(int Index, string Title, string Text);

    /// <summary>Book-level metadata cached alongside chapter data.</summary>
    public record BookMeta(
        string Title, string TitleEn,
        string Author, string AuthorEn,
        string? CoverUrl);

    /// <summary>Summary metadata for a saved checkpoint file.</summary>
    public record CheckpointSummary(
        string FilePath,
        string Url,
        int Count,
        bool? Translate = null,
        int ChapterFrom = 0,
        int ChapterLimit = 0);

    private record CheckpointData(
        string Url,
        List<ChapterRecord> Chapters,
        BookMeta? Meta = null,
        bool? Translate = null,
        int ChapterFrom = 0,
        int ChapterLimit = 0);

    private static int NormalizeChapterFrom(int chapterFrom) =>
        chapterFrom <= 1 ? 0 : chapterFrom;

    /// <summary>
    /// Returns the checkpoint file path for a given download URL, translation mode, and chapter range.
    /// The path is deterministic so retries with the same parameters always find the same file,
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
        // Use a stable MD5 hash as the filename (GetHashCode is randomized per-run in .NET Core)
        byte[] hashBytes = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        string hex = Convert.ToHexString(hashBytes);
        return Path.Combine(cacheDir, $"_checkpoint_{hex}.json");
    }

    /// <summary>
    /// Loads previously completed chapters from a checkpoint file.
    /// Returns an empty array if the file doesn't exist or is corrupt.
    /// </summary>
    public static async Task<(string title, string text)?[]> LoadAsync(
        string checkpointPath, int totalChapters)
    {
        var results = new (string title, string text)?[totalChapters];
        if (!File.Exists(checkpointPath)) return results;

        try
        {
            string json = await File.ReadAllTextAsync(checkpointPath);
            var data = JsonSerializer.Deserialize<CheckpointData>(json);
            if (data?.Chapters == null) return results;

            foreach (var ch in data.Chapters)
            {
                if (ch.Index >= 0 && ch.Index < totalChapters)
                    results[ch.Index] = (ch.Title, ch.Text);
            }
        }
        catch { /* corrupt checkpoint — start fresh */ }

        return results;
    }

    /// <summary>
    /// Appends a completed chapter to the checkpoint file.
    /// Called after each chapter finishes so progress is never lost.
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
            // Load existing data
            CheckpointData data;
            if (File.Exists(checkpointPath))
            {
                try
                {
                    string existing = await File.ReadAllTextAsync(checkpointPath);
                    data = JsonSerializer.Deserialize<CheckpointData>(existing)
                           ?? new CheckpointData(url, new List<ChapterRecord>());
                }
                catch { data = new CheckpointData(url, new List<ChapterRecord>()); }
            }
            else
            {
                data = new CheckpointData(url, new List<ChapterRecord>());
            }

            // Add this chapter (avoid duplicates)
            data.Chapters.RemoveAll(c => c.Index == index);
            data.Chapters.Add(new ChapterRecord(index, title, text));
            data = data with
            {
                Translate = translate ?? data.Translate,
                ChapterFrom = chapterFrom > 0 ? NormalizeChapterFrom(chapterFrom) : data.ChapterFrom,
                ChapterLimit = chapterLimit > 0 ? chapterLimit : data.ChapterLimit,
            };

            await File.WriteAllTextAsync(checkpointPath,
                JsonSerializer.Serialize(data));
        }
        finally { writeLock.Release(); }
    }

    /// <summary>
    /// Saves book-level metadata (title, author, cover URL) into the checkpoint file.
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
        // Use a dedicated lock per path — reuse the chapter write pattern (no external lock needed
        // here since this is called once before the chapter loop starts).
        CheckpointData data;
        if (File.Exists(checkpointPath))
        {
            try
            {
                string existing = await File.ReadAllTextAsync(checkpointPath);
                data = JsonSerializer.Deserialize<CheckpointData>(existing)
                       ?? new CheckpointData(url, new List<ChapterRecord>());
            }
            catch { data = new CheckpointData(url, new List<ChapterRecord>()); }
        }
        else
        {
            data = new CheckpointData(url, new List<ChapterRecord>());
        }

        data = data with
        {
            Meta = meta,
            Translate = translate ?? data.Translate,
            ChapterFrom = chapterFrom > 0 ? NormalizeChapterFrom(chapterFrom) : data.ChapterFrom,
            ChapterLimit = chapterLimit > 0 ? chapterLimit : data.ChapterLimit,
        };
        await File.WriteAllTextAsync(checkpointPath, JsonSerializer.Serialize(data));
    }

    /// <summary>
    /// Reads the cached book metadata from a checkpoint file.
    /// Returns null if the file doesn't exist, is corrupt, or has no metadata.
    /// </summary>
    public static async Task<BookMeta?> LoadBookMetaAsync(string checkpointPath)
    {
        if (!File.Exists(checkpointPath)) return null;
        try
        {
            string json = await File.ReadAllTextAsync(checkpointPath);
            var data = JsonSerializer.Deserialize<CheckpointData>(json);
            return data?.Meta;
        }
        catch { return null; }
    }

    /// <summary>Deletes the checkpoint file after a successful download.</summary>
    public static void Delete(string checkpointPath)
    {
        try { if (File.Exists(checkpointPath)) File.Delete(checkpointPath); }
        catch { }
    }

    /// <summary>
    /// Deletes all checkpoint files in the specified cache directory.
    /// Returns the number of checkpoint files deleted.
    /// </summary>
    public static int ClearAll(string cacheDir)
    {
        if (!Directory.Exists(cacheDir)) return 0;
        int deleted = 0;
        foreach (string file in Directory.GetFiles(cacheDir, "_checkpoint_*.json"))
        {
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch { }
        }
        return deleted;
    }

    /// <summary>Returns how many chapters are already saved in the checkpoint.</summary>
    public static int CountSaved(string checkpointPath)
    {
        if (!File.Exists(checkpointPath)) return 0;
        try
        {
            string json = File.ReadAllText(checkpointPath);
            var data = JsonSerializer.Deserialize<CheckpointData>(json);
            return data?.Chapters?.Count ?? 0;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Loads all saved chapters from a checkpoint file, ordered by chapter index.
    /// </summary>
    public static async Task<List<(int Idx, string Title, string Text)>> LoadAllSavedChaptersAsync(string checkpointPath)
    {
        var list = new List<(int Idx, string Title, string Text)>();
        if (!File.Exists(checkpointPath)) return list;

        try
        {
            string json = await File.ReadAllTextAsync(checkpointPath);
            var data = JsonSerializer.Deserialize<CheckpointData>(json);
            if (data?.Chapters != null)
            {
                foreach (var ch in data.Chapters.OrderBy(c => c.Index))
                {
                    list.Add((ch.Index + 1, ch.Title, ch.Text));
                }
            }
        }
        catch { /* corrupt checkpoint */ }

        return list;
    }

    /// <summary>
    /// Scans <paramref name="cacheDir"/> for all checkpoint files and returns
    /// detailed summaries (including range and translation mode).
    /// Files that cannot be read or have no chapters are skipped.
    /// </summary>
    public static List<CheckpointSummary> ListAllCheckpointSummaries(string cacheDir)
    {
        var results = new List<CheckpointSummary>();
        if (!Directory.Exists(cacheDir)) return results;

        foreach (string file in Directory.GetFiles(cacheDir, "_checkpoint_*.json"))
        {
            try
            {
                string json = File.ReadAllText(file);
                var data = JsonSerializer.Deserialize<CheckpointData>(json);
                if (data?.Url != null && data.Chapters?.Count > 0)
                {
                    results.Add(new CheckpointSummary(
                        file,
                        data.Url,
                        data.Chapters.Count,
                        data.Translate,
                        data.ChapterFrom,
                        data.ChapterLimit));
                }
            }
            catch { /* skip corrupt files */ }
        }

        // Most-recently-modified first
        results.Sort((a, b) =>
            File.GetLastWriteTimeUtc(b.FilePath).CompareTo(File.GetLastWriteTimeUtc(a.FilePath)));

        return results;
    }

    /// <summary>
    /// Scans <paramref name="cacheDir"/> for all checkpoint files and returns
    /// a summary of each one: (FilePath, Url, ChapterCount).
    /// Files that cannot be read or have no chapters are skipped.
    /// </summary>
    public static List<(string FilePath, string Url, int Count)> ListAllCheckpoints(string cacheDir) =>
        ListAllCheckpointSummaries(cacheDir)
            .Select(s => (s.FilePath, s.Url, s.Count))
            .ToList();
}
