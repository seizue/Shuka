using System.Collections.Specialized;
using System.ComponentModel;
using Shuka.Android.Behaviors;
using Shuka.Android.Platforms.Android;
using Shuka.Android.Services;

namespace Shuka.Android.Pages;

public partial class DownloadsPage : ContentPage
{
    public enum DownloadCategory
    {
        Downloading,
        Queued,
        Paused,
        Completed,
        Failed
    }

    private const string PrefKeyLastCategory = "last_download_category";

    private DownloadCategory _activeCategory = DownloadCategory.Downloading;
    private bool _isOptionsSheetOpen;
    private DownloadItem? _activeOptionsItem;
    private bool _isPageActionsSheetOpen;
    private bool _isCategoryPickerOpen;
    private bool _isSortSheetOpen;
    private bool _isLogSheetOpen;
    private DownloadItem? _activeLogItem;
    private bool _logFilterErrorsOnly;
    private System.Threading.CancellationTokenSource? _refreshCts;
    private List<Guid>? _currentFilteredIds;

    private bool _isVisible;
    private int _summaryAnimGen;

    private bool _optionsSheetLoaded;
    private Grid OptionsSheetOverlay = null!;
    private Border OptionsSheet = null!;
    private Label OptionsSheetSubtitle = null!;
    private Border OptionsSheetOpenBtn = null!;
    private Border OptionsSheetShareBtn = null!;
    private Border OptionsSheetRetranslateBtn = null!;
    private Label OptionsSheetRetranslateLabel = null!;
    private Border OptionsSheetRegenerateBtn = null!;
    private Border OptionsSheetRedownloadBtn = null!;
    private Border OptionsSheetCopyTitleBtn = null!;
    private Border OptionsSheetCopyAuthorBtn = null!;
    private Border OptionsSheetPauseBtn = null!;
    private Border OptionsSheetOpenInBrowserBtn = null!;
    private Border OptionsSheetResumeBtn = null!;
    private Label OptionsSheetResumeIcon = null!;
    private Label OptionsSheetResumeLabel = null!;
    private Border OptionsSheetCancelBtn = null!;
    private Border OptionsSheetMoveToTopBtn = null!;
    private Border OptionsSheetMoveUpBtn = null!;
    private Border OptionsSheetMoveDownBtn = null!;
    private Border OptionsSheetMoveToBottomBtn = null!;
    private Border OptionsSheetDismissBtn = null!;

    private bool _pageActionsSheetLoaded;
    private Grid PageActionsSheetOverlay = null!;
    private Border PageActionsSheet = null!;

    private bool _categoryPickerLoaded;
    private Grid CategoryPickerOverlay = null!;
    private Border CategoryPickerSheet = null!;
    private Border CategoryPickerDownloadingBtn = null!;
    private Label CategoryPickerDownloadingCount = null!;
    private Label CategoryPickerDownloadingCheck = null!;
    private Border CategoryPickerQueuedBtn = null!;
    private Label CategoryPickerQueuedCount = null!;
    private Label CategoryPickerQueuedCheck = null!;
    private Border CategoryPickerPausedBtn = null!;
    private Label CategoryPickerPausedCount = null!;
    private Label CategoryPickerPausedCheck = null!;
    private Border CategoryPickerCompletedBtn = null!;
    private Label CategoryPickerCompletedCount = null!;
    private Label CategoryPickerCompletedCheck = null!;
    private Border CategoryPickerFailedBtn = null!;
    private Label CategoryPickerFailedCount = null!;
    private Label CategoryPickerFailedCheck = null!;

    private bool _sortSheetLoaded;
    private Grid SortSheetOverlay = null!;
    private Border SortSheet = null!;

    private bool _logSheetLoaded;
    private Grid LogSheetOverlay = null!;
    private Border LogSheet = null!;
    private Label LogSheetNovelTitle = null!;
    private Border LogFilterAllBtn = null!;
    private Label LogFilterAllLabel = null!;
    private Border LogFilterErrorsBtn = null!;
    private Label LogFilterErrorsIcon = null!;
    private Label LogFilterErrorsLabel = null!;
    private ScrollView LogScrollView = null!;
    private Label LogContentLabel = null!;
    private Label LogStatsLabel = null!;

    private void EnsureOptionsSheet()
    {
        if (_optionsSheetLoaded) return;
        _optionsSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["OptionsSheetTemplate"]).CreateContent();
        OptionsSheetOverlay = overlay;
        OptionsSheet = (Border)overlay.FindByName("OptionsSheet");
        OptionsSheetSubtitle = (Label)overlay.FindByName("OptionsSheetSubtitle");
        OptionsSheetOpenBtn = (Border)overlay.FindByName("OptionsSheetOpenBtn");
        OptionsSheetShareBtn = (Border)overlay.FindByName("OptionsSheetShareBtn");
        OptionsSheetRetranslateBtn = (Border)overlay.FindByName("OptionsSheetRetranslateBtn");
        OptionsSheetRetranslateLabel = (Label)overlay.FindByName("OptionsSheetRetranslateLabel");
        OptionsSheetRegenerateBtn = (Border)overlay.FindByName("OptionsSheetRegenerateBtn");
        OptionsSheetRedownloadBtn = (Border)overlay.FindByName("OptionsSheetRedownloadBtn");
        OptionsSheetCopyTitleBtn = (Border)overlay.FindByName("OptionsSheetCopyTitleBtn");
        OptionsSheetCopyAuthorBtn = (Border)overlay.FindByName("OptionsSheetCopyAuthorBtn");
        OptionsSheetPauseBtn = (Border)overlay.FindByName("OptionsSheetPauseBtn");
        OptionsSheetOpenInBrowserBtn = (Border)overlay.FindByName("OptionsSheetOpenInBrowserBtn");
        OptionsSheetResumeBtn = (Border)overlay.FindByName("OptionsSheetResumeBtn");
        OptionsSheetResumeIcon = (Label)overlay.FindByName("OptionsSheetResumeIcon");
        OptionsSheetResumeLabel = (Label)overlay.FindByName("OptionsSheetResumeLabel");
        OptionsSheetCancelBtn = (Border)overlay.FindByName("OptionsSheetCancelBtn");
        OptionsSheetMoveToTopBtn = (Border)overlay.FindByName("OptionsSheetMoveToTopBtn");
        OptionsSheetMoveUpBtn = (Border)overlay.FindByName("OptionsSheetMoveUpBtn");
        OptionsSheetMoveDownBtn = (Border)overlay.FindByName("OptionsSheetMoveDownBtn");
        OptionsSheetMoveToBottomBtn = (Border)overlay.FindByName("OptionsSheetMoveToBottomBtn");
        OptionsSheetDismissBtn = (Border)overlay.FindByName("OptionsSheetDismissBtn");
        RootGrid.Children.Add(overlay);
    }

    private void EnsurePageActionsSheet()
    {
        if (_pageActionsSheetLoaded) return;
        _pageActionsSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["PageActionsSheetTemplate"]).CreateContent();
        PageActionsSheetOverlay = overlay;
        PageActionsSheet = (Border)overlay.FindByName("PageActionsSheet");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureCategoryPicker()
    {
        if (_categoryPickerLoaded) return;
        _categoryPickerLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["CategoryPickerTemplate"]).CreateContent();
        CategoryPickerOverlay = overlay;
        CategoryPickerSheet = (Border)overlay.FindByName("CategoryPickerSheet");
        CategoryPickerDownloadingBtn = (Border)overlay.FindByName("CategoryPickerDownloadingBtn");
        CategoryPickerDownloadingCount = (Label)overlay.FindByName("CategoryPickerDownloadingCount");
        CategoryPickerDownloadingCheck = (Label)overlay.FindByName("CategoryPickerDownloadingCheck");
        CategoryPickerQueuedBtn = (Border)overlay.FindByName("CategoryPickerQueuedBtn");
        CategoryPickerQueuedCount = (Label)overlay.FindByName("CategoryPickerQueuedCount");
        CategoryPickerQueuedCheck = (Label)overlay.FindByName("CategoryPickerQueuedCheck");
        CategoryPickerPausedBtn = (Border)overlay.FindByName("CategoryPickerPausedBtn");
        CategoryPickerPausedCount = (Label)overlay.FindByName("CategoryPickerPausedCount");
        CategoryPickerPausedCheck = (Label)overlay.FindByName("CategoryPickerPausedCheck");
        CategoryPickerCompletedBtn = (Border)overlay.FindByName("CategoryPickerCompletedBtn");
        CategoryPickerCompletedCount = (Label)overlay.FindByName("CategoryPickerCompletedCount");
        CategoryPickerCompletedCheck = (Label)overlay.FindByName("CategoryPickerCompletedCheck");
        CategoryPickerFailedBtn = (Border)overlay.FindByName("CategoryPickerFailedBtn");
        CategoryPickerFailedCount = (Label)overlay.FindByName("CategoryPickerFailedCount");
        CategoryPickerFailedCheck = (Label)overlay.FindByName("CategoryPickerFailedCheck");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureSortSheet()
    {
        if (_sortSheetLoaded) return;
        _sortSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["SortSheetTemplate"]).CreateContent();
        SortSheetOverlay = overlay;
        SortSheet = (Border)overlay.FindByName("SortSheet");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureLogSheet()
    {
        if (_logSheetLoaded) return;
        _logSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["LogSheetTemplate"]).CreateContent();
        LogSheetOverlay = overlay;
        LogSheet = (Border)overlay.FindByName("LogSheet");
        LogSheetNovelTitle = (Label)overlay.FindByName("LogSheetNovelTitle");
        LogFilterAllBtn = (Border)overlay.FindByName("LogFilterAllBtn");
        LogFilterAllLabel = (Label)overlay.FindByName("LogFilterAllLabel");
        LogFilterErrorsBtn = (Border)overlay.FindByName("LogFilterErrorsBtn");
        LogFilterErrorsIcon = (Label)overlay.FindByName("LogFilterErrorsIcon");
        LogFilterErrorsLabel = (Label)overlay.FindByName("LogFilterErrorsLabel");
        LogScrollView = (ScrollView)overlay.FindByName("LogScrollView");
        LogContentLabel = (Label)overlay.FindByName("LogContentLabel");
        LogStatsLabel = (Label)overlay.FindByName("LogStatsLabel");
        RootGrid.Children.Add(overlay);
    }

    public DownloadsPage()
    {
        InitializeComponent();

        _activeCategory = (DownloadCategory)Preferences.Default.Get(PrefKeyLastCategory, (int)DownloadCategory.Queued);

        // Apply lightweight selector state; list filtering runs either during background
        // prewarm or in OnAppearing after the tab slide completes.
        UpdateCategorySelectorUI(_activeCategory);

        // Same RecyclerView tuning the History grid uses: no reset animator, an item-view cache,
        // a per-type recycled pool and a few spare ViewHolders. Without it the 100+ completed
        // cards are re-inflated on every scroll and every ItemsSource reset animates each cell.
        ConfigureCollectionViewRecycler(DownloadsCollectionView,
            fixedItemSize: false, itemCacheSize: 6, maxPoolPerType: 12, prewarmPoolCount: 6);
    }

    internal void PrewarmData()
    {
        if (Handler == null || _isVisible)
            return;

        RefreshUI(immediate: true);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _isVisible = true;
        MainActivity.Instance?.SetTabBarVisible(true);

        // Prepare the off-screen start state and lightweight subscriptions before starting
        // the slide; defer heavy list filtering until after the slide completes.
        TabTransition.Prepare(RootGrid, myTabIndex: 1);
        SubscribeDownloadEvents();
        UpdateCategorySelectorUI(_activeCategory);

        await TabTransition.FadeInAsync(RootGrid);

        RefreshUI(immediate: true);

        // Check if navigated from CF notification — show the loading verification overlay
        // immediately so the user gets instant feedback while the challenge page loads.
        if (!string.IsNullOrEmpty(MainActivity.PendingCfItemId))
        {
            string cfId = MainActivity.PendingCfItemId;
            MainActivity.PendingCfItemId = null;
            DownloadItem? cfItem = null;
            if (Guid.TryParse(cfId, out var cfGuid))
                cfItem = DownloadManager.Instance.Downloads.FirstOrDefault(d => d.Id == cfGuid);

            Platform.WebViewCloudflareBypass.ShowInteractiveLoadingOverlay(cfItem?.LastCfChallengeUrl ?? cfItem?.Url);

            if (cfItem != null)
            {
                // Switch to whatever category the item currently belongs to so it's visible underneath.
                DownloadCategory itemCategory = cfItem.Status switch
                {
                    DownloadStatus.WaitingForCF or DownloadStatus.Paused => DownloadCategory.Paused,
                    DownloadStatus.Pending                                => DownloadCategory.Queued,
                    DownloadStatus.Downloading or DownloadStatus.Resuming => DownloadCategory.Downloading,
                    DownloadStatus.Failed or DownloadStatus.Cancelled     => DownloadCategory.Failed,
                    DownloadStatus.Completed                              => DownloadCategory.Completed,
                    _                                                     => DownloadCategory.Queued
                };
                SwitchCategory(itemCategory);
                await Task.Delay(300); // let the list render
                DownloadsCollectionView.ScrollTo(cfItem, animate: true);
            }
        }

        // Check if navigated from notification wanting to retranslate
        if (!string.IsNullOrEmpty(MainActivity.PendingRetranslateItemId))
        {
            string idStr = MainActivity.PendingRetranslateItemId;
            MainActivity.PendingRetranslateItemId = null;
            if (Guid.TryParse(idStr, out var targetId))
            {
                var target = DownloadManager.Instance.Downloads.FirstOrDefault(d => d.Id == targetId);
                if (target != null && target.HasFailedChapters)
                {
                    string chStr = target.FailedChapters.Count == 1
                        ? $"Chapter {target.FailedChapters[0]}"
                        : $"Chapters {string.Join(", ", target.FailedChapters.Take(4))}{(target.FailedChapters.Count > 4 ? "..." : "")}";
                    bool confirm = await DisplayAlertAsync(
                        target.RetryActionLabel,
                        $"'{target.Title}' has {target.FailedChaptersSummary} ({chStr}).\n\n{(target.Translates ? "Translate again now?" : "Retry now?")}",
                        target.RetryActionLabel,
                        "Cancel");
                    if (confirm)
                    {
                        DownloadManager.Instance.RetranslateFailedChapters(target);
                    }
                }
            }
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _isVisible = false;
        TabTransition.PrepareForTabLeave(myTabIndex: 1, RootGrid);
        CancelPendingRefresh();
        UnsubscribeDownloadEvents();
    }

    private void CancelPendingRefresh()
    {
        var cts = Interlocked.Exchange(ref _refreshCts, null);
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    // ── Collection / Property Changes ──────────────────────────────────────────

    // DownloadManager is a process-scoped singleton, so we subscribe only while the page is
    // visible and release on OnDisappearing — otherwise every page instance created by a
    // recreated AppShell (Activity recreation) stays pinned by the singleton.
    private void SubscribeDownloadEvents()
    {
        UnsubscribeDownloadEvents();
        DownloadManager.Instance.Downloads.CollectionChanged += OnCollectionChanged;
        foreach (var item in DownloadManager.Instance.Downloads)
            item.PropertyChanged += OnItemPropertyChanged;
    }

    private void UnsubscribeDownloadEvents()
    {
        DownloadManager.Instance.Downloads.CollectionChanged -= OnCollectionChanged;
        foreach (var item in DownloadManager.Instance.Downloads)
            item.PropertyChanged -= OnItemPropertyChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var item in DownloadManager.Instance.Downloads)
            {
                item.PropertyChanged -= OnItemPropertyChanged;
                item.PropertyChanged += OnItemPropertyChanged;
            }
        }
        else
        {
            if (e.OldItems != null)
            {
                foreach (DownloadItem item in e.OldItems)
                    item.PropertyChanged -= OnItemPropertyChanged;
            }
            if (e.NewItems != null)
            {
                foreach (DownloadItem item in e.NewItems)
                    item.PropertyChanged += OnItemPropertyChanged;
            }
        }

        if (!_isVisible) return;
        MainThread.BeginInvokeOnMainThread(() => RefreshUI(immediate: false));
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadItem.Status))
        {
            if (!_isVisible) return;
            MainThread.BeginInvokeOnMainThread(() => RefreshUI(immediate: false));
        }

        if (_isLogSheetOpen && _activeLogItem != null && ReferenceEquals(sender, _activeLogItem) && e.PropertyName == nameof(DownloadItem.LogText))
        {
            MainThread.BeginInvokeOnMainThread(() => UpdateLogContent(scrollToEnd: true));
        }
    }

    // ── UI Refreshing & Filtering ──────────────────────────────────────────────

    private void RefreshUI(bool immediate = false)
    {
        if (!_isVisible && !immediate)
            return;

        CancelPendingRefresh();

        if (immediate)
        {
            UpdateCategoryCounts();
            RefreshSummary();
            _ = FilterListAsync(_activeCategory);
            return;
        }

        var cts = new System.Threading.CancellationTokenSource();
        _refreshCts = cts;
        var token = cts.Token;

        _ = DebouncedRefreshAsync(cts, token);
    }

    private async Task DebouncedRefreshAsync(System.Threading.CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            await Task.Delay(100, token);
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (token.IsCancellationRequested || !_isVisible) return;
                UpdateCategoryCounts();
                RefreshSummary();
                _ = FilterListAsync(_activeCategory);
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (Interlocked.CompareExchange(ref _refreshCts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private void UpdateCategoryCounts()
    {
        var all = DownloadManager.Instance.Downloads;

        int downloading = all.Count(d => d.Status is DownloadStatus.Downloading or DownloadStatus.Resuming);
        int queued      = all.Count(d => d.Status == DownloadStatus.Pending);
        int paused      = all.Count(d => d.Status is DownloadStatus.Paused or DownloadStatus.WaitingForCF);
        int completed   = all.Count(d => d.Status == DownloadStatus.Completed);
        int failed      = all.Count(d => d.Status is DownloadStatus.Failed or DownloadStatus.Cancelled);

        // Update picker sheet counts when inflated
        if (_categoryPickerLoaded)
        {
            CategoryPickerDownloadingCount.Text = downloading.ToString();
            CategoryPickerQueuedCount.Text      = queued.ToString();
            CategoryPickerPausedCount.Text      = paused.ToString();
            CategoryPickerCompletedCount.Text   = completed.ToString();
            CategoryPickerFailedCount.Text      = failed.ToString();
        }

        // Update selector badge with the active category's count
        int activeCount = _activeCategory switch
        {
            DownloadCategory.Downloading => downloading,
            DownloadCategory.Queued      => queued,
            DownloadCategory.Paused      => paused,
            DownloadCategory.Completed   => completed,
            DownloadCategory.Failed      => failed,
            _                            => 0
        };
        CategorySelectorCount.Text      = activeCount.ToString();
        CategorySelectorBadge.IsVisible = activeCount > 0;
    }

    private async Task FilterListAsync(DownloadCategory category)
    {
        // Snapshot the UI-bound ObservableCollection on the main thread before filtering off-thread.
        var snapshot = MainThread.IsMainThread
            ? DownloadManager.Instance.Downloads.ToList()
            : await MainThread.InvokeOnMainThreadAsync(() => DownloadManager.Instance.Downloads.ToList());

        var filteredList = await Task.Run(() =>
        {
            return category switch
            {
                DownloadCategory.Downloading => snapshot.Where(d => d.Status is DownloadStatus.Downloading or DownloadStatus.Resuming).ToList(),
                DownloadCategory.Queued      => snapshot.Where(d => d.Status == DownloadStatus.Pending).ToList(),
                DownloadCategory.Paused      => snapshot.Where(d => d.Status is DownloadStatus.Paused or DownloadStatus.WaitingForCF).ToList(),
                DownloadCategory.Completed   => snapshot.Where(d => d.Status == DownloadStatus.Completed).ToList(),
                DownloadCategory.Failed      => snapshot.Where(d => d.Status is DownloadStatus.Failed or DownloadStatus.Cancelled).ToList(),
                _ => new List<DownloadItem>()
            };
        });

        MainThread.BeginInvokeOnMainThread(() =>
        {
            bool isIdentical = _currentFilteredIds != null && _currentFilteredIds.Count == filteredList.Count;
            if (isIdentical)
            {
                for (int i = 0; i < filteredList.Count; i++)
                {
                    if (_currentFilteredIds![i] != filteredList[i].Id)
                    {
                        isIdentical = false;
                        break;
                    }
                }
            }

            if (!isIdentical)
            {
                _currentFilteredIds = filteredList.Select(x => x.Id).ToList();
                DownloadsCollectionView.ItemsSource = filteredList;
            }

            bool hasItems = filteredList.Count > 0;
            EmptyStateLayout.IsVisible = !hasItems;
            DownloadsCollectionView.IsVisible = hasItems;

            if (!hasItems)
            {
                UpdateEmptyState(category);
            }
        });
    }

    private void UpdateEmptyState(DownloadCategory category)
    {
        switch (category)
        {
            case DownloadCategory.Downloading:
                EmptyStateIcon.Text = "\uE2C4"; // download
                EmptyStateTitle.Text = "No active downloads";
                EmptyStateSubtitle.Text = "Start a download from the Home tab";
                break;
            case DownloadCategory.Queued:
                EmptyStateIcon.Text = "\uE8B6"; // schedule/pending
                EmptyStateTitle.Text = "No queued downloads";
                EmptyStateSubtitle.Text = "Novels waiting for a slot appear here";
                break;
            case DownloadCategory.Paused:
                EmptyStateIcon.Text = "\uE034"; // pause
                EmptyStateTitle.Text = "No paused downloads";
                EmptyStateSubtitle.Text = "Paused downloads appear here";
                break;
            case DownloadCategory.Completed:
                EmptyStateIcon.Text = "\uE876"; // check/completed
                EmptyStateTitle.Text = "No completed downloads";
                EmptyStateSubtitle.Text = "Finished novels will appear here";
                break;
            case DownloadCategory.Failed:
                EmptyStateIcon.Text = "\uE5CD"; // close/failed
                EmptyStateTitle.Text = "No failed downloads";
                EmptyStateSubtitle.Text = "Failed or cancelled jobs appear here";
                break;
        }
    }

    private void UpdateCategorySelectorUI(DownloadCategory category)
    {
        (string icon, string label) = category switch
        {
            DownloadCategory.Downloading => ("\uE2C4", "Downloading"),
            DownloadCategory.Queued      => ("\uE8B6", "Queued"),
            DownloadCategory.Paused      => ("\uE034", "Paused"),
            DownloadCategory.Completed   => ("\uE876", "Completed"),
            DownloadCategory.Failed      => ("\uE5CD", "Failed / Cancelled"),
            _                            => ("\uE8B6", "Queued")
        };
        CategorySelectorIcon.Text = icon;
        CategorySelectorText.Text = label;

        if (!_categoryPickerLoaded)
            return;

        Color accentContainer = (Color)(Application.Current!.Resources["AccentContainer"]);
        Color accentLight     = (Color)(Application.Current!.Resources["AccentLight"]);
        Color bgInput         = (Color)(Application.Current!.Resources["BgInput"]);
        Color stroke          = (Color)(Application.Current!.Resources["Stroke"]);

        void SetPickerRow(Border btn, Label check, bool isActive)
        {
            btn.BackgroundColor = isActive ? accentContainer : bgInput;
            btn.Stroke          = isActive ? accentLight : stroke;
            check.IsVisible     = isActive;
        }

        SetPickerRow(CategoryPickerDownloadingBtn, CategoryPickerDownloadingCheck, category == DownloadCategory.Downloading);
        SetPickerRow(CategoryPickerQueuedBtn,      CategoryPickerQueuedCheck,      category == DownloadCategory.Queued);
        SetPickerRow(CategoryPickerPausedBtn,      CategoryPickerPausedCheck,      category == DownloadCategory.Paused);
        SetPickerRow(CategoryPickerCompletedBtn,   CategoryPickerCompletedCheck,   category == DownloadCategory.Completed);
        SetPickerRow(CategoryPickerFailedBtn,      CategoryPickerFailedCheck,      category == DownloadCategory.Failed);
    }

    private void RefreshSummary()
    {
        var all     = DownloadManager.Instance.Downloads;
        int running = all.Count(d => d.IsRunning);
        int done    = all.Count(d => d.IsDone);

        bool showPill = running > 0 || done > 0;
        DownloadsSubLabel.IsVisible = !showPill;

        if (showPill && !SummaryPill.IsVisible)
        {
            _summaryAnimGen++;
            SummaryPill.CancelAnimations();
            SummaryPill.Opacity      = 0;
            SummaryPill.TranslationY = -10;
            SummaryPill.IsVisible    = true;
            _ = Task.WhenAll(
                SummaryPill.FadeToAsync(1.0, 250, Easing.CubicOut),
                SummaryPill.TranslateToAsync(0, 0, 250, Easing.CubicOut)
            );
        }
        else if (!showPill && SummaryPill.IsVisible)
        {
            int gen = ++_summaryAnimGen;
            SummaryPill.CancelAnimations();
            _ = HideSummaryPillAsync(gen);
        }

        RunningBadge.IsVisible = running > 0;
        RunningLabel.Text      = running == 1 ? "1 in progress" : $"{running} in progress";
        DoneBadge.IsVisible    = done > 0;
        DoneLabel.Text         = done == 1 ? "1 done" : $"{done} done";
    }

    private async Task HideSummaryPillAsync(int gen)
    {
        try
        {
            await Task.WhenAll(
                SummaryPill.FadeToAsync(0, 200, Easing.CubicIn),
                SummaryPill.TranslateToAsync(0, -10, 200, Easing.CubicIn));
        }
        finally
        {
            if (gen == _summaryAnimGen)
                SummaryPill.IsVisible = false;
        }
    }

    // ── Category Tab Switch Taps ────────────────────────────────────────────────

    // ── Category Selector Tap ──────────────────────────────────────────────────

    private void OnCategorySelectorTapped(object sender, TappedEventArgs e) => _ = ShowCategoryPickerAsync();

    private void SwitchCategory(DownloadCategory category)
    {
        if (_activeCategory == category) return;
        _activeCategory = category;
        Preferences.Default.Set(PrefKeyLastCategory, (int)category);

        UpdateCategorySelectorUI(category);
        RefreshUI(immediate: true);
    }

    // ── Bubbled Events from DownloadCard ───────────────────────────────────────

    internal void HandleOptionsRequested(DownloadItem item) => _ = ShowOptionsSheetAsync(item);
    internal void HandleRetryRequested(DownloadItem item) => DownloadManager.Instance.Retry(item);
    internal void HandleDismissRequested(DownloadItem item) => DownloadManager.Instance.Dismiss(item);

    internal void HandleShareRequested(DownloadItem item) => _ = HandleShareRequestedAsync(item);

    private async Task HandleShareRequestedAsync(DownloadItem item)
    {
        string? epubPath = item.EpubPath;
        if (string.IsNullOrEmpty(epubPath)) return;

        bool accessible = await Task.Run(() => EpubOpener.IsAccessible(epubPath));
        if (!accessible) return;
        try
        {
            EpubOpener.Share(epubPath, item.Title);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DownloadsPage] Share failed: {ex.Message}");
        }
    }

    internal void HandleOpenRequested(DownloadItem item) => _ = HandleOpenRequestedAsync(item);

    private async Task HandleOpenRequestedAsync(DownloadItem item)
    {
        string? storedPath = item.EpubPath;
        string title = item.Title;
        string url = item.Url;

        string? epubPath = await Task.Run(() =>
        {
            string? resolved = EpubOpener.ResolveAccessiblePath(storedPath, title, url);
            return resolved != null ? EpubOpener.PreferFilesystemPath(resolved) : null;
        });
        if (epubPath == null) return;

        // Heal the stored path if it changed (e.g. file was moved)
        if (epubPath != item.EpubPath)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[DownloadsPage] Healing EpubPath for '{item.Title}': '{item.EpubPath}' → '{epubPath}'");
            item.EpubPath = epubPath;

            // Also heal the matching HistoryEntry so the History tab stays in sync
            var histEntry = HistoryService.Instance.Entries
                .FirstOrDefault(e => e.Url == item.Url);
            if (histEntry != null)
            {
                histEntry.EpubPath       = epubPath;
                histEntry.IsFileAvailable = true;
            }
            _ = HistoryService.Instance.SaveAsync();
        }

        System.Diagnostics.Debug.WriteLine($"[DownloadsPage] Opening existing EPUB at: {epubPath} for '{item.Title}'");
        try
        {
            EpubOpener.Open(epubPath);
        }
        catch (InvalidOperationException)
        {
            try
            {
                EpubOpener.Share(epubPath, item.Title);
            }
            catch { }
        }
        catch { }
    }

    // ── Individual Card Options Sheet ──────────────────────────────────────────

    private async Task ShowOptionsSheetAsync(DownloadItem item)
    {
        if (_isOptionsSheetOpen || item == null)
            return;

        EnsureOptionsSheet();
        _isOptionsSheetOpen = true;
        _activeOptionsItem = item;
        OptionsSheetSubtitle.Text = item.Title;

        // Options visibility configurations
        bool isCompleted = item.Status == DownloadStatus.Completed;
        OptionsSheetOpenBtn.IsVisible = isCompleted;
        OptionsSheetShareBtn.IsVisible = isCompleted;

        bool hasFailedChs = item.HasFailedChapters ||
            (item.StatusText != null &&
             (item.StatusText.Contains("untranslated", StringComparison.OrdinalIgnoreCase) ||
              item.StatusText.Contains("failed to download", StringComparison.OrdinalIgnoreCase)));
        OptionsSheetRetranslateBtn.IsVisible = isCompleted && hasFailedChs;
        if (OptionsSheetRetranslateBtn.IsVisible)
        {
            int count = item.UntranslatedCount > 0 ? item.UntranslatedCount : item.FailedChapters.Count;
            OptionsSheetRetranslateLabel.Text = count > 0
                ? (item.Translates ? $"Retranslate {count} Failed Chapter(s)" : $"Retry {count} Failed Chapter(s)")
                : item.RetryActionLabel;
        }

        OptionsSheetRedownloadBtn.IsVisible = isCompleted;

        // Regenerate EPUB: offer it when the download/translation finished (or failed) but the
        // EPUB is missing, and the chapter checkpoint is still on disk. Check off the UI thread.
        bool canOfferRegenerate = item.Status is DownloadStatus.Failed or DownloadStatus.Cancelled
            || (isCompleted && !item.HasEpub);
        bool hasSavedChapters = canOfferRegenerate &&
            await Task.Run(() => DownloadManager.Instance.HasRegeneratableCheckpoint(item));
        OptionsSheetRegenerateBtn.IsVisible = hasSavedChapters;

        OptionsSheetDismissBtn.IsVisible = isCompleted || item.Status == DownloadStatus.Failed || item.Status == DownloadStatus.Cancelled;

        // Cancel should only be visible for active, pending, or paused items — not already completed, failed, or cancelled
        OptionsSheetCancelBtn.IsVisible = item.Status is DownloadStatus.Downloading or DownloadStatus.Pending or DownloadStatus.Resuming or DownloadStatus.Paused or DownloadStatus.WaitingForCF;
        OptionsSheetPauseBtn.IsVisible = item.Status is DownloadStatus.Downloading or DownloadStatus.Pending or DownloadStatus.Resuming;

        bool isResumeOrRetry = item.Status is DownloadStatus.Paused or DownloadStatus.WaitingForCF or DownloadStatus.Failed or DownloadStatus.Cancelled;
        OptionsSheetResumeBtn.IsVisible = isResumeOrRetry;
        OptionsSheetOpenInBrowserBtn.IsVisible = !string.IsNullOrWhiteSpace(item.Url);
        if (isResumeOrRetry)
        {
            bool isRetry = item.Status is DownloadStatus.Failed or DownloadStatus.Cancelled;
            bool isWaitingCf = item.Status == DownloadStatus.WaitingForCF;
            OptionsSheetResumeLabel.Text = isRetry ? "Retry Download" : (isWaitingCf ? "Verify Human & Resume" : "Resume Download");
            OptionsSheetResumeIcon.Text = isRetry ? "" : (isWaitingCf ? "" : "");
        }

        OptionsSheetCopyTitleBtn.IsVisible = !string.IsNullOrWhiteSpace(item.OriginalTitle);
        OptionsSheetCopyAuthorBtn.IsVisible = !string.IsNullOrWhiteSpace(item.OriginalAuthor);

        // Queue reordering actions (only for queued/Pending novels)
        bool isQueued = item.Status == DownloadStatus.Pending;
        OptionsSheetMoveToTopBtn.IsVisible = isQueued;
        OptionsSheetMoveUpBtn.IsVisible = isQueued;
        OptionsSheetMoveDownBtn.IsVisible = isQueued;
        OptionsSheetMoveToBottomBtn.IsVisible = isQueued;

        OptionsSheetOverlay.IsVisible = true;
        OptionsSheetOverlay.Opacity = 0;
        OptionsSheet.Opacity = 0;
        OptionsSheet.TranslationY = 28;

        UpdateSheetBottomMargins();

        await Task.WhenAll(
            OptionsSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            OptionsSheet.FadeToAsync(1, 180, Easing.CubicOut),
            OptionsSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideOptionsSheetAsync()
    {
        if (!_isOptionsSheetOpen)
            return;

        _isOptionsSheetOpen = false;
        await Task.WhenAll(
            OptionsSheet.FadeToAsync(0, 140, Easing.CubicIn),
            OptionsSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            OptionsSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        OptionsSheetOverlay.IsVisible = false;
        _activeOptionsItem = null;
    }

    private async void OnOptionsSheetOverlayTapped(object sender, TappedEventArgs e) => await HideOptionsSheetAsync();
    private void OnOptionsSheetTapped(object sender, TappedEventArgs e) { }
    private async void OnOptionsSheetCloseTapped(object sender, TappedEventArgs e) => await HideOptionsSheetAsync();

    private async void OnOptionsSheetOpenTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        HandleOpenRequested(item);
    }

    private async void OnOptionsSheetShareTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        HandleShareRequested(item);
    }

    private async void OnOptionsSheetRetranslateTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.RetranslateFailedChapters(item);
    }

    private async void OnOptionsSheetRegenerateTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.RegenerateEpub(item);
    }

    private async void OnOptionsSheetRedownloadTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;

        bool confirmed = await DisplayAlertAsync(
            "Redownload Novel",
            $"Redownload \u201c{item.Title}\u201d from chapter 1?\nThe existing EPUB file will be replaced.",
            "Redownload", "Cancel");

        if (!confirmed) return;

        await HideOptionsSheetAsync();
        DownloadManager.Instance.Redownload(item);
    }

    private async void OnOptionsSheetDismissTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.Dismiss(item);
    }

    private async void OnOptionsSheetCopyTitleTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        string title = string.IsNullOrEmpty(_activeOptionsItem.OriginalTitle) ? _activeOptionsItem.Title : _activeOptionsItem.OriginalTitle;
        await HideOptionsSheetAsync();
        if (!string.IsNullOrEmpty(title))
        {
            try { await Clipboard.Default.SetTextAsync(title); } catch { }
        }
    }

    private async void OnOptionsSheetCopyAuthorTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        string author = string.IsNullOrEmpty(_activeOptionsItem.OriginalAuthor) ? _activeOptionsItem.Author : _activeOptionsItem.OriginalAuthor;
        await HideOptionsSheetAsync();
        if (!string.IsNullOrEmpty(author))
        {
            try { await Clipboard.Default.SetTextAsync(author); } catch { }
        }
    }

    private async void OnOptionsSheetCancelTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.Cancel(item);
    }

    private async void OnOptionsSheetCopyLogTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        string logText = _activeOptionsItem.LogText;
        await HideOptionsSheetAsync();
        if (!string.IsNullOrWhiteSpace(logText))
        {
            try
            {
                await Clipboard.Default.SetTextAsync(logText);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DownloadsPage] Copy log error: {ex.Message}");
            }
        }
    }

    private async void OnOptionsSheetPauseTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.Pause(item);
    }

    private async void OnOptionsSheetResumeTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        bool interactiveCf = item.Status == DownloadStatus.WaitingForCF;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.Resume(item, interactiveCf: interactiveCf);
    }

    private async void OnOptionsSheetOpenInBrowserTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        if (string.IsNullOrWhiteSpace(item.Url)) return;

        try
        {
            var nav = Shell.Current?.Navigation;
            if (nav != null)
            {
                var webPage = new WebBrowsePage(item.Url);
                await nav.PushAsync(webPage, true);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DownloadsPage] Open in browser error: {ex.Message}");
        }
    }

    private async void OnOptionsSheetMoveToTopTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.MoveToTop(item);
    }

    private async void OnOptionsSheetMoveUpTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.MoveUp(item);
    }

    private async void OnOptionsSheetMoveDownTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.MoveDown(item);
    }

    private async void OnOptionsSheetMoveToBottomTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsItem == null) return;
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        DownloadManager.Instance.MoveToBottom(item);
    }

    // ── Page Actions Menu Sheet (Three-dot) ────────────────────────────────────

    private void OnPageActionsClicked(object sender, TappedEventArgs e) => _ = ShowPageActionsSheetAsync();

    private async Task ShowPageActionsSheetAsync()
    {
        if (_isPageActionsSheetOpen)
            return;

        EnsurePageActionsSheet();
        _isPageActionsSheetOpen = true;

        PageActionsSheetOverlay.IsVisible = true;
        PageActionsSheetOverlay.Opacity = 0;
        PageActionsSheet.Opacity = 0;
        PageActionsSheet.TranslationY = 28;

        UpdatePageSheetBottomMargins();

        await Task.WhenAll(
            PageActionsSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            PageActionsSheet.FadeToAsync(1, 180, Easing.CubicOut),
            PageActionsSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HidePageActionsSheetAsync()
    {
        if (!_isPageActionsSheetOpen)
            return;

        _isPageActionsSheetOpen = false;
        await Task.WhenAll(
            PageActionsSheet.FadeToAsync(0, 140, Easing.CubicIn),
            PageActionsSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            PageActionsSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        PageActionsSheetOverlay.IsVisible = false;
    }

    private async void OnPageActionsSheetOverlayTapped(object sender, TappedEventArgs e) => await HidePageActionsSheetAsync();
    private void OnPageActionsSheetTapped(object sender, TappedEventArgs e) { }
    private async void OnPageActionsSheetCloseTapped(object sender, TappedEventArgs e) => await HidePageActionsSheetAsync();

    private async void OnPageActionPauseAllTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();
        DownloadManager.Instance.PauseAll();
    }

    private async void OnPageActionResumeAllTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();
        DownloadManager.Instance.ResumeAll();
    }

    private async void OnPageActionCancelAllTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();

        bool hasActive = DownloadManager.Instance.Downloads.Any(d => d.IsRunning);
        if (!hasActive) return;

        bool confirm = await DisplayAlertAsync(
            "Cancel All", "Cancel all active downloads?", "Cancel All", "Keep");

        if (confirm)
            DownloadManager.Instance.CancelAll();
    }

    private async void OnPageActionClearCompletedTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();

        bool hasFinished = DownloadManager.Instance.Downloads.Any(d => d.IsFinished);
        if (!hasFinished)
        {
            await DisplayAlertAsync("Nothing to clear", "No completed downloads to remove.", "OK");
            return;
        }

        bool confirm = await DisplayAlertAsync(
            "Clear History",
            "Remove all completed, cancelled, and failed downloads from the list? Files on disk are not deleted.",
            "Clear", "Cancel");

        if (confirm)
            DownloadManager.Instance.ClearHistory();
    }

    private async void OnPageActionSortTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();
        await ShowSortSheetAsync();
    }

    // ── Sort Sheet ─────────────────────────────────────────────────────────────

    private async Task ShowSortSheetAsync()
    {
        if (_isSortSheetOpen) return;
        EnsureSortSheet();
        _isSortSheetOpen = true;

        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        SortSheet.Margin = new Thickness(12, 0, 12, bottomInset);

        SortSheetOverlay.IsVisible = true;
        SortSheetOverlay.Opacity   = 0;
        SortSheet.Opacity     = 0;
        SortSheet.TranslationY = 28;

        await Task.WhenAll(
            SortSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            SortSheet.FadeToAsync(1, 180, Easing.CubicOut),
            SortSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideSortSheetAsync()
    {
        if (!_isSortSheetOpen) return;
        _isSortSheetOpen = false;
        await Task.WhenAll(
            SortSheet.FadeToAsync(0, 140, Easing.CubicIn),
            SortSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            SortSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        SortSheetOverlay.IsVisible = false;
    }

    private async void OnSortSheetOverlayTapped(object sender, TappedEventArgs e) => await HideSortSheetAsync();
    private void OnSortSheetTapped(object sender, TappedEventArgs e) { }
    private async void OnSortSheetCloseTapped(object sender, TappedEventArgs e) => await HideSortSheetAsync();

    private async void OnSortNewestTapped(object sender, TappedEventArgs e)
    {
        await HideSortSheetAsync();
        DownloadManager.Instance.Sort("Date Added (Newest)");
    }

    private async void OnSortOldestTapped(object sender, TappedEventArgs e)
    {
        await HideSortSheetAsync();
        DownloadManager.Instance.Sort("Date Added (Oldest)");
    }

    private async void OnSortTitleAZTapped(object sender, TappedEventArgs e)
    {
        await HideSortSheetAsync();
        DownloadManager.Instance.Sort("Title (A-Z)");
    }

    private async void OnSortTitleZATapped(object sender, TappedEventArgs e)
    {
        await HideSortSheetAsync();
        DownloadManager.Instance.Sort("Title (Z-A)");
    }

    private async void OnSortProgressHighestTapped(object sender, TappedEventArgs e)
    {
        await HideSortSheetAsync();
        DownloadManager.Instance.Sort("Progress (Highest)");
    }

    private async void OnSortProgressLowestTapped(object sender, TappedEventArgs e)
    {
        await HideSortSheetAsync();
        DownloadManager.Instance.Sort("Progress (Lowest)");
    }

    // ── Category Picker Sheet ──────────────────────────────────────────────────

    private async Task ShowCategoryPickerAsync()
    {
        if (_isCategoryPickerOpen) return;
        EnsureCategoryPicker();
        UpdateCategoryCounts();
        UpdateCategorySelectorUI(_activeCategory);
        _isCategoryPickerOpen = true;

        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        CategoryPickerSheet.Margin = new Thickness(12, 0, 12, bottomInset);

        CategoryPickerOverlay.IsVisible = true;
        CategoryPickerOverlay.Opacity   = 0;
        CategoryPickerSheet.Opacity     = 0;
        CategoryPickerSheet.TranslationY = 28;

        await Task.WhenAll(
            CategoryPickerOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            CategoryPickerSheet.FadeToAsync(1, 180, Easing.CubicOut),
            CategoryPickerSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideCategoryPickerAsync()
    {
        if (!_isCategoryPickerOpen) return;
        _isCategoryPickerOpen = false;
        await Task.WhenAll(
            CategoryPickerSheet.FadeToAsync(0, 140, Easing.CubicIn),
            CategoryPickerSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            CategoryPickerOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        CategoryPickerOverlay.IsVisible = false;
    }

    private async void OnCategoryPickerOverlayTapped(object sender, TappedEventArgs e) => await HideCategoryPickerAsync();
    private void OnCategoryPickerSheetTapped(object sender, TappedEventArgs e) { }
    private async void OnCategoryPickerCloseTapped(object sender, TappedEventArgs e) => await HideCategoryPickerAsync();

    private async void OnCategoryPickerDownloadingTapped(object sender, TappedEventArgs e)
    {
        await HideCategoryPickerAsync();
        SwitchCategory(DownloadCategory.Downloading);
    }

    private async void OnCategoryPickerQueuedTapped(object sender, TappedEventArgs e)
    {
        await HideCategoryPickerAsync();
        SwitchCategory(DownloadCategory.Queued);
    }

    private async void OnCategoryPickerPausedTapped(object sender, TappedEventArgs e)
    {
        await HideCategoryPickerAsync();
        SwitchCategory(DownloadCategory.Paused);
    }

    private async void OnCategoryPickerCompletedTapped(object sender, TappedEventArgs e)
    {
        await HideCategoryPickerAsync();
        SwitchCategory(DownloadCategory.Completed);
    }

    private async void OnCategoryPickerFailedTapped(object sender, TappedEventArgs e)
    {
        await HideCategoryPickerAsync();
        SwitchCategory(DownloadCategory.Failed);
    }

    // ── Layout Margin/Inset Calculations ───────────────────────────────────────

    private void UpdateSheetBottomMargins()
    {
        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        if (_optionsSheetLoaded)
            OptionsSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_sortSheetLoaded)
            SortSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_logSheetLoaded)
            LogSheet.Margin = new Thickness(10, 0, 10, bottomInset);
    }

    private void UpdatePageSheetBottomMargins()
    {
        if (!_pageActionsSheetLoaded)
            return;

        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        PageActionsSheet.Margin = new Thickness(12, 0, 12, bottomInset);
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateSheetBottomMargins();
        UpdatePageSheetBottomMargins();
    }

    // ── Log Viewer Sheet ────────────────────────────────────────────────────────

    public async Task ShowLogSheetAsync(DownloadItem item)
    {
        if (_isLogSheetOpen || item == null)
            return;

        EnsureLogSheet();
        _isLogSheetOpen = true;
        _activeLogItem = item;
        _logFilterErrorsOnly = false;
        LogSheetNovelTitle.Text = item.Title;

        UpdateLogFilterButtonsUI();
        UpdateLogContent(scrollToEnd: true);

        LogSheetOverlay.IsVisible = true;
        LogSheetOverlay.Opacity = 0;
        LogSheet.Opacity = 0;
        LogSheet.TranslationY = 28;

        UpdateSheetBottomMargins();

        await Task.WhenAll(
            LogSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            LogSheet.FadeToAsync(1, 180, Easing.CubicOut),
            LogSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));

        await ScrollLogToBottomAsync(animated: false);
    }

    public async Task HideLogSheetAsync()
    {
        if (!_isLogSheetOpen)
            return;

        _isLogSheetOpen = false;
        await Task.WhenAll(
            LogSheet.FadeToAsync(0, 140, Easing.CubicIn),
            LogSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            LogSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        LogSheetOverlay.IsVisible = false;
        _activeLogItem = null;
    }

    private void UpdateLogContent(bool scrollToEnd = false)
    {
        if (_activeLogItem == null) return;

        string rawLog = _activeLogItem.LogText ?? "";
        if (string.IsNullOrWhiteSpace(rawLog))
        {
            LogContentLabel.Text = "(no logs recorded yet)";
            LogStatsLabel.Text = "0 entries";
            return;
        }

        string[] lines = rawLog.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (_logFilterErrorsOnly)
        {
            var filtered = lines.Where(line =>
                line.Contains("fail", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("exception", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("rate-limit", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("429", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("blocked", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("retry", StringComparison.OrdinalIgnoreCase)
            ).ToList();

            if (filtered.Count == 0)
            {
                LogContentLabel.Text = "(No error or warning entries found in this download log)";
                LogStatsLabel.Text = $"0 of {lines.Length} lines match error filter";
            }
            else
            {
                LogContentLabel.Text = string.Join("\n", filtered);
                LogStatsLabel.Text = $"{filtered.Count} error/warning lines (of {lines.Length} total)";
            }
        }
        else
        {
            LogContentLabel.Text = rawLog.TrimEnd();
            LogStatsLabel.Text = $"{lines.Length} total lines";
        }

        if (scrollToEnd)
        {
            _ = ScrollLogToBottomAsync(animated: false);
        }
    }

    private async Task ScrollLogToBottomAsync(bool animated = true)
    {
        try
        {
            await Task.Delay(40);
            await LogScrollView.ScrollToAsync(0, LogContentLabel.Height + 500, animated);
        }
        catch { }
    }

    private void UpdateLogFilterButtonsUI()
    {
        if (_logFilterErrorsOnly)
        {
            // "All Logs" — inactive
            LogFilterAllBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            LogFilterAllBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
            LogFilterAllBtn.StrokeThickness = 1;
            LogFilterAllLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted"); // theme-aware muted text

            // "Errors Only" — active (Danger background)
            LogFilterErrorsBtn.SetDynamicResource(Border.BackgroundColorProperty, "Danger");
            LogFilterErrorsBtn.StrokeThickness = 0;
            LogFilterErrorsIcon.TextColor = Colors.White;
            LogFilterErrorsLabel.TextColor = Colors.White;
        }
        else
        {
            // "All Logs" — active (AccentLight background)
            LogFilterAllBtn.SetDynamicResource(Border.BackgroundColorProperty, "AccentLight");
            LogFilterAllBtn.StrokeThickness = 0;
            LogFilterAllLabel.TextColor = Colors.White;

            // "Errors Only" — inactive
            LogFilterErrorsBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            LogFilterErrorsBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
            LogFilterErrorsBtn.StrokeThickness = 1;
            LogFilterErrorsIcon.SetDynamicResource(Label.TextColorProperty, "Danger");
            LogFilterErrorsLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        }
    }

    private void OnLogSheetOverlayTapped(object? sender, TappedEventArgs e) => _ = HideLogSheetAsync();
    private void OnLogSheetTapped(object? sender, TappedEventArgs e) { /* absorb tap */ }
    private void OnLogSheetCloseTapped(object? sender, TappedEventArgs e) => _ = HideLogSheetAsync();

    private void OnLogFilterAllTapped(object? sender, TappedEventArgs e)
    {
        if (!_logFilterErrorsOnly) return;
        _logFilterErrorsOnly = false;
        UpdateLogFilterButtonsUI();
        UpdateLogContent(scrollToEnd: true);
    }

    private void OnLogFilterErrorsTapped(object? sender, TappedEventArgs e)
    {
        if (_logFilterErrorsOnly) return;
        _logFilterErrorsOnly = true;
        UpdateLogFilterButtonsUI();
        UpdateLogContent(scrollToEnd: true);
    }

    private async void OnLogCopyTapped(object? sender, TappedEventArgs e)
    {
        if (_activeLogItem == null) return;
        string textToCopy = LogContentLabel.Text ?? "";
        if (!string.IsNullOrEmpty(textToCopy))
        {
            await Clipboard.Default.SetTextAsync(textToCopy);
            LogStatsLabel.Text = "Copied to clipboard!";
            _ = Task.Run(async () =>
            {
                await Task.Delay(2000);
                MainThread.BeginInvokeOnMainThread(() => UpdateLogContent(false));
            });
        }
    }

    private async void OnLogScrollBottomTapped(object? sender, TappedEventArgs e)
    {
        await ScrollLogToBottomAsync(animated: true);
    }

    private async void OnOptionsSheetViewLogsTapped(object? sender, TappedEventArgs e)
    {
        var item = _activeOptionsItem;
        await HideOptionsSheetAsync();
        if (item != null)
        {
            await ShowLogSheetAsync(item);
        }
    }

    // ── RecyclerView Tuning ─────────────────────────────────────────────────────

    private void ConfigureCollectionViewRecycler(
        CollectionView collectionView,
        bool fixedItemSize,
        int itemCacheSize,
        int maxPoolPerType,
        int prewarmPoolCount = 0)
    {
#if ANDROID
        AndroidX.RecyclerView.Widget.RecyclerView? attachedRv = null;
        EventHandler<AndroidX.RecyclerView.Widget.RecyclerView.ChildViewAttachedToWindowEventArgs>? attachedHandler = null;
#endif
        collectionView.HandlerChanged += (_, _) =>
        {
#if ANDROID
            if (attachedRv != null && attachedHandler != null)
            {
                attachedRv.ChildViewAttachedToWindow -= attachedHandler;
                attachedRv = null;
                attachedHandler = null;
            }

            if (collectionView.Handler?.PlatformView is AndroidX.RecyclerView.Widget.RecyclerView rv)
            {
                rv.SetItemAnimator(null);
                rv.HasFixedSize = fixedItemSize;
                rv.SetItemViewCacheSize(itemCacheSize);

                var configuredTypes = new HashSet<int>();
                var prewarmedTypes = new HashSet<int>();
                var pool = rv.GetRecycledViewPool();
                attachedRv = rv;
                attachedHandler = (_, args) =>
                {
                    if (pool == null) return;
                    var vh = rv.GetChildViewHolder(args.View);
                    if (vh == null) return;

                    int viewType = vh.ItemViewType;
                    if (configuredTypes.Add(viewType))
                        pool.SetMaxRecycledViews(viewType, maxPoolPerType);

                    if (prewarmPoolCount > 0 && prewarmedTypes.Add(viewType))
                        _ = PrewarmRecyclerPoolAsync(rv, pool, viewType, prewarmPoolCount);
                };
                rv.ChildViewAttachedToWindow += attachedHandler;
            }
#endif
        };
    }

#if ANDROID
    private async Task PrewarmRecyclerPoolAsync(
        AndroidX.RecyclerView.Widget.RecyclerView rv,
        AndroidX.RecyclerView.Widget.RecyclerView.RecycledViewPool pool,
        int viewType,
        int targetCount)
    {
        try
        {
            // Let the first frame settle before creating spare ViewHolders.
            await Task.Delay(120);

            int batch = 0;
            while (rv.IsAttachedToWindow)
            {
                var adapter = rv.GetAdapter();
                if (adapter == null || adapter.ItemCount <= 8)
                    break;

                if (pool.GetRecycledViewCount(viewType) >= targetCount)
                    break;

                if (adapter.CreateViewHolder(rv, viewType) is not AndroidX.RecyclerView.Widget.RecyclerView.ViewHolder vh)
                    break;

                pool.PutRecycledView(vh);

                if (++batch >= 2)
                {
                    batch = 0;
                    await Task.Delay(16);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DownloadsPage] PrewarmRecyclerPoolAsync error: {ex.Message}");
        }
    }
#endif
}
