using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Services;

/// <summary>
/// Persists completed downloads as history entries.
/// Covers are downloaded and cached locally so they display offline.
/// </summary>
public class HistoryService
{
    private const string PrefKeyDefaultTags = "history_default_tags_json";
    private static readonly string[] InitialDefaultTags =
        { "Reading", "Completed", "Favorite", "To Read", "Archived" };
    private static readonly Dictionary<string, ImageSource?> _coverImageCache = new();
    private static readonly object _coverImageLock = new();

    // Keep Instance after all static fields used during construction (e.g. InitialDefaultTags)
    // so C# static field initialization order never passes null into HistoryService().
    public static readonly HistoryService Instance = new();

    public ObservableCollectionEx<HistoryEntry> Entries { get; } = new();

    // Covers are stored at full resolution (often 100 KB – 1 MB) and MAUI decodes the bitmap on
    // every cell bind. A 4-column grid realizes far more cells per screen than the list, so those
    // full-size decodes stall scrolling. We keep small RGB565 downsampled thumbnails next to the
    // originals and bind those; the full-size file is only used if no thumbnail exists yet.
    private const int CoverThumbnailMaxEdge = 240;

    // The directory is keyed by the target size so changing CoverThumbnailMaxEdge transparently
    // regenerates thumbnails at the new size instead of reusing stale, larger ones.
    private static string CoversThumbnailDir =>
        Path.Combine(FileSystem.AppDataDirectory, $"covers_thumbs_{CoverThumbnailMaxEdge}");

    /// <summary>
    /// Returns a cached ImageSource for the local cover path, or null if unavailable.
    /// Caches the existence check per original path so recycled CollectionView cells never
    /// run synchronous File.Exists() calls on the UI thread during scrolling.
    /// </summary>
    public static ImageSource? TryGetCoverImageSource(string? localPath)
    {
        if (string.IsNullOrWhiteSpace(localPath))
            return null;

        lock (_coverImageLock)
        {
            if (_coverImageCache.TryGetValue(localPath, out var cached))
                return cached;
        }

        string path = ThumbnailPathFor(localPath);
        if (!File.Exists(path))
            path = File.Exists(localPath) ? localPath : "";

        ImageSource? source = string.IsNullOrEmpty(path) ? null : ImageSource.FromFile(path);

        lock (_coverImageLock)
        {
            _coverImageCache[localPath] = source;
        }

        return source;
    }

    /// <summary>
    /// Returns a cached ImageSource for the local cover path, or the default cover. Prefers the
    /// downsampled thumbnail when one has been generated.
    /// </summary>
    public static ImageSource GetCoverImageSource(string? localPath)
        => TryGetCoverImageSource(localPath) ?? ImageSource.FromFile("lily.png");

    /// <summary>
    /// Pre-resolves <see cref="TryGetCoverImageSource"/> lookups off the UI thread so recycled
    /// CollectionView cells hit the in-memory cache instead of running File.Exists() during scroll.
    /// </summary>
    public static Task WarmCoverLookupCacheAsync(IEnumerable<string?> coverPaths)
        => Task.Run(() =>
        {
            foreach (string? coverPath in coverPaths)
            {
                try { TryGetCoverImageSource(coverPath); }
                catch { }
            }
        });

    /// <summary>
    /// Generates any missing cover thumbnails off the UI thread so grid cells bind small bitmaps.
    /// Returns the original cover paths for which a new thumbnail was generated.
    /// Safe to call repeatedly — existing thumbnails are skipped.
    /// </summary>
    public static Task<IReadOnlyList<string>> WarmCoverThumbnailsAsync(IEnumerable<string?> coverPaths)
        => Task.Run<IReadOnlyList<string>>(() =>
        {
            var generated = new List<string>();
            foreach (string? coverPath in coverPaths)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(coverPath) && EnsureCoverThumbnail(coverPath))
                        generated.Add(coverPath);
                }
                catch { /* best effort — fall back to the original cover */ }
            }
            return generated;
        });

    private static bool EnsureCoverThumbnail(string? coverPath)
    {
        if (string.IsNullOrWhiteSpace(coverPath) || !File.Exists(coverPath))
            return false;

        string thumbnailPath = ThumbnailPathFor(coverPath);
        if (File.Exists(thumbnailPath))
            return false;

        // First pass reads only the dimensions so we can pick a power-of-two downsample factor.
        var bounds = new global::Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        global::Android.Graphics.BitmapFactory.DecodeFile(coverPath, bounds);
        int width  = bounds.OutWidth;
        int height = bounds.OutHeight;
        if (width <= 0 || height <= 0)
            return false;

        // Coarse power-of-two downsample first — cheap, and it avoids ever decoding the full-size
        // bitmap for large covers.
        int sample = 1;
        int longestEdge = Math.Max(width, height);
        while (longestEdge / (sample * 2) >= CoverThumbnailMaxEdge)
            sample *= 2;

        var options = new global::Android.Graphics.BitmapFactory.Options
        {
            InSampleSize = sample,
            InPreferredConfig = global::Android.Graphics.Bitmap.Config.Rgb565,
        };
        using var decoded = global::Android.Graphics.BitmapFactory.DecodeFile(coverPath, options);
        if (decoded == null)
            return false;

        // Then scale the remainder precisely. InSampleSize can only halve, so it typically leaves
        // the bitmap well above the target edge (a 400×600 cover decodes at full size, sample 1),
        // which is what makes 4-column grid cells upload oversized textures.
        int decodedLongest = Math.Max(decoded.Width, decoded.Height);
        using global::Android.Graphics.Bitmap? scaled = decodedLongest > CoverThumbnailMaxEdge
            ? global::Android.Graphics.Bitmap.CreateScaledBitmap(
                decoded,
                Math.Max(1, (int)Math.Round(decoded.Width  * (double)CoverThumbnailMaxEdge / decodedLongest)),
                Math.Max(1, (int)Math.Round(decoded.Height * (double)CoverThumbnailMaxEdge / decodedLongest)),
                filter: true)
            : null;

        global::Android.Graphics.Bitmap bitmap = scaled ?? decoded;

        Directory.CreateDirectory(CoversThumbnailDir);

        // Write to a temp file first so GetCoverImageSource never observes a half-written image.
        string tempPath = $"{thumbnailPath}.{Guid.NewGuid():N}.tmp";
        using (var stream = File.Create(tempPath))
            bitmap.Compress(global::Android.Graphics.Bitmap.CompressFormat.Jpeg!, 78, stream);

        File.Move(tempPath, thumbnailPath, overwrite: true);

        // Swap the cached ImageSource to the newly generated thumbnail.
        var thumbSource = ImageSource.FromFile(thumbnailPath);
        lock (_coverImageLock)
        {
            _coverImageCache[coverPath] = thumbSource;
        }

        return true;
    }

    private static string ThumbnailPathFor(string coverPath)
        => Path.Combine(CoversThumbnailDir, Path.GetFileName(coverPath) + ".jpg");

    private static bool IsEpubAccessible(string? path)
    {
        return Shuka.Android.Platforms.Android.EpubOpener.IsAccessible(path);
    }

    private static string HistoryFile =>
        Path.Combine(FileSystem.AppDataDirectory, "history.json");

    private static string DismissedFile =>
        Path.Combine(FileSystem.AppDataDirectory, "history_dismissed.json");

    private const string ExternalDismissedBackupFileName = ".shuka_history_dismissed_backup.json";

    private static string CoversDir =>
        Path.Combine(FileSystem.AppDataDirectory, "covers");

    private sealed class DismissedHistoryState
    {
        public List<string> Urls { get; set; } = new();
        public List<string> Paths { get; set; } = new();
        public bool ClearedAll { get; set; }
    }

    private readonly HashSet<string> _dismissedUrls  = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dismissedPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool _clearedAll;
    private readonly object _dismissedMemLock = new();
    private readonly SemaphoreSlim _dismissedSaveLock = new(1, 1);

    /// <summary>
    /// Returns the single dedicated folder for external backup JSONs
    /// (<c>Android/data/com.seizue.shuka/files/backups</c> on Android), creating it if needed.
    /// </summary>
    public static string? GetExternalBackupDir()
    {
#if ANDROID
        try
        {
            var extRoot = global::Android.App.Application.Context.GetExternalFilesDir(null);
            if (extRoot != null && !string.IsNullOrWhiteSpace(extRoot.AbsolutePath))
            {
                string dir = Path.Combine(extRoot.AbsolutePath, "backups");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
        catch { }
#endif
        return null;
    }

    /// <summary>
    /// Returns directories to search when restoring an external backup: the dedicated
    /// <see cref="GetExternalBackupDir"/> first, followed by any existing legacy download
    /// directories from earlier app versions (without creating missing folders).
    /// </summary>
    public static IEnumerable<string> GetExternalBackupSearchDirs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? primary = GetExternalBackupDir();
        if (!string.IsNullOrWhiteSpace(primary) && seen.Add(primary))
            yield return primary;

#if ANDROID
        List<string> legacyDirs;
        try
        {
            legacyDirs = Shuka.Android.Platforms.Android.EpubOpener.EnumerateDownloadDirectories().ToList();
        }
        catch
        {
            yield break;
        }

        foreach (string dir in legacyDirs)
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && seen.Add(dir))
                yield return dir;
        }
#endif
    }

    /// <summary>
    /// Atomically writes or removes a backup JSON file inside the single dedicated
    /// <see cref="GetExternalBackupDir"/> folder.
    /// </summary>
    internal static async Task SaveExternalBackupFileAsync(string fileName, string json, bool hasData)
    {
        try
        {
            if (GetExternalBackupDir() is not { } dir) return;
            string backupPath = Path.Combine(dir, fileName);
            if (hasData)
            {
                string tmpBackup = backupPath + ".tmp";
                await File.WriteAllTextAsync(tmpBackup, json);
                File.Move(tmpBackup, backupPath, overwrite: true);
            }
            else if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }
        }
        catch { }
    }

    /// <summary>
    /// Searches <see cref="GetExternalBackupSearchDirs"/> for <paramref name="backupFileName"/>
    /// and, when found, atomically restores it to <paramref name="targetPath"/>.
    /// </summary>
    internal static string? TryRestoreExternalBackup(string backupFileName, string targetPath)
    {
        foreach (string dir in GetExternalBackupSearchDirs())
        {
            try
            {
                string backupPath = Path.Combine(dir, backupFileName);
                if (!File.Exists(backupPath)) continue;

                string json = File.ReadAllText(backupPath);
                if (string.IsNullOrWhiteSpace(json)) continue;

                string tmpPath = targetPath + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, targetPath, overwrite: true);
                return json;
            }
            catch { }
        }
        return null;
    }

    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private readonly TaskCompletionSource _loadedTcs = new();

    /// <summary>Awaitable task that completes once history has been loaded from disk.</summary>
    public Task LoadedTask => _loadedTcs.Task;

    private readonly object _defaultTagsLock = new();
    private List<string> _defaultTags = new();

    private HistoryService()
    {
        LoadDefaultTags();
        _ = LoadAsync();
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public static bool Matches(
        string? urlA, int fromA, int limitA, bool translateA,
        string? urlB, int fromB, int limitB, bool translateB)
    {
        if (string.IsNullOrWhiteSpace(urlA) || string.IsNullOrWhiteSpace(urlB))
            return false;
        if (!string.Equals(urlA.Trim(), urlB.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;

        int normFromA = fromA <= 1 ? 0 : fromA;
        int normFromB = fromB <= 1 ? 0 : fromB;
        return normFromA == normFromB
            && Math.Max(0, limitA) == Math.Max(0, limitB)
            && BookService.ShouldTranslate(urlA, translateA) == BookService.ShouldTranslate(urlB, translateB);
    }

    public HistoryEntry? FindMatching(string? url, int chapters = 0, int chapterFrom = 0, bool translate = true)
    {
        // Snapshot the UI-bound collection on the main thread — enumerating it from a
        // background thread (e.g. LoadQueueAsync) can race a user delete and throw
        // InvalidOperationException: Collection was modified.
        var snapshot = MainThread.IsMainThread
            ? Entries.ToList()
            : MainThread.InvokeOnMainThreadAsync(() => Entries.ToList()).GetAwaiter().GetResult();

        return snapshot.FirstOrDefault(e =>
            Matches(e.Url, e.ChapterFrom, e.ChapterLimit, e.Translate,
                    url, chapterFrom, chapters, translate));
    }

    /// <summary>
    /// Called when a download completes. Saves the entry and caches the cover.
    /// If an entry for the same URL, range, and translation mode already exists it is
    /// updated in-place rather than inserting a duplicate.
    /// </summary>
    public async Task AddAsync(DownloadItem item)
    {
        if (item.Status != DownloadStatus.Completed) return;

        await UnDismissAsync(item.Url, item.EpubPath);

        int normFrom = item.ChapterFrom <= 1 ? 0 : item.ChapterFrom;
        int normLimit = Math.Max(0, item.Chapters);
        bool effTranslate = BookService.ShouldTranslate(item.Url, item.Translate);

        var existing = FindMatching(item.Url, normLimit, normFrom, effTranslate);

        if (existing != null)
        {
            // Update existing entry with latest details, path, and completion timestamp
            System.Diagnostics.Debug.WriteLine(
                $"[HistoryService] Updating existing entry for '{existing.Title}' (path: {item.EpubPath})");

            // The entry already lives in the UI-bound Entries collection, so every mutation must
            // run on the main thread — otherwise PropertyChanged fires from a background thread
            // while the CollectionView enumerates the list (stale UI / InvalidOperationException).
            // Do the I/O-bound work (cover caching/extraction, file-existence checks) off the UI
            // thread first, then apply all mutations and the reorder in one main-thread block.
            bool refreshCover = string.IsNullOrWhiteSpace(existing.CoverLocalPath)
                || !File.Exists(existing.CoverLocalPath);
            string? newCoverLocalPath = existing.CoverLocalPath;
            if (refreshCover)
            {
                string? coverToUse = !string.IsNullOrWhiteSpace(item.CoverUrl) ? item.CoverUrl : existing.CoverUrl;
                if (!string.IsNullOrWhiteSpace(coverToUse))
                    newCoverLocalPath = await CacheCoverAsync(existing.Id, coverToUse);

                if (string.IsNullOrWhiteSpace(newCoverLocalPath) || !File.Exists(newCoverLocalPath))
                    newCoverLocalPath = TryExtractCoverFromEpub(item.EpubPath, existing.Id);
            }

            bool fileAvailable  = IsEpubAccessible(item.EpubPath);
            bool coverAvailable = !string.IsNullOrWhiteSpace(newCoverLocalPath) && File.Exists(newCoverLocalPath);

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                existing.Title           = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : existing.Title;
                existing.Author          = !string.IsNullOrWhiteSpace(item.Author) ? item.Author : existing.Author;
                existing.EpubPath        = item.EpubPath;
                existing.ChapterCount    = item.TotalChapters > 0 ? item.TotalChapters : (item.Chapters > 0 ? item.Chapters : existing.ChapterCount);
                existing.ChapterFrom     = normFrom;
                existing.ChapterLimit    = normLimit;
                existing.Translate       = effTranslate;
                existing.CompletedAt     = DateTime.Now;
                existing.IsFileAvailable = fileAvailable;

                if (refreshCover)
                {
                    existing.CoverLocalPath   = newCoverLocalPath;
                    existing.IsCoverAvailable = coverAvailable;
                }

                // Move updated entry to the front of the list so it appears first in history
                int currentIndex = Entries.IndexOf(existing);
                if (currentIndex > 0)
                {
                    Entries.Move(currentIndex, 0);
                }
                else if (currentIndex < 0)
                {
                    Entries.Insert(0, existing);
                }
                else
                {
                    // Item was already at index 0, but trigger a collection reset or re-sort so UI refreshes cards
                    Entries.RemoveAt(0);
                    Entries.Insert(0, existing);
                }
            });

            await SaveAsync();
            return;
        }

        var entry = new HistoryEntry
        {
            Id           = item.Id,
            Title        = item.Title,
            Author       = item.Author,
            Url          = item.Url,
            EpubPath     = item.EpubPath,
            CoverUrl     = string.IsNullOrWhiteSpace(item.CoverUrl) ? null : item.CoverUrl,
            ChapterCount = item.TotalChapters > 0 ? item.TotalChapters : item.Chapters,
            ChapterFrom  = normFrom,
            ChapterLimit = normLimit,
            Translate    = effTranslate,
            CompletedAt  = DateTime.Now,
        };

        // Cache cover image locally
        if (!string.IsNullOrWhiteSpace(entry.CoverUrl))
            entry.CoverLocalPath = await CacheCoverAsync(entry.Id, entry.CoverUrl);

        // Fallback: extract cover image directly from the generated EPUB if network cache was skipped or failed
        if (string.IsNullOrWhiteSpace(entry.CoverLocalPath) || !File.Exists(entry.CoverLocalPath))
            entry.CoverLocalPath = TryExtractCoverFromEpub(entry.EpubPath, entry.Id);

        entry.IsFileAvailable  = IsEpubAccessible(entry.EpubPath);
        entry.IsCoverAvailable = !string.IsNullOrWhiteSpace(entry.CoverLocalPath) && File.Exists(entry.CoverLocalPath);

        await MainThread.InvokeOnMainThreadAsync(() => Entries.Insert(0, entry));
        await SaveAsync();
    }

    /// <summary>Remove a single entry and delete its cached cover (and optionally its EPUB file).</summary>
    public Task<int> RemoveAsync(
        HistoryEntry entry,
        bool deleteEpub = false,
        IReadOnlyDictionary<Guid, string?>? resolvedPaths = null)
    {
        return RemoveRangeAsync([entry], deleteEpub, resolvedPaths);
    }

    /// <summary>Remove multiple entries in one collection update and delete their cached covers (and optionally EPUB files).</summary>
    public async Task<int> RemoveRangeAsync(
        IEnumerable<HistoryEntry> entries,
        bool deleteEpub = false,
        IReadOnlyDictionary<Guid, string?>? resolvedPaths = null)
    {
        var toRemove = entries?.Where(e => e != null).ToList();
        if (toRemove == null || toRemove.Count == 0) return 0;

        await MainThread.InvokeOnMainThreadAsync(() => Entries.RemoveRange(toRemove));

        RecordDismissed(toRemove, clearedAll: false);

        int failedEpubDeletes = await Task.Run(() =>
            DeleteEntryAssets(toRemove, deleteEpub, resolvedPaths));

        await SaveDismissedAsync();
        await SaveAsync();
        return failedEpubDeletes;
    }

    /// <summary>Clear all history entries and cached covers (and optionally EPUB files).</summary>
    public async Task<int> ClearAllAsync(
        bool deleteEpub = false,
        IReadOnlyDictionary<Guid, string?>? resolvedPaths = null)
    {
        var entries = Entries.ToList();
        await MainThread.InvokeOnMainThreadAsync(() => Entries.Clear());

        RecordDismissed(entries, clearedAll: true);

        lock (_coverImageLock)
        {
            _coverImageCache.Clear();
        }

        int failedEpubDeletes = await Task.Run(() =>
            DeleteEntryAssets(entries, deleteEpub, resolvedPaths));

        await SaveDismissedAsync();
        await SaveAsync();
        return failedEpubDeletes;
    }

    private static int DeleteEntryAssets(
        IEnumerable<HistoryEntry> entries,
        bool deleteEpub,
        IReadOnlyDictionary<Guid, string?>? resolvedPaths)
    {
        int failedEpubDeletes = 0;

        foreach (var entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.CoverLocalPath))
            {
                lock (_coverImageLock)
                {
                    _coverImageCache.Remove(entry.CoverLocalPath);
                }

                if (File.Exists(entry.CoverLocalPath))
                {
                    try { File.Delete(entry.CoverLocalPath); } catch { }
                }
            }

            if (deleteEpub)
            {
                string? resolved = null;
                resolvedPaths?.TryGetValue(entry.Id, out resolved);
                resolved ??= Shuka.Android.Platforms.Android.EpubOpener.ResolveAccessiblePath(
                    entry.EpubPath, entry.Title, entry.Url);

                if (!string.IsNullOrWhiteSpace(resolved) || !string.IsNullOrWhiteSpace(entry.EpubPath))
                {
                    if (!Shuka.Android.Platforms.Android.EpubOpener.DeleteFile(entry.EpubPath, resolved))
                        failedEpubDeletes++;
                }
            }
        }

        return failedEpubDeletes;
    }

    /// <summary>
    /// True if the user previously deleted or cleared this novel from History.
    /// Used on startup so completed items in Downloads are not re-added to History.
    /// </summary>
    public bool IsDismissed(string? url, string? epubPath = null)
    {
        lock (_dismissedMemLock)
        {
            if (!string.IsNullOrWhiteSpace(url) && _dismissedUrls.Contains(url.Trim()))
                return true;

            if (!string.IsNullOrWhiteSpace(epubPath))
            {
                string trimmedPath = epubPath.Trim();
                if (_dismissedPaths.Contains(trimmedPath))
                    return true;

                try
                {
                    string fsPath = Shuka.Android.Platforms.Android.EpubOpener.PreferFilesystemPath(trimmedPath);
                    if (!string.IsNullOrWhiteSpace(fsPath) && _dismissedPaths.Contains(fsPath.Trim()))
                        return true;
                }
                catch { }
            }

            return false;
        }
    }

    /// <summary>Clears dismissal state for a restored or re-downloaded novel.</summary>
    public async Task UnDismissAsync(string? url, string? epubPath = null)
    {
        bool changed = RemoveFromDismissedSet(url, epubPath);
        if (changed)
            await SaveDismissedAsync();
    }

    /// <summary>Clears dismissal state for a batch of restored history entries.</summary>
    public async Task UnDismissRangeAsync(IEnumerable<HistoryEntry> entries)
    {
        if (entries == null) return;
        bool changed = false;
        foreach (var entry in entries)
        {
            if (RemoveFromDismissedSet(entry.Url, entry.EpubPath))
                changed = true;
        }
        if (changed)
            await SaveDismissedAsync();
    }

    private void RecordDismissed(IEnumerable<HistoryEntry> entries, bool clearedAll)
    {
        lock (_dismissedMemLock)
        {
            if (clearedAll)
                _clearedAll = true;

            foreach (var entry in entries)
            {
                if (!string.IsNullOrWhiteSpace(entry.Url))
                    _dismissedUrls.Add(entry.Url.Trim());

                if (!string.IsNullOrWhiteSpace(entry.EpubPath))
                {
                    string trimmed = entry.EpubPath.Trim();
                    _dismissedPaths.Add(trimmed);
                    try
                    {
                        string fsPath = Shuka.Android.Platforms.Android.EpubOpener.PreferFilesystemPath(trimmed);
                        if (!string.IsNullOrWhiteSpace(fsPath))
                            _dismissedPaths.Add(fsPath.Trim());
                    }
                    catch { }
                }
            }
        }
    }

    private bool RemoveFromDismissedSet(string? url, string? epubPath)
    {
        bool changed = false;
        lock (_dismissedMemLock)
        {
            if (_clearedAll)
            {
                _clearedAll = false;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(url) && _dismissedUrls.Remove(url.Trim()))
                changed = true;

            if (!string.IsNullOrWhiteSpace(epubPath))
            {
                string trimmed = epubPath.Trim();
                if (_dismissedPaths.Remove(trimmed))
                    changed = true;
                try
                {
                    string fsPath = Shuka.Android.Platforms.Android.EpubOpener.PreferFilesystemPath(trimmed);
                    if (!string.IsNullOrWhiteSpace(fsPath) && _dismissedPaths.Remove(fsPath.Trim()))
                        changed = true;
                }
                catch { }
            }
        }
        return changed;
    }

    private async Task LoadDismissedAsync()
    {
        try
        {
            // Filesystem work runs off the UI thread: enumerating the external backup dirs goes
            // through Android's FUSE layer and can block for seconds while MediaProvider rescans.
            var state = await Task.Run(() =>
            {
                string? json = null;
                if (File.Exists(DismissedFile))
                {
                    json = File.ReadAllText(DismissedFile);
                }
                else
                {
                    json = TryRestoreExternalBackup(ExternalDismissedBackupFileName, DismissedFile);
                }

                if (string.IsNullOrWhiteSpace(json)) return null;
                try { return JsonSerializer.Deserialize<DismissedHistoryState>(json); } catch { return null; }
            });

            if (state == null) return;

            lock (_dismissedMemLock)
            {
                _clearedAll = state.ClearedAll;
                foreach (var url in state.Urls)
                {
                    if (!string.IsNullOrWhiteSpace(url))
                        _dismissedUrls.Add(url.Trim());
                }
                foreach (var path in state.Paths)
                {
                    if (!string.IsNullOrWhiteSpace(path))
                        _dismissedPaths.Add(path.Trim());
                }
            }
        }
        catch { }
    }

    private async Task SaveDismissedAsync()
    {
        await _dismissedSaveLock.WaitAsync();
        try
        {
            DismissedHistoryState state;
            lock (_dismissedMemLock)
            {
                state = new DismissedHistoryState
                {
                    Urls       = _dismissedUrls.ToList(),
                    Paths      = _dismissedPaths.ToList(),
                    ClearedAll = _clearedAll,
                };
            }

            bool hasData = state.ClearedAll || state.Urls.Count > 0 || state.Paths.Count > 0;
            string json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = false });

            if (hasData)
            {
                string tmpPath = DismissedFile + ".tmp";
                await File.WriteAllTextAsync(tmpPath, json);
                File.Move(tmpPath, DismissedFile, overwrite: true);
            }
            else if (File.Exists(DismissedFile))
            {
                File.Delete(DismissedFile);
            }

            await SaveExternalBackupFileAsync(ExternalDismissedBackupFileName, json, hasData);
        }
        catch { }
        finally { _dismissedSaveLock.Release(); }
    }

    // ── Persistence ───────────────────────────────────────────────────────────

    private async Task LoadAsync()
    {
        try
        {
            await LoadDismissedAsync();

            // Everything here reads/writes external storage: history.json, the external backups,
            // directory enumeration, File.Exists and EPUB ZIP reads all go through Android's FUSE
            // layer, which blocks for many seconds while MediaProvider rescans the same folders.
            // LoadAsync is first invoked on the UI thread (HistoryService is touched from App()'s
            // constructor), so run the whole load on a background thread to avoid stalling the UI
            // thread and triggering an ANR.
            var (list, needsSave) = await Task.Run(() =>
            {
                Directory.CreateDirectory(CoversDir);

                bool historyFileExisted = File.Exists(HistoryFile);
                string? json = null;
                if (historyFileExisted)
                {
                    json = File.ReadAllText(HistoryFile);
                }
                else if (!_clearedAll)
                {
                    // Restore from the dedicated backup folder (or legacy download directories from older versions)
                    json = TryRestoreExternalBackup(".shuka_history_backup.json", HistoryFile);
                }

                List<HistoryEntry>? loaded = null;
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try { loaded = JsonSerializer.Deserialize<List<HistoryEntry>>(json); } catch { }
                }

                bool changed = false;

                // Fallback: On a true fresh install (no history.json yet and not cleared by user),
                // scan download directories for existing EPUBs to auto-reconstruct history.
                if (!historyFileExisted && !_clearedAll && (loaded == null || loaded.Count == 0))
                {
                    loaded = ReconstructHistoryFromEpubFiles()
                        .Where(e => !IsDismissed(e.Url, e.EpubPath))
                        .ToList();
                    if (loaded.Count > 0)
                        changed = true;
                }

                if (loaded == null || loaded.Count == 0)
                    return ((List<HistoryEntry>?)null, changed);

                // ── Fast pass: set file/cover availability (no ZIP reads) ──────────
                foreach (var entry in loaded)
                {
                    string? resolved = Shuka.Android.Platforms.Android.EpubOpener
                        .ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url);
                    if (resolved != null)
                    {
                        if (entry.EpubPath != resolved)
                        {
                            entry.EpubPath = resolved;
                            changed = true;
                        }
                        entry.IsFileAvailable = true;
                    }
                    else
                    {
                        entry.IsFileAvailable = false;
                    }
                    entry.Tags ??= new List<string>();
                    entry.IsCoverAvailable = !string.IsNullOrWhiteSpace(entry.CoverLocalPath)
                        && File.Exists(entry.CoverLocalPath);
                }

                return (loaded, changed);
            });

            if (list == null || list.Count == 0)
            {
                _loadedTcs.TrySetResult();
                return;
            }

            // ── Populate collection then signal — RunAsync can now proceed ─────
            await MainThread.InvokeOnMainThreadAsync(() => Entries.AddRange(list));
            _loadedTcs.TrySetResult(); // signal BEFORE slow chapter migration

            // ── Slow pass: count chapters & extract missing covers from EPUB (migration) ─
            // Runs off the UI thread too — each pass opens the EPUB ZIP from external storage.
            // Only the new values are computed here; the mutations are applied on the main thread
            // below because these entries now live in the UI-bound Entries collection.
            var updates = await Task.Run(() =>
            {
                var results = new List<(HistoryEntry Entry, int ChapterCount, string? CoverPath)>();
                foreach (var entry in list)
                {
                    int chapterCount = 0;
                    if (entry.ChapterCount == 0)
                    {
                        int count = TryCountChaptersFromEpub(entry.EpubPath);
                        if (count > 0)
                            chapterCount = count;
                    }

                    string? coverPath = null;
                    if (!entry.IsCoverAvailable || string.IsNullOrWhiteSpace(entry.CoverLocalPath) || !File.Exists(entry.CoverLocalPath))
                    {
                        string? extracted = TryExtractCoverFromEpub(entry.EpubPath, entry.Id);
                        if (!string.IsNullOrWhiteSpace(extracted) && File.Exists(extracted))
                            coverPath = extracted;
                    }

                    if (chapterCount > 0 || coverPath != null)
                        results.Add((entry, chapterCount, coverPath));
                }
                return results;
            });

            bool slowNeedsSave = updates.Count > 0;
            if (slowNeedsSave)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    foreach (var (entry, chapterCount, coverPath) in updates)
                    {
                        if (chapterCount > 0)
                            entry.ChapterCount = chapterCount;
                        if (coverPath != null)
                        {
                            entry.CoverLocalPath   = coverPath;
                            entry.IsCoverAvailable = true;
                        }
                    }
                });
            }

            if (needsSave || slowNeedsSave)
                await SaveAsync();
        }
        catch { /* corrupt file — start fresh */ }
        finally
        {
            // Safety net: ensure signal is always fired even on exception.
            _loadedTcs.TrySetResult();
        }
    }

    /// <summary>
    /// Opens the EPUB zip and counts chapter spine items from content.opf.
    /// The spine contains: cover, titlepage, ch1, ch2, ... chN.
    /// Returns 0 if the file can't be read.
    /// </summary>
    private static int TryCountChaptersFromEpub(string? epubPath)
    {
        if (string.IsNullOrWhiteSpace(epubPath)) return 0;

        try
        {
            Stream? stream = null;
            if (epubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                var ctx = global::Android.App.Application.Context;
                var uri = global::Android.Net.Uri.Parse(epubPath);
                if (uri == null) return 0;
                stream = ctx.ContentResolver?.OpenInputStream(uri);
            }
            else
            {
                if (!File.Exists(epubPath)) return 0;
                stream = File.OpenRead(epubPath);
            }

            if (stream == null) return 0;

            using (stream)
            {
                using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
                var opf = archive.GetEntry("OEBPS/content.opf");
                if (opf == null) return 0;

                using var reader = new StreamReader(opf.Open());
                string content = reader.ReadToEnd();

                // Count <itemref idref="chN"/> entries — each chapter has id="chN"
                int count = System.Text.RegularExpressions.Regex.Matches(
                    content,
                    @"<itemref\s+idref=""ch\d+""",
                    System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Count;

                return count;
            }
        }
        catch { return 0; }
    }

    public async Task SaveAsync()
    {
        await _saveLock.WaitAsync();
        try
        {
            // Entries is an ObservableCollection owned by the UI thread — snapshot it there
            // to avoid "Collection was modified" when the UI mutates it mid-enumeration.
            var list = MainThread.IsMainThread
                ? Entries.ToList()
                : await MainThread.InvokeOnMainThreadAsync(() => Entries.ToList());
            string json = JsonSerializer.Serialize(list,
                new JsonSerializerOptions { WriteIndented = false });

            // All file I/O runs off the UI thread so primary and backup writes stay off the main thread.
            await Task.Run(async () =>
            {
                string tmpHistory = HistoryFile + ".tmp";
                await File.WriteAllTextAsync(tmpHistory, json);
                File.Move(tmpHistory, HistoryFile, overwrite: true);

                // Mirror backup into the single dedicated app external backup folder
                await SaveExternalBackupFileAsync(".shuka_history_backup.json", json, list.Count > 0);
            });
        }
        catch { }
        finally { _saveLock.Release(); }
    }

    /// <summary>
    /// If history was wiped (e.g. clean install or uninstall), scans all known EPUB
    /// download folders and automatically reconstructs history records from existing EPUB files.
    /// </summary>
    private static List<HistoryEntry> ReconstructHistoryFromEpubFiles()
    {
        var recovered = new List<HistoryEntry>();
        try
        {
            foreach (string dir in Shuka.Android.Platforms.Android.EpubOpener.EnumerateDownloadDirectories())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.EnumerateFiles(dir, "*.epub"))
                {
                    try
                    {
                        string fileName = Path.GetFileNameWithoutExtension(file);
                        if (fileName.StartsWith("_sample_", StringComparison.OrdinalIgnoreCase)) continue;

                        string title = fileName.Replace('_', ' ');
                        string author = "Unknown";
                        int chapterCount = TryCountChaptersFromEpub(file);

                        // Try extracting OPF title/creator from the EPUB package
                        try
                        {
                            using var stream = File.OpenRead(file);
                            using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
                            var opf = archive.GetEntry("OEBPS/content.opf");
                            if (opf != null)
                            {
                                using var reader = new StreamReader(opf.Open());
                                string opfText = reader.ReadToEnd();
                                var tMatch = System.Text.RegularExpressions.Regex.Match(opfText, @"<dc:title[^>]*>(.*?)</dc:title>", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                                if (tMatch.Success && !string.IsNullOrWhiteSpace(tMatch.Groups[1].Value))
                                    title = System.Net.WebUtility.HtmlDecode(tMatch.Groups[1].Value.Trim());

                                var aMatch = System.Text.RegularExpressions.Regex.Match(opfText, @"<dc:creator[^>]*>(.*?)</dc:creator>", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                                if (aMatch.Success && !string.IsNullOrWhiteSpace(aMatch.Groups[1].Value))
                                    author = System.Net.WebUtility.HtmlDecode(aMatch.Groups[1].Value.Trim());
                            }
                        }
                        catch { }

                        var entry = new HistoryEntry
                        {
                            Id = Guid.NewGuid(),
                            Title = title,
                            Author = author,
                            Url = "",
                            EpubPath = file,
                            ChapterCount = chapterCount,
                            CompletedAt = File.GetLastWriteTime(file),
                            IsFileAvailable = true
                        };
                        recovered.Add(entry);
                    }
                    catch { }
                }
            }
        }
        catch { }
        return recovered;
    }

    // ── Cover caching & extraction ───────────────────────────────────────────

    private static string? TryExtractCoverFromEpub(string? epubPath, Guid id)
    {
        if (string.IsNullOrWhiteSpace(epubPath)) return null;

        try
        {
            Stream? stream = null;
            if (epubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                var ctx = global::Android.App.Application.Context;
                var uri = global::Android.Net.Uri.Parse(epubPath);
                if (uri == null) return null;
                stream = ctx.ContentResolver?.OpenInputStream(uri);
            }
            else
            {
                if (!File.Exists(epubPath)) return null;
                stream = File.OpenRead(epubPath);
            }

            if (stream == null) return null;

            using (stream)
            {
                using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);

                // Look for cover image entry in EPUB (exclude SVG and HTML/XML)
                var coverEntry = archive.Entries.FirstOrDefault(e =>
                {
                    string name = e.FullName.ToLowerInvariant();
                    return (name.Contains("cover.") || name.StartsWith("oebps/cover.") || name.EndsWith("/cover.jpg") || name.EndsWith("/cover.png") || name.EndsWith("/cover.jpeg") || name.EndsWith("/cover.webp") || name.EndsWith("/cover.gif"))
                        && (name.EndsWith(".jpg") || name.EndsWith(".jpeg") || name.EndsWith(".png") || name.EndsWith(".webp") || name.EndsWith(".gif"));
                });

                // Fallback: any image file in archive
                coverEntry ??= archive.Entries.FirstOrDefault(e =>
                {
                    string name = e.FullName.ToLowerInvariant();
                    return (name.EndsWith(".jpg") || name.EndsWith(".jpeg") || name.EndsWith(".png") || name.EndsWith(".webp") || name.EndsWith(".gif"))
                        && !name.EndsWith(".svg");
                });

                if (coverEntry == null) return null;

                string ext = Path.GetExtension(coverEntry.Name).ToLowerInvariant();
                if (string.IsNullOrEmpty(ext) || ext.Length > 5) ext = ".jpg";

                Directory.CreateDirectory(CoversDir);
                string outPath = Path.Combine(CoversDir, $"{id:N}{ext}");

                using var entryStream = coverEntry.Open();
                using var outStream = File.Create(outPath);
                entryStream.CopyTo(outStream);

                return outPath;
            }
        }
        catch { return null; }
    }

    private static async Task<string?> CacheCoverAsync(Guid id, string url)
    {
        try
        {
            string fetchUrl = NoveldexAdapter.NormalizeCoverUrl(url) ?? url;
            Directory.CreateDirectory(CoversDir);

            // Do NOT use the URL path extension for cover file naming — CDN script URLs
            // like jjwxc.net's authorimagespace.php return a JPEG despite having a .php
            // extension, and Android's ImageSource can't load a .php file.
            // We download first, detect the real MIME from magic bytes, then save with
            // the correct extension.  An existing cached file with the right extension
            // is returned immediately (avoid re-downloading on every history AddAsync).
            foreach (string candidate in new[] { $"{id:N}.jpg", $"{id:N}.jpeg", $"{id:N}.png", $"{id:N}.gif", $"{id:N}.webp" })
            {
                string candidatePath = Path.Combine(CoversDir, candidate);
                if (File.Exists(candidatePath)) return candidatePath;
            }

            if (!Uri.TryCreate(fetchUrl, UriKind.Absolute, out var fetchUri))
                return null;

            string? referer = NoveldexAdapter.GetCoverReferer(fetchUrl)
                ?? $"{fetchUri.Scheme}://{fetchUri.Host}/";

            byte[]? bytes = await CoverImageCacheService.FetchBytesAsync(fetchUri, referer);
            if (bytes == null || bytes.Length == 0)
                return null;

            // Determine real extension from magic bytes, not URL
            string ext = ".jpg";
            if (bytes.Length >= 4)
            {
                if      (bytes[0] == 0x89 && bytes[1] == 0x50) ext = ".png";
                else if (bytes[0] == 0x47 && bytes[1] == 0x49) ext = ".gif";
                else if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46) ext = ".webp";
                // 0xFF 0xD8 → JPEG → ".jpg" (default)
            }

            string path = Path.Combine(CoversDir, $"{id:N}{ext}");
            await File.WriteAllBytesAsync(path, bytes);
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Replaces a history entry's cached cover image (using a fresh filename so ImageViews
    /// reload immediately instead of showing a stale Glide-cached bitmap) and persists
    /// <c>history.json</c>. Pass <paramref name="coverBytes"/> = <c>null</c> to reset to the
    /// default placeholder cover.
    /// </summary>
    public async Task ReplaceCoverAsync(
        HistoryEntry entry,
        byte[]? coverBytes,
        string? coverMime,
        string? newCoverUrl)
    {
        string? oldPath = entry.CoverLocalPath;
        string idPrefix = $"{entry.Id:N}";

        string? newPath = await Task.Run(() =>
        {
            Directory.CreateDirectory(CoversDir);

            // Evict cached ImageSource entries for old cover files.
            var filesToDelete = new List<string>();
            if (!string.IsNullOrWhiteSpace(oldPath))
                EvictCoverCache(oldPath);

            try
            {
                foreach (string file in Directory.EnumerateFiles(CoversDir, $"{idPrefix}*"))
                    filesToDelete.Add(file);
            }
            catch { }

            string? writtenPath = null;
            if (coverBytes != null && coverBytes.Length > 0)
            {
                var (_, ext) = EpubBuilder.DetectImageFormat(coverBytes, coverMime);
                if (ext == "svg")
                {
                    // Android BitmapFactory/MAUI Image can't render raw SVG files from disk,
                    // so keep the history placeholder clean when using an SVG/default cover.
                    writtenPath = null;
                }
                else
                {
                    string fileName = $"{idPrefix}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.{ext}";
                    writtenPath = Path.Combine(CoversDir, fileName);
                    string tmpPath = writtenPath + ".tmp";
                    File.WriteAllBytes(tmpPath, coverBytes);
                    File.Move(tmpPath, writtenPath, overwrite: true);
                    EnsureCoverThumbnail(writtenPath);
                }
            }

            foreach (string oldFile in filesToDelete)
            {
                if (writtenPath != null && string.Equals(oldFile, writtenPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                EvictCoverCache(oldFile);
                try { if (File.Exists(oldFile)) File.Delete(oldFile); } catch { }
                try
                {
                    string thumb = ThumbnailPathFor(oldFile);
                    if (File.Exists(thumb)) File.Delete(thumb);
                }
                catch { }
            }

            return writtenPath;
        });

        entry.CoverLocalPath   = newPath;
        entry.IsCoverAvailable = newPath != null && File.Exists(newPath);
        entry.CoverUrl         = newCoverUrl;

        await SaveAsync();
    }

    private static void EvictCoverCache(string localPath)
    {
        lock (_coverImageLock)
        {
            _coverImageCache.Remove(localPath);
        }
    }

    // ── Tags ──────────────────────────────────────────────────────────────────

    private void LoadDefaultTags()
    {
        lock (_defaultTagsLock)
        {
            try
            {
                if (Preferences.Default.ContainsKey(PrefKeyDefaultTags))
                {
                    string json = Preferences.Default.Get(PrefKeyDefaultTags, "[]");
                    var loaded = JsonSerializer.Deserialize<List<string>>(json);
                    _defaultTags = loaded != null
                        ? loaded.Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(t => t.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList()
                        : new List<string>();
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[HistoryService] Error loading default tags: {ex.Message}");
            }

            _defaultTags = new List<string>(InitialDefaultTags);
        }
    }

    private void SaveDefaultTagsLocked()
    {
        try
        {
            Preferences.Default.Set(PrefKeyDefaultTags, JsonSerializer.Serialize(_defaultTags));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryService] Error saving default tags: {ex.Message}");
        }
    }

    public List<string> GetDefaultTags()
    {
        lock (_defaultTagsLock)
            return new List<string>(_defaultTags);
    }

    public List<string> GetAllTags()
    {
        var tags = GetDefaultTags();
        var seen = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);

        var entryTags = MainThread.IsMainThread
            ? CollectEntryTags()
            : MainThread.InvokeOnMainThreadAsync(CollectEntryTags).GetAwaiter().GetResult();

        foreach (var tag in entryTags)
        {
            if (seen.Add(tag))
                tags.Add(tag);
        }
        return tags;

        List<string> CollectEntryTags() => Entries
            .Where(e => e.Tags != null)
            .SelectMany(e => e.Tags)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .ToList();
    }

    public void AddTagDefinition(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        string trimmed = tag.Trim();

        lock (_defaultTagsLock)
        {
            if (_defaultTags.Any(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)))
                return;
            _defaultTags.Add(trimmed);
            SaveDefaultTagsLocked();
        }
    }

    public void RenameTag(string oldTag, string newTag)
    {
        if (string.IsNullOrWhiteSpace(oldTag) || string.IsNullOrWhiteSpace(newTag)) return;
        string oldTrimmed = oldTag.Trim();
        string newTrimmed = newTag.Trim();
        if (string.Equals(oldTrimmed, newTrimmed, StringComparison.Ordinal)) return;

        lock (_defaultTagsLock)
        {
            int idx = _defaultTags.FindIndex(t =>
                string.Equals(t, oldTrimmed, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                bool targetExists = _defaultTags.Where((_, i) => i != idx)
                    .Any(t => string.Equals(t, newTrimmed, StringComparison.OrdinalIgnoreCase));
                if (targetExists)
                    _defaultTags.RemoveAt(idx);
                else
                    _defaultTags[idx] = newTrimmed;
                SaveDefaultTagsLocked();
            }
            else if (!_defaultTags.Any(t => string.Equals(t, newTrimmed, StringComparison.OrdinalIgnoreCase)))
            {
                _defaultTags.Add(newTrimmed);
                SaveDefaultTagsLocked();
            }
        }

        UpdateMatchingEntryTags(_ => true, entry =>
        {
            if (entry.Tags == null || entry.Tags.Count == 0) return false;
            bool changed = false;
            var updated = new List<string>(entry.Tags.Count);
            foreach (var existing in entry.Tags)
            {
                string candidate = string.Equals(existing, oldTrimmed, StringComparison.OrdinalIgnoreCase)
                    ? newTrimmed
                    : existing;
                if (!string.Equals(candidate, existing, StringComparison.Ordinal))
                    changed = true;
                if (!updated.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    updated.Add(candidate);
                else if (string.Equals(existing, oldTrimmed, StringComparison.OrdinalIgnoreCase))
                    changed = true;
            }
            if (changed)
                entry.Tags = updated;
            return changed;
        });
    }

    public void DeleteTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        string trimmed = tag.Trim();

        lock (_defaultTagsLock)
        {
            if (_defaultTags.RemoveAll(t =>
                    string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                SaveDefaultTagsLocked();
            }
        }

        UpdateMatchingEntryTags(_ => true, entry =>
        {
            if (entry.Tags == null || entry.Tags.Count == 0) return false;
            return entry.Tags.RemoveAll(t =>
                string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) > 0;
        });
    }

    public void AddTagToEntries(IEnumerable<Guid> ids, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        var targetIds = ids.ToHashSet();
        if (targetIds.Count == 0) return;
        string trimmed = tag.Trim();

        UpdateMatchingEntryTags(e => targetIds.Contains(e.Id), entry =>
        {
            entry.Tags ??= new List<string>();
            if (entry.Tags.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                return false;
            entry.Tags.Add(trimmed);
            return true;
        });
    }

    public void RemoveTagFromEntries(IEnumerable<Guid> ids, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        var targetIds = ids.ToHashSet();
        if (targetIds.Count == 0) return;
        string trimmed = tag.Trim();

        UpdateMatchingEntryTags(e => targetIds.Contains(e.Id), entry =>
        {
            if (entry.Tags == null || entry.Tags.Count == 0) return false;
            return entry.Tags.RemoveAll(t =>
                string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) > 0;
        });
    }

    public void ClearTagsForEntries(IEnumerable<Guid> ids)
    {
        var targetIds = ids.ToHashSet();
        if (targetIds.Count == 0) return;

        UpdateMatchingEntryTags(e => targetIds.Contains(e.Id), entry =>
        {
            if (entry.Tags == null || entry.Tags.Count == 0) return false;
            entry.Tags.Clear();
            return true;
        });
    }

    private void UpdateMatchingEntryTags(Func<HistoryEntry, bool> predicate, Func<HistoryEntry, bool> mutator)
    {
        bool anyChanged = false;
        void Apply()
        {
            foreach (var entry in Entries)
            {
                if (predicate(entry) && mutator(entry))
                    anyChanged = true;
            }
        }

        if (MainThread.IsMainThread)
            Apply();
        else
            MainThread.InvokeOnMainThreadAsync(Apply).GetAwaiter().GetResult();

        if (anyChanged)
            _ = SaveAsync();
    }
}
