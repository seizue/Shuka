using System.IO.Compression;
using System.Text.Json;
using Shuka.Core;

namespace Shuka.Android.Services;

public enum AutoBackupUnit
{
    Hours,
    Days,
    Months
}

public sealed record BackupArchiveResult(
    byte[] ZipBytes,
    int BookmarkCount,
    int HistoryCount,
    int DownloadCount,
    int CoverCount,
    int PinCount);

public sealed record AutoBackupRunResult(
    bool Succeeded,
    string LocationDescription,
    string? ErrorMessage = null,
    BackupArchiveResult? Archive = null);

/// <summary>
/// Builds and stores full Shuka app backups (.zip) and manages automatic backup
/// preferences, storage location (custom SAF folder or default Shuka folder), and schedule.
/// </summary>
public static class BackupService
{
    // ── Zip entry names (shared with restore in SettingsPage) ────────────────
    public const string BackupKeyBookmarks = "bookmarks.json";
    public const string BackupKeyHistory   = "history.json";
    public const string BackupKeyDownloads = "downloads.json";
    public const string BackupKeyPins      = "pinned_sources.json";
    public const string BackupCoversPrefix = "covers/";

    public const string AutoBackupFileName = "shuka_auto_backup.zip";
    private const string AutoBackupMimeType = "application/zip";

    // ── Preference keys ───────────────────────────────────────────────────────
    private const string PrefKeyEnabled        = "auto_backup_enabled";
    private const string PrefKeyIntervalValue  = "auto_backup_interval_value";
    private const string PrefKeyIntervalUnit   = "auto_backup_interval_unit";
    private const string PrefKeyTreeUri        = "auto_backup_tree_uri";
    private const string PrefKeyDownloadTreeUri = "download_tree_uri";
    private const string PrefKeyLastUtc        = "auto_backup_last_utc";
    private const string PrefKeyNextUtc        = "auto_backup_next_utc";
    private const string PrefKeyLastStatus     = "auto_backup_last_status";
    private const string PrefKeyLastLocation   = "auto_backup_last_location";

    private static readonly SemaphoreSlim _runLock = new(1, 1);

    public static string CoversDirPath =>
        Path.Combine(FileSystem.AppDataDirectory, "covers");

    // ── Settings accessors ────────────────────────────────────────────────────

    public static bool IsAutoBackupEnabled
    {
        get => Preferences.Default.Get(PrefKeyEnabled, false);
        set
        {
            Preferences.Default.Set(PrefKeyEnabled, value);
            if (value)
            {
                if (NextBackupUtc == null)
                    ScheduleNextFrom(DateTimeOffset.UtcNow);
            }
            else
            {
                Preferences.Default.Remove(PrefKeyNextUtc);
            }
            SyncPlatformScheduler();
        }
    }

    public static int IntervalValue
    {
        get => ClampIntervalValue(Preferences.Default.Get(PrefKeyIntervalValue, 1), IntervalUnit);
        set
        {
            int clamped = ClampIntervalValue(value, IntervalUnit);
            Preferences.Default.Set(PrefKeyIntervalValue, clamped);
            if (IsAutoBackupEnabled)
            {
                ScheduleNextFrom(LastBackupUtc ?? DateTimeOffset.UtcNow);
                SyncPlatformScheduler();
            }
        }
    }

    public static AutoBackupUnit IntervalUnit
    {
        get
        {
            string raw = Preferences.Default.Get(PrefKeyIntervalUnit, nameof(AutoBackupUnit.Days));
            return Enum.TryParse<AutoBackupUnit>(raw, ignoreCase: true, out var unit)
                ? unit
                : AutoBackupUnit.Days;
        }
        set
        {
            Preferences.Default.Set(PrefKeyIntervalUnit, value.ToString());
            int clamped = ClampIntervalValue(Preferences.Default.Get(PrefKeyIntervalValue, 1), value);
            Preferences.Default.Set(PrefKeyIntervalValue, clamped);
            if (IsAutoBackupEnabled)
            {
                ScheduleNextFrom(LastBackupUtc ?? DateTimeOffset.UtcNow);
                SyncPlatformScheduler();
            }
        }
    }

    public static void SetSchedule(int value, AutoBackupUnit unit)
    {
        int clamped = ClampIntervalValue(value, unit);
        Preferences.Default.Set(PrefKeyIntervalUnit, unit.ToString());
        Preferences.Default.Set(PrefKeyIntervalValue, clamped);

        if (IsAutoBackupEnabled)
        {
            ScheduleNextFrom(DateTimeOffset.UtcNow);
            SyncPlatformScheduler();
        }
    }

    public static int GetMaxIntervalValue(AutoBackupUnit unit) => unit switch
    {
        AutoBackupUnit.Hours  => 720,
        AutoBackupUnit.Days   => 365,
        AutoBackupUnit.Months => 24,
        _                     => 365
    };

    public static int ClampIntervalValue(int value, AutoBackupUnit unit)
        => Math.Clamp(value, 1, GetMaxIntervalValue(unit));

    public static string FormatInterval(int value, AutoBackupUnit unit)
    {
        string unitLabel = unit switch
        {
            AutoBackupUnit.Hours  => value == 1 ? "hour" : "hours",
            AutoBackupUnit.Days   => value == 1 ? "day" : "days",
            AutoBackupUnit.Months => value == 1 ? "month" : "months",
            _                     => "days"
        };
        return $"Every {value} {unitLabel}";
    }

    public static DateTimeOffset AddInterval(DateTimeOffset from, int value, AutoBackupUnit unit)
    {
        int safeValue = ClampIntervalValue(value, unit);
        return unit switch
        {
            AutoBackupUnit.Hours  => from.AddHours(safeValue),
            AutoBackupUnit.Days   => from.AddDays(safeValue),
            AutoBackupUnit.Months => from.AddMonths(safeValue),
            _                     => from.AddDays(safeValue)
        };
    }

    public static DateTimeOffset? LastBackupUtc
    {
        get
        {
            long sec = Preferences.Default.Get(PrefKeyLastUtc, 0L);
            return sec > 0 ? DateTimeOffset.FromUnixTimeSeconds(sec) : null;
        }
    }

    public static DateTimeOffset? NextBackupUtc
    {
        get
        {
            long sec = Preferences.Default.Get(PrefKeyNextUtc, 0L);
            return sec > 0 ? DateTimeOffset.FromUnixTimeSeconds(sec) : null;
        }
    }

    public static string LastBackupStatus => Preferences.Default.Get(PrefKeyLastStatus, "");
    public static string LastBackupLocation => Preferences.Default.Get(PrefKeyLastLocation, "");

    // ── Storage location accessors ────────────────────────────────────────────

    public static bool HasCustomLocation =>
        !string.IsNullOrWhiteSpace(Preferences.Default.Get(PrefKeyTreeUri, ""));

    public static string? CustomTreeUriString
    {
        get
        {
            string s = Preferences.Default.Get(PrefKeyTreeUri, "");
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }
    }

    public static void SetCustomLocationFromUri(string treeUri)
    {
        if (string.IsNullOrWhiteSpace(treeUri)) return;
        Preferences.Default.Set(PrefKeyTreeUri, treeUri);
    }

    public static void ResetToDefaultLocation()
    {
        Preferences.Default.Remove(PrefKeyTreeUri);
    }

    /// <summary>
    /// Human-readable description of where automatic backups will be written.
    /// </summary>
    public static string GetBackupLocationDisplay()
    {
#if ANDROID
        string treeUriStr = Preferences.Default.Get(PrefKeyTreeUri, "");
        if (!string.IsNullOrWhiteSpace(treeUriStr))
        {
            string? resolved = TryResolveSafTreeDisplayPath(treeUriStr);
            return resolved ?? "Custom folder";
        }
#endif
        return $"{OutputDirectoryService.GetOutputDirectory()} (Default Shuka folder)";
    }

    public static void SyncPlatformScheduler()
    {
#if ANDROID
        Platforms.Android.AutoBackupJobService.SyncSchedule();
#endif
    }

    private static void ScheduleNextFrom(DateTimeOffset fromUtc)
    {
        var next = AddInterval(fromUtc, IntervalValue, IntervalUnit);
        Preferences.Default.Set(PrefKeyNextUtc, next.ToUnixTimeSeconds());
    }

    public static bool IsBackupDue(DateTimeOffset nowUtc)
    {
        if (!IsAutoBackupEnabled) return false;
        var next = NextBackupUtc;
        if (next == null) return true;
        return nowUtc >= next.Value;
    }

    // ── Backup creation ───────────────────────────────────────────────────────

    /// <summary>
    /// Builds a complete backup zip archive. When <paramref name="useLiveSnapshots"/> is true
    /// (foreground/manual runs), live in-memory collections are snapshotted safely; when false
    /// (cold background JobService runs), persisted files on disk are read directly so no UI
    /// services need to be initialized.
    /// </summary>
    public static async Task<BackupArchiveResult> BuildBackupArchiveAsync(
        bool useLiveSnapshots = true, CancellationToken ct = default)
    {
        string appData = FileSystem.AppDataDirectory;
        string bookmarksPath = Path.Combine(appData, "bookmarks.json");
        string historyPath   = Path.Combine(appData, "history.json");
        string downloadsPath = Path.Combine(appData, "downloads.json");

        string bookmarksJson;
        string historyJson;
        string downloadsJson;
        int bookmarkCount = 0;
        int historyCount  = 0;
        int downloadCount = 0;

        if (useLiveSnapshots)
        {
            await BookmarkService.Instance.LoadedTask;
            var bookmarks = BookmarkService.Instance.GetExportSnapshot();
            bookmarkCount = bookmarks.Count;
            bookmarksJson = JsonSerializer.Serialize(bookmarks);

            var history = await MainThread.InvokeOnMainThreadAsync(
                () => HistoryService.Instance.Entries.ToList());
            historyCount = history.Count;

            var downloads = await MainThread.InvokeOnMainThreadAsync(
                () => DownloadManager.Instance.Downloads.ToList());
            downloadCount = downloads.Count;

            // Prefer raw on-disk JSON so output stays byte-identical to persisted files.
            historyJson = File.Exists(historyPath)
                ? await File.ReadAllTextAsync(historyPath, ct)
                : JsonSerializer.Serialize(history);

            downloadsJson = File.Exists(downloadsPath)
                ? await File.ReadAllTextAsync(downloadsPath, ct)
                : JsonSerializer.Serialize(downloads);
        }
        else
        {
            bookmarksJson = File.Exists(bookmarksPath)
                ? await File.ReadAllTextAsync(bookmarksPath, ct)
                : "[]";
            historyJson = File.Exists(historyPath)
                ? await File.ReadAllTextAsync(historyPath, ct)
                : "[]";
            downloadsJson = File.Exists(downloadsPath)
                ? await File.ReadAllTextAsync(downloadsPath, ct)
                : "[]";

            bookmarkCount = CountJsonArrayItems(bookmarksJson);
            historyCount  = CountJsonArrayItems(historyJson);
            downloadCount = CountJsonArrayItems(downloadsJson);
        }

        string pinsRaw = Preferences.Default.Get("discover_pinned_sources", "");
        var pins = pinsRaw
            .Split('|', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .ToList();

        byte[] zipBytes;
        int coverCount = 0;
        using (var ms = new MemoryStream())
        {
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                await WriteEntryAsync(zip, BackupKeyBookmarks, bookmarksJson);
                await WriteEntryAsync(zip, BackupKeyHistory,   historyJson);
                await WriteEntryAsync(zip, BackupKeyDownloads, downloadsJson);
                await WriteEntryAsync(zip, BackupKeyPins,      JsonSerializer.Serialize(pins));

                try
                {
                    if (Directory.Exists(CoversDirPath))
                    {
                        foreach (string file in Directory.EnumerateFiles(CoversDirPath))
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                string name = Path.GetFileName(file);
                                var entry = zip.CreateEntry(BackupCoversPrefix + name,
                                    CompressionLevel.Optimal);
                                await using var src = File.OpenRead(file);
                                await using var dst = entry.Open();
                                await src.CopyToAsync(dst, ct);
                                coverCount++;
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                /* skip unreadable cover */
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    /* covers dir missing — fine */
                }
            }
            zipBytes = ms.ToArray();
        }

        return new BackupArchiveResult(
            zipBytes, bookmarkCount, historyCount, downloadCount, coverCount, pins.Count);
    }

    private static async Task WriteEntryAsync(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        await using var w = new StreamWriter(entry.Open());
        await w.WriteAsync(content);
    }

    private static int CountJsonArrayItems(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.GetArrayLength()
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    // ── Automatic backup execution ────────────────────────────────────────────

    /// <summary>
    /// Runs an automatic backup if enabled and due. Safe to call from foreground or background.
    /// </summary>
    public static async Task<AutoBackupRunResult?> RunIfDueAsync(
        bool useLiveSnapshots = true, CancellationToken ct = default)
    {
        if (!IsBackupDue(DateTimeOffset.UtcNow))
            return null;
        return await RunAutoBackupNowAsync(useLiveSnapshots, ct);
    }

    /// <summary>
    /// Immediately builds and writes the automatic backup zip to the configured location
    /// (custom SAF folder if set, otherwise the default Shuka folder).
    /// </summary>
    public static async Task<AutoBackupRunResult> RunAutoBackupNowAsync(
        bool useLiveSnapshots = true, CancellationToken ct = default)
    {
        if (!await _runLock.WaitAsync(0, ct))
            return new AutoBackupRunResult(false, "", "A backup is already in progress.");

        try
        {
            var archive = await BuildBackupArchiveAsync(useLiveSnapshots, ct);
            if (archive.ZipBytes.Length == 0)
            {
                const string err = "Could not build backup archive.";
                RecordFailure(err);
                return new AutoBackupRunResult(false, "", err);
            }

            string location = await WriteAutoBackupZipAsync(archive.ZipBytes, ct);
            var now = DateTimeOffset.UtcNow;
            Preferences.Default.Set(PrefKeyLastUtc, now.ToUnixTimeSeconds());
            Preferences.Default.Set(PrefKeyLastLocation, location);
            Preferences.Default.Set(PrefKeyLastStatus,
                $"OK · {archive.BookmarkCount} bookmarks, {archive.HistoryCount} history, {archive.DownloadCount} downloads");

            if (IsAutoBackupEnabled)
            {
                ScheduleNextFrom(now);
                SyncPlatformScheduler();
            }

            System.Diagnostics.Debug.WriteLine($"[BackupService] Auto backup saved to: {location}");
            return new AutoBackupRunResult(true, location, Archive: archive);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"[BackupService] Auto backup failed: {ex.Message}");
            RecordFailure(ex.Message);
            return new AutoBackupRunResult(false, "", ex.Message);
        }
        finally
        {
            _runLock.Release();
        }
    }

    private static void RecordFailure(string error)
    {
        Preferences.Default.Set(PrefKeyLastStatus, $"Failed: {error}");
    }

    private static async Task<string> WriteAutoBackupZipAsync(byte[] zipBytes, CancellationToken ct)
    {
#if ANDROID
        // 1. Custom auto-backup folder chosen by the user (SAF tree URI).
        string customUriStr = Preferences.Default.Get(PrefKeyTreeUri, "");
        if (!string.IsNullOrWhiteSpace(customUriStr))
        {
            try
            {
                return await WriteZipToSafTreeAsync(customUriStr, AutoBackupFileName, zipBytes, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[BackupService] Custom auto-backup SAF folder failed, falling back to default Shuka folder: {ex.Message}");
            }
        }

        // 2. If no custom auto-backup folder is set, check if user already granted a SAF folder
        //    for Downloads/Shuka so we write directly into their visible Shuka folder with no extra prompt.
        string downloadTreeUriStr = Preferences.Default.Get(PrefKeyDownloadTreeUri, "");
        if (!string.IsNullOrWhiteSpace(downloadTreeUriStr))
        {
            try
            {
                return await WriteZipToSafTreeAsync(downloadTreeUriStr, AutoBackupFileName, zipBytes, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[BackupService] Download SAF folder fallback failed: {ex.Message}");
            }
        }

        // 3. Direct write to default Shuka folder (works on Android <= 10 or with All Files Access).
        if (HasLegacyStorageWriteAccess())
        {
            try
            {
                string dir = OutputDirectoryService.GetOutputDirectory();
                return await WriteZipToDirectoryAsync(dir, AutoBackupFileName, zipBytes, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[BackupService] Direct default Shuka write failed: {ex.Message}");
            }
        }

        // 4. Android 10+ MediaStore.Downloads → public Downloads/Shuka without requiring permissions.
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            try
            {
                return await WriteZipToMediaStoreDownloadsAsync(AutoBackupFileName, zipBytes, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[BackupService] MediaStore Downloads/Shuka write failed: {ex.Message}");
            }
        }

        // 5. Final safety net: app-specific external Downloads/Shuka folder.
        var extDir = global::Android.App.Application.Context
            .GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads);
        string fallbackDir = extDir != null
            ? Path.Combine(extDir.AbsolutePath, "Shuka")
            : Path.Combine(FileSystem.AppDataDirectory, "Shuka");
        return await WriteZipToDirectoryAsync(fallbackDir, AutoBackupFileName, zipBytes, ct);
#else
        string dir = OutputDirectoryService.GetOutputDirectory();
        return await WriteZipToDirectoryAsync(dir, AutoBackupFileName, zipBytes, ct);
#endif
    }

    private static async Task<string> WriteZipToDirectoryAsync(
        string dir, string fileName, byte[] zipBytes, CancellationToken ct)
    {
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, fileName);
        string tmp = target + ".tmp";
        await File.WriteAllBytesAsync(tmp, zipBytes, ct);
        File.Move(tmp, target, overwrite: true);
        return target;
    }

#if ANDROID
    private static bool HasLegacyStorageWriteAccess()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            return global::Android.OS.Environment.IsExternalStorageManager;
        return true;
    }

    private static string? TryResolveSafTreeDisplayPath(string treeUriStr)
    {
        try
        {
            var uri = global::Android.Net.Uri.Parse(treeUriStr);
            if (uri == null) return null;
            var docId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(uri);
            if (docId != null && docId.StartsWith("primary:", StringComparison.Ordinal))
            {
                string rel = docId["primary:".Length..];
#pragma warning disable CA1422
                string root = global::Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath;
#pragma warning restore CA1422
                return Path.Combine(root, rel);
            }
            return docId;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> WriteZipToSafTreeAsync(
        string treeUriStr, string fileName, byte[] zipBytes, CancellationToken ct)
    {
        var treeUri = global::Android.Net.Uri.Parse(treeUriStr)
            ?? throw new InvalidOperationException("Invalid backup folder URI.");
        var ctx = global::Android.App.Application.Context;
        var cr = ctx.ContentResolver
            ?? throw new InvalidOperationException("ContentResolver unavailable.");

        var docUri = FindFileInSafTree(cr, treeUri, fileName);
        if (docUri == null)
        {
            var treeDocId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
            var parentUri = global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, treeDocId!);
            docUri = global::Android.Provider.DocumentsContract.CreateDocument(
                cr, parentUri!, AutoBackupMimeType, fileName);
        }

        if (docUri == null)
            throw new IOException("Could not create backup file in selected folder.");

        await using var dest = cr.OpenOutputStream(docUri, "wt")
            ?? throw new IOException("Could not open output stream for backup file.");
        await dest.WriteAsync(zipBytes, ct);
        await dest.FlushAsync(ct);

        string? display = TryResolveSafTreeDisplayPath(treeUriStr);
        return display != null ? Path.Combine(display, fileName) : docUri.ToString()!;
    }

    private static global::Android.Net.Uri? FindFileInSafTree(
        global::Android.Content.ContentResolver cr,
        global::Android.Net.Uri treeUri,
        string fileName)
    {
        try
        {
            var treeDocId   = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
            var childrenUri = global::Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(
                treeUri, treeDocId!);

            string[] projection =
            {
                global::Android.Provider.DocumentsContract.Document.ColumnDocumentId,
                global::Android.Provider.DocumentsContract.Document.ColumnDisplayName
            };

            using var cursor = cr.Query(childrenUri!, projection, null, null, null);
            if (cursor == null) return null;

            int idIdx   = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDocumentId);
            int nameIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDisplayName);

            while (cursor.MoveToNext())
            {
                string? name = cursor.GetString(nameIdx);
                if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    string? docId = cursor.GetString(idIdx);
                    if (docId == null) continue;
                    return global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BackupService] FindFileInSafTree error: {ex.Message}");
        }
        return null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android29.0")]
    private static async Task<string> WriteZipToMediaStoreDownloadsAsync(
        string fileName, byte[] zipBytes, CancellationToken ct)
    {
        var ctx = global::Android.App.Application.Context;
        var cr = ctx.ContentResolver
            ?? throw new InvalidOperationException("ContentResolver unavailable.");

        var collection = global::Android.Provider.MediaStore.Downloads.ExternalContentUri
            ?? throw new InvalidOperationException("MediaStore Downloads URI unavailable.");

        string relativePath = global::Android.OS.Environment.DirectoryDownloads + "/Shuka/";

        string colId = global::Android.Provider.IBaseColumns.Id;
        string colDisplayName = global::Android.Provider.MediaStore.IMediaColumns.DisplayName;
        string colRelativePath = global::Android.Provider.MediaStore.IMediaColumns.RelativePath;

        global::Android.Net.Uri? existingUri = null;
        string[] projection = { colId };
        string selection = $"{colDisplayName} = ? AND {colRelativePath} = ?";
        using (var cursor = cr.Query(collection, projection, selection, [fileName, relativePath], null))
        {
            if (cursor != null && cursor.MoveToFirst())
            {
                long id = cursor.GetLong(0);
                existingUri = global::Android.Content.ContentUris.WithAppendedId(collection, id);
            }
        }

        // If an older backup exists from this install, overwrite it; otherwise insert a new entry.
        var targetUri = existingUri;
        if (targetUri == null)
        {
            var values = new global::Android.Content.ContentValues();
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.DisplayName, fileName);
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.MimeType, AutoBackupMimeType);
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.RelativePath, relativePath);
            values.Put(global::Android.Provider.MediaStore.IMediaColumns.IsPending, 1);

            targetUri = cr.Insert(collection, values)
                ?? throw new IOException("MediaStore could not create backup file.");

            try
            {
                await using var dest = cr.OpenOutputStream(targetUri, "wt")
                    ?? throw new IOException("Could not open MediaStore output stream.");
                await dest.WriteAsync(zipBytes, ct);
                await dest.FlushAsync(ct);

                var doneValues = new global::Android.Content.ContentValues();
                doneValues.Put(global::Android.Provider.MediaStore.IMediaColumns.IsPending, 0);
                cr.Update(targetUri, doneValues, null, null);
            }
            catch
            {
                try { cr.Delete(targetUri, null, null); } catch { }
                throw;
            }
        }
        else
        {
            await using var dest = cr.OpenOutputStream(targetUri, "wt")
                ?? throw new IOException("Could not open existing MediaStore backup stream.");
            await dest.WriteAsync(zipBytes, ct);
            await dest.FlushAsync(ct);
        }

        return Path.Combine("Downloads", "Shuka", fileName);
    }
#endif
}
