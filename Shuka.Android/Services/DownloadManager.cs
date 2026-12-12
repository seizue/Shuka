using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Text.Json;
using Shuka.Core;
using Shuka.Core.Adapters;
using Shuka.Android.Platform;
#if ANDROID
using Shuka.Android.Platforms.Android;
#endif

namespace Shuka.Android.Services;

/// <summary>
/// Singleton service that manages all download jobs.
/// Limits concurrent downloads to 2 — beyond that, jobs queue and start
/// automatically when a slot frees up. This keeps Google Translate load
/// manageable and prevents rate-limiting with large queues.
/// </summary>
public class DownloadManager
{
    public static readonly DownloadManager Instance = new();

    public ObservableCollection<DownloadItem> Downloads { get; } = new();

    // Lock for queue processing to ensure serialized checks
    private readonly SemaphoreSlim _queueLock = new(1, 1);

    private readonly SemaphoreSlim _saveLock = new(1, 1);
    // 0/1 debounce flag, only ever touched via Interlocked (see SaveQueueAsync).
    private int _savePending;
    private Guid? _pendingInteractiveCfItemId;

    // Tracks which items currently have a retranslate task in flight. Using a live
    // set (instead of only the item Status) lets a retranslate that was cut short
    // by a frozen/killed process be retried, while still preventing double-starts.
    private readonly object _retranslateGate = new();
    private readonly HashSet<Guid> _retranslating = new();

    private DownloadManager()
    {
        Downloads.CollectionChanged += (s, e) =>
        {
            if (e.OldItems != null)
            {
                foreach (DownloadItem item in e.OldItems)
                    item.PropertyChanged -= OnItemPropertyChanged;
            }
            if (e.NewItems != null)
            {
                foreach (DownloadItem item in e.NewItems)
                    RegisterItemChange(item);
            }
            _ = SaveQueueAsync(includeExternalBackup: true);
            UpdateQueuePositions();
        };

        _ = LoadQueueAsync();
    }

    public async Task SaveQueueAsync(bool includeExternalBackup = false)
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
            // Downloads is an ObservableCollection owned by the UI thread — enumerate it there.
            var list = MainThread.IsMainThread
                ? Downloads.ToList()
                : await MainThread.InvokeOnMainThreadAsync(() => Downloads.ToList());
            string json = JsonSerializer.Serialize(list);
            string path = Path.Combine(FileSystem.AppDataDirectory, "downloads.json");
            await File.WriteAllTextAsync(path, json);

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

    private void RegisterItemChange(DownloadItem item)
    {
        item.PropertyChanged -= OnItemPropertyChanged;
        item.PropertyChanged += OnItemPropertyChanged;
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // NEVER save queue on high-frequency Progress or LogText changes!
        // Resumed downloads recover progress from the checkpoint file on disk.
        if (e.PropertyName == nameof(DownloadItem.Status))
        {
            bool isFinished = sender is DownloadItem item && item.IsFinished;
            _ = SaveQueueAsync(includeExternalBackup: isFinished);
            UpdateQueuePositions();
        }
        else if (e.PropertyName is nameof(DownloadItem.Title) or 
                                  nameof(DownloadItem.Author) or 
                                  nameof(DownloadItem.EpubPath))
        {
            _ = SaveQueueAsync(includeExternalBackup: false);
        }
    }

    private void UpdateQueuePositions()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(UpdateQueuePositions);
            return;
        }

        int position = 1;
        foreach (var item in Downloads)
        {
            if (item.Status == DownloadStatus.Pending)
            {
                if (item.QueuePosition != position)
                {
                    item.QueuePosition = position;
                }
                position++;
            }
            else
            {
                if (item.QueuePosition != 0)
                {
                    item.QueuePosition = 0;
                }
            }
        }
    }

    private async Task LoadQueueAsync()
    {
        try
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

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                foreach (var item in list)
                {
                    item.Cts = new CancellationTokenSource();
                    Downloads.Add(item);
                }
            });

            // Wait for history before reconciling — otherwise we cannot match URL → EPUB path.
            await HistoryService.Instance.LoadedTask;

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                foreach (var item in list)
                {
                    if (item.Status is DownloadStatus.Downloading or DownloadStatus.Resuming
                        or DownloadStatus.Pending)
                    {
                        item.Status = DownloadStatus.Pending;
                        item.StatusText = "Queued — waiting for slot...";
                        item.ForceRebuild = false;
                    }
                    else if (item.Status == DownloadStatus.WaitingForCF)
                    {
                        // A Cloudflare wait cannot survive an app restart: its
                        // CookiesRefreshed subscription and 5-minute timeout live only
                        // inside the running download task, so the item would otherwise
                        // sit in WaitingForCF forever until the user taps Resume.
                        // Re-queue it exactly like a manual Resume so it re-enters the
                        // CF flow and re-arms the notification and timeout.
                        item.Status       = DownloadStatus.Pending;
                        item.StatusText   = "Queued — waiting for slot...";
                        item.CfRetryCount = 0;
                        item.ForceRebuild = false;
                    }
                }

                foreach (var item in list.Where(i => i.Status == DownloadStatus.Pending))
                {
                    if (TryAdoptExistingEpub(item))
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[DownloadManager] LoadQueueAsync adopted existing EPUB for '{item.Title}'");
                    }
                }

                UpdateQueuePositions();
            });

            // Reconcile: completed downloads that have no history entry are added to history now.
            // This covers novels that were downloaded before history.json existed, or whose
            // history entry was lost (e.g. reinstall wiped app-data but downloads.json survived
            // in an external backup, or the EPUB is stored as a content:// URI that the
            // filesystem scan in ReconstructHistoryFromEpubFiles cannot reach).
            var completedWithoutHistory = list
                .Where(i => i.Status == DownloadStatus.Completed &&
                            !string.IsNullOrWhiteSpace(i.Url) &&
                            !string.IsNullOrWhiteSpace(i.EpubPath) &&
                            !HistoryService.Instance.IsDismissed(i.Url, i.EpubPath) &&
                            HistoryService.Instance.FindMatching(i.Url, i.Chapters, i.ChapterFrom, i.Translate) == null)
                .ToList();

            foreach (var orphan in completedWithoutHistory)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DownloadManager] LoadQueueAsync: adding completed item '{orphan.Title}' to history (no existing entry found).");
                await HistoryService.Instance.AddAsync(orphan);
            }

            if (_pendingInteractiveCfItemId is Guid pendingCfId)
            {
                _pendingInteractiveCfItemId = null;
                var pendingItem = Downloads.FirstOrDefault(d => d.Id == pendingCfId);
                if (pendingItem != null)
                    Resume(pendingItem, interactiveCf: true);
            }

            if (Downloads.Any(d => d.Status == DownloadStatus.Pending))
                await ProcessQueueAsync();
        }
        catch { }
    }

    /// <summary>
    /// Cancel queued/active downloads matching the given URL, range, and translation mode.
    /// Used when opening an existing EPUB from history so a stale queue item cannot
    /// regenerate the file in the background.
    /// </summary>
    public void CancelActiveForUrl(string url, int chapters = 0, int chapterFrom = 0, bool? translate = null)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        bool shouldTranslate = ResolveTranslate(url, translate);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            var active = Downloads.Where(d =>
                HistoryService.Matches(d.Url, d.ChapterFrom, d.Chapters, d.Translate,
                                       url, chapterFrom, chapters, shouldTranslate) &&
                d.Status is DownloadStatus.Pending or DownloadStatus.Downloading
                    or DownloadStatus.Resuming).ToList();

            if (active.Count == 0) return;

            System.Diagnostics.Debug.WriteLine(
                $"[DownloadManager] CancelActiveForUrl: cancelling {active.Count} item(s) for {url}");

            foreach (var item in active)
            {
                item.StatusText = "Cancelled — EPUB already on device";
                item.Status     = DownloadStatus.Cancelled;
                item.Cts.Cancel();
            }
            _ = ProcessQueueAsync();
        });
    }

    /// <summary>
    /// If an accessible EPUB already exists for this item's URL, range, and translation mode,
    /// mark it completed without downloading. Returns true when an existing file was adopted.
    /// </summary>
    public bool TryAdoptExistingEpub(DownloadItem item)
    {
        if (item.ForceRebuild) return false;

        var existing = HistoryService.Instance.FindMatching(
            item.Url, item.Chapters, item.ChapterFrom, item.Translate);

        string? searchTitle = existing?.Title;
        if (string.IsNullOrWhiteSpace(searchTitle) && !string.IsNullOrWhiteSpace(item.Title))
            searchTitle = item.Title;

#if ANDROID
        string? path = null;
        if (existing != null && !string.IsNullOrWhiteSpace(existing.EpubPath) && Platforms.Android.EpubOpener.IsAccessible(existing.EpubPath))
        {
            path = Platforms.Android.EpubOpener.PreferFilesystemPath(existing.EpubPath);
        }
        else if (existing != null)
        {
            bool isDefaultVariant = item.ChapterFrom <= 1 && item.Chapters == 0
                && BookService.ShouldTranslate(item.Url, item.Translate) == BookService.ShouldTranslate(item.Url, true);
            if (isDefaultVariant)
            {
                path = Platforms.Android.EpubOpener.ResolveAccessiblePath(
                    existing.EpubPath, existing.Title, existing.Url);

                if (path == null && !string.IsNullOrWhiteSpace(searchTitle))
                    path = Platforms.Android.EpubOpener.FindExistingEpub(searchTitle, item.EpubPath);
            }
        }

        if (path == null) return false;

        System.Diagnostics.Debug.WriteLine(
            $"[DownloadManager] TryAdoptExistingEpub: adopting '{path}' for URL={item.Url}");

        if (existing != null && existing.EpubPath != path)
        {
            existing.EpubPath = path;
            existing.IsFileAvailable = true;
            _ = HistoryService.Instance.SaveAsync();
        }

        if (!string.IsNullOrWhiteSpace(existing?.Title))
        {
            item.Title          = existing.Title;
            item.Author         = existing.Author;
            item.OriginalTitle  = existing.Title;
            item.OriginalAuthor = existing.Author;
        }
        if (existing != null && existing.ChapterCount > 0)
        {
            item.TotalChapters = existing.ChapterCount;
        }

        item.EpubPath   = path;
        item.Progress   = 1.0;
        item.StatusText = "Done";
        item.Status     = DownloadStatus.Completed;
        return true;
#else
        return false;
#endif
    }

    private static bool ResolveTranslate(string url, bool? translate) =>
        BookService.ShouldTranslate(url,
            translate ?? Preferences.Default.Get("translate_to_english_enabled", true));

    /// <summary>
    /// Enqueue a new download.
    /// Returns the new item, or null if the URL is already actively running/queued.
    /// Use <see cref="FindExisting"/> first to check for duplicates before calling this.
    /// </summary>
    public DownloadItem Enqueue(string url, int chapters, string? coverUrl,
        int chapterFrom = 0, bool? translate = null, bool forceRebuild = false)
    {
        bool shouldTranslate = ResolveTranslate(url, translate);

#if ANDROID
        if (!forceRebuild)
        {
            var hist = HistoryService.Instance.FindMatching(url, chapters, chapterFrom, shouldTranslate);
            if (hist != null && !string.IsNullOrWhiteSpace(hist.EpubPath) && Platforms.Android.EpubOpener.IsAccessible(hist.EpubPath))
            {
                string existingPath = Platforms.Android.EpubOpener.PreferFilesystemPath(hist.EpubPath);
                System.Diagnostics.Debug.WriteLine(
                    $"[DownloadManager] Enqueue skipped — EPUB already exists at '{existingPath}' for {url}");
                var adopted = new DownloadItem
                {
                    Url           = url,
                    Chapters      = chapters,
                    CoverUrl      = coverUrl ?? "",
                    ChapterFrom   = chapterFrom,
                    Translate     = shouldTranslate,
                    ForceRebuild  = false,
                    Status        = DownloadStatus.Completed,
                    EpubPath      = existingPath,
                    Progress      = 1.0,
                    StatusText    = "Done",
                    EnqueuedAt    = DateTime.UtcNow,
                    Title         = hist.Title ?? "",
                    Author        = hist.Author ?? "",
                    TotalChapters = hist.ChapterCount,
                };
                MainThread.BeginInvokeOnMainThread(() => Downloads.Insert(0, adopted));
                return adopted;
            }
        }
#endif

        var item = new DownloadItem
        {
            Url          = url,
            Chapters     = chapters,
            CoverUrl     = coverUrl ?? "",
            ChapterFrom  = chapterFrom,
            Translate    = shouldTranslate,
            ForceRebuild = forceRebuild,
            Status       = DownloadStatus.Pending,
            EnqueuedAt   = DateTime.UtcNow
        };

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Downloads.Insert(0, item);
            _ = ProcessQueueAsync();
        });
        return item;
    }

    /// <summary>
    /// Returns any existing download item matching the given URL, chapter range, and translation mode, or null if none.
    /// </summary>
    public DownloadItem? FindExisting(string url, int chapters = 0, int chapterFrom = 0, bool? translate = null)
    {
        bool shouldTranslate = ResolveTranslate(url, translate);
        return Downloads.FirstOrDefault(d =>
            HistoryService.Matches(d.Url, d.ChapterFrom, d.Chapters, d.Translate,
                                   url, chapterFrom, chapters, shouldTranslate));
    }

    /// <summary>Cancel a single download.</summary>
    public void Cancel(DownloadItem item)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            item.StatusText = "Cancelled";
            item.Status     = DownloadStatus.Cancelled;
            item.Cts.Cancel();
            _ = ProcessQueueAsync();
        });
    }

    /// <summary>Cancel all active downloads.</summary>
    public void CancelAll()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var activeOrPending = Downloads.Where(d => d.IsRunning || d.Status == DownloadStatus.Paused).ToList();
            foreach (var item in activeOrPending)
            {
                item.StatusText = "Cancelled";
                item.Status     = DownloadStatus.Cancelled;
                item.Cts.Cancel();
            }
            _ = ProcessQueueAsync();
        });
    }

    /// <summary>Pause a running/queued download.</summary>
    public void Pause(DownloadItem item)
    {
        if (item.Status is DownloadStatus.Downloading or DownloadStatus.Pending or DownloadStatus.Resuming)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                item.StatusText = "Paused";
                item.Status     = DownloadStatus.Paused;
                item.Cts.Cancel();
                _ = ProcessQueueAsync();
            });
        }
    }

    /// <summary>Resume a paused, failed, cancelled, or WaitingForCF download.</summary>
    public void Resume(DownloadItem item, bool interactiveCf = false)
    {
        if (item.Status is DownloadStatus.Paused or DownloadStatus.Failed or DownloadStatus.Cancelled or DownloadStatus.WaitingForCF)
        {
            if (interactiveCf)
            {
                try
                {
                    if (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri))
                        CancelCloudflareNotification(uri.Host);
                }
                catch { }
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (interactiveCf)
                    WebViewCloudflareBypass.ShowInteractiveLoadingOverlay(item.LastCfChallengeUrl ?? item.Url);

                item.Cts = new CancellationTokenSource();
                // Reset the CF retry counter so manual retries don't consume the automatic cap.
                item.CfRetryCount = 0;
                item.ForceInteractiveCf = interactiveCf;
                item.StatusText = interactiveCf
                    ? "Opening Cloudflare verification..."
                    : "Queued — waiting for slot...";
                item.Status     = DownloadStatus.Pending;
                _ = ProcessQueueAsync();
            });
        }
    }

    /// <summary>
    /// Resumes an item by ID (e.g. from a notification tap), queuing it if the
    /// download list has not finished loading on cold start.
    /// </summary>
    public void ResumeById(Guid itemId, bool interactiveCf = false)
    {
        var item = Downloads.FirstOrDefault(d => d.Id == itemId);
        if (item != null)
        {
            Resume(item, interactiveCf);
            return;
        }

        if (interactiveCf)
            _pendingInteractiveCfItemId = itemId;
    }

    /// <summary>Pause all running/queued downloads.</summary>
    public void PauseAll()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var activeOrPending = Downloads.Where(d => d.Status is DownloadStatus.Downloading or DownloadStatus.Pending or DownloadStatus.Resuming).ToList();
            foreach (var item in activeOrPending)
            {
                item.StatusText = "Paused";
                item.Status     = DownloadStatus.Paused;
                item.Cts.Cancel();
            }
            _ = ProcessQueueAsync();
        });
    }

    /// <summary>Resume all paused downloads.</summary>
    public void ResumeAll()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var paused = Downloads.Where(d => d.Status == DownloadStatus.Paused).ToList();
            foreach (var item in paused)
            {
                item.Cts = new CancellationTokenSource();
                item.StatusText = "Queued — waiting for slot...";
                item.Status     = DownloadStatus.Pending;
            }
            _ = ProcessQueueAsync();
        });
    }

    /// <summary>
    /// Generates a sample EPUB from chapters downloaded so far for a download item.
    /// If the item is currently running, it pauses first.
    /// </summary>
    public async Task<string?> GenerateSampleEpubAsync(DownloadItem item)
    {
        if (item == null) return null;

#if ANDROID
        // Sample EPUB export is not supported on Android. Report this *before* touching the
        // item's status, otherwise the pause below would leave a running download stuck in Paused.
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var mainPage = Application.Current?.Windows.FirstOrDefault()?.Page;
            if (mainPage != null)
            {
                await mainPage.DisplayAlertAsync("Sample EPUB",
                    "Sample EPUB generation is disabled on Android to maximize download performance.", "OK");
            }
        });
        return null;
#else
        // If running, pause first
        if (item.Status is DownloadStatus.Downloading or DownloadStatus.Pending or DownloadStatus.Resuming)
        {
            Pause(item);
            await Task.Delay(600); // Allow active worker loop to observe cancellation & stop cleanly
        }

        string cacheDir = GetCacheDirectory();
        string checkpointPath = CheckpointService.GetCheckpointPath(
            GetCheckpointDirectory(), item.Url, item.Translate, item.ChapterFrom, item.Chapters);
        int savedCount = CheckpointService.CountSaved(checkpointPath);

        if (savedCount == 0)
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var mainPage = Application.Current?.Windows.FirstOrDefault()?.Page;
                if (mainPage != null)
                {
                    await mainPage.DisplayAlertAsync("Sample EPUB",
                        "No chapters downloaded yet to generate sample EPUB.", "OK");
                }
            });
            return null;
        }

        System.Diagnostics.Debug.WriteLine($"[DownloadManager] Generating sample EPUB for '{item.Title}' ({savedCount} chapters)...");

        try
        {
            var savedChapters = await CheckpointService.LoadAllSavedChaptersAsync(checkpointPath);
            if (savedChapters.Count == 0)
            {
                System.Diagnostics.Debug.WriteLine("[DownloadManager] Sample EPUB: Checkpoint contains no valid chapter data.");
                return null;
            }

            string tempSamplePath = Path.Combine(cacheDir, $"_shuka_sample_{item.Id:N}.epub");
            if (File.Exists(tempSamplePath)) File.Delete(tempSamplePath);

            byte[]? coverBytes = null;
            string coverMime = "image/jpeg";
            if (!string.IsNullOrWhiteSpace(item.CoverUrl))
            {
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    coverBytes = await http.GetByteArrayAsync(item.CoverUrl);
                    if (coverBytes != null && coverBytes.Length >= 4)
                    {
                        if (coverBytes[0] == 0x89 && coverBytes[1] == 0x50) coverMime = "image/png";
                        else if (coverBytes[0] == 0xFF && coverBytes[1] == 0xD8) coverMime = "image/jpeg";
                        else if (coverBytes[0] == 0x47 && coverBytes[1] == 0x49) coverMime = "image/gif";
                    }
                }
                catch { }
            }

            EpubBuilder.Build(
                tempSamplePath,
                item.OriginalTitle ?? item.Title,
                item.Title,
                item.OriginalAuthor ?? item.Author,
                item.Author,
                savedChapters,
                coverBytes,
                coverMime,
                item.Translate);

            string rawTitle = item.Title;
            string finalName = SanitizeFileName(rawTitle) + $"_sample_ch1-{savedChapters.Count}";

            string finalPath = await CopyToOutputAsync(tempSamplePath, finalName, CancellationToken.None);

            System.Diagnostics.Debug.WriteLine($"[DownloadManager] Saved sample EPUB ({savedChapters.Count} chapters): {finalPath}");

            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var mainPage = Application.Current?.Windows.FirstOrDefault()?.Page;
                if (mainPage != null)
                {
                    await mainPage.DisplayAlertAsync("Sample EPUB Generated",
                        $"Exported {savedChapters.Count} downloaded chapter(s) as EPUB:\n\n{finalPath}", "OK");
                }
            });

            return finalPath;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DownloadManager] Failed to generate sample EPUB: {ex.Message}");
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var mainPage = Application.Current?.Windows.FirstOrDefault()?.Page;
                if (mainPage != null)
                {
                    await mainPage.DisplayAlertAsync("Error",
                        $"Could not generate sample EPUB: {ex.Message}", "OK");
                }
            });
            return null;
        }
#endif
    }

    public void MoveUp(DownloadItem item)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            int index = Downloads.IndexOf(item);
            if (index > 0)
            {
                Downloads.Move(index, index - 1);
                _ = ProcessQueueAsync();
            }
        });
    }

    public void MoveDown(DownloadItem item)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            int index = Downloads.IndexOf(item);
            if (index >= 0 && index < Downloads.Count - 1)
            {
                Downloads.Move(index, index + 1);
                _ = ProcessQueueAsync();
            }
        });
    }

    public void MoveToTop(DownloadItem item)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            int index = Downloads.IndexOf(item);
            if (index > 0)
            {
                Downloads.Move(index, 0);
                _ = ProcessQueueAsync();
            }
        });
    }

    public void MoveToBottom(DownloadItem item)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            int index = Downloads.IndexOf(item);
            if (index >= 0 && index < Downloads.Count - 1)
            {
                Downloads.Move(index, Downloads.Count - 1);
                _ = ProcessQueueAsync();
            }
        });
    }

    public void Sort(string criterion)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            List<DownloadItem> sorted;
            switch (criterion)
            {
                case "Title (A-Z)":
                    sorted = Downloads.OrderBy(d => d.Title, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
                case "Title (Z-A)":
                    sorted = Downloads.OrderByDescending(d => d.Title, StringComparer.OrdinalIgnoreCase).ToList();
                    break;
                case "Progress (Highest)":
                    sorted = Downloads.OrderByDescending(d => d.Progress).ToList();
                    break;
                case "Progress (Lowest)":
                    sorted = Downloads.OrderBy(d => d.Progress).ToList();
                    break;
                case "Date Added (Oldest)":
                    sorted = Downloads.OrderBy(d => d.EnqueuedAt).ToList();
                    break;
                case "Date Added (Newest)":
                default:
                    sorted = Downloads.OrderByDescending(d => d.EnqueuedAt).ToList();
                    break;
            }

            for (int i = 0; i < sorted.Count; i++)
            {
                int oldIndex = Downloads.IndexOf(sorted[i]);
                if (oldIndex != i)
                {
                    Downloads.Move(oldIndex, i);
                }
            }

            _ = ProcessQueueAsync();
        });
    }

    /// <summary>Remove all finished (done/cancelled/failed) items from the list.</summary>
    public void ClearHistory()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var finished = Downloads.Where(d => d.IsFinished).ToList();
            foreach (var item in finished)
                Downloads.Remove(item);
        });
    }

    /// <summary>Retry a failed or cancelled download — resumes from checkpoint if available.</summary>
    public DownloadItem? Retry(DownloadItem failed)
    {
        if (!failed.IsFailed && !failed.IsCancelled) return null;
        Resume(failed);
        return failed;
    }

    /// <summary>
    /// True when a chapter checkpoint still exists for this item, meaning the EPUB can be
    /// regenerated locally without re-downloading or re-translating anything.
    /// </summary>
    public bool HasRegeneratableCheckpoint(DownloadItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Url)) return false;
        try
        {
            string cp = CheckpointService.GetCheckpointPath(
                GetCheckpointDirectory(), item.Url, item.Translate, item.ChapterFrom, item.Chapters);
            return Directory.Exists(cp);
        }
        catch { return false; }
    }

    /// <summary>
    /// Rebuilds the EPUB from the already-downloaded/translated checkpoint chapters and saves
    /// it to the output folder. No chapter is fetched or translated again — chapters already in
    /// the checkpoint are skipped, so this recovers a download whose EPUB could not be written
    /// (e.g. a storage-permission failure) without starting over. Only the book's index page and
    /// cover image are re-fetched.
    /// </summary>
    public void RegenerateEpub(DownloadItem item)
    {
        if (item == null || !item.IsFinished) return;

        if (!HasRegeneratableCheckpoint(item))
        {
            _ = MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var page = Application.Current?.Windows.FirstOrDefault()?.Page;
                if (page != null)
                    await page.DisplayAlertAsync(
                        "Cannot Regenerate EPUB",
                        "The saved chapters for this novel are no longer available on this device.\n\n" +
                        "Please redownload the novel to generate the EPUB again.",
                        "OK");
            });
            return;
        }

        Translator.ClearGoogleRateLimit();

        // Re-enqueue through the normal pipeline: every chapter is already in the checkpoint so
        // DownloadChapters skips them all and only the EPUB build + save runs. ForceRebuild makes
        // sure we actually rebuild instead of adopting an existing file.
        MainThread.BeginInvokeOnMainThread(() =>
        {
            item.Cts             = new CancellationTokenSource();
            item.ForceRebuild    = true;
            item.Progress        = 0;
            item.UntranslatedCount = 0;
            item.FailedChapters  = new List<int>();
            item.StatusText      = "Regenerating EPUB from saved chapters...";
            item.Status          = DownloadStatus.Pending;
            _ = ProcessQueueAsync();
        });
    }

    /// <summary>Retranslates only the chapters that failed in a completed download.</summary>
    public void RetranslateFailedChapters(DownloadItem item)
    {
        // Only finished items (completed/failed/cancelled) can be retranslated — this
        // guarantees we never overlap with a download that is still queued or running.
        if (!item.IsFinished)
            return;

        // Prevent two retranslates for the same item running at once, but allow a
        // retry when a previous run is no longer in flight (e.g. it was frozen or
        // killed while the item was stuck showing "Resuming").
        lock (_retranslateGate)
        {
            if (!_retranslating.Add(item.Id))
                return;
        }

        Translator.ClearGoogleRateLimit();
        item.Status = DownloadStatus.Resuming;
        item.StatusText = "Retranslating failed chapters...";
        _ = ProcessRetranslateAsync(item);
    }

    private async Task ProcessRetranslateAsync(DownloadItem item)
    {
        void Log(string msg) =>
            item.AppendLog(msg);

        try
        {
            string cacheDir = GetCacheDirectory();
            string? checkpointPath = CheckpointService.GetCheckpointPath(
                GetCheckpointDirectory(), item.Url, item.Translate, item.ChapterFrom, item.Chapters);
            item.Cts = new CancellationTokenSource();
            var ct = item.Cts.Token;

#if ANDROID
            // Run under the same foreground service/wake-lock as downloads so the task
            // keeps running when the app is backgrounded or the screen turns off.
            DownloadForegroundService.Start();
#endif

            using var service = new BookService(new WebViewCloudflareBypass());
            var book = await service.GatherBookInfo(item.Url, item.Chapters, item.CoverUrl, Log, ct, item.ChapterFrom);

            // GatherBookInfo does not translate title/author — seed them from the saved item
            // so EpubBuilder.Build does not receive null TitleEn/AuthorEn (NullReferenceException).
            book.TitleEn  ??= !string.IsNullOrWhiteSpace(item.Title)  ? item.Title  : book.Title;
            book.AuthorEn ??= !string.IsNullOrWhiteSpace(item.Author) ? item.Author : book.Author;

            await service.DownloadCoverAsync(book.CoverUrl, Log, ct);

            var saved = checkpointPath != null
                ? await CheckpointService.LoadAsync(checkpointPath, book.Total)
                : null;

            if (saved != null)
            {
                var chapters = new List<(int Idx, string Title, string Text)>();
                var failedIndices = new List<int>();

                for (int i = 0; i < saved.Length; i++)
                {
                    if (saved[i] != null)
                    {
                        string t = saved[i]!.Value.title;
                        string txt = saved[i]!.Value.text;
                        if (txt.StartsWith("[Translation unavailable", StringComparison.OrdinalIgnoreCase))
                        {
                            failedIndices.Add(i + 1);
                        }
                        chapters.Add((i + 1, t, txt));
                    }
                }

                if (failedIndices.Count == 0 && item.FailedChapters.Count > 0)
                {
                    failedIndices.AddRange(item.FailedChapters);
                }

                if (failedIndices.Count > 0)
                {
                    service.LastTranslationFailures.Clear();
                    service.LastTranslationFailures.AddRange(failedIndices);

                    string tempPath = Path.Combine(cacheDir, $"_shuka_{item.Id:N}.epub");

                    var progress = new Progress<ProgressEventArgs>(p =>
                    {
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            item.StatusText = p.Message ?? $"Retranslating {p.Current}/{p.Total}...";
                            if (p.Total > 0) item.Progress = (double)p.Current / p.Total;
                        });

#if ANDROID
                        DownloadForegroundService.UpdateProgress(
                            item.Id,
                            !string.IsNullOrWhiteSpace(item.Title) && item.Title != "Loading..." ? item.Title : "Shuka",
                            p.Current,
                            p.Total);
#endif
                    });

                    var (resolved, remaining) = await service.RetranslateFailedChaptersAsync(
                        book, chapters, tempPath, checkpointPath, progress, Log, ct,
                        keepCheckpointOnSuccess: true);

                    string finalName = BuildOutputBaseName(book, item);

                    // Only copy to output if the EPUB was actually rebuilt (resolved > 0).
                    // When resolved == 0 the temp file was never created by RetranslateFailedChaptersAsync.
                    string finalPath = resolved > 0 && File.Exists(tempPath)
                        ? await CopyToOutputAsync(tempPath, finalName, ct, overwrite: true)
                        : item.EpubPath ?? "";

                    // Delete the checkpoint only once the rebuilt EPUB is safely on disk, so a
                    // failed save can still be regenerated without re-downloading.
                    if (resolved > 0 && remaining == 0 && checkpointPath != null)
                        CheckpointService.Delete(checkpointPath);
                    if (!string.IsNullOrEmpty(finalPath))
                        item.EpubPath = finalPath;
                    item.UntranslatedCount = remaining;
                    item.FailedChapters = new List<int>(service.LastTranslationFailures);

                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        item.Progress = 1.0;
                        if (remaining == 0)
                        {
                            item.StatusText = "Done (all retranslated)";
                        }
                        else
                        {
                            string chStr = item.FailedChapters.Count == 1
                                ? $"Ch {item.FailedChapters[0]}"
                                : (item.FailedChapters.Count <= 3 ? $"Ch {string.Join(", ", item.FailedChapters)}" : $"{remaining} ch");
                            // resolved == 0 means nothing could be translated this run
                            // (e.g. endpoints rate-limited) — say so instead of implying success.
                            item.StatusText = resolved == 0
                                ? $"Retranslate failed ({chStr} still untranslated — tap to retry)"
                                : $"Done ({chStr} untranslated — tap to retry)";
                        }
                        item.Status = DownloadStatus.Completed;
                    });

#if ANDROID
                    DownloadForegroundService.NotifyDone(
                        book.TitleEn ?? book.Title,
                        finalPath,
                        remaining,
                        item.FailedChapters,
                        item.Id.ToString());
#endif

                    Log($"Retranslation complete: {resolved} resolved, {remaining} remaining.");

                    // Keep persistent history entry updated with latest EPUB and completion state
                    await HistoryService.Instance.AddAsync(item);
                    return;
                }
            }

            // No failed chapters were found to retranslate. Do NOT silently restart the
            // whole download — report it and leave the item completed/retryable instead.
            Log("Retranslate skipped: no failed chapters found in the checkpoint.");
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                item.Status = DownloadStatus.Completed;
                item.StatusText = item.HasFailedChapters
                    ? "Retranslate unavailable (checkpoint missing — tap to retry)"
                    : "Nothing to retranslate";
            });
            await HistoryService.Instance.AddAsync(item);
        }
        catch (OperationCanceledException)
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                item.Status = DownloadStatus.Paused;
                item.StatusText = "Retranslation paused";
            });
        }
        catch (Exception ex)
        {
            Log($"Retranslation error: {ex.Message}");
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                item.Status = DownloadStatus.Completed;
                item.StatusText = $"Retranslate failed: {ex.Message}";
            });
        }
        finally
        {
            lock (_retranslateGate)
                _retranslating.Remove(item.Id);

#if ANDROID
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                // Drop this item from the shared notification; only tear the foreground
                // service down once nothing else is running.
                if (Downloads.Any(d => d.IsRunning))
                    DownloadForegroundService.CompleteProgress(item.Id);
                else
                    DownloadForegroundService.Stop();
            });
#endif
        }
    }

    /// <summary>Dismiss a failed or cancelled item from the list without retrying.</summary>
    public void Dismiss(DownloadItem item)
    {
        if (!item.IsFinished) return;
        MainThread.BeginInvokeOnMainThread(() => Downloads.Remove(item));
    }

    /// <summary>
    /// Redownload a completed novel from chapter 1.
    /// Clears the checkpoint so it starts fresh, preserves the cover URL,
    /// and forces a rebuild of the EPUB (bypasses any existing file).
    /// </summary>
    public void Redownload(DownloadItem item)
    {
        // Delete existing checkpoints (both the item's original range and chapterFrom: 0
        // which this redownload resets to) so we restart fresh from chapter 1.
        try
        {
            string checkpointDir = GetCheckpointDirectory();
            string cpOriginal = CheckpointService.GetCheckpointPath(
                checkpointDir, item.Url, item.Translate, item.ChapterFrom, item.Chapters);
            CheckpointService.Delete(cpOriginal);

            string cpFromZero = CheckpointService.GetCheckpointPath(
                checkpointDir, item.Url, item.Translate, 0, item.Chapters);
            if (!string.Equals(cpFromZero, cpOriginal, StringComparison.Ordinal))
                CheckpointService.Delete(cpFromZero);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DownloadManager.Redownload] Failed to delete checkpoint: {ex.Message}");
        }

        string preservedCover = item.CoverUrl; // remember the cover link

        MainThread.BeginInvokeOnMainThread(() =>
        {
            item.Cts             = new CancellationTokenSource();
            item.ForceRebuild    = true;
            item.ChapterFrom     = 0;
            item.Progress        = 0;
            item.UntranslatedCount = 0;
            item.FailedChapters  = new List<int>();
            item.CoverUrl        = preservedCover; // restore cover after property reset
            item.EpubPath        = null;
            item.StatusText      = "Queued";
            item.Status          = DownloadStatus.Pending;
            _ = ProcessQueueAsync();
        });
    }

    private const string PrefKeyDownloadPath    = "download_output_path";
    private const string PrefKeyDownloadTreeUri = "download_tree_uri";

    public async Task ProcessQueueAsync()
    {
        // Status/StatusText belong to UI-bound items and Downloads is an ObservableCollection,
        // so selection and mutation must run on the main thread. Callers include worker threads.
        if (!MainThread.IsMainThread)
        {
            await MainThread.InvokeOnMainThreadAsync(ProcessQueueAsync);
            return;
        }

        await _queueLock.WaitAsync();
        try
        {
            int maxConcurrent = 2;
            int activeCount = Downloads.Count(d => d.Status is DownloadStatus.Downloading or DownloadStatus.Resuming);

            while (activeCount < maxConcurrent)
            {
                var next = Downloads.FirstOrDefault(d => d.Status == DownloadStatus.Pending);
                if (next == null) break;

                // Set status synchronously to reserve slot
                next.Status = DownloadStatus.Resuming;
                next.StatusText = "Starting...";

                // Start execution asynchronously
                _ = Task.Run(() => RunAsync(next));
                activeCount++;
            }
        }
        catch { }
        finally
        {
            _queueLock.Release();
        }
    }

    private async Task RunAsync(DownloadItem item)
    {
        // noveldex.io is English-only — force translation off even for resumed/queued items
        item.Translate = BookService.ShouldTranslate(item.Url, item.Translate);

        var ct = item.Cts.Token;

        void Log(string msg) =>
            item.AppendLog(msg);

#if ANDROID
        DownloadForegroundService.Start();
#endif

        string tempPath = "";
        try
        {
#if ANDROID
            if (!item.ForceRebuild)
            {
                // RunAsync executes on a thread-pool thread (Task.Run), but
                // TryAdoptExistingEpub mutates bound properties (Title, Status,
                // Progress...). Marshal to the UI thread so PropertyChanged
                // fires there, matching the rest of the pipeline.
                bool adopted = false;
                await MainThread.InvokeOnMainThreadAsync(() => adopted = TryAdoptExistingEpub(item));
                if (adopted)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DownloadManager.RunAsync] Early-adopted existing EPUB for URL={item.Url}");
                    return;
                }
            }
#endif

            await MainThread.InvokeOnMainThreadAsync(() => item.Status = DownloadStatus.Downloading);

            bool interactiveCf = item.ForceInteractiveCf;
            item.ForceInteractiveCf = false;
            if (interactiveCf)
            {
                string verifyUrl = !string.IsNullOrWhiteSpace(item.LastCfChallengeUrl)
                    ? item.LastCfChallengeUrl
                    : item.Url;
                MainThread.BeginInvokeOnMainThread(() =>
                    item.StatusText = "Waiting for Cloudflare verification...");
                await WebViewCloudflareBypass.VerifyInteractivelyAsync(verifyUrl, ct);
            }

            MainThread.BeginInvokeOnMainThread(() =>
                item.StatusText = "Gathering book info...");
            using var service = new BookService(new WebViewCloudflareBypass(interactiveOnChallenge: false));

            ct.ThrowIfCancellationRequested();

            var book = await service.GatherBookInfo(
                item.Url, item.Chapters,
                string.IsNullOrWhiteSpace(item.CoverUrl) ? null : item.CoverUrl,
                Log, ct, item.ChapterFrom);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                item.Title          = book.TitleEn ?? book.Title;
                item.Author         = book.AuthorEn ?? book.Author;
                item.OriginalTitle  = book.Title;
                item.OriginalAuthor = book.Author;
                item.TotalChapters  = book.Total;
                if (string.IsNullOrWhiteSpace(item.CoverUrl) && !string.IsNullOrWhiteSpace(book.CoverUrl))
                {
                    item.CoverUrl = book.CoverUrl;
                }
            });

            Log($"Title:    {book.Title}");
            Log($"Author:   {book.Author}");
            Log($"Chapters: {book.Total}");
            Log($"Translate: {(item.Translate ? "Yes" : "No")}");

            MainThread.BeginInvokeOnMainThread(() =>
                item.StatusText = item.Translate ? $"Downloading & translating {book.Total} chapters..." : $"Downloading {book.Total} chapters...");

            long lastProgressUiMs = 0;
            var progress = new Progress<ProgressEventArgs>(p =>
            {
                long now = System.Environment.TickCount64;
                bool isDone = p.Current >= p.Total;
                if (isDone || (now - lastProgressUiMs) >= 250)
                {
                    lastProgressUiMs = now;
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        item.Progress    = p.Total > 0 ? (double)p.Current / p.Total : 0;
                        item.StatusText  = p.Message;
                    });

#if ANDROID
                    DownloadForegroundService.UpdateProgress(
                        item.Id,
                        !string.IsNullOrWhiteSpace(item.Title) && item.Title != "Loading..." ? item.Title : "Shuka",
                        p.Current,
                        p.Total);
#endif
                }
            });

            // Always write the EPUB to app-private cache first — avoids
            // UnauthorizedAccessException on scoped storage (Android 10+).
            // We copy/move to the user's chosen folder afterwards via SAF.
            string cacheDir = GetCacheDirectory();
            tempPath        = Path.Combine(cacheDir, $"_shuka_{item.Id:N}.epub");

            // Checkpoints live in app-private data (not the OS cache dir) so a paused/cancelled
            // download can resume even after Android reclaims cache space.
            string? checkpointPath = CheckpointService.GetCheckpointPath(
                GetCheckpointDirectory(), item.Url, item.Translate, item.ChapterFrom, item.Chapters);
            int savedCount = CheckpointService.CountSaved(checkpointPath);
            if (savedCount > 0)
                Log($"Resuming: {savedCount} chapters already done, continuing from ch{savedCount + 1}...");

            string epubPath = "";
            try
            {
                // keepCheckpointOnSuccess:true — the chapter checkpoint is only deleted below,
                // AFTER the EPUB has been copied to the output folder. If the copy fails (e.g. a
                // storage-permission error) the checkpoint survives so the EPUB can be regenerated
                // via "Regenerate EPUB" without re-downloading or re-translating anything.
                epubPath = await service.ProcessBook(book, tempPath, progress, Log, ct,
                    checkpointPath, item.Translate, keepCheckpointOnSuccess: true);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new Exception("A request timed out during processing. Please retry.");
            }

            ct.ThrowIfCancellationRequested();

            string finalName = BuildOutputBaseName(book, item);

            // Copy from cache to the user's chosen output folder via SAF.
            // Always overwrite so a re-download of the same range/mode replaces any stale file.
            string finalPath = await CopyToOutputAsync(epubPath, finalName, ct, overwrite: true);

            // The EPUB is now safely on disk — drop the checkpoint (unless some chapters failed
            // to translate, in which case it is kept so they can be retranslated later).
            if (checkpointPath != null && service.LastTranslationFailures.Count == 0)
                CheckpointService.Delete(checkpointPath);

            Log($"Saved: {finalPath}");

            // Update TotalChapters to reflect actual chapters downloaded (not website total).
            int actualChapterCount = service.LastChapters?.Count ?? 0;
            if (actualChapterCount > 0)
            {
                MainThread.BeginInvokeOnMainThread(() => item.TotalChapters = actualChapterCount);
            }

            int untranslatedCount = service.LastTranslationFailures.Count;
            var failedList = new List<int>(service.LastTranslationFailures);
            if (untranslatedCount > 0)
            {
                Log($"Completed with {untranslatedCount} untranslated chapter(s) due to translation limits.");
            }

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                item.Title      = book.TitleEn ?? book.Title;
                item.Author     = book.AuthorEn ?? book.Author;
                item.EpubPath   = finalPath;
                item.Progress   = 1.0;
                item.UntranslatedCount = untranslatedCount;
                item.FailedChapters = failedList;
                string statusMsg;
                if (item.StatusText != null && item.StatusText.Contains("is locked"))
                {
                    statusMsg = item.StatusText;
                }
                else if (untranslatedCount > 0)
                {
                    string chStr = failedList.Count == 1
                        ? $"Ch {failedList[0]}"
                        : (failedList.Count <= 3 ? $"Ch {string.Join(", ", failedList)}" : $"{untranslatedCount} ch");
                    statusMsg = $"Done ({chStr} untranslated — tap to retry)";
                }
                else
                {
                    statusMsg = "Done";
                }
                item.StatusText = statusMsg;
                item.Status     = DownloadStatus.Completed;
            });

            // Save to persistent history (cover cached locally)
            await HistoryService.Instance.AddAsync(item);

#if ANDROID
            DownloadForegroundService.NotifyDone(
                book.TitleEn ?? book.Title,
                finalPath,
                untranslatedCount,
                failedList,
                item.Id.ToString());

            // In-app alert if download finishes while user is inside the app
            if (untranslatedCount > 0)
            {
                _ = MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var mainPage = Application.Current?.Windows.FirstOrDefault()?.Page;
                    if (mainPage != null)
                    {
                        string chStr = failedList.Count == 1
                            ? $"Chapter {failedList[0]} is not translated."
                            : $"Chapters {string.Join(", ", failedList.Take(5))}{(failedList.Count > 5 ? "..." : "")} are not translated.";
                        bool retranslate = await mainPage.DisplayAlertAsync(
                            "Translation Incomplete",
                            $"{book.TitleEn ?? book.Title}\n{chStr}\n\nTranslate again now?",
                            "Translate Again",
                            "Later");
                        if (retranslate)
                        {
                            RetranslateFailedChapters(item);
                        }
                    }
                });
            }
#endif
        }
        catch (OperationCanceledException)
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (item.Status == DownloadStatus.Paused)
                {
                    Log("Download paused.");
                    item.StatusText = "Paused";
                }
                else if (item.Status == DownloadStatus.Cancelled)
                {
                    Log("Download cancelled.");
                    item.StatusText = "Cancelled";
                }
                else if (item.Status == DownloadStatus.Pending)
                {
                    Log("Download resumed.");
                }
                else
                {
                    Log("Download cancelled.");
                    item.StatusText = "Cancelled";
                    item.Status     = DownloadStatus.Cancelled;
                }

                // The slot this item was holding is now free — let the next pending item start.
                _ = ProcessQueueAsync();
            });
        }
        catch (Shuka.Core.CloudflareExpiredException ex)
        {
            if (!string.IsNullOrWhiteSpace(ex.FailedUrl))
                item.LastCfChallengeUrl = ex.FailedUrl;
            Log($"Cloudflare verification required for {ex.SiteUrl}.");

            // Retry once before bothering the user or parking the item:
            //  - ex.UserDismissed: the user closed the verify overlay, but the persistent
            //    WebView has almost always already stored cf_clearance by then — retrying
            //    immediately usually just works (that's why "Later" appeared to fix it),
            //    instead of idling in WaitingForCF for up to 5 minutes.
            //  - first miss: CF's JS challenge often resolves just past the silent window,
            //    so give it one more silent pass before popping a notification.
            bool quickRetry = ex.UserDismissed ? item.CfRetryCount < 3 : item.CfRetryCount == 0;
            if (quickRetry)
            {
                item.CfRetryCount++;
                Log(ex.UserDismissed
                    ? "Cloudflare overlay dismissed — retrying with the fresh cookie..."
                    : "Cloudflare check still settling — retrying silently before prompting...");
                await Task.Delay(1500); // let CookieManager.Flush() propagate to WebKit
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    item.Cts        = new CancellationTokenSource();
                    item.StatusText = "Retrying after Cloudflare check...";
                    item.Status     = DownloadStatus.Pending;
                    _ = ProcessQueueAsync();
                });
                return;
            }

            if (!ex.UserDismissed)
                NotifyCloudflareCookieExpired(ex.SiteUrl, item.Id, item.Title);

            if (item.CfRetryCount >= 3)
            {
                // Hit the retry cap — give up and mark Failed so the user knows to intervene.
                Log($"Cloudflare retry limit reached for {ex.SiteUrl}.");
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    item.StatusText = "Cloudflare verification needed — tap notification or Verify Human to retry.";
                    item.Status     = DownloadStatus.Failed;
                });
            }
            else
            {
                item.CfRetryCount++;
                Log($"Cloudflare verification required for {ex.SiteUrl} (attempt {item.CfRetryCount}/3). Waiting for cookie refresh...");
                System.Diagnostics.Debug.WriteLine($"[DownloadManager] WaitingForCF: attempt {item.CfRetryCount}/3 for {ex.SiteUrl}, item={item.Title}");

                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    item.StatusText = "Verification needed — tap notification or Verify Human to check the box";
                    item.Status     = DownloadStatus.WaitingForCF;
                });

                // One-shot subscription: when the user passes the CF challenge in WebBrowsePage
                // (or the hidden WebView resolves it), CookiesRefreshed fires and we re-queue.
                var cookieRefreshCts = new CancellationTokenSource();
                EventHandler? cookieHandler = null;
                cookieHandler = (_, _) =>
                {
                    // Unsubscribe immediately — one-shot
                    Platform.WebViewCloudflareBypass.CookiesRefreshed -= cookieHandler;
                    cookieRefreshCts.Cancel();
                    CancelCloudflareNotification(ex.SiteUrl);
                    System.Diagnostics.Debug.WriteLine($"[DownloadManager] CookiesRefreshed fired — scheduling re-queue for '{item.Title}' in 1.5s");

                    // Small delay so the CookieManager flush has fully propagated to WebKit
                    // before the persistent WebView starts its next navigation. Without this,
                    // the WebView may start loading before cf_clearance is visible and trigger
                    // a fresh CF challenge instead of passing with the new cookie.
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(1500); // let CookieManager.Flush() settle
                        await MainThread.InvokeOnMainThreadAsync(() =>
                        {
                            if (item.Status != DownloadStatus.WaitingForCF) return;
                            item.Cts = new CancellationTokenSource();
                            item.StatusText = "Queued — Cloudflare cookies refreshed";
                            item.Status     = DownloadStatus.Pending;
                            _ = ProcessQueueAsync();
                        });
                    });
                };
                Platform.WebViewCloudflareBypass.CookiesRefreshed += cookieHandler;

                // 5-minute timeout: if the event never fires, give up and mark Failed.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMinutes(5), cookieRefreshCts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        // Event fired before timeout — nothing to do.
                        return;
                    }

                    // Timeout expired without cookie refresh — unsubscribe and fail.
                    Platform.WebViewCloudflareBypass.CookiesRefreshed -= cookieHandler;
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        if (item.Status != DownloadStatus.WaitingForCF) return;
                        item.StatusText = "Cloudflare wait timed out — please retry manually.";
                        item.Status     = DownloadStatus.Failed;
                        _ = ProcessQueueAsync();
                    });
                });
            }
        }
        catch (Exception ex)
        {
            Log($"Error: {ex.Message}");
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                item.StatusText = $"Failed: {ex.Message}";
                item.Status     = DownloadStatus.Failed;
            });
        }
        finally
        {
            // Clean up temp file in cache
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                // Release is replaced by calling ProcessQueueAsync:
                _ = ProcessQueueAsync();

#if ANDROID
                if (Downloads.Any(d => d.IsRunning))
                    DownloadForegroundService.CompleteProgress(item.Id);
                else
                    DownloadForegroundService.Stop();
#endif
            });
        }
    }

    /// <summary>
    /// True when the app may write to public storage paths directly (legacy write access).
    /// On Android 11+ this requires All Files Access (MANAGE_EXTERNAL_STORAGE); without it,
    /// files must be written through SAF (DocumentsContract) instead.
    /// </summary>
    private static bool HasLegacyStorageWriteAccess()
    {
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            return global::Android.OS.Environment.IsExternalStorageManager;
        return true;
#else
        return true;
#endif
    }

    /// <summary>
    /// Copies the EPUB from the app cache to the user's chosen output folder.
    /// On Android uses SAF DocumentsContract when a tree URI is set so scoped
    /// storage restrictions are bypassed. Falls back to a plain File.Move on
    /// other platforms or when no tree URI is configured.
    /// Returns the final file path (or content URI string on Android SAF).
    /// </summary>
    private static async Task<string> CopyToOutputAsync(
        string sourcePath, string baseName, CancellationToken ct, bool overwrite = false)
    {
#if ANDROID
        string treeUriStr = Preferences.Default.Get(PrefKeyDownloadTreeUri, "");
        if (!string.IsNullOrWhiteSpace(treeUriStr))
        {
            try
            {
                var treeUri = global::Android.Net.Uri.Parse(treeUriStr)!;
                var ctx     = global::Android.App.Application.Context;
                var cr      = ctx.ContentResolver!;

                string fileName = baseName + ".epub";

                if (!overwrite)
                {
                    // Reuse an existing on-disk copy before creating a new SAF document.
                    foreach (string searchDir in Platforms.Android.EpubOpener.EnumerateDownloadDirectories())
                    {
                        string fsPath = Path.Combine(searchDir, fileName);
                        if (File.Exists(fsPath))
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[DownloadManager] EPUB already on disk \u2014 reusing: {fsPath}");
                            try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                            return fsPath;
                        }
                    }
                }
                else if (HasLegacyStorageWriteAccess())
                {
                    // Overwrite mode (retranslate): overwrite existing on-disk copy directly.
                    // Only safe with legacy write access — under scoped storage this raw File.Move
                    // throws EACCES, so fall through to the SAF document path below instead.
                    foreach (string searchDir in Platforms.Android.EpubOpener.EnumerateDownloadDirectories())
                    {
                        string fsPath = Path.Combine(searchDir, fileName);
                        if (File.Exists(fsPath))
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[DownloadManager] Overwriting existing EPUB on disk: {fsPath}");
                            File.Move(sourcePath, fsPath, overwrite: true);
                            return fsPath;
                        }
                    }
                }

                // Try to find existing file first \u2014 pass the original tree URI
                var docUri = FindFileInSafTree(cr, treeUri, fileName);

                if (docUri == null)
                {
                    // Build parent document URI to create the file under
                    var treeDocId  = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
                    var parentUri  = global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, treeDocId!);

                    // Create the document via SAF
                    docUri = global::Android.Provider.DocumentsContract.CreateDocument(
                        cr, parentUri!, "application/epub+zip", baseName);
                }

                if (docUri == null)
                    throw new Exception("Could not create document in selected folder.");

                // Stream the file into the SAF URI (mode "wt" truncates before writing)
                await using var src  = File.OpenRead(sourcePath);
                await using var dest = cr.OpenOutputStream(docUri, "wt")
                    ?? throw new Exception("Could not open output stream for SAF URI.");

                await src.CopyToAsync(dest, ct);

                try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                return docUri.ToString()!;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"[SAF] copy failed: {ex.Message}\n{ex}");
                // Surface the failure to the user so they know the EPUB ended up in app storage.
                _ = MainThread.InvokeOnMainThreadAsync(() =>
                {
                    var page = Microsoft.Maui.Controls.Application.Current?.Windows
                                   .FirstOrDefault()?.Page;
                    if (page != null)
                        _ = page.DisplayAlertAsync(
                            "Save Location Issue",
                            $"Could not save to your chosen Downloads folder (SAF write failed: {ex.Message}). The EPUB was saved to app storage instead. Go to Settings → Download Location to pick a folder again.",
                            "OK");
                });
            }
        }
#endif
        string dir       = GetOutputDirectory();
        string finalPath = Path.Combine(dir, baseName + ".epub");

        if (!overwrite)
        {
            // Guard against creating a duplicate if the EPUB already
            // exists at the destination (e.g. the earlier FindExistingEpub check missed
            // it because of a transient SAF permission issue).
            if (File.Exists(finalPath))
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DownloadManager] EPUB already exists at destination \u2014 discarding temp and reusing: {finalPath}");
                try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                return finalPath;
            }

            // Also check default Shuka folder when output dir differs (e.g. custom path changed)
            string defaultDir = GetDefaultOutputDirectory();
            if (!string.Equals(dir, defaultDir, StringComparison.OrdinalIgnoreCase))
            {
                string defaultPath = Path.Combine(defaultDir, baseName + ".epub");
                if (File.Exists(defaultPath))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DownloadManager] EPUB found in default folder \u2014 reusing: {defaultPath}");
                    try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                    return defaultPath;
                }
            }
        }
        else
        {
            // Overwrite mode (retranslate): also check the default Shuka folder.
            string defaultDir2 = GetDefaultOutputDirectory();
            if (!string.Equals(dir, defaultDir2, StringComparison.OrdinalIgnoreCase))
            {
                string defaultPath2 = Path.Combine(defaultDir2, baseName + ".epub");
                if (File.Exists(defaultPath2))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DownloadManager] Overwriting EPUB in default folder: {defaultPath2}");
                    File.Move(sourcePath, defaultPath2, overwrite: true);
                    return defaultPath2;
                }
            }
        }

        File.Move(sourcePath, finalPath, overwrite: true);
        return finalPath;
    }
    private static global::Android.Net.Uri? FindFileInSafTree(global::Android.Content.ContentResolver cr, global::Android.Net.Uri treeUri, string fileName)
    {
        try
        {
            // Must use GetTreeDocumentId (not GetDocumentId) for a tree URI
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
            System.Diagnostics.Debug.WriteLine($"[DownloadManager] FindFileInSafTree error: {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Directory holding per-book checkpoint folders. Lives in app-private data
    /// (FileSystem.AppDataDirectory) rather than the OS cache dir so paused/cancelled
    /// downloads survive "Clear cache" and system cache eviction.
    /// </summary>
    private static string GetCheckpointDirectory()
    {
        string dir = Path.Combine(FileSystem.AppDataDirectory, "checkpoints");
        MigrateLegacyCheckpointsOnce(dir);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static int _checkpointMigrationDone;

    /// <summary>One-time move of checkpoints written by older versions out of the cache dir.</summary>
    private static void MigrateLegacyCheckpointsOnce(string newDir)
    {
        if (Interlocked.Exchange(ref _checkpointMigrationDone, 1) != 0) return;
        try
        {
#if ANDROID
            CheckpointService.MigrateLegacyDirectory(
                newDir, global::Android.App.Application.Context.CacheDir!.AbsolutePath);
#else
            CheckpointService.MigrateLegacyDirectory(newDir, Path.GetTempPath());
#endif
        }
        catch { /* migration is best-effort */ }
    }

    /// <summary>App-private cache directory — always writable, no permissions needed.</summary>
    private static string GetCacheDirectory()
    {
#if ANDROID
        string dir = global::Android.App.Application.Context.CacheDir!.AbsolutePath;
#else
        string dir = Path.GetTempPath();
#endif
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Posts a notification telling the user that Cloudflare human verification is needed.
    /// Tapping the notification opens the app to DownloadsPage and immediately launches
    /// the interactive WebView overlay so the user can check the human verification box.
    /// </summary>
    private static void NotifyCloudflareCookieExpired(string siteHost, Guid itemId, string? bookTitle = null)
    {
#if ANDROID
        const string ChannelId = "shuka_cf_channel";
        var ctx = global::Android.App.Application.Context;

        // Ensure notification channel exists
        if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.O)
        {
#pragma warning disable CA1416
            var nm = (global::Android.App.NotificationManager?)
                ctx.GetSystemService(global::Android.Content.Context.NotificationService);
            if (nm?.GetNotificationChannel(ChannelId) == null)
            {
                var ch = new global::Android.App.NotificationChannel(
                    ChannelId, "Cloudflare Alerts",
                    global::Android.App.NotificationImportance.High)
                {
                    Description = "Alerts when Cloudflare human verification is needed"
                };
                nm?.CreateNotificationChannel(ch);
            }
#pragma warning restore CA1416
        }

        // Tapping the notification resumes the item with interactiveCf=true so the
        // verification WebView opens immediately for the user to check the box.
        var intent = new global::Android.Content.Intent(ctx, typeof(MainActivity));
        intent.SetAction(global::Android.Content.Intent.ActionMain);
        intent.AddCategory(global::Android.Content.Intent.CategoryLauncher);
        intent.AddFlags(global::Android.Content.ActivityFlags.NewTask | global::Android.Content.ActivityFlags.SingleTop);
        intent.PutExtra("resume_cf_item_id", itemId.ToString());

#pragma warning disable CA1416
        var pendingFlags = global::Android.OS.Build.VERSION.SdkInt >=
                           global::Android.OS.BuildVersionCodes.M
            ? global::Android.App.PendingIntentFlags.UpdateCurrent |
              global::Android.App.PendingIntentFlags.Immutable
            : global::Android.App.PendingIntentFlags.UpdateCurrent;
#pragma warning restore CA1416

        var pi = global::Android.App.PendingIntent.GetActivity(
            ctx, siteHost.GetHashCode(), intent, pendingFlags);

        if (pi == null) return;

        string targetLabel = !string.IsNullOrWhiteSpace(bookTitle) && bookTitle != "Loading..."
            ? $"\"{bookTitle}\""
            : siteHost;

#pragma warning disable CS8602
        var notification = new AndroidX.Core.App.NotificationCompat.Builder(ctx, ChannelId)
            .SetContentTitle("Cloudflare verification needed")
            .SetContentText($"Tap to verify you're human on {siteHost} and resume {targetLabel}.")
            .SetSmallIcon(global::Android.Resource.Drawable.StatSysWarning)
            .SetAutoCancel(true)
            .SetContentIntent(pi)
            .SetPriority(AndroidX.Core.App.NotificationCompat.PriorityHigh)
            .Build()!;
#pragma warning restore CS8602

        var mgr = AndroidX.Core.App.NotificationManagerCompat.From(ctx);
        mgr?.Notify(GetCfNotificationId(siteHost), notification);
#endif
    }

    private static int GetCfNotificationId(string siteHost)
        => Math.Abs(siteHost.GetHashCode() % 9000) + 3000;

    private static void CancelCloudflareNotification(string siteHost)
    {
#if ANDROID
        try
        {
            if (string.IsNullOrWhiteSpace(siteHost)) return;
            var ctx = global::Android.App.Application.Context;
            var mgr = AndroidX.Core.App.NotificationManagerCompat.From(ctx);
            mgr?.Cancel(GetCfNotificationId(siteHost));
        }
        catch { }
#endif
    }

    public static string GetOutputDirectory()
    {
        // Prefer the tree-URI path (set via folder picker)
#if ANDROID
        string treeUriStr = Preferences.Default.Get(PrefKeyDownloadTreeUri, "");
        if (!string.IsNullOrWhiteSpace(treeUriStr))
        {
            try
            {
                var uri  = global::Android.Net.Uri.Parse(treeUriStr)!;
                var docId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(uri);
                // Convert content URI → real file path for the public Downloads tree
                if (docId != null && docId.StartsWith("primary:"))
                {
                    string rel  = docId["primary:".Length..];
#pragma warning disable CA1422
                    string root = global::Android.OS.Environment
                        .ExternalStorageDirectory!.AbsolutePath;
#pragma warning restore CA1422
                    string path = Path.Combine(root, rel);
                    Directory.CreateDirectory(path);
                    return path;
                }
            }
            catch { /* fall through */ }
        }
#endif
        string saved = Preferences.Default.Get(PrefKeyDownloadPath, "");
        if (!string.IsNullOrWhiteSpace(saved))
        {
            try { Directory.CreateDirectory(saved); return saved; }
            catch { /* fall through to default */ }
        }
        return GetDefaultOutputDirectory();
    }

    public static void SetOutputDirectory(string path)
    {
        Directory.CreateDirectory(path);
        Preferences.Default.Set(PrefKeyDownloadPath, path);
    }

#if ANDROID
    /// <summary>Persist a folder chosen via ACTION_OPEN_DOCUMENT_TREE.</summary>
    public static void SetOutputDirectoryFromUri(global::Android.Net.Uri treeUri)    {
        Preferences.Default.Set(PrefKeyDownloadTreeUri, treeUri.ToString());
        Preferences.Default.Remove(PrefKeyDownloadPath); // clear any old manual path
    }
#endif

    public static void ResetOutputDirectory()
    {
        Preferences.Default.Remove(PrefKeyDownloadPath);
        Preferences.Default.Remove(PrefKeyDownloadTreeUri);
    }

    private static string GetDefaultOutputDirectory()
    {
#if ANDROID
        // Prefer the public Downloads/Shuka folder — accessible from any file manager.
        // This works when the SAF tree URI has been granted (CopyToOutputAsync uses SAF),
        // or on devices where direct filesystem access to Downloads is still allowed.
        // Falls back to app-specific external storage (no-permission-needed) as a safety net.
        try
        {
            var downloads = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDownloads)!.AbsolutePath;
            string dir = Path.Combine(downloads, "Shuka");
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            // Android 10+ scoped storage: fall back to app-specific external storage.
            // User can grant proper Downloads access via the first-launch folder prompt.
            var externalFilesDir = global::Android.App.Application.Context
                .GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads);
            string dir = externalFilesDir != null
                ? Path.Combine(externalFilesDir.AbsolutePath, "Shuka")
                : Path.Combine(FileSystem.AppDataDirectory, "Shuka");
            Directory.CreateDirectory(dir);
            return dir;
        }
#else
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Shuka");
        Directory.CreateDirectory(dir);
        return dir;
#endif
    }

    private static string BuildOutputBaseName(BookInfo book, DownloadItem item)
    {
        string baseName = SanitizeFileName(book.TitleEn ?? book.Title);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = SanitizeFileName(book.Title);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = SanitizeFileName(Regex.Match(book.IndexUrl, @"/n/([^/?#]+)").Groups[1].Value);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = $"novel_{item.Id:N8}";

        int from  = book.ChapterFrom > 0 ? book.ChapterFrom : item.ChapterFrom;
        int limit = book.ChapterLimit > 0 ? book.ChapterLimit : item.Chapters;
        int startCh = from > 0 ? from : 1;
        string rangeSuffix = (from > 1 || limit > 0) && book.Total > 0
            ? $"_ch{startCh}-{startCh + book.Total - 1}"
            : "";

        bool isOriginal = !BookService.ShouldTranslate(book.IndexUrl, item.Translate)
                       && BookService.ShouldTranslate(book.IndexUrl, true);
        string suffix = rangeSuffix + (isOriginal ? "-original" : "");

        if (suffix.Length > 0)
        {
            string stem = baseName[..Math.Min(baseName.Length, 60)].TrimEnd('_');
            baseName = (string.IsNullOrEmpty(stem) ? $"novel_{item.Id:N8}" : stem) + suffix;
        }
        return baseName;
    }

    private static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = Regex.Replace(name, @"_+", "_").Trim('_');
        return name.Length > 80 ? name[..80] : name;
    }

    /// <summary>
    /// Returns a path that doesn't collide with any existing file.
    /// e.g. Title.epub → Title (2).epub → Title (3).epub …
    /// </summary>
    private static string ResolveUniqueFilePath(string dir, string baseName)
    {
        string candidate = Path.Combine(dir, baseName + ".epub");
        if (!File.Exists(candidate))
            return candidate;

        int n = 2;
        do
        {
            candidate = Path.Combine(dir, $"{baseName} ({n}).epub");
            n++;
        }
        while (File.Exists(candidate));

        return candidate;
    }
}
