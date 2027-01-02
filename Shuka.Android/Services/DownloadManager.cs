using System.Collections.ObjectModel;
using System.ComponentModel;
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

    public ObservableCollectionEx<DownloadItem> Downloads { get; } = new();

    private bool _suppressAutoSave;

    // Lock for queue processing to ensure serialized checks
    private readonly SemaphoreSlim _queueLock = new(1, 1);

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
            if (!_suppressAutoSave)
                _ = SaveQueueAsync(includeExternalBackup: true);
            UpdateQueuePositions();
        };

        _ = LoadQueueAsync();
    }

    public Task SaveQueueAsync(bool includeExternalBackup = false) =>
        // Downloads is an ObservableCollection owned by the UI thread — hand the store a
        // snapshot producer that enumerates it there.
        DownloadQueueStore.SaveAsync(
            async () => MainThread.IsMainThread
                ? Downloads.ToList()
                : await MainThread.InvokeOnMainThreadAsync(() => Downloads.ToList()),
            includeExternalBackup);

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
            var list = await DownloadQueueStore.LoadItemsAsync();

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                _suppressAutoSave = true;
                try
                {
                    foreach (var item in list)
                    {
                        item.ResetCts();
                        RegisterItemChange(item);
                    }
                    Downloads.AddRange(list);
                }
                finally
                {
                    _suppressAutoSave = false;
                }
            });

            // Wait for history before reconciling — otherwise we cannot match URL → EPUB path.
            await HistoryService.Instance.LoadedTask;

#if ANDROID
            // Warm the recursive EPUB index before deciding what to re-run. A queued item may
            // already have its EPUB on disk — possibly moved into a user category folder (incl. an
            // SD card). Without a warm index the adoption check below cannot find it, so the item
            // re-downloads and writes a NEW EPUB into the default output folder next to the moved one.
            try { await Platforms.Android.EpubOpener.WarmEpubIndexAsync(); } catch { }
#endif

            // Re-queue unfinished items on the UI thread, then resolve any existing EPUB paths
            // off the UI thread before applying adoptions back on the main thread.
            var candidatesToAdopt = new List<DownloadItem>();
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

                    if (item.Status == DownloadStatus.Pending && !item.ForceRebuild)
                        candidatesToAdopt.Add(item);
                }

                UpdateQueuePositions();
            });

            var adoptions = new List<(DownloadItem Item, HistoryEntry? Existing, string Path)>();
            foreach (var item in candidatesToAdopt)
            {
                var (existing, path) = ResolveExistingEpubForAdoption(item);
                if (path != null)
                    adoptions.Add((item, existing, path));
            }

            if (adoptions.Count > 0)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    foreach (var (item, existing, path) in adoptions)
                    {
                        ApplyExistingEpubAdoption(item, existing, path);
                        System.Diagnostics.Debug.WriteLine(
                            $"[DownloadManager] LoadQueueAsync adopted existing EPUB for '{item.Title}'");
                    }

                    UpdateQueuePositions();
                });
            }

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

    private static (HistoryEntry? Existing, string? Path) ResolveExistingEpubForAdoption(DownloadItem item)
    {
        if (item.ForceRebuild) return (null, null);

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

        return (existing, path);
#else
        return (existing, null);
#endif
    }

    private static void ApplyExistingEpubAdoption(DownloadItem item, HistoryEntry? existing, string path)
    {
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
    }

    /// <summary>
    /// If an accessible EPUB already exists for this item's URL, range, and translation mode,
    /// mark it completed without downloading. Returns true when an existing file was adopted.
    /// </summary>
    public bool TryAdoptExistingEpub(DownloadItem item)
    {
        var (existing, path) = ResolveExistingEpubForAdoption(item);
        if (path == null) return false;

        ApplyExistingEpubAdoption(item, existing, path);
        return true;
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
            // Prefer the stored path, but fall back to a full resolve so an EPUB the user moved into
            // another folder (incl. an SD card) still counts as "already downloaded" — otherwise we
            // would queue a job that regenerates a duplicate alongside the moved file.
            string? existingPath = hist != null && !string.IsNullOrWhiteSpace(hist.EpubPath)
                ? (Platforms.Android.EpubOpener.IsAccessible(hist.EpubPath)
                    ? Platforms.Android.EpubOpener.PreferFilesystemPath(hist.EpubPath)
                    : Platforms.Android.EpubOpener.ResolveAccessiblePath(hist.EpubPath, hist.Title, hist.Url))
                : null;

            if (hist != null && existingPath != null)
            {
                if (hist.EpubPath != existingPath)
                {
                    hist.EpubPath        = existingPath;
                    hist.IsFileAvailable = true;
                    _ = HistoryService.Instance.SaveAsync();
                }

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
                // Insert synchronously (marshalled to the UI thread when needed) so the item
                // is in the collection before we return — otherwise an immediate FindExisting()
                // lookup on the caller's thread can miss it.
                if (MainThread.IsMainThread)
                    Downloads.Insert(0, adopted);
                else
                    MainThread.InvokeOnMainThreadAsync(() => Downloads.Insert(0, adopted))
                        .GetAwaiter().GetResult();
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

        // Insert synchronously (marshalled to the UI thread when needed) so the item is in the
        // collection before we return — otherwise an immediate FindExisting() lookup on the
        // caller's thread can miss it.
        if (MainThread.IsMainThread)
        {
            Downloads.Insert(0, item);
            _ = ProcessQueueAsync();
        }
        else
        {
            MainThread.InvokeOnMainThreadAsync(() =>
            {
                Downloads.Insert(0, item);
                _ = ProcessQueueAsync();
            }).GetAwaiter().GetResult();
        }
        return item;
    }

    /// <summary>
    /// Returns any existing download item matching the given URL, chapter range, and translation mode, or null if none.
    /// </summary>
    public DownloadItem? FindExisting(string url, int chapters = 0, int chapterFrom = 0, bool? translate = null)
    {
        bool shouldTranslate = ResolveTranslate(url, translate);

        // Snapshot the UI-bound collection on the main thread — enumerating it from a
        // background thread (e.g. LoadQueueAsync) can race a user delete and throw
        // InvalidOperationException: Collection was modified.
        var snapshot = MainThread.IsMainThread
            ? Downloads.ToList()
            : MainThread.InvokeOnMainThreadAsync(() => Downloads.ToList()).GetAwaiter().GetResult();

        return snapshot.FirstOrDefault(d =>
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
                        DownloadNotifier.CancelCloudflareNotification(uri.Host);
                }
                catch { }
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (interactiveCf)
                    WebViewCloudflareBypass.ShowInteractiveLoadingOverlay(item.LastCfChallengeUrl ?? item.Url);

                item.ResetCts();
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
                item.ResetCts();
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
            // Locked/paywalled chapters are checkpointed as empty records so a resume skips
            // them; drop those so they do not become blank pages in the sample EPUB.
            var savedChapters = (await CheckpointService.LoadAllSavedChaptersAsync(checkpointPath))
                .Where(c => !string.IsNullOrWhiteSpace(c.Text))
                .ToList();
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
            string finalName = OutputDirectoryService.SanitizeFileName(rawTitle) + $"_sample_ch1-{savedChapters.Count}";

            string finalPath = await OutputDirectoryService.CopyToOutputAsync(tempSamplePath, finalName, CancellationToken.None);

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

            Downloads.Reset(sorted);

            _ = ProcessQueueAsync();
        });
    }

    /// <summary>Remove all finished (done/cancelled/failed) items from the list.</summary>
    public void ClearHistory()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var finished = Downloads.Where(d => d.IsFinished).ToList();
            if (finished.Count == 0) return;

            foreach (var item in finished)
                item.PropertyChanged -= OnItemPropertyChanged;
            Downloads.RemoveRange(finished);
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
            item.ResetCts();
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
            var ct = item.ResetCts().Token;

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
                for (int i = 0; i < saved.Length; i++)
                {
                    if (saved[i] != null)
                        chapters.Add((i + 1, saved[i]!.Value.title, saved[i]!.Value.text));
                }

                // Union of the checkpoint failures and the item's recorded failures, so a chapter
                // flagged without the visible notice (e.g. only leftover Chinese) is still retried
                // instead of silently reporting "all retranslated" while it stays untranslated.
                var failedIndices = BookService.CollectRetranslationFailures(saved, item.FailedChapters);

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

                    string finalName = OutputDirectoryService.BuildOutputBaseName(book, item);

                    // Only copy to output if the EPUB was actually rebuilt (resolved > 0).
                    // When resolved == 0 the temp file was never created by RetranslateFailedChaptersAsync.
                    string finalPath = resolved > 0 && File.Exists(tempPath)
                        ? await OutputDirectoryService.CopyToOutputAsync(tempPath, finalName, ct, overwrite: true)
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
                            item.StatusText = item.Translate ? "Done (all retranslated)" : "Done (all chapters downloaded)";
                        }
                        else
                        {
                            string chStr = item.FailedChapters.Count == 1
                                ? $"Ch {item.FailedChapters[0]}"
                                : (item.FailedChapters.Count <= 3 ? $"Ch {string.Join(", ", item.FailedChapters)}" : $"{remaining} ch");
                            // resolved == 0 means nothing could be recovered this run
                            // (e.g. endpoints rate-limited) — say so instead of implying success.
                            item.StatusText = resolved == 0
                                ? $"Retry failed ({chStr} still {item.FailedChaptersNoun} — tap to retry)"
                                : $"Done ({chStr} {item.FailedChaptersNoun} — tap to retry)";
                        }
                        item.Status = DownloadStatus.Completed;
                    });

#if ANDROID
                    DownloadForegroundService.NotifyDone(
                        book.TitleEn ?? book.Title,
                        finalPath,
                        remaining,
                        item.FailedChapters,
                        item.Id.ToString(),
                        item.Translate);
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
    /// Cancels an active or paused item if needed and removes it from <see cref="Downloads"/>
    /// synchronously on the main thread so re-enqueuing the same book does not leave duplicates.
    /// </summary>
    public void CancelAndDismiss(DownloadItem item)
    {
        void Remove()
        {
            if (!item.IsFinished)
            {
                item.StatusText = "Cancelled";
                item.Status     = DownloadStatus.Cancelled;
                try { item.Cts.Cancel(); } catch { }
            }
            item.PropertyChanged -= OnItemPropertyChanged;
            if (Downloads.Remove(item))
            {
                item.CancelAndDisposeCts();
                _ = ProcessQueueAsync();
            }
        }

        if (MainThread.IsMainThread)
            Remove();
        else
            MainThread.InvokeOnMainThreadAsync(Remove).GetAwaiter().GetResult();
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
            item.ResetCts();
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
                // Resolve the EPUB path on the background thread (RunAsync runs on Task.Run),
                // then marshal only the property mutations to the UI thread.
                var (existing, path) = ResolveExistingEpubForAdoption(item);
                if (path != null)
                {
                    await MainThread.InvokeOnMainThreadAsync(() =>
                        ApplyExistingEpubAdoption(item, existing, path));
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
            // Once the user has engaged (tapped Verify and completed the challenge), keep the
            // bypass interactive for the whole run: a mid-download challenge then shows the
            // overlay in place and continues, instead of aborting and bouncing back to a fresh
            // "verify" prompt. A first run with no engagement stays silent so it never hijacks
            // the UI uninvited.
            using var service = new BookService(new WebViewCloudflareBypass(interactiveOnChallenge: interactiveCf));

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

            string finalName = OutputDirectoryService.BuildOutputBaseName(book, item);

            // Copy from cache to the user's chosen output folder via SAF.
            // Always overwrite so a re-download of the same range/mode replaces any stale file.
            string finalPath = await OutputDirectoryService.CopyToOutputAsync(epubPath, finalName, ct, overwrite: true);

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
                Log(item.Translate
                    ? $"Completed with {untranslatedCount} untranslated chapter(s) due to translation limits."
                    : $"Completed with {untranslatedCount} chapter(s) that failed to download.");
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
                    statusMsg = $"Done ({chStr} {item.FailedChaptersNoun} — tap to retry)";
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
                item.Id.ToString(),
                item.Translate);

            // In-app alert if download finishes while user is inside the app
            if (untranslatedCount > 0)
            {
                _ = MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var mainPage = Application.Current?.Windows.FirstOrDefault()?.Page;
                    if (mainPage != null)
                    {
                        string chStr = item.Translate
                            ? (failedList.Count == 1
                                ? $"Chapter {failedList[0]} is not translated."
                                : $"Chapters {string.Join(", ", failedList.Take(5))}{(failedList.Count > 5 ? "..." : "")} are not translated.")
                            : (failedList.Count == 1
                                ? $"Chapter {failedList[0]} could not be downloaded."
                                : $"Chapters {string.Join(", ", failedList.Take(5))}{(failedList.Count > 5 ? "..." : "")} could not be downloaded.");
                        bool retranslate = await mainPage.DisplayAlertAsync(
                            item.Translate ? "Translation Incomplete" : "Download Incomplete",
                            $"{book.TitleEn ?? book.Title}\n{chStr}\n\n{(item.Translate ? "Translate again now?" : "Retry now?")}",
                            item.RetryActionLabel,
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
                    item.ResetCts();
                    item.StatusText = "Retrying after Cloudflare check...";
                    item.Status     = DownloadStatus.Pending;
                    _ = ProcessQueueAsync();
                });
                return;
            }

            if (!ex.UserDismissed)
                DownloadNotifier.NotifyCloudflareCookieExpired(ex.SiteUrl, item.Id, item.Title);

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
                    DownloadNotifier.CancelCloudflareNotification(ex.SiteUrl);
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
                            item.ResetCts();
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
                    finally
                    {
                        try { cookieRefreshCts.Dispose(); } catch { }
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

}
