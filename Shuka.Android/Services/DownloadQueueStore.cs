using System.Text.Json;
using Shuka.Core;

namespace Shuka.Android.Services;

/// <summary>
/// Persists and restores the download queue (<c>downloads.json</c> inside the app data
/// directory), mirroring snapshots to any external download folders as a backup. Handles
/// the debounced write, the legacy/external-backup restore paths, and the fallback that
/// rebuilds the list from history when the queue file is missing. Extracted from
/// <see cref="DownloadManager"/> so queue processing and queue persistence can be reasoned
/// about independently.
/// </summary>
internal static class DownloadQueueStore
{
    private static readonly SemaphoreSlim _saveLock = new(1, 1);
    // 0/1 debounce flag, only ever touched via Interlocked (see SaveAsync).
    private static int _savePending;

    /// <summary>
    /// Serializes and writes the queue, debounced to avoid rapid-fire writes on frequent
    /// property updates. The snapshot is produced by <paramref name="snapshot"/> on the
    /// caller's thread — <see cref="DownloadManager"/> supplies it from the UI thread so the
    /// UI-owned collection is not enumerated off-thread.
    /// </summary>
    public static async Task SaveAsync(Func<Task<IReadOnlyList<DownloadItem>>> snapshot, bool includeExternalBackup)
    {
        // Atomic check-and-set: a plain `if (_savePending) return; _savePending = true;` lets
        // concurrent callers all slip through and schedule redundant writes.
        if (Interlocked.CompareExchange(ref _savePending, 1, 0) != 0) return;
        // Debounce to avoid rapid-fire writes on frequent property updates
        await Task.Delay(500);
        Interlocked.Exchange(ref _savePending, 0);

        await _saveLock.WaitAsync();
        try
        {
            var list = await snapshot();
            string json = JsonSerializer.Serialize(list);
            string path = Path.Combine(FileSystem.AppDataDirectory, "downloads.json");
            // Atomic write: stage to a sibling .tmp file and move it into place, so a crash
            // mid-write cannot leave a truncated/corrupt queue behind.
            string tmpPath = path + ".tmp";
            await File.WriteAllTextAsync(tmpPath, json);
            File.Move(tmpPath, path, overwrite: true);

            // Mirror to external directories ONLY on milestone events (completion, add/remove)
            // to avoid continuous disk I/O thrashing during active chapter downloads.
            if (includeExternalBackup)
            {
                try
                {
                    foreach (string extDir in HistoryService.GetExternalBackupDirs())
                    {
                        try
                        {
                            string backupPath = Path.Combine(extDir, ".shuka_downloads_backup.json");
                            if (list.Count > 0)
                                await File.WriteAllTextAsync(backupPath, json);
                            else if (File.Exists(backupPath))
                                File.Delete(backupPath);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }
        catch { }
        finally { _saveLock.Release(); }
    }

    /// <summary>
    /// Loads the persisted queue. Falls back to the newest external backup when the app-data
    /// file is missing, and — if still empty — rebuilds completed items from history so the
    /// downloads list stays populated after a clean install or update.
    /// </summary>
    public static async Task<List<DownloadItem>> LoadItemsAsync()
    {
        string path = Path.Combine(FileSystem.AppDataDirectory, "downloads.json");
        string? json = null;
        if (File.Exists(path))
        {
            json = await File.ReadAllTextAsync(path);
        }
        else
        {
            // Restore from external backup across any known download directory (custom or default)
            foreach (string extDir in HistoryService.GetExternalBackupDirs())
            {
                try
                {
                    string backupPath = Path.Combine(extDir, ".shuka_downloads_backup.json");
                    if (File.Exists(backupPath))
                    {
                        json = await File.ReadAllTextAsync(backupPath);
                        if (!string.IsNullOrWhiteSpace(json))
                        {
                            await File.WriteAllTextAsync(path, json);
                            break;
                        }
                    }
                }
                catch { }
            }
        }

        List<DownloadItem>? list = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try { list = JsonSerializer.Deserialize<List<DownloadItem>>(json); } catch { }
        }

        // Wait for history before reconciling — otherwise we cannot match URL → EPUB path.
        await HistoryService.Instance.LoadedTask;

        // If downloads queue is still empty, populate completed items from history so
        // the downloads list stays populated after clean installs / updates
        if (list == null || list.Count == 0)
        {
            list = new List<DownloadItem>();
            foreach (var h in HistoryService.Instance.Entries)
            {
                list.Add(new DownloadItem
                {
                    Id = h.Id,
                    Title = h.Title,
                    Author = h.Author,
                    Url = h.Url,
                    CoverUrl = h.CoverUrl ?? "",
                    Chapters = h.ChapterLimit,
                    ChapterFrom = h.ChapterFrom,
                    TotalChapters = h.ChapterCount,
                    Translate = BookService.ShouldTranslate(h.Url, h.Translate),
                    EpubPath = h.EpubPath,
                    Status = DownloadStatus.Completed,
                    StatusText = "Done",
                    Progress = 1.0,
                    EnqueuedAt = h.CompletedAt
                });
            }
        }

        return list;
    }
}
