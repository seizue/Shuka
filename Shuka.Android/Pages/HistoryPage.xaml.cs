using System.Collections.Specialized;
using Shuka.Android.Behaviors;
using Shuka.Android.Platforms.Android;
using Shuka.Android.Services;

namespace Shuka.Android.Pages;

public partial class HistoryPage : ContentPage
{
    private const string PrefKeyViewMode = "history_view_mode";

    // Everything the (virtualized) CollectionViews are bound to. Kept in sync with the filtered /
    // sorted view of HistoryService.Entries; selection and grid-height changes are pushed into the
    // items themselves so already-realized cells update in place instead of being rebuilt.
    private readonly ObservableCollectionEx<HistoryDisplayEntry> _displayEntries = new();

    private string _searchQuery = "";
    private string? _filterTag; // null = All, "__untagged__" = Untagged, else tag name
    private const string UntaggedFilterKey = "__untagged__";

    private enum SortField { Date, Title, Author }
    private SortField _sortField     = SortField.Date;
    private bool      _sortAscending = false; // date defaults to newest-first

    private enum RemoveSheetChoice { Cancel, HistoryOnly, DeleteEpub }

    private bool _isOptionsSheetOpen;
    private HistoryEntry? _activeOptionsEntry;
    private bool _isSortFilterSheetOpen;
    private bool _isTagFilterPickerOpen;
    private bool _isTagSheetOpen;
    private bool _isGlobalTagManagerMode;
    private List<HistoryEntry> _tagSheetEntries = new();
    private bool _isProgressSheetOpen;
    private HistoryEntry? _activeProgressEntry;
    private bool _updatingProgressControls;
    private bool _isRebuildCoverSheetOpen;
    private bool _isRebuildingCover;
    private HistoryEntry? _activeCoverEntry;
    private string? _activeCoverFilePath;
    private string? _activeCoverFileName;
    private Shuka.Core.EpubBasicMetadata? _activeCoverFileMeta;
    private byte[]? _pendingCoverBytes;
    private string? _pendingCoverMime;
    private bool _pendingCoverUseDefault;
    private bool _isRemoveSheetOpen;
    private TaskCompletionSource<RemoveSheetChoice>? _removeSheetTcs;
    private bool _isPageActionsSheetOpen;
    private bool _isCompactView; // true => grid layout
    private bool _isVisible;
    private bool _needsReload = true;
    private double _lastWidth = -1;
    private double _gridCardWidth = 80;
    private double _gridCardHeight = 120;

    // Coalesces rapid rebuild requests (search debounce, collection changes, view toggles).
    private readonly SemaphoreSlim _reloadLock = new(1, 1);
    private bool _reloadPending;
    private CancellationTokenSource? _searchDebounceTokenSource;

    private bool _selectMode = false;
    private readonly HashSet<Guid> _selectedIds = new();

    // Throttle: skip reconcile if called within 30 seconds of the last run.
    private DateTime _lastReconcileTime = DateTime.MinValue;
    private const int ReconcileCooldownSeconds = 30;

    private bool _pageActionsSheetLoaded;
    private Grid PageActionsSheetOverlay = null!;
    private Border PageActionsSheet = null!;

    private bool _optionsSheetLoaded;
    private Grid OptionsSheetOverlay = null!;
    private Border OptionsSheet = null!;
    private Label OptionsSheetSubtitle = null!;
    private Grid OptionsSheetCheckingRow = null!;
    private Border OptionsSheetMissingBanner = null!;
    private Label OptionsSheetProgressValueLabel = null!;
    private Border OptionsSheetShareBtn = null!;
    private Label OptionsSheetBookmarkIcon = null!;
    private Label OptionsSheetBookmarkLabel = null!;
    private Border OptionsSheetLocateBtn = null!;
    private Border OptionsSheetScanBtn = null!;
    private Border OptionsSheetRedownloadBtn = null!;

    private bool _removeSheetLoaded;
    private Grid RemoveSheetOverlay = null!;
    private Border RemoveSheet = null!;
    private Label RemoveSheetTitle = null!;
    private Label RemoveSheetNovelLabel = null!;
    private Label RemoveSheetInfoLabel = null!;
    private Border RemoveSheetHistoryOnlyBtn = null!;
    private Label RemoveSheetHistoryOnlyIcon = null!;
    private Label RemoveSheetHistoryOnlyLabel = null!;
    private Label RemoveSheetHistoryOnlyChevron = null!;
    private Border RemoveSheetDeleteEpubBtn = null!;
    private Label RemoveSheetDeleteEpubLabel = null!;

    private bool _progressSheetLoaded;
    private Grid ProgressSheetOverlay = null!;
    private Border ProgressSheet = null!;
    private Label ProgressSheetSubtitle = null!;
    private Label ProgressSheetPercentLabel = null!;
    private Label ProgressSheetStatusLabel = null!;
    private Slider ProgressSlider = null!;
    private Grid ProgressChapterRow = null!;
    private Entry ProgressChapterEntry = null!;
    private Label ProgressChapterTotalLabel = null!;

    private bool _rebuildCoverSheetLoaded;
    private Grid RebuildCoverSheetOverlay = null!;
    private Border RebuildCoverSheet = null!;
    private Label RebuildCoverSheetSubtitle = null!;
    private Grid RebuildCoverFileRow = null!;
    private Label RebuildCoverSelectedFileLabel = null!;
    private Image RebuildCoverPreviewImg = null!;
    private Label RebuildCoverStatusTitle = null!;
    private Label RebuildCoverStatusSub = null!;
    private Entry RebuildCoverUrlEntry = null!;
    private Label RebuildCoverClearUrlBtn = null!;
    private Label RebuildCoverApplyLabel = null!;

    private bool _sortFilterSheetLoaded;
    private Grid SortFilterSheetOverlay = null!;
    private Border SortFilterSheet = null!;
    private Border SortOptionDateRow = null!;
    private Label SortOptionDateLabel = null!;
    private Label SortOptionDateDir = null!;
    private Label SortOptionDateArrow = null!;
    private Border SortOptionTitleRow = null!;
    private Label SortOptionTitleLabel = null!;
    private Label SortOptionTitleDir = null!;
    private Label SortOptionTitleArrow = null!;
    private Border SortOptionAuthorRow = null!;
    private Label SortOptionAuthorLabel = null!;
    private Label SortOptionAuthorDir = null!;
    private Label SortOptionAuthorArrow = null!;

    private bool _tagFilterPickerLoaded;
    private Grid TagFilterPickerOverlay = null!;
    private Border TagFilterPickerSheet = null!;
    private VerticalStackLayout TagFilterOptionsList = null!;

    private bool _tagSheetLoaded;
    private Grid TagSheetOverlay = null!;
    private Border TagSheet = null!;
    private Label TagSheetSubtitle = null!;
    private VerticalStackLayout TagSheetOptionsList = null!;
    private Border TagSheetClearAllBtn = null!;

    private void EnsurePageActionsSheet()
    {
        if (_pageActionsSheetLoaded) return;
        _pageActionsSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["PageActionsSheetTemplate"]).CreateContent();
        PageActionsSheetOverlay = overlay;
        PageActionsSheet = (Border)overlay.FindByName("PageActionsSheet");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureOptionsSheet()
    {
        if (_optionsSheetLoaded) return;
        _optionsSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["OptionsSheetTemplate"]).CreateContent();
        OptionsSheetOverlay = overlay;
        OptionsSheet = (Border)overlay.FindByName("OptionsSheet");
        OptionsSheetSubtitle = (Label)overlay.FindByName("OptionsSheetSubtitle");
        OptionsSheetCheckingRow = (Grid)overlay.FindByName("OptionsSheetCheckingRow");
        OptionsSheetMissingBanner = (Border)overlay.FindByName("OptionsSheetMissingBanner");
        OptionsSheetProgressValueLabel = (Label)overlay.FindByName("OptionsSheetProgressValueLabel");
        OptionsSheetShareBtn = (Border)overlay.FindByName("OptionsSheetShareBtn");
        OptionsSheetBookmarkIcon = (Label)overlay.FindByName("OptionsSheetBookmarkIcon");
        OptionsSheetBookmarkLabel = (Label)overlay.FindByName("OptionsSheetBookmarkLabel");
        OptionsSheetLocateBtn = (Border)overlay.FindByName("OptionsSheetLocateBtn");
        OptionsSheetScanBtn = (Border)overlay.FindByName("OptionsSheetScanBtn");
        OptionsSheetRedownloadBtn = (Border)overlay.FindByName("OptionsSheetRedownloadBtn");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureRemoveSheet()
    {
        if (_removeSheetLoaded) return;
        _removeSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["RemoveSheetTemplate"]).CreateContent();
        RemoveSheetOverlay = overlay;
        RemoveSheet = (Border)overlay.FindByName("RemoveSheet");
        RemoveSheetTitle = (Label)overlay.FindByName("RemoveSheetTitle");
        RemoveSheetNovelLabel = (Label)overlay.FindByName("RemoveSheetNovelLabel");
        RemoveSheetInfoLabel = (Label)overlay.FindByName("RemoveSheetInfoLabel");
        RemoveSheetHistoryOnlyBtn = (Border)overlay.FindByName("RemoveSheetHistoryOnlyBtn");
        RemoveSheetHistoryOnlyIcon = (Label)overlay.FindByName("RemoveSheetHistoryOnlyIcon");
        RemoveSheetHistoryOnlyLabel = (Label)overlay.FindByName("RemoveSheetHistoryOnlyLabel");
        RemoveSheetHistoryOnlyChevron = (Label)overlay.FindByName("RemoveSheetHistoryOnlyChevron");
        RemoveSheetDeleteEpubBtn = (Border)overlay.FindByName("RemoveSheetDeleteEpubBtn");
        RemoveSheetDeleteEpubLabel = (Label)overlay.FindByName("RemoveSheetDeleteEpubLabel");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureProgressSheet()
    {
        if (_progressSheetLoaded) return;
        _progressSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["ProgressSheetTemplate"]).CreateContent();
        ProgressSheetOverlay = overlay;
        ProgressSheet = (Border)overlay.FindByName("ProgressSheet");
        ProgressSheetSubtitle = (Label)overlay.FindByName("ProgressSheetSubtitle");
        ProgressSheetPercentLabel = (Label)overlay.FindByName("ProgressSheetPercentLabel");
        ProgressSheetStatusLabel = (Label)overlay.FindByName("ProgressSheetStatusLabel");
        ProgressSlider = (Slider)overlay.FindByName("ProgressSlider");
        ProgressChapterRow = (Grid)overlay.FindByName("ProgressChapterRow");
        ProgressChapterEntry = (Entry)overlay.FindByName("ProgressChapterEntry");
        ProgressChapterTotalLabel = (Label)overlay.FindByName("ProgressChapterTotalLabel");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureRebuildCoverSheet()
    {
        if (_rebuildCoverSheetLoaded) return;
        _rebuildCoverSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["RebuildCoverSheetTemplate"]).CreateContent();
        RebuildCoverSheetOverlay = overlay;
        RebuildCoverSheet = (Border)overlay.FindByName("RebuildCoverSheet");
        RebuildCoverSheetSubtitle = (Label)overlay.FindByName("RebuildCoverSheetSubtitle");
        RebuildCoverFileRow = (Grid)overlay.FindByName("RebuildCoverFileRow");
        RebuildCoverSelectedFileLabel = (Label)overlay.FindByName("RebuildCoverSelectedFileLabel");
        RebuildCoverPreviewImg = (Image)overlay.FindByName("RebuildCoverPreviewImg");
        RebuildCoverStatusTitle = (Label)overlay.FindByName("RebuildCoverStatusTitle");
        RebuildCoverStatusSub = (Label)overlay.FindByName("RebuildCoverStatusSub");
        RebuildCoverUrlEntry = (Entry)overlay.FindByName("RebuildCoverUrlEntry");
        RebuildCoverClearUrlBtn = (Label)overlay.FindByName("RebuildCoverClearUrlBtn");
        RebuildCoverApplyLabel = (Label)overlay.FindByName("RebuildCoverApplyLabel");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureSortFilterSheet()
    {
        if (_sortFilterSheetLoaded) return;
        _sortFilterSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["SortFilterSheetTemplate"]).CreateContent();
        SortFilterSheetOverlay = overlay;
        SortFilterSheet = (Border)overlay.FindByName("SortFilterSheet");
        SortOptionDateRow = (Border)overlay.FindByName("SortOptionDateRow");
        SortOptionDateLabel = (Label)overlay.FindByName("SortOptionDateLabel");
        SortOptionDateDir = (Label)overlay.FindByName("SortOptionDateDir");
        SortOptionDateArrow = (Label)overlay.FindByName("SortOptionDateArrow");
        SortOptionTitleRow = (Border)overlay.FindByName("SortOptionTitleRow");
        SortOptionTitleLabel = (Label)overlay.FindByName("SortOptionTitleLabel");
        SortOptionTitleDir = (Label)overlay.FindByName("SortOptionTitleDir");
        SortOptionTitleArrow = (Label)overlay.FindByName("SortOptionTitleArrow");
        SortOptionAuthorRow = (Border)overlay.FindByName("SortOptionAuthorRow");
        SortOptionAuthorLabel = (Label)overlay.FindByName("SortOptionAuthorLabel");
        SortOptionAuthorDir = (Label)overlay.FindByName("SortOptionAuthorDir");
        SortOptionAuthorArrow = (Label)overlay.FindByName("SortOptionAuthorArrow");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureTagFilterPicker()
    {
        if (_tagFilterPickerLoaded) return;
        _tagFilterPickerLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["TagFilterPickerTemplate"]).CreateContent();
        TagFilterPickerOverlay = overlay;
        TagFilterPickerSheet = (Border)overlay.FindByName("TagFilterPickerSheet");
        TagFilterOptionsList = (VerticalStackLayout)overlay.FindByName("TagFilterOptionsList");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureTagSheet()
    {
        if (_tagSheetLoaded) return;
        _tagSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["TagSheetTemplate"]).CreateContent();
        TagSheetOverlay = overlay;
        TagSheet = (Border)overlay.FindByName("TagSheet");
        TagSheetSubtitle = (Label)overlay.FindByName("TagSheetSubtitle");
        TagSheetOptionsList = (VerticalStackLayout)overlay.FindByName("TagSheetOptionsList");
        TagSheetClearAllBtn = (Border)overlay.FindByName("TagSheetClearAllBtn");
        RootGrid.Children.Add(overlay);
    }

    public HistoryPage()
    {
        InitializeComponent();

        // Virtualized cells: the CollectionView creates and recycles HistoryCard instances and
        // assigns each one its HistoryDisplayEntry as BindingContext. The card rebuilds its own
        // visuals in OnBindingContextChanged, so we never construct cards by hand.
        HistoryListCollectionView.ItemTemplate = new DataTemplate(() => CreateCard(isCompact: false));
        HistoryGridCollectionView.ItemTemplate = new DataTemplate(() => CreateCard(isCompact: true));
        ConfigureCollectionViewRecycler(HistoryListCollectionView, fixedItemSize: false, itemCacheSize: 6, maxPoolPerType: 10);
        ConfigureCollectionViewRecycler(HistoryGridCollectionView, fixedItemSize: true, itemCacheSize: 8, maxPoolPerType: 28, prewarmPoolCount: 12);

        _isCompactView = Preferences.Default.Get(PrefKeyViewMode, false);
        RefreshToggleViewPill();

        RefreshSortPills();
        UpdateTagsFilterPillUI();

        // Show loading skeleton initially; defer data loading to background prewarm or OnAppearing
        // (after SlideInAsync) so constructing HistoryPage never stalls an incoming slide.
        ShowLoadingSkeleton();
    }

    internal async Task PrewarmDataAsync()
    {
        try
        {
            await HistoryService.Instance.LoadedTask;
            if (Handler == null || _isVisible || !_needsReload)
                return;

            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Handler == null || _isVisible || !_needsReload)
                    return;
                await LoadInitialBatch();
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] PrewarmDataAsync error: {ex.Message}");
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _isVisible = true;
        // Re-subscribe only while visible: HistoryService is a process-scoped singleton, so
        // subscribing in the constructor would pin this page — and every page created by a
        // recreated AppShell (Activity recreation) — for the app's lifetime.
        HistoryService.Instance.Entries.CollectionChanged -= OnCollectionChanged;
        HistoryService.Instance.Entries.CollectionChanged += OnCollectionChanged;
        try
        {
            MainActivity.Instance?.SetTabBarVisible(true);
            TabTransition.Prepare(RootGrid, myTabIndex: 2);
            await TabTransition.SlideInAsync(RootGrid);

            // Smoothly auto-reconcile any EPUB files moved to another folder
            _ = ReconcileMissingFilesAsync();

            if (_needsReload || (_displayEntries.Count != HistoryService.Instance.Entries.Count && string.IsNullOrEmpty(_searchQuery) && string.IsNullOrEmpty(_filterTag)))
                await LoadInitialBatch();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] OnAppearing error: {ex.Message}");
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _isVisible = false;
        TabTransition.PrepareForTabLeave(myTabIndex: 2, RootGrid);
        HistoryService.Instance.Entries.CollectionChanged -= OnCollectionChanged;
        CancelAndDisposeSearchDebounce();

        if (_isRemoveSheetOpen || _removeSheetTcs != null)
        {
            _isRemoveSheetOpen = false;
            if (_removeSheetLoaded)
                RemoveSheetOverlay.IsVisible = false;
            _removeSheetTcs?.TrySetResult(RemoveSheetChoice.Cancel);
            _removeSheetTcs = null;
        }

        if (_isPageActionsSheetOpen)
        {
            _isPageActionsSheetOpen = false;
            if (_pageActionsSheetLoaded)
                PageActionsSheetOverlay.IsVisible = false;
        }

        if (_isProgressSheetOpen)
        {
            _isProgressSheetOpen = false;
            if (_progressSheetLoaded)
                ProgressSheetOverlay.IsVisible = false;
            _activeProgressEntry = null;
        }

        if (_isSortFilterSheetOpen)
        {
            _isSortFilterSheetOpen = false;
            if (_sortFilterSheetLoaded)
                SortFilterSheetOverlay.IsVisible = false;
        }

        if (_isTagFilterPickerOpen)
        {
            _isTagFilterPickerOpen = false;
            if (_tagFilterPickerLoaded)
                TagFilterPickerOverlay.IsVisible = false;
        }

        if (_isTagSheetOpen)
        {
            _isTagSheetOpen = false;
            _isGlobalTagManagerMode = false;
            if (_tagSheetLoaded)
                TagSheetOverlay.IsVisible = false;
            _tagSheetEntries.Clear();
        }

        if (_isRebuildCoverSheetOpen)
        {
            _isRebuildCoverSheetOpen = false;
            if (_rebuildCoverSheetLoaded)
                RebuildCoverSheetOverlay.IsVisible = false;
            _activeCoverEntry = null;
            _activeCoverFilePath = null;
            _activeCoverFileName = null;
            _activeCoverFileMeta = null;
            _pendingCoverBytes = null;
            _pendingCoverMime = null;
            _pendingCoverUseDefault = false;
        }
    }

    /// <summary>
    /// Scans known locations to automatically rediscover EPUBs that were moved to another folder.
    /// Heals the entry and refreshes cards smoothly without crashing or interrupting the user.
    /// </summary>
    private async Task<int> ReconcileMissingFilesAsync(bool force = false)
    {
        try
        {
            // Throttle: skip if called within the cooldown window (unless forced by a manual scan).
            var now = DateTime.UtcNow;
            if (!force && (now - _lastReconcileTime).TotalSeconds < ReconcileCooldownSeconds)
            {
                System.Diagnostics.Debug.WriteLine(
                    "[HistoryPage] ReconcileMissingFilesAsync skipped (throttled)");
                return 0;
            }
            _lastReconcileTime = now;

            // Warm the recursive EPUB index (off the UI thread) so EPUBs the user moved into
            // category folders — including on an SD card — can be rediscovered and reopened.
            // A forced (manual) scan rebuilds the index so it reflects the current filesystem.
            if (force)
                await EpubOpener.ForceRebuildEpubIndexAsync();
            else
                await EpubOpener.WarmEpubIndexAsync();

            int healedCount = 0;
            bool anyChanged = false;
            var entries = HistoryService.Instance.Entries.ToList();

            // All EpubOpener calls do blocking I/O (ContentResolver, File.Exists, folder scans).
            // Run the entire loop on a background thread to prevent main-thread stalls.
            anyChanged = await Task.Run(() =>
            {
                bool changed = false;
                foreach (var entry in entries)
                {
                    bool isAccessible = EpubOpener.IsAccessible(entry.EpubPath);
                    if (!isAccessible)
                    {
                        string? resolved = EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url);
                        if (resolved != null && resolved != entry.EpubPath)
                        {
                            // NOTE: mutations on a background thread are safe only while HistoryEntry is a plain POCO
                            // (no INotifyPropertyChanged). If INotifyPropertyChanged is ever added to HistoryEntry,
                            // move these mutations to the InvokeOnMainThreadAsync block below.
                            entry.EpubPath = resolved;
                            entry.IsFileAvailable = true;
                            changed = true;
                            healedCount++;
                            System.Diagnostics.Debug.WriteLine(
                                $"[HistoryPage] Auto-healed moved EPUB for '{entry.Title}': {resolved}");
                        }
                        else if (resolved != null)
                        {
                            if (!entry.IsFileAvailable)
                            {
                                entry.IsFileAvailable = true;
                                changed = true;
                            }
                        }
                        else if (entry.IsFileAvailable)
                        {
                            entry.IsFileAvailable = false;
                            changed = true;
                        }
                    }
                    else if (!entry.IsFileAvailable)
                    {
                        entry.IsFileAvailable = true;
                        changed = true;
                    }
                }
                return changed;
            });

            if (anyChanged)
            {
                await HistoryService.Instance.SaveAsync();
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    RebuildCards();
                });
            }

            return healedCount;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] ReconcileMissingFilesAsync error: {ex.Message}");
            return 0;
        }
    }

    // ── Loading ───────────────────────────────────────────────────────────────

    private void ShowLoadingSkeleton()
    {
        try
        {
            if (LoadingSkeletonView != null)
            {
                LoadingSkeletonView.Opacity = 1;
                LoadingSkeletonView.IsVisible = true;
            }
            HistoryListCollectionView.IsVisible = false;
            HistoryGridCollectionView.IsVisible = false;
            EmptyState.IsVisible = false;
            NoResultsState.IsVisible = false;
        }
        catch { }
    }

    private async Task HideLoadingSkeleton()
    {
        try
        {
            if (LoadingSkeletonView != null && LoadingSkeletonView.IsVisible)
            {
                if (!_isVisible)
                {
                    LoadingSkeletonView.StopAnimation();
                    LoadingSkeletonView.IsVisible = false;
                    return;
                }

                await LoadingSkeletonView.FadeOut();
            }
        }
        catch { }
    }

    /// <summary>
    /// Rebuilds the whole bound list from the current search / sort state. The entire filtered
    /// result is handed to the CollectionViews in a single reset (no mid-scroll inserts), which is
    /// what keeps the virtualized grid scrolling smoothly.
    /// </summary>
    private async Task LoadInitialBatch()
    {
        if (!await _reloadLock.WaitAsync(0))
        {
            _reloadPending = true;
            return;
        }

        try
        {
            do
            {
                _reloadPending = false;

                var sorted = GetSortedEntries();
                var filtered = sorted;

                if (!string.IsNullOrEmpty(_filterTag))
                {
                    if (_filterTag == UntaggedFilterKey)
                    {
                        filtered = filtered.Where(e => e.Tags == null || e.Tags.Count == 0);
                    }
                    else
                    {
                        filtered = filtered.Where(e =>
                            e.Tags != null && e.Tags.Contains(_filterTag, StringComparer.OrdinalIgnoreCase));
                    }
                }

                if (!string.IsNullOrEmpty(_searchQuery))
                {
                    filtered = filtered.Where(e =>
                        (!string.IsNullOrEmpty(e.Title) && e.Title.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(e.Author) && e.Author.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)));
                }

                var list = filtered.ToList();

                (_gridCardWidth, _gridCardHeight) = ComputeGridCardSize();

                var items = new List<HistoryDisplayEntry>(list.Count);
                var coverPaths = new List<string?>(list.Count);
                foreach (var entry in list)
                {
                    coverPaths.Add(entry.CoverLocalPath);
                    items.Add(new HistoryDisplayEntry(
                        entry,
                        isSelectMode: _selectMode,
                        isSelected: _selectMode && _selectedIds.Contains(entry.Id),
                        gridCardHeight: _gridCardHeight,
                        gridCardWidth: _gridCardWidth));
                }

                // Pre-resolve File.Exists() checks off the UI thread before binding so
                // recycled cells hit the in-memory cache while scrolling.
                await HistoryService.WarmCoverLookupCacheAsync(coverPaths);

                _displayEntries.Reset(items); // single Reset notification
                _needsReload = false;

                await HideLoadingSkeleton();
                UpdateTagsFilterPillUI();
                UpdateCountLabel();
                UpdateLayoutVisibility();

                // Generate any missing cover thumbnails off the UI thread so grid cells bind small
                // bitmaps (full-size covers stall the 4-column grid's image uploads), then refresh
                // any bound items whose thumbnail was newly created.
                _ = WarmAndRefreshThumbnailsAsync(coverPaths);
            } while (_reloadPending);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] LoadInitialBatch error: {ex.Message}");
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    // ── Collection changes ────────────────────────────────────────────────────

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _needsReload = true;
        if (!_isVisible) return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await LoadInitialBatch();
        });
    }

    private HistoryCard CreateCard(bool isCompact)
    {
        var card = new HistoryCard(isCompact);
        card.OpenRequested      += OnOpenRequested;
        card.OptionsRequested   += OnOptionsRequested;
        card.LongPressRequested += OnLongPressRequested;
        return card;
    }

    // ── Select Mode ───────────────────────────────────────────────────────────

    private void EnterSelectMode(HistoryEntry? initialEntry = null)
    {
        _selectMode = true;
        _selectedIds.Clear();
        if (initialEntry != null)
            _selectedIds.Add(initialEntry.Id);
        PushSelectionToEntries();
        UpdateSelectionCount();
    }

    private void ExitSelectMode()
    {
        _selectMode = false;
        _selectedIds.Clear();
        SelectionActionBar.IsVisible = false;
        PushSelectionToEntries();
    }

    /// <summary>
    /// Pushes the current select-mode / selection state into every bound item. Realized cells pick
    /// the change up through INotifyPropertyChanged, so nothing needs to be rebuilt.
    /// </summary>
    private void PushSelectionToEntries()
    {
        foreach (var display in _displayEntries)
        {
            display.IsSelectMode = _selectMode;
            display.IsSelected   = _selectMode && _selectedIds.Contains(display.Entry.Id);
        }
    }

    private void ToggleSelection(HistoryEntry entry)
    {
        if (!_selectedIds.Add(entry.Id))
            _selectedIds.Remove(entry.Id);

        if (_selectedIds.Count == 0)
        {
            ExitSelectMode();
            return;
        }

        PushSelectionToEntries();
        UpdateSelectionCount();
    }

    private void UpdateSelectionCount()
    {
        int count = _selectedIds.Count;
        SelectionCountLabel.Text = count == 1 ? "1 selected" : $"{count} selected";
        UpdateSheetBottomMargins();
        SelectionActionBar.IsVisible = _selectMode && count > 0;
    }

    private void OnLongPressRequested(HistoryEntry entry)
    {
        if (!_selectMode)
        {
            EnterSelectMode(entry);
            return;
        }

        ToggleSelection(entry);
    }

    private void OnCancelSelectionTapped(object sender, TappedEventArgs e)
    {
        ExitSelectMode();
    }

    private async void OnTagSelectedTapped(object sender, TappedEventArgs e)
    {
        if (_selectedIds.Count == 0) return;

        var selectedIds = _selectedIds.ToHashSet();
        var entries = HistoryService.Instance.Entries
            .Where(entry => selectedIds.Contains(entry.Id))
            .ToList();
        if (entries.Count == 0) return;

        _isGlobalTagManagerMode = false;
        _tagSheetEntries = entries;
        await ShowTagSheetAsync();
    }

    private async void OnShareSelectedTapped(object sender, TappedEventArgs e)
    {
        if (_selectedIds.Count == 0) return;

        var selectedIds = _selectedIds.ToHashSet();
        var toShare = HistoryService.Instance.Entries
            .Where(entry => selectedIds.Contains(entry.Id))
            .ToList();
        if (toShare.Count == 0) return;

        await ShareEntriesAsync(toShare, exitSelectModeOnLaunch: true);
    }

    private async void OnDeleteSelectedTapped(object sender, TappedEventArgs e)
    {
        if (_selectedIds.Count == 0) return;

        var selectedIds = _selectedIds.ToHashSet();
        var toRemove = HistoryService.Instance.Entries
            .Where(entry => selectedIds.Contains(entry.Id))
            .ToList();
        if (toRemove.Count == 0) return;

        int count = toRemove.Count;
        var (confirmed, deleteEpub, resolvedPaths) = await ConfirmRemovalAsync(
            toRemove,
            sheetTitle: count == 1 ? "Remove from History" : "Remove Selected",
            subjectLabel: count == 1 ? toRemove[0].Title : $"{count} novels selected",
            noFileAction: count == 1 ? "Remove from history" : $"Remove {count} from history");

        if (!confirmed) return;

        ExitSelectMode();
        int failedDeletes = await HistoryService.Instance.RemoveRangeAsync(toRemove, deleteEpub, resolvedPaths);
        await NotifyPartialFileDeleteAsync(deleteEpub, failedDeletes);
    }

    protected override bool OnBackButtonPressed()
    {
        if (_isPageActionsSheetOpen)
        {
            _ = HidePageActionsSheetAsync();
            return true;
        }
        if (_isRemoveSheetOpen)
        {
            _ = HideRemoveSheetAsync(RemoveSheetChoice.Cancel);
            return true;
        }
        if (_isOptionsSheetOpen)
        {
            _ = HideOptionsSheetAsync();
            return true;
        }
        if (_isProgressSheetOpen)
        {
            _ = HideProgressSheetAsync();
            return true;
        }
        if (_isTagSheetOpen)
        {
            _ = HideTagSheetAsync();
            return true;
        }
        if (_isTagFilterPickerOpen)
        {
            _ = HideTagFilterPickerAsync();
            return true;
        }
        if (_isSortFilterSheetOpen)
        {
            _ = HideSortFilterSheetAsync();
            return true;
        }
        if (_isRebuildCoverSheetOpen)
        {
            _ = HideRebuildCoverSheetAsync();
            return true;
        }
        if (_selectMode)
        {
            ExitSelectMode();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    // ── Sort / Filter dropdown ────────────────────────────────────────────────

    private void OnSortFilterPillTapped(object sender, TappedEventArgs e)
        => _ = ShowSortFilterSheetAsync();

    private async Task ShowSortFilterSheetAsync()
    {
        if (_isSortFilterSheetOpen) return;
        EnsureSortFilterSheet();
        _isSortFilterSheetOpen = true;

        RefreshSortPills();
        UpdateSheetBottomMargins();

        SortFilterSheetOverlay.IsVisible = true;
        SortFilterSheetOverlay.Opacity = 0;
        SortFilterSheet.Opacity = 0;
        SortFilterSheet.TranslationY = 28;

        await Task.WhenAll(
            SortFilterSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            SortFilterSheet.FadeToAsync(1, 180, Easing.CubicOut),
            SortFilterSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideSortFilterSheetAsync()
    {
        if (!_isSortFilterSheetOpen) return;
        _isSortFilterSheetOpen = false;

        SortFilterSheet.CancelAnimations();
        SortFilterSheetOverlay.CancelAnimations();

        await Task.WhenAll(
            SortFilterSheet.FadeToAsync(0, 140, Easing.CubicIn),
            SortFilterSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            SortFilterSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        SortFilterSheetOverlay.IsVisible = false;
    }

    private async void OnSortFilterSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HideSortFilterSheetAsync();

    private void OnSortFilterSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnSortFilterSheetCloseTapped(object sender, TappedEventArgs e)
        => await HideSortFilterSheetAsync();

    private async void OnSortDateTapped(object sender, TappedEventArgs e)
    {
        if (_sortField == SortField.Date)
            _sortAscending = !_sortAscending;
        else
        {
            _sortField     = SortField.Date;
            _sortAscending = false; // newest first by default
        }
        RefreshSortPills();
        await HideSortFilterSheetAsync();
        ShowLoadingSkeleton();
        await LoadInitialBatch();
    }

    private async void OnSortTitleTapped(object sender, TappedEventArgs e)
    {
        if (_sortField == SortField.Title)
            _sortAscending = !_sortAscending;
        else
        {
            _sortField     = SortField.Title;
            _sortAscending = true; // A→Z by default
        }
        RefreshSortPills();
        await HideSortFilterSheetAsync();
        ShowLoadingSkeleton();
        await LoadInitialBatch();
    }

    private async void OnSortAuthorTapped(object sender, TappedEventArgs e)
    {
        if (_sortField == SortField.Author)
            _sortAscending = !_sortAscending;
        else
        {
            _sortField     = SortField.Author;
            _sortAscending = true; // A→Z by default
        }
        RefreshSortPills();
        await HideSortFilterSheetAsync();
        ShowLoadingSkeleton();
        await LoadInitialBatch();
    }

    private void RefreshSortPills()
    {
        (string Label, string Icon, string DirArrow) current = _sortField switch
        {
            SortField.Title  => ("Title",  "\uE264", _sortAscending ? "↑" : "↓"),
            SortField.Author => ("Author", "\uE7FD", _sortAscending ? "↑" : "↓"),
            _                => ("Date",   "\uE164", _sortAscending ? "↑" : "↓"),
        };

        SortFilterIcon.Text  = current.Icon;
        SortFilterLabel.Text = $"{current.Label} {current.DirArrow}";

        if (!_sortFilterSheetLoaded)
            return;

        StyleSortRow(SortOptionDateRow,   SortOptionDateLabel,   SortOptionDateDir,   SortOptionDateArrow,   SortField.Date,
            _sortField == SortField.Date ? (_sortAscending ? "Oldest first" : "Newest first") : "Newest first");
        StyleSortRow(SortOptionTitleRow,  SortOptionTitleLabel,  SortOptionTitleDir,  SortOptionTitleArrow,  SortField.Title,
            _sortField == SortField.Title ? (_sortAscending ? "A → Z" : "Z → A") : "A → Z");
        StyleSortRow(SortOptionAuthorRow, SortOptionAuthorLabel, SortOptionAuthorDir, SortOptionAuthorArrow, SortField.Author,
            _sortField == SortField.Author ? (_sortAscending ? "A → Z" : "Z → A") : "A → Z");
    }

    private void StyleSortRow(Border row, Label label, Label dirLabel, Label arrow, SortField field, string dirText)
    {
        bool active = _sortField == field;
        row.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgInput");
        row.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        label.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextPrimary");
        dirLabel.Text = dirText;
        dirLabel.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
        arrow.IsVisible = active;
        arrow.Text = _sortAscending ? "\uE5C7" : "\uE5C5";
    }

    // ── Tags dropdown & manager ───────────────────────────────────────────────

    private void UpdateTagsFilterPillUI()
    {
        bool active = !string.IsNullOrEmpty(_filterTag);
        string text = _filterTag switch
        {
            null or ""         => "Tags",
            UntaggedFilterKey  => "Untagged",
            var tag            => tag
        };

        TagsFilterLabel.Text = text;
        TagsFilterPill.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgInput");
        TagsFilterPill.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        TagsFilterIcon.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
        TagsFilterLabel.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
        TagsFilterChevron.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
    }

    private void OnTagsFilterPillTapped(object sender, TappedEventArgs e)
        => _ = ShowTagFilterPickerAsync();

    private void BuildTagFilterOptions()
    {
        TagFilterOptionsList.Clear();
        var entries = HistoryService.Instance.Entries.ToList();

        TagFilterOptionsList.Add(CreateTagFilterRow("All Novels", null, entries.Count, "\uE889"));

        foreach (string tag in HistoryService.Instance.GetAllTags())
        {
            int count = entries.Count(e =>
                e.Tags != null && e.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
            TagFilterOptionsList.Add(CreateTagFilterRow(tag, tag, count, "\uE893"));
        }

        int untaggedCount = entries.Count(e => e.Tags == null || e.Tags.Count == 0);
        TagFilterOptionsList.Add(CreateTagFilterRow("Untagged", UntaggedFilterKey, untaggedCount, "\uE892"));
    }

    private Border CreateTagFilterRow(string labelText, string? tagValue, int count, string glyph)
    {
        bool isActive = string.Equals(_filterTag, tagValue, StringComparison.OrdinalIgnoreCase);

        var icon = new Label
        {
            Text = glyph,
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
        };
        icon.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var title = new Label
        {
            Text = labelText,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        title.SetDynamicResource(Label.TextColorProperty, isActive ? "AccentLight" : "TextPrimary");

        var badge = new Label
        {
            Text = count.ToString(),
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        badge.SetDynamicResource(Label.TextColorProperty, isActive ? "AccentLight" : "TextMuted");

        var check = new Label
        {
            Text = "\uE876",
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
            IsVisible = isActive,
        };
        check.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Auto),
                new ColumnDefinition(GridLength.Auto),
            },
            ColumnSpacing = 10,
        };
        grid.Add(icon, 0, 0);
        grid.Add(title, 1, 0);
        grid.Add(badge, 2, 0);
        grid.Add(check, 3, 0);

        var row = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(14, 12),
            Content = grid,
        };
        row.SetDynamicResource(Border.BackgroundColorProperty, isActive ? "AccentContainer" : "BgInput");
        row.SetDynamicResource(Border.StrokeProperty, isActive ? "AccentLight" : "Stroke");

        row.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await HideTagFilterPickerAsync();
                if (!string.Equals(_filterTag, tagValue, StringComparison.OrdinalIgnoreCase))
                {
                    _filterTag = tagValue;
                    UpdateTagsFilterPillUI();
                    await LoadInitialBatch();
                }
            })
        });

        return row;
    }

    private async Task ShowTagFilterPickerAsync()
    {
        if (_isTagFilterPickerOpen) return;
        EnsureTagFilterPicker();
        _isTagFilterPickerOpen = true;

        BuildTagFilterOptions();
        UpdateSheetBottomMargins();

        TagFilterPickerOverlay.IsVisible = true;
        TagFilterPickerOverlay.Opacity = 0;
        TagFilterPickerSheet.Opacity = 0;
        TagFilterPickerSheet.TranslationY = 28;

        await Task.WhenAll(
            TagFilterPickerOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            TagFilterPickerSheet.FadeToAsync(1, 180, Easing.CubicOut),
            TagFilterPickerSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideTagFilterPickerAsync()
    {
        if (!_isTagFilterPickerOpen) return;
        _isTagFilterPickerOpen = false;

        TagFilterPickerSheet.CancelAnimations();
        TagFilterPickerOverlay.CancelAnimations();

        await Task.WhenAll(
            TagFilterPickerSheet.FadeToAsync(0, 140, Easing.CubicIn),
            TagFilterPickerSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            TagFilterPickerOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        TagFilterPickerOverlay.IsVisible = false;
    }

    private async void OnTagFilterPickerOverlayTapped(object sender, TappedEventArgs e)
        => await HideTagFilterPickerAsync();

    private void OnTagFilterPickerSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnTagFilterPickerCloseTapped(object sender, TappedEventArgs e)
        => await HideTagFilterPickerAsync();

    private async void OnManageTagsFromDropdownTapped(object sender, TappedEventArgs e)
    {
        await HideTagFilterPickerAsync();
        _isGlobalTagManagerMode = true;
        _tagSheetEntries.Clear();
        await ShowTagSheetAsync();
    }

    private async void OnOptionsSheetTagsTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();

        _isGlobalTagManagerMode = false;
        _tagSheetEntries = [entry];
        await ShowTagSheetAsync();
    }

    private void BuildTagSheetOptions()
    {
        if (!_isGlobalTagManagerMode && _tagSheetEntries.Count == 0)
            return;

        TagSheetOptionsList.Clear();
        int totalCount = _tagSheetEntries.Count;
        TagSheetSubtitle.Text = _isGlobalTagManagerMode
            ? "Create, rename, or delete tags"
            : (totalCount == 1 ? _tagSheetEntries[0].Title : $"{totalCount} selected novels");
        TagSheetClearAllBtn.IsVisible = !_isGlobalTagManagerMode &&
            _tagSheetEntries.Any(e => e.Tags != null && e.Tags.Count > 0);

        var availableTags = HistoryService.Instance.GetAllTags();
        if (availableTags.Count == 0)
        {
            var emptyLabel = new Label
            {
                Text = "No tags yet. Tap \"+ Custom Tag\" to create one.",
                FontSize = 12,
                HorizontalTextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 16),
            };
            emptyLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            TagSheetOptionsList.Add(emptyLabel);
            return;
        }

        foreach (string tag in availableTags)
        {
            int matchCount = _isGlobalTagManagerMode
                ? 0
                : _tagSheetEntries.Count(e =>
                    e.Tags != null && e.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
            bool allSelected = !_isGlobalTagManagerMode && matchCount == totalCount;
            bool someSelected = !_isGlobalTagManagerMode && matchCount > 0 && !allSelected;

            var row = new Border
            {
                StrokeThickness = 1,
                Padding = new Thickness(12, 8),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            };
            row.SetDynamicResource(Border.BackgroundColorProperty, allSelected ? "AccentContainer" : "BgInput");
            row.SetDynamicResource(Border.StrokeProperty, (allSelected || someSelected) ? "AccentLight" : "Stroke");

            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 4
            };

            var toggleGrid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 10,
                BackgroundColor = Colors.Transparent,
            };

            var icon = new Label
            {
                Text = _isGlobalTagManagerMode
                    ? "\uE893"
                    : (allSelected ? "\uE876" : (someSelected ? "\uE15B" : "\uE835")),
                FontFamily = "MaterialSymbols",
                FontSize = 18,
                VerticalOptions = LayoutOptions.Center
            };
            icon.SetDynamicResource(Label.TextColorProperty,
                (_isGlobalTagManagerMode || allSelected || someSelected) ? "AccentLight" : "TextMuted");

            var title = new Label
            {
                Text = tag,
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            title.SetDynamicResource(Label.TextColorProperty, allSelected ? "AccentLight" : "TextPrimary");

            toggleGrid.Add(icon, 0, 0);
            toggleGrid.Add(title, 1, 0);

            if (_isGlobalTagManagerMode)
            {
                int usageCount = HistoryService.Instance.Entries.Count(e =>
                    e.Tags != null && e.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
                var countBadge = new Label
                {
                    Text = usageCount == 1 ? "1 novel" : $"{usageCount} novels",
                    FontSize = 11,
                    VerticalOptions = LayoutOptions.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                };
                countBadge.SetDynamicResource(Label.TextColorProperty, "TextMuted");
                toggleGrid.Add(countBadge, 2, 0);
            }
            else if (totalCount > 1 && matchCount > 0)
            {
                var countBadge = new Label
                {
                    Text = $"{matchCount}/{totalCount}",
                    FontSize = 11,
                    FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center
                };
                countBadge.SetDynamicResource(Label.TextColorProperty, "AccentLight");
                toggleGrid.Add(countBadge, 2, 0);
            }

            if (!_isGlobalTagManagerMode)
            {
                toggleGrid.GestureRecognizers.Add(new TapGestureRecognizer
                {
                    Command = new Command(() => ToggleHistoryTag(tag))
                });
            }

            var editBtn = CreateTagActionButton("\uE3C9", "TextMuted", () => _ = EditHistoryTagAsync(tag));
            var deleteBtn = CreateTagActionButton("\uE872", "Warning", () => _ = DeleteHistoryTagAsync(tag));

            grid.Add(toggleGrid, 0, 0);
            grid.Add(editBtn, 1, 0);
            grid.Add(deleteBtn, 2, 0);
            row.Content = grid;

            TagSheetOptionsList.Add(row);
        }
    }

    private static Border CreateTagActionButton(string glyph, string colorKey, Action onTapped)
    {
        var icon = new Label
        {
            Text = glyph,
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        icon.SetDynamicResource(Label.TextColorProperty, colorKey);

        var btn = new Border
        {
            WidthRequest = 36,
            HeightRequest = 36,
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            VerticalOptions = LayoutOptions.Center,
            Content = icon,
        };
        btn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await btn.ScaleToAsync(0.85, 60, Easing.CubicOut);
                await btn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                onTapped();
            })
        });
        return btn;
    }

    private void ToggleHistoryTag(string tag)
    {
        if (_tagSheetEntries.Count == 0) return;

        bool allSelected = _tagSheetEntries.All(e =>
            e.Tags != null && e.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        var ids = _tagSheetEntries.Select(e => e.Id).ToList();

        if (allSelected)
            HistoryService.Instance.RemoveTagFromEntries(ids, tag);
        else
            HistoryService.Instance.AddTagToEntries(ids, tag);

        BuildTagSheetOptions();
        RefreshHistoryAfterTagChange();
    }

    private async Task EditHistoryTagAsync(string tag)
    {
        string? newName = await DisplayPromptAsync("Edit Tag",
            $"Rename \"{tag}\" to:",
            "Save", "Cancel",
            initialValue: tag,
            maxLength: 20);

        if (string.IsNullOrWhiteSpace(newName)) return;
        string trimmed = newName.Trim();
        if (string.Equals(trimmed, tag, StringComparison.Ordinal)) return;

        HistoryService.Instance.RenameTag(tag, trimmed);
        if (string.Equals(_filterTag, tag, StringComparison.OrdinalIgnoreCase))
            _filterTag = trimmed;

        BuildTagSheetOptions();
        RefreshHistoryAfterTagChange();
    }

    private async Task DeleteHistoryTagAsync(string tag)
    {
        bool confirm = await DisplayAlertAsync("Delete Tag",
            $"Delete \"{tag}\" from tags and remove it from all history novels?",
            "Delete", "Cancel");
        if (!confirm) return;

        HistoryService.Instance.DeleteTag(tag);
        if (string.Equals(_filterTag, tag, StringComparison.OrdinalIgnoreCase))
            _filterTag = null;

        BuildTagSheetOptions();
        RefreshHistoryAfterTagChange();
    }

    private void RefreshHistoryAfterTagChange()
    {
        UpdateTagsFilterPillUI();

        if (!string.IsNullOrEmpty(_filterTag))
        {
            _ = LoadInitialBatch();
            return;
        }

        foreach (var display in _displayEntries)
            display.NotifyTagsChanged();
    }

    private async Task ShowTagSheetAsync()
    {
        if (_isTagSheetOpen || (!_isGlobalTagManagerMode && _tagSheetEntries.Count == 0))
            return;

        EnsureTagSheet();
        _isTagSheetOpen = true;
        BuildTagSheetOptions();
        UpdateSheetBottomMargins();

        TagSheetOverlay.IsVisible = true;
        TagSheetOverlay.Opacity = 0;
        TagSheet.Opacity = 0;
        TagSheet.TranslationY = 28;

        await Task.WhenAll(
            TagSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            TagSheet.FadeToAsync(1, 180, Easing.CubicOut),
            TagSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideTagSheetAsync()
    {
        if (!_isTagSheetOpen) return;
        _isTagSheetOpen = false;
        _isGlobalTagManagerMode = false;

        TagSheet.CancelAnimations();
        TagSheetOverlay.CancelAnimations();

        await Task.WhenAll(
            TagSheet.FadeToAsync(0, 140, Easing.CubicIn),
            TagSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            TagSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        TagSheetOverlay.IsVisible = false;
        _tagSheetEntries.Clear();
    }

    private async void OnTagSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HideTagSheetAsync();

    private void OnTagSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnTagSheetCloseTapped(object sender, TappedEventArgs e)
        => await HideTagSheetAsync();

    private void OnTagSheetClearAllTapped(object sender, TappedEventArgs e)
    {
        if (_tagSheetEntries.Count == 0) return;

        HistoryService.Instance.ClearTagsForEntries(_tagSheetEntries.Select(e => e.Id).ToList());
        BuildTagSheetOptions();
        RefreshHistoryAfterTagChange();
    }

    private async void OnTagSheetAddCustomTapped(object sender, TappedEventArgs e)
    {
        if (!_isGlobalTagManagerMode && _tagSheetEntries.Count == 0) return;

        string? customTag = await DisplayPromptAsync("Add Tag",
            "Enter a custom tag:",
            "Add", "Cancel",
            maxLength: 20);
        if (string.IsNullOrWhiteSpace(customTag)) return;

        string trimmed = customTag.Trim();
        HistoryService.Instance.AddTagDefinition(trimmed);

        if (!_isGlobalTagManagerMode && _tagSheetEntries.Count > 0)
            HistoryService.Instance.AddTagToEntries(_tagSheetEntries.Select(e => e.Id).ToList(), trimmed);

        BuildTagSheetOptions();
        RefreshHistoryAfterTagChange();
    }

    // ── Search ────────────────────────────────────────────────────────────────

    private void CancelAndDisposeSearchDebounce()
    {
        var prev = Interlocked.Exchange(ref _searchDebounceTokenSource, null);
        if (prev == null) return;
        try { prev.Cancel(); } catch { }
        try { prev.Dispose(); } catch { }
    }

    private async void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = e.NewTextValue?.Trim() ?? "";
        ClearSearchBtn.IsVisible = !string.IsNullOrEmpty(_searchQuery);

        // Cancel any pending search
        CancelAndDisposeSearchDebounce();
        var cts = new CancellationTokenSource();
        _searchDebounceTokenSource = cts;
        var token = cts.Token;

        try
        {
            // Debounce search for 300ms
            await Task.Delay(300, token);

            if (!token.IsCancellationRequested)
            {
                ShowLoadingSkeleton();
                await LoadInitialBatch();
            }
        }
        catch (TaskCanceledException)
        {
            // Search was cancelled, ignore
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _searchDebounceTokenSource, null, cts) == cts)
            {
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private async void OnClearSearchTapped(object sender, TappedEventArgs e)
    {
        _searchQuery = "";
        SearchEntry.Text = "";
        ClearSearchBtn.IsVisible = false;

        // Cancel any pending search
        CancelAndDisposeSearchDebounce();

        ShowLoadingSkeleton();
        await LoadInitialBatch();
    }

    // ── Layout visibility / grid sizing ───────────────────────────────────────

    private void UpdateLayoutVisibility()
    {
        bool hasEntries = HistoryService.Instance.Entries.Count > 0;
        bool hasResults = _displayEntries.Count > 0;

        EmptyState.IsVisible     = !hasEntries;
        NoResultsState.IsVisible = hasEntries && !hasResults;
        LoadingSkeletonView.StopAnimation();
        LoadingSkeletonView.IsVisible = false;

        bool showList = hasResults && !_isCompactView;
        bool showGrid = hasResults && _isCompactView;

        // Lazily bind each CollectionView the first time its mode is shown, and keep it bound
        // while hidden (Visibility=Gone) so its warmed RecycledViewPool survives List ↔ Grid switches.
        if (showList && !ReferenceEquals(HistoryListCollectionView.ItemsSource, _displayEntries))
            HistoryListCollectionView.ItemsSource = _displayEntries;
        if (showGrid && !ReferenceEquals(HistoryGridCollectionView.ItemsSource, _displayEntries))
            HistoryGridCollectionView.ItemsSource = _displayEntries;

        HistoryListCollectionView.IsVisible = showList;
        HistoryGridCollectionView.IsVisible = showGrid;

        if (hasEntries && !hasResults)
        {
            if (!string.IsNullOrEmpty(_searchQuery))
                NoResultsLabel.Text = $"No results for \"{_searchQuery}\"";
            else if (_filterTag == UntaggedFilterKey)
                NoResultsLabel.Text = "No untagged novels";
            else if (!string.IsNullOrEmpty(_filterTag))
                NoResultsLabel.Text = $"No novels tagged \"{_filterTag}\"";
            else
                NoResultsLabel.Text = "No results found";
        }
    }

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
            // Let the initial grid frame settle before creating spare ViewHolders.
            await Task.Delay(120);

            int batch = 0;
            while (_isVisible && _isCompactView && rv.IsAttachedToWindow)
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
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] PrewarmRecyclerPoolAsync error: {ex.Message}");
        }
    }
#endif

    private async Task WarmAndRefreshThumbnailsAsync(IReadOnlyList<string?> coverPaths)
    {
        var generated = await HistoryService.WarmCoverThumbnailsAsync(coverPaths);
        if (generated.Count == 0)
            return;

        var generatedSet = new HashSet<string>(generated, StringComparer.OrdinalIgnoreCase);
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            foreach (var display in _displayEntries)
            {
                string? path = display.Entry.CoverLocalPath;
                if (!string.IsNullOrWhiteSpace(path) && generatedSet.Contains(path))
                    display.NotifyCoverChanged();
            }
        });
    }

    /// <summary>Width and height (DIP) of one grid cell so all cards in the 4-column grid stay uniform.</summary>
    private (double Width, double Height) ComputeGridCardSize()
    {
        double width = _lastWidth;
        if (width <= 0)
        {
            try
            {
                var display = DeviceDisplay.Current.MainDisplayInfo;
                double density = display.Density <= 0 ? 1.0 : display.Density;
                width = display.Width / density;
            }
            catch
            {
                width = 360;
            }
        }
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
            width = 360;

        // Page padding (12 + 12) plus three 8 DIP gaps = 48 DIP between/around the 4 columns.
        if (width <= 48) return (80, 120);
        double cardWidth = (width - 48) / 4.0;
        return (cardWidth, cardWidth * 1.5); // covers are 2:3
    }

    private void UpdateGridCardHeight()
    {
        var (width, height) = ComputeGridCardSize();
        if (Math.Abs(height - _gridCardHeight) < 0.5 && Math.Abs(width - _gridCardWidth) < 0.5)
            return;

        _gridCardWidth  = width;
        _gridCardHeight = height;
        foreach (var display in _displayEntries)
        {
            display.GridCardWidth  = width;
            display.GridCardHeight = height;
        }
    }

    private IEnumerable<HistoryEntry> GetSortedEntries()
    {
        var entries = HistoryService.Instance.Entries.AsEnumerable();
        return (_sortField, _sortAscending) switch
        {
            (SortField.Date,   false) => entries.OrderByDescending(e => e.CompletedAt),
            (SortField.Date,   true)  => entries.OrderBy(e => e.CompletedAt),
            (SortField.Title,  true)  => entries.OrderBy(e => e.Title, StringComparer.OrdinalIgnoreCase),
            (SortField.Title,  false) => entries.OrderByDescending(e => e.Title, StringComparer.OrdinalIgnoreCase),
            (SortField.Author, true)  => entries.OrderBy(e => e.Author, StringComparer.OrdinalIgnoreCase),
            (SortField.Author, false) => entries.OrderByDescending(e => e.Author, StringComparer.OrdinalIgnoreCase),
            _                         => entries.OrderByDescending(e => e.CompletedAt),
        };
    }

    private void UpdateCountLabel()
    {
        int total = HistoryService.Instance.Entries.Count;
        CountLabel.Text = total == 0
            ? "Your downloaded novels"
            : total == 1 ? "1 novel" : $"{total} novels";
    }

    // ── Actions ───────────────────────────────────────────────────────────────

    // ── Page Actions sheet (three-dot menu) ───────────────────────────────────

    private void OnPageActionsClicked(object sender, TappedEventArgs e)
    {
        // Tapping the menu while selecting entries cancels the selection,
        // matching the previous top-bar button behaviour.
        if (_selectMode)
        {
            ExitSelectMode();
            return;
        }

        _ = ShowPageActionsSheetAsync();
    }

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

        UpdateSheetBottomMargins();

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
        PageActionsSheet.CancelAnimations();
        PageActionsSheetOverlay.CancelAnimations();

        await Task.WhenAll(
            PageActionsSheet.FadeToAsync(0, 140, Easing.CubicIn),
            PageActionsSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            PageActionsSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        PageActionsSheetOverlay.IsVisible = false;
    }

    private async void OnPageActionsSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HidePageActionsSheetAsync();

    private void OnPageActionsSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnPageActionsSheetCloseTapped(object sender, TappedEventArgs e)
        => await HidePageActionsSheetAsync();

    private async void OnPageActionScanTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();
        await RunScanAsync();
    }

    private async void OnPageActionRebuildCoverFromFileTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();

        var picked = await PickEpubFileForCoverRebuildAsync();
        if (picked == null) return;

        await ShowRebuildCoverSheetForFileAsync(picked.Value.Uri, picked.Value.DisplayName, picked.Value.Meta);
    }

    private async Task<(string Uri, string DisplayName, Shuka.Core.EpubBasicMetadata Meta)?> PickEpubFileForCoverRebuildAsync()
    {
#if ANDROID
        var activity = MainActivity.Instance;
        if (activity == null)
        {
            await DisplayAlertAsync("Error", "Cannot open file picker right now.", "OK");
            return null;
        }

        try
        {
            var uri = await activity.PickOpenFileAsync("application/epub+zip", requestWriteAccess: true, strictMimeFilter: true);
            if (uri == null) return null;

            string uriStr = uri.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(uriStr)) return null;

            string? safName = GetSafDisplayName(uri);
            string displayName = !string.IsNullOrWhiteSpace(safName)
                ? safName
                : (uri.LastPathSegment ?? "novel.epub");

            string? mime = null;
            try { mime = activity.ContentResolver?.GetType(uri); } catch { }

            if (!Shuka.Core.EpubPathHelpers.IsAcceptedEpubFile(displayName, mime))
            {
                await DisplayAlertAsync("Invalid File", "Only .epub files are supported.", "OK");
                return null;
            }

            string fallbackTitle = Path.GetFileNameWithoutExtension(displayName);
            Shuka.Core.EpubBasicMetadata meta;

            try
            {
                using var stream = activity.ContentResolver?.OpenInputStream(uri)
                    ?? throw new IOException("Could not open EPUB for reading.");
                meta = await Task.Run(() => Shuka.Core.CoverRebuildService.ReadMetadata(stream, fallbackTitle));
            }
            catch (Exception ex)
            {
                await DisplayAlertAsync("Invalid File", $"Could not read the selected EPUB:\n{ex.Message}", "OK");
                return null;
            }

            return (uriStr, displayName, meta);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] RebuildCoverFromFile pick error: {ex.Message}");
            await DisplayAlertAsync("Error", $"Could not open the EPUB file:\n{ex.Message}", "OK");
            return null;
        }
#else
        await DisplayAlertAsync("Not Supported", "File picking is only available on Android.", "OK");
        return null;
#endif
    }

#if ANDROID
    private static string? GetSafDisplayName(global::Android.Net.Uri uri)
    {
        try
        {
            var cr = global::Android.App.Application.Context.ContentResolver;
            if (cr == null) return null;
            using var cursor = cr.Query(uri, [global::Android.Provider.IOpenableColumns.DisplayName], null, null, null);
            if (cursor != null && cursor.MoveToFirst())
            {
                int idx = cursor.GetColumnIndex(global::Android.Provider.IOpenableColumns.DisplayName);
                if (idx >= 0) return cursor.GetString(idx);
            }
        }
        catch { }
        return null;
    }
#endif

    private async void OnPageActionShareAllTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();
        var allEntries = HistoryService.Instance.Entries.ToList();
        await ShareEntriesAsync(allEntries, exitSelectModeOnLaunch: false);
    }

    private async void OnPageActionDeleteAllTapped(object sender, TappedEventArgs e)
    {
        await HidePageActionsSheetAsync();
        await DeleteAllAsync();
    }

    private async Task ShareEntriesAsync(IReadOnlyList<HistoryEntry> entries, bool exitSelectModeOnLaunch)
    {
        if (entries.Count == 0)
        {
            await DisplayAlertAsync("Nothing to Share", "No novels found in History.", "OK");
            return;
        }

        // Resolve accessible EPUB paths off the UI thread (also heals stale paths).
        var resolved = await Task.Run(() =>
        {
            var available = new List<(string Path, string Title)>();
            var healed = new List<(HistoryEntry Entry, string Path)>();
            int missing = 0;

            foreach (var entry in entries)
            {
                string? path = EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url);
                if (string.IsNullOrWhiteSpace(path))
                {
                    missing++;
                    continue;
                }

                string preferred = EpubOpener.PreferFilesystemPath(path);
                if (!string.Equals(preferred, entry.EpubPath, StringComparison.Ordinal))
                    healed.Add((entry, preferred));

                available.Add((preferred, entry.Title));
            }

            return (Available: available, Healed: healed, Missing: missing);
        });

        if (resolved.Healed.Count > 0)
        {
            foreach (var (entry, path) in resolved.Healed)
            {
                entry.EpubPath = path;
                entry.IsFileAvailable = true;
            }
            _ = HistoryService.Instance.SaveAsync();
            foreach (var (entry, _) in resolved.Healed)
                NotifyDisplayEntry(entry.Id, d => d.NotifyFileStatusChanged());
        }

        if (resolved.Available.Count == 0)
        {
            await DisplayAlertAsync(
                "No Files Available",
                entries.Count == 1
                    ? "The EPUB file is not available on disk."
                    : "None of the EPUB files are available on disk.",
                "OK");
            return;
        }

        if (resolved.Missing > 0)
        {
            bool proceed = await DisplayAlertAsync(
                "Some Files Missing",
                $"{resolved.Available.Count} of {entries.Count} EPUB files are available on disk. Share the {resolved.Available.Count} available file{(resolved.Available.Count == 1 ? "" : "s")}?",
                "Share",
                "Cancel");
            if (!proceed) return;
        }

        try
        {
            if (exitSelectModeOnLaunch)
                ExitSelectMode();

            EpubOpener.ShareMultiple(resolved.Available);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] ShareMultiple failed: {ex.Message}");
            await DisplayAlertAsync("Share Failed",
                $"Could not share the EPUB files.\n{ex.Message}", "OK");
        }
    }

    /// <summary>
    /// Rescans the known folders (download/output, internal storage, and any SD card) for
    /// EPUB files that were moved after download, re-linking them so they stay openable in History.
    /// </summary>
    private async Task RunScanAsync()
    {
        int healed = await ReconcileMissingFilesAsync(force: true);
        UpdateCountLabel();

        await DisplayAlertAsync("Scan Complete",
            healed > 0
                ? $"Re-linked {healed} moved {(healed == 1 ? "novel" : "novels")} back into History."
                : "No moved EPUB files were found in the scanned folders.",
            "OK");
    }

    /// <summary>
    /// Removes every novel from History, using the same confirmation sheet wording and flow
    /// as the selection-mode delete.
    /// </summary>
    private async Task DeleteAllAsync()
    {
        var allEntries = HistoryService.Instance.Entries.ToList();
        if (allEntries.Count == 0) return;

        int count = allEntries.Count;
        var (confirmed, deleteEpub, resolvedPaths) = await ConfirmRemovalAsync(
            allEntries,
            sheetTitle: "Remove from History",
            subjectLabel: count == 1 ? allEntries[0].Title : $"{count} novels in history",
            noFileAction: count == 1 ? "Remove from history" : $"Remove {count} from history");

        if (!confirmed) return;

        SearchEntry.Text = "";
        int failedDeletes = await HistoryService.Instance.ClearAllAsync(deleteEpub, resolvedPaths);
        _displayEntries.Clear();
        UpdateLayoutVisibility();
        UpdateCountLabel();
        await NotifyPartialFileDeleteAsync(deleteEpub, failedDeletes);
    }

    private async void OnOpenRequested(HistoryEntry entry)
    {
        if (_selectMode)
        {
            ToggleSelection(entry);
            return;
        }

        try
        {
            if (entry == null)
            {
                await DisplayAlertAsync("Error", "Invalid history entry.", "OK");
                return;
            }

            // Shared "file not found → offer to locate" prompt used by the guards below.
            async Task PromptLocateAsync(string message)
            {
                bool locate = await DisplayAlertAsync("File Not Found", message, "Locate File", "Cancel");
                if (locate)
                {
                    await LocateAndAdoptEpubAsync(entry);
                }
            }

            // Ensure the recursive EPUB index is warm so a file the user moved into a category
            // folder (incl. SD card) is found on the first tap, before resolving the path.
            await EpubOpener.WarmEpubIndexAsync();

            // Resolve the best accessible path off the UI thread — never enqueue a download from here.
            string storedPath = entry.EpubPath ?? "";
            string title = entry.Title;
            string url = entry.Url;
            string? epubPath = await Task.Run(() =>
                EpubOpener.ResolveAccessiblePath(storedPath, title, url));

            if (epubPath != null && epubPath != entry.EpubPath)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[HistoryPage] Healed EpubPath for '{entry.Title}': '{entry.EpubPath}' → '{epubPath}'");
                entry.EpubPath = epubPath;
                entry.IsFileAvailable = true;
                await HistoryService.Instance.SaveAsync();
            }
            else if (epubPath != null)
            {
                entry.IsFileAvailable = true;
            }

            if (string.IsNullOrWhiteSpace(epubPath))
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[HistoryPage] Cannot open — no accessible EPUB for '{entry.Title}' " +
                    $"(storedPath='{entry.EpubPath ?? "null"}')");

                await PromptLocateAsync(
                    $"The EPUB file for \"{entry.Title}\" was moved or cannot be found.\n\n" +
                    "Would you like to locate the moved EPUB file on your device?");
                return;
            }

            // Prefer a real filesystem path for external readers (Moon+ etc.) and verify accessibility off the UI thread.
            var (preferredPath, isAccessible) = await Task.Run(() =>
            {
                string preferred = EpubOpener.PreferFilesystemPath(epubPath);
                return (preferred, EpubOpener.IsAccessible(preferred));
            });
            epubPath = preferredPath;

            // Never open a missing/stale file in an external reader: re-verify the resolved path
            // is still reachable and offer to locate the file instead of launching an app that
            // would show nothing (or an old imported copy).
            if (!isAccessible)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[HistoryPage] Resolved path no longer accessible — not opening: '{epubPath}'");

                entry.IsFileAvailable = false;
                await HistoryService.Instance.SaveAsync();
                RebuildCards();

                await PromptLocateAsync(
                    $"The EPUB file for \"{entry.Title}\" is no longer available at its recorded location.\n\n" +
                    "Would you like to locate it on your device?");
                return;
            }

            System.Diagnostics.Debug.WriteLine(
                $"[HistoryPage] Opening EPUB at: {epubPath} for '{entry.Title}'");

            // Stop any queued/active download for this URL — opening must not trigger regeneration.
            DownloadManager.Instance.CancelActiveForUrl(entry.Url);
            try
            {
                EpubOpener.Open(epubPath);
            }
            catch (InvalidOperationException)
            {
                // No EPUB reader installed — fall back to share sheet
                try
                {
                    EpubOpener.Share(epubPath, entry.Title);
                }
                catch
                {
                    await DisplayAlertAsync("No EPUB Reader",
                        "No EPUB reader app is installed. Install one from the Play Store and try again.",
                        "OK");
                }
            }
            catch (FileNotFoundException)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[HistoryPage] FileNotFoundException opening '{epubPath}' for '{entry.Title}'");
                bool locate = await DisplayAlertAsync("File Moved",
                    $"The EPUB file could not be opened at this location.\n\nWould you like to locate the moved file on your device?",
                    "Locate File", "Cancel");
                if (locate)
                {
                    await LocateAndAdoptEpubAsync(entry);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[HistoryPage] OnOpenRequested unhandled: {ex.GetType().Name}: {ex.Message}");

            // Last resort: try native share
            try
            {
                if (EpubOpener.IsAccessible(entry?.EpubPath) && entry?.EpubPath is string path)
                    EpubOpener.Share(path, entry.Title);
            }
            catch
            {
                await DisplayAlertAsync("Error",
                    "Could not open or share the EPUB file.", "OK");
            }
        }
    }

    private async void OnShareRequested(HistoryEntry entry)
    {
        string? epubPath = EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url);
        if (epubPath == null) return;

        try
        {
            EpubOpener.Share(EpubOpener.PreferFilesystemPath(epubPath), entry.Title);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] Share failed: {ex.Message}");
            await DisplayAlertAsync("Share Failed",
                "Could not share the EPUB file.", "OK");
        }
    }

    private async void OnDeleteRequested(HistoryEntry entry)
    {
        if (entry == null) return;

        var (confirmed, deleteEpub, resolvedPaths) = await ConfirmRemovalAsync(
            [entry],
            sheetTitle: "Remove from History",
            subjectLabel: entry.Title,
            noFileAction: "Remove from history");

        if (!confirmed) return;

        int failedDeletes = await HistoryService.Instance.RemoveAsync(entry, deleteEpub, resolvedPaths);
        await NotifyPartialFileDeleteAsync(deleteEpub, failedDeletes);
    }

    private async Task<(bool Confirmed, bool DeleteEpub, Dictionary<Guid, string?> ResolvedPaths)> ConfirmRemovalAsync(
        IReadOnlyList<HistoryEntry> entries,
        string sheetTitle,
        string subjectLabel,
        string noFileAction)
    {
        var resolvedPaths = await Task.Run(() => entries.ToDictionary(
            e => e.Id,
            e => EpubOpener.ResolveAccessiblePath(e.EpubPath, e.Title, e.Url)));

        int onDiskCount = resolvedPaths.Values.Count(p => !string.IsNullOrWhiteSpace(p));

        RemoveSheetChoice choice = await ShowRemoveSheetAsync(
            onDiskCount: onDiskCount,
            sheetTitle: sheetTitle,
            subjectLabel: subjectLabel,
            noFileAction: noFileAction);

        return choice switch
        {
            RemoveSheetChoice.HistoryOnly => (true, false, resolvedPaths),
            RemoveSheetChoice.DeleteEpub => (true, true, resolvedPaths),
            _ => (false, false, resolvedPaths)
        };
    }

    private async Task<RemoveSheetChoice> ShowRemoveSheetAsync(
        int onDiskCount,
        string sheetTitle,
        string subjectLabel,
        string noFileAction)
    {
        if (_isRemoveSheetOpen)
            return RemoveSheetChoice.Cancel;

        EnsureRemoveSheet();
        _isRemoveSheetOpen = true;
        var tcs = new TaskCompletionSource<RemoveSheetChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        _removeSheetTcs = tcs;

        bool hasDiskFiles = onDiskCount > 0;
        RemoveSheetDeleteEpubBtn.IsVisible = hasDiskFiles;

        RemoveSheetTitle.Text = sheetTitle;
        RemoveSheetNovelLabel.Text = subjectLabel;
        RemoveSheetInfoLabel.Text = hasDiskFiles
            ? (onDiskCount == 1 ? "EPUB file found on disk" : $"{onDiskCount} EPUB files found on disk")
            : "No EPUB file found on disk";

        if (hasDiskFiles)
        {
            RemoveSheetHistoryOnlyBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
            RemoveSheetHistoryOnlyBtn.StrokeThickness = 1;
            RemoveSheetHistoryOnlyIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            RemoveSheetHistoryOnlyIcon.Text = "\uE889";
            RemoveSheetHistoryOnlyLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            RemoveSheetHistoryOnlyLabel.Text = "Remove from history only";
            RemoveSheetHistoryOnlyChevron.SetDynamicResource(Label.TextColorProperty, "TextMuted");

            RemoveSheetDeleteEpubLabel.Text = onDiskCount == 1
                ? "Also delete EPUB file"
                : $"Also delete EPUB files ({onDiskCount} on disk)";
        }
        else
        {
            RemoveSheetHistoryOnlyBtn.SetDynamicResource(Border.StrokeProperty, "Danger");
            RemoveSheetHistoryOnlyBtn.StrokeThickness = 1.5;
            RemoveSheetHistoryOnlyIcon.SetDynamicResource(Label.TextColorProperty, "Danger");
            RemoveSheetHistoryOnlyIcon.Text = "\uE872";
            RemoveSheetHistoryOnlyLabel.SetDynamicResource(Label.TextColorProperty, "Danger");
            RemoveSheetHistoryOnlyLabel.Text = noFileAction;
            RemoveSheetHistoryOnlyChevron.SetDynamicResource(Label.TextColorProperty, "Danger");
        }

        RemoveSheetOverlay.IsVisible = true;
        RemoveSheetOverlay.Opacity = 0;
        RemoveSheet.Opacity = 0;
        RemoveSheet.TranslationY = 30;

        UpdateSheetBottomMargins();

        await Task.WhenAll(
            RemoveSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            RemoveSheet.FadeToAsync(1, 180, Easing.CubicOut),
            RemoveSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));

        return await tcs.Task;
    }

    private async Task HideRemoveSheetAsync(RemoveSheetChoice choice)
    {
        if (!_isRemoveSheetOpen)
            return;

        _isRemoveSheetOpen = false;
        var tcs = _removeSheetTcs;
        _removeSheetTcs = null;

        RemoveSheet.CancelAnimations();
        RemoveSheetOverlay.CancelAnimations();

        await Task.WhenAll(
            RemoveSheet.FadeToAsync(0, 140, Easing.CubicIn),
            RemoveSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            RemoveSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        RemoveSheetOverlay.IsVisible = false;

        tcs?.TrySetResult(choice);
    }

    private async void OnRemoveSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HideRemoveSheetAsync(RemoveSheetChoice.Cancel);

    private void OnRemoveSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnRemoveSheetCancelTapped(object sender, TappedEventArgs e)
        => await HideRemoveSheetAsync(RemoveSheetChoice.Cancel);

    private async void OnRemoveSheetHistoryOnlyTapped(object sender, TappedEventArgs e)
        => await HideRemoveSheetAsync(RemoveSheetChoice.HistoryOnly);

    private async void OnRemoveSheetDeleteEpubTapped(object sender, TappedEventArgs e)
        => await HideRemoveSheetAsync(RemoveSheetChoice.DeleteEpub);

    private async Task NotifyPartialFileDeleteAsync(bool deleteEpub, int failedDeletes)
    {
        if (!deleteEpub || failedDeletes <= 0) return;

        await DisplayAlertAsync(
            "Removed from History",
            $"Removed from history, but {failedDeletes} EPUB file{(failedDeletes == 1 ? "" : "s")} could not be deleted from storage.",
            "OK");
    }

    private async void OnRedownloadRequested(HistoryEntry entry)
    {
        // ── Guard: check if the EPUB already exists somewhere before re-downloading ──
        // The options sheet only checked the stored EpubPath. The file might still be
        // present at a different location (SAF real path, custom folder, default folder).
        // If we find it, heal the entry and offer to open rather than re-download.
        string? recoveredPath = EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url);
        if (recoveredPath != null)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[HistoryPage] OnRedownloadRequested — existing EPUB found at '{recoveredPath}'");
        }

        if (recoveredPath != null)
        {
            // File found at a different location — heal the entry and ask the user
            entry.EpubPath = recoveredPath;
            entry.IsFileAvailable = true;
            _ = HistoryService.Instance.SaveAsync();

            bool openExisting = await DisplayAlertAsync(
                "EPUB File Found",
                $"The EPUB for \"{entry.Title}\" was found at:\n{recoveredPath}\n\n" +
                "Open the existing file, or re-download to replace it?",
                "Open File", "Re-download");

            if (openExisting)
            {
                OnOpenRequested(entry);
                return;
            }
            // Fall through: user explicitly chose to re-download
        }
        else
        {
            bool confirm = await DisplayAlertAsync(
                "Re-download",
                $"Re-download \"{entry.Title}\"?\n\nThis will queue a new download using the original URL.",
                "Download", "Cancel");

            if (!confirm) return;
        }

        // Check for an existing active download for this URL, range, and translation mode
        var existingDownload = DownloadManager.Instance.FindExisting(
            entry.Url, entry.ChapterLimit, entry.ChapterFrom, entry.Translate);
        if (existingDownload != null && existingDownload.IsRunning)
        {
            await DisplayAlertAsync("Already Downloading",
                "This novel is already in the download queue.", "OK");
            return;
        }

        System.Diagnostics.Debug.WriteLine(
            $"[HistoryPage] Enqueuing re-download for '{entry.Title}' URL: {entry.Url}");

        // Enqueue via DownloadManager — same as tapping Download on the Home tab
        DownloadManager.Instance.Enqueue(
            entry.Url, entry.ChapterLimit,
            string.IsNullOrWhiteSpace(entry.CoverUrl) ? null : entry.CoverUrl,
            entry.ChapterFrom, entry.Translate, forceRebuild: true);

        // Navigate to Downloads tab so the user can watch progress
        if (Shell.Current != null)
            await Shell.Current.GoToAsync("//DownloadsPage", animate: false);
    }

    // ── Options sheet ─────────────────────────────────────────────────────────

    private async void OnOptionsRequested(HistoryEntry entry)
    {
        if (_selectMode)
        {
            ToggleSelection(entry);
            return;
        }

        await ShowOptionsSheetAsync(entry);
    }

    private async Task ShowOptionsSheetAsync(HistoryEntry entry)
    {
        if (_isOptionsSheetOpen || entry == null)
            return;

        EnsureOptionsSheet();
        _isOptionsSheetOpen = true;
        _activeOptionsEntry = entry;
        OptionsSheetSubtitle.Text = entry.Title;
        OptionsSheetProgressValueLabel.Text = entry.ReadProgress > 0 ? $"{Math.Clamp(entry.ReadProgress, 0, 100)}%" : "Unread";
        UpdateOptionsSheetBookmarkButton(entry);

        // Show the sheet immediately with buttons hidden — don't block the UI
        // waiting for file I/O. Resolve the path on a background thread and
        // update the buttons once done.
        OptionsSheetMissingBanner.IsVisible = false;
        OptionsSheetShareBtn.IsVisible      = false;
        OptionsSheetRedownloadBtn.IsVisible = false;
        OptionsSheetLocateBtn.IsVisible     = false;
        OptionsSheetScanBtn.IsVisible       = false;
        OptionsSheetCheckingRow.IsVisible   = true;

        OptionsSheetOverlay.IsVisible = true;
        OptionsSheetOverlay.Opacity   = 0;
        OptionsSheet.Opacity          = 0;
        OptionsSheet.TranslationY     = 28;

        UpdateSheetBottomMargins();

        // Animate the sheet in immediately — no waiting for I/O
        await Task.WhenAll(
            OptionsSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            OptionsSheet.FadeToAsync(1, 180, Easing.CubicOut),
            OptionsSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));

        // Now resolve the path on a background thread
        string? resolvedPath = await Task.Run(() =>
            EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url));

        // Sheet may have been closed while we were resolving — bail out
        if (!_isOptionsSheetOpen || _activeOptionsEntry?.Id != entry.Id)
            return;

        bool fileExists = resolvedPath != null;
        System.Diagnostics.Debug.WriteLine(
            $"[HistoryPage] ShowOptionsSheetAsync: title='{entry.Title}' storedPath='{entry.EpubPath}' " +
            $"resolved='{resolvedPath ?? "null"}'");

        if (resolvedPath != null && resolvedPath != entry.EpubPath)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[HistoryPage] Healing stale EpubPath for '{entry.Title}': {entry.EpubPath} → {resolvedPath}");
            entry.EpubPath = resolvedPath;
            entry.IsFileAvailable = true;
            _ = HistoryService.Instance.SaveAsync();
        }
        else
        {
            entry.IsFileAvailable = fileExists;
        }

        NotifyDisplayEntry(entry.Id, d => d.NotifyFileStatusChanged());

        // Hide the checking indicator and reveal the correct buttons
        OptionsSheetCheckingRow.IsVisible   = false;
        OptionsSheetMissingBanner.IsVisible = !fileExists;
        OptionsSheetShareBtn.IsVisible      = fileExists;
        OptionsSheetRedownloadBtn.IsVisible = !fileExists;
        OptionsSheetLocateBtn.IsVisible     = !fileExists;
        OptionsSheetScanBtn.IsVisible       = !fileExists;
    }

    private async Task HideOptionsSheetAsync()
    {
        if (!_isOptionsSheetOpen)
            return;

        _isOptionsSheetOpen = false;
        OptionsSheetCheckingRow.IsVisible = false;
        await Task.WhenAll(
            OptionsSheet.FadeToAsync(0, 140, Easing.CubicIn),
            OptionsSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            OptionsSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        OptionsSheetOverlay.IsVisible = false;
        _activeOptionsEntry = null;
    }

    private async void OnOptionsSheetOverlayTapped(object sender, TappedEventArgs e)
    {
        await HideOptionsSheetAsync();
    }

    private void OnOptionsSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnOptionsSheetCloseTapped(object sender, TappedEventArgs e)
    {
        await HideOptionsSheetAsync();
    }

    private async void OnOptionsSheetShareTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();
        OnShareRequested(entry);
    }

    private async void OnOptionsSheetProgressTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();
        await ShowProgressSheetAsync(entry);
    }

    private async void OnOptionsSheetRebuildCoverTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();
        await ShowRebuildCoverSheetAsync(entry);
    }

    // ── Rebuild Cover sheet ───────────────────────────────────────────────────

    private async Task ShowRebuildCoverSheetAsync(HistoryEntry entry)
    {
        if (_isRebuildCoverSheetOpen) return;

        EnsureRebuildCoverSheet();
        _isRebuildCoverSheetOpen = true;
        _activeCoverEntry = entry;
        _activeCoverFilePath = null;
        _activeCoverFileName = null;
        _activeCoverFileMeta = null;
        _pendingCoverBytes = null;
        _pendingCoverMime = null;
        _pendingCoverUseDefault = false;

        RebuildCoverFileRow.IsVisible = false;
        RebuildCoverSheetSubtitle.Text = entry.Title;
        RebuildCoverUrlEntry.Text = entry.CoverUrl ?? "";
        RebuildCoverClearUrlBtn.IsVisible = !string.IsNullOrEmpty(RebuildCoverUrlEntry.Text);
        RebuildCoverApplyLabel.Text = "Rebuild Cover";

        var currentSource = entry.IsCoverAvailable
            ? HistoryService.TryGetCoverImageSource(entry.CoverLocalPath)
            : null;
        RebuildCoverPreviewImg.Source = currentSource;
        RebuildCoverPreviewImg.Opacity = currentSource != null ? 1 : 0;

        UpdateRebuildCoverStatus();

        RebuildCoverSheetOverlay.IsVisible = true;
        RebuildCoverSheetOverlay.Opacity = 0;
        RebuildCoverSheet.Opacity = 0;
        RebuildCoverSheet.TranslationY = 28;

        UpdateSheetBottomMargins();

        await Task.WhenAll(
            RebuildCoverSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            RebuildCoverSheet.FadeToAsync(1, 180, Easing.CubicOut),
            RebuildCoverSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task ShowRebuildCoverSheetForFileAsync(
        string epubUriOrPath, string displayName, Shuka.Core.EpubBasicMetadata meta)
    {
        if (_isRebuildCoverSheetOpen) return;

        EnsureRebuildCoverSheet();
        _isRebuildCoverSheetOpen = true;
        _activeCoverEntry = null;
        _activeCoverFilePath = epubUriOrPath;
        _activeCoverFileName = displayName;
        _activeCoverFileMeta = meta;
        _pendingCoverBytes = null;
        _pendingCoverMime = null;
        _pendingCoverUseDefault = false;

        RebuildCoverFileRow.IsVisible = true;
        RebuildCoverSelectedFileLabel.Text = displayName;
        RebuildCoverSheetSubtitle.Text = $"{meta.Title} · {displayName}";
        RebuildCoverUrlEntry.Text = "";
        RebuildCoverClearUrlBtn.IsVisible = false;
        RebuildCoverApplyLabel.Text = "Rebuild Cover";

        RebuildCoverPreviewImg.Source = null;
        RebuildCoverPreviewImg.Opacity = 0;

        UpdateRebuildCoverStatus();

        RebuildCoverSheetOverlay.IsVisible = true;
        RebuildCoverSheetOverlay.Opacity = 0;
        RebuildCoverSheet.Opacity = 0;
        RebuildCoverSheet.TranslationY = 28;

        UpdateSheetBottomMargins();

        await Task.WhenAll(
            RebuildCoverSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            RebuildCoverSheet.FadeToAsync(1, 180, Easing.CubicOut),
            RebuildCoverSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideRebuildCoverSheetAsync()
    {
        if (!_isRebuildCoverSheetOpen || _isRebuildingCover) return;

        _isRebuildCoverSheetOpen = false;
        RebuildCoverSheet.CancelAnimations();
        RebuildCoverSheetOverlay.CancelAnimations();

        await Task.WhenAll(
            RebuildCoverSheet.FadeToAsync(0, 140, Easing.CubicIn),
            RebuildCoverSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            RebuildCoverSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        RebuildCoverSheetOverlay.IsVisible = false;

        _activeCoverEntry = null;
        _activeCoverFilePath = null;
        _activeCoverFileName = null;
        _activeCoverFileMeta = null;
        _pendingCoverBytes = null;
        _pendingCoverMime = null;
        _pendingCoverUseDefault = false;
    }

    private void UpdateRebuildCoverStatus()
    {
        if (_pendingCoverBytes is { Length: > 0 })
        {
            RebuildCoverStatusTitle.Text = "Photo Selected";
            RebuildCoverStatusSub.Text = "Tap Rebuild Cover to replace the EPUB and History cover with this photo.";
        }
        else if (_pendingCoverUseDefault)
        {
            RebuildCoverStatusTitle.Text = "Default Cover";
            RebuildCoverStatusSub.Text = "Tap Rebuild Cover to generate Shuka's default cover inside the EPUB.";
        }
        else if (!string.IsNullOrWhiteSpace(RebuildCoverUrlEntry.Text))
        {
            RebuildCoverStatusTitle.Text = "Cover URL Ready";
            RebuildCoverStatusSub.Text = "Tap Rebuild Cover to download this image and update the EPUB cover.";
        }
        else
        {
            RebuildCoverStatusTitle.Text = "Default Cover";
            RebuildCoverStatusSub.Text = "No URL or photo selected. Tap Rebuild Cover to use the default cover.";
        }
    }

    private void OnRebuildCoverUrlTextChanged(object sender, TextChangedEventArgs e)
    {
        string text = e.NewTextValue ?? "";
        RebuildCoverClearUrlBtn.IsVisible = !string.IsNullOrEmpty(text);

        if (!string.IsNullOrWhiteSpace(text))
        {
            _pendingCoverBytes = null;
            _pendingCoverMime = null;
            _pendingCoverUseDefault = false;
        }
        UpdateRebuildCoverStatus();
    }

    private void OnRebuildCoverClearUrlTapped(object sender, TappedEventArgs e)
    {
        RebuildCoverUrlEntry.Text = "";
        _pendingCoverBytes = null;
        _pendingCoverMime = null;
        _pendingCoverUseDefault = false;
        RebuildCoverPreviewImg.Source = null;
        RebuildCoverPreviewImg.Opacity = 0;
        UpdateRebuildCoverStatus();
    }

    private async void OnRebuildCoverPickPhotoTapped(object sender, TappedEventArgs e)
    {
        if (_isRebuildingCover) return;

        try
        {
#if ANDROID
            var activity = MainActivity.Instance;
            if (activity == null)
            {
                await DisplayAlertAsync("Error", "Cannot open photo picker right now.", "OK");
                return;
            }

            var uri = await activity.PickOpenFileAsync("image/*");
            if (uri == null) return;

            byte[] rawBytes = await Task.Run(() => activity.ReadUriToBytes(uri));
            if (rawBytes.Length == 0)
            {
                await DisplayAlertAsync("Invalid Image", "The selected image appears to be empty.", "OK");
                return;
            }

            string? mime = null;
            try { mime = activity.ContentResolver?.GetType(uri); } catch { }
            var (detectedMime, _) = Shuka.Core.EpubBuilder.DetectImageFormat(rawBytes, mime);

            _pendingCoverBytes = rawBytes;
            _pendingCoverMime = detectedMime;
            _pendingCoverUseDefault = false;

            RebuildCoverPreviewImg.Source = ImageSource.FromStream(() => new MemoryStream(rawBytes));
            RebuildCoverPreviewImg.Opacity = 1;
            UpdateRebuildCoverStatus();
#else
            await DisplayAlertAsync("Not Supported", "Photo picking is only available on Android.", "OK");
#endif
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[HistoryPage] Pick cover photo failed: {ex.Message}");
            await DisplayAlertAsync("Error", $"Could not read the selected image:\n{ex.Message}", "OK");
        }
    }

    private void OnRebuildCoverUseDefaultTapped(object sender, TappedEventArgs e)
    {
        if (_isRebuildingCover) return;

        _pendingCoverBytes = null;
        _pendingCoverMime = null;
        _pendingCoverUseDefault = true;
        RebuildCoverUrlEntry.Text = "";
        RebuildCoverPreviewImg.Source = null;
        RebuildCoverPreviewImg.Opacity = 0;
        UpdateRebuildCoverStatus();
    }

    private async void OnRebuildCoverChangeFileTapped(object sender, TappedEventArgs e)
    {
        if (_isRebuildingCover || _activeCoverEntry != null) return;

        var picked = await PickEpubFileForCoverRebuildAsync();
        if (picked == null) return;

        _activeCoverFilePath = picked.Value.Uri;
        _activeCoverFileName = picked.Value.DisplayName;
        _activeCoverFileMeta = picked.Value.Meta;
        RebuildCoverSelectedFileLabel.Text = picked.Value.DisplayName;
        RebuildCoverSheetSubtitle.Text = $"{picked.Value.Meta.Title} · {picked.Value.DisplayName}";
    }

    private async void OnRebuildCoverSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HideRebuildCoverSheetAsync();

    private void OnRebuildCoverSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnRebuildCoverSheetCloseTapped(object sender, TappedEventArgs e)
        => await HideRebuildCoverSheetAsync();

    private async void OnRebuildCoverApplyTapped(object sender, TappedEventArgs e)
    {
        if (_isRebuildingCover) return;
        var entry = _activeCoverEntry;
        var filePath = _activeCoverFilePath;
        var fileMeta = _activeCoverFileMeta;
        var fileName = _activeCoverFileName ?? "novel.epub";

        if (entry == null && string.IsNullOrWhiteSpace(filePath)) return;

        _isRebuildingCover = true;
        RebuildCoverApplyLabel.Text = "Rebuilding…";

        try
        {
            byte[]? coverBytes = null;
            string? coverMime = null;
            string? newCoverUrl = null;
            string urlInput = RebuildCoverUrlEntry.Text?.Trim() ?? "";

            if (_pendingCoverBytes is { Length: > 0 })
            {
                coverBytes = _pendingCoverBytes;
                coverMime = _pendingCoverMime;
                newCoverUrl = null; // local photo replaces remote URL
            }
            else if (!_pendingCoverUseDefault && !string.IsNullOrWhiteSpace(urlInput))
            {
                var fetchResult = await Shuka.Core.CoverRebuildService.FetchCoverFromUrlAsync(
                    urlInput,
                    customFetcher: (uri, referer, ct) => CoverImageCacheService.FetchBytesAsync(uri, referer, ct));

                if (!fetchResult.Succeeded || fetchResult.Payload is not { } payload)
                {
                    await DisplayAlertAsync("Download Failed",
                        fetchResult.ErrorMessage ?? "Could not download a valid image from that URL. Check the link or pick a photo instead.",
                        "OK");
                    return;
                }

                coverBytes = payload.Bytes;
                coverMime = payload.Mime;
                newCoverUrl = urlInput;
            }
            // else: coverBytes stays null → default generated cover

            // Standalone file mode (EPUB not in History — does NOT modify History)
            if (entry == null && !string.IsNullOrWhiteSpace(filePath))
            {
                string title = fileMeta?.Title ?? Path.GetFileNameWithoutExtension(fileName);
                string author = fileMeta?.Author ?? "Unknown";
                bool translate = fileMeta?.Translate ?? true;

                var result = await Task.Run(() =>
                    RewriteEpubCoverAsync(filePath, coverBytes, coverMime, title, author, translate));

                bool savedAsCopy = false;
                if (!result.Succeeded)
                {
                    string errText = result.ErrorMessage ?? "Could not overwrite the EPUB file.";
                    if (result.ValidationErrors is { Count: > 0 })
                    {
                        await DisplayAlertAsync("Rebuild Failed",
                            $"{errText}\n{result.ValidationErrors[0]}", "OK");
                        return;
                    }

#if ANDROID
                    // If the picked document provider is read-only / denies "wt" writes, offer Save as Copy.
                    bool saveCopy = await DisplayAlertAsync(
                        "Cannot Overwrite File",
                        $"The selected file could not be overwritten ({errText}).\n\nSave a rebuilt copy to a new location instead?",
                        "Save Copy", "Cancel");
                    if (!saveCopy || MainActivity.Instance is not { } activity) return;

                    var saveUri = await activity.PickSaveFileAsync(fileName, "application/epub+zip");
                    if (saveUri == null) return;

                    var copyResult = await Task.Run(() =>
                        RewriteEpubCoverToTargetAsync(filePath, saveUri.ToString()!, coverBytes, coverMime, title, author, translate));
                    if (!copyResult.Succeeded)
                    {
                        await DisplayAlertAsync("Save Failed",
                            copyResult.ErrorMessage ?? "Could not save the rebuilt EPUB copy.", "OK");
                        return;
                    }
                    savedAsCopy = true;
#else
                    await DisplayAlertAsync("Rebuild Failed", errText, "OK");
                    return;
#endif
                }

                // If the overwritten EPUB corresponds to an existing History entry, refresh its cached
                // cover and visible card so the History page updates immediately without reopening.
                if (!savedAsCopy)
                {
                    await SyncMatchingHistoryEntriesCoverAsync(
                        filePath, fileName, title, coverBytes, coverMime, newCoverUrl);
                }

                _isRebuildingCover = false;
                await HideRebuildCoverSheetAsync();

                await DisplayAlertAsync("Cover Rebuilt",
                    savedAsCopy
                        ? $"Saved a copy of \"{title}\" with only the cover updated."
                        : coverBytes == null
                            ? $"\"{title}\" now uses the default cover. Chapter content was not modified."
                            : $"Cover updated for \"{title}\". Chapter content was not modified.",
                    "OK");
                return;
            }

            // History entry mode (existing flow)
            // 1. Update cached History cover & metadata
            await HistoryService.Instance.ReplaceCoverAsync(entry!, coverBytes, coverMime, newCoverUrl);
            NotifyDisplayEntry(entry!.Id, d => d.NotifyCoverChanged());

            // 2. Rewrite the EPUB file's embedded cover (validated before replacing) if accessible
            bool epubUpdated = false;
            string? epubError = null;
            string? resolvedPath = await Task.Run(() =>
                EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url));

            if (!string.IsNullOrWhiteSpace(resolvedPath))
            {
                try
                {
                    string targetPath = EpubOpener.PreferFilesystemPath(resolvedPath);
                    var rebuildResult = await Task.Run(() => RewriteEpubCoverAsync(
                        targetPath, coverBytes, coverMime, entry.Title, entry.Author, entry.Translate));

                    if (rebuildResult.Succeeded)
                    {
                        if (!string.Equals(targetPath, entry.EpubPath, StringComparison.Ordinal))
                        {
                            entry.EpubPath = targetPath;
                            entry.IsFileAvailable = true;
                            _ = HistoryService.Instance.SaveAsync();
                            NotifyDisplayEntry(entry.Id, d => d.NotifyFileStatusChanged());
                        }
                        epubUpdated = true;
                    }
                    else
                    {
                        epubError = rebuildResult.ErrorMessage ?? "Could not rewrite EPUB.";
                        if (rebuildResult.ValidationErrors is { Count: > 0 })
                            epubError += $"\n{rebuildResult.ValidationErrors[0]}";
                    }
                }
                catch (Exception ex)
                {
                    epubError = ex.Message;
                    System.Diagnostics.Debug.WriteLine($"[HistoryPage] RewriteEpubCover failed: {ex.Message}");
                }
            }

            _isRebuildingCover = false;
            await HideRebuildCoverSheetAsync();

            if (epubUpdated)
            {
                await DisplayAlertAsync("Cover Rebuilt",
                    coverBytes == null
                        ? $"\"{entry.Title}\" now uses the default cover."
                        : $"Cover updated for \"{entry.Title}\".",
                    "OK");
            }
            else if (epubError != null)
            {
                await DisplayAlertAsync("Partially Updated",
                    $"History cover was updated, but the EPUB file could not be rewritten:\n{epubError}",
                    "OK");
            }
            else
            {
                await DisplayAlertAsync("History Updated",
                    $"History cover was updated for \"{entry.Title}\", but the EPUB file was not found on disk.",
                    "OK");
            }
        }
        finally
        {
            _isRebuildingCover = false;
            RebuildCoverApplyLabel.Text = "Rebuild Cover";
        }
    }

#if ANDROID
    private static async Task<Shuka.Core.CoverRebuildResult> RewriteEpubCoverToTargetAsync(
        string sourceUriStr, string destUriStr, byte[]? coverBytes, string? coverMime, string title, string author, bool translate)
    {
        var ctx = global::Android.App.Application.Context;
        var cr = ctx.ContentResolver
            ?? throw new IOException("ContentResolver unavailable.");
        var srcUri = global::Android.Net.Uri.Parse(sourceUriStr)
            ?? throw new IOException("Invalid source EPUB URI.");
        var dstUri = global::Android.Net.Uri.Parse(destUriStr)
            ?? throw new IOException("Invalid destination EPUB URI.");

        using var src = cr.OpenInputStream(srcUri)
            ?? throw new IOException("Could not open EPUB for reading.");

        return await Shuka.Core.CoverRebuildService.RebuildValidatedAsync(
            src,
            coverBytes,
            coverMime,
            title,
            author,
            translate,
            commitAsync: async tempPath =>
            {
                await using var outStream = cr.OpenOutputStream(dstUri, "wt")
                    ?? throw new IOException("Could not open destination file for writing.");
                await using var rebuilt = File.OpenRead(tempPath);
                await rebuilt.CopyToAsync(outStream);
                await outStream.FlushAsync();
            },
            tempDirectory: FileSystem.CacheDirectory,
            disposeSourceBeforeCommit: true);
    }
#endif

    private static async Task<Shuka.Core.CoverRebuildResult> RewriteEpubCoverAsync(
        string epubPath, byte[]? coverBytes, string? coverMime, string title, string author, bool translate)
    {
#if ANDROID
        if (epubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var ctx = global::Android.App.Application.Context;
            var cr = ctx.ContentResolver
                ?? throw new IOException("ContentResolver unavailable.");
            var uri = global::Android.Net.Uri.Parse(epubPath)
                ?? throw new IOException("Invalid EPUB URI.");

            using var src = cr.OpenInputStream(uri)
                ?? throw new IOException("Could not open EPUB for reading.");

            return await Shuka.Core.CoverRebuildService.RebuildValidatedAsync(
                src,
                coverBytes,
                coverMime,
                title,
                author,
                translate,
                commitAsync: async tempPath =>
                {
                    await using var outStream = cr.OpenOutputStream(uri, "wt")
                        ?? throw new IOException("Could not open EPUB for writing.");
                    await using var rebuilt = File.OpenRead(tempPath);
                    await rebuilt.CopyToAsync(outStream);
                    await outStream.FlushAsync();
                },
                tempDirectory: FileSystem.CacheDirectory,
                disposeSourceBeforeCommit: true);
        }
#endif
        return await Shuka.Core.CoverRebuildService.RebuildFileInPlaceAsync(
            epubPath, coverBytes, coverMime, title, author, translate,
            tempDirectory: FileSystem.CacheDirectory);
    }

    // ── Reading Progress sheet ────────────────────────────────────────────────

    private async Task ShowProgressSheetAsync(HistoryEntry entry)
    {
        if (_isProgressSheetOpen || entry == null)
            return;

        EnsureProgressSheet();
        _isProgressSheetOpen = true;
        _activeProgressEntry = entry;

        int progress = Math.Clamp(entry.ReadProgress, 0, 100);
        ProgressSheetSubtitle.Text = entry.Title;

        _updatingProgressControls = true;
        try
        {
            ProgressSlider.Value = progress;
            UpdateProgressSheetLabels(progress);

            if (entry.ChapterCount > 0)
            {
                ProgressChapterRow.IsVisible = true;
                ProgressChapterTotalLabel.Text = $"/ {entry.ChapterCount}";
                int ch = entry.LastReadChapter > 0
                    ? Math.Clamp(entry.LastReadChapter, 0, entry.ChapterCount)
                    : (int)Math.Round(progress * entry.ChapterCount / 100.0);
                ProgressChapterEntry.Text = ch > 0 ? ch.ToString() : "";
            }
            else
            {
                ProgressChapterRow.IsVisible = false;
                ProgressChapterEntry.Text = "";
            }
        }
        finally
        {
            _updatingProgressControls = false;
        }

        ProgressSheetOverlay.IsVisible = true;
        ProgressSheetOverlay.Opacity   = 0;
        ProgressSheet.Opacity          = 0;
        ProgressSheet.TranslationY     = 28;

        UpdateSheetBottomMargins();

        await Task.WhenAll(
            ProgressSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            ProgressSheet.FadeToAsync(1, 180, Easing.CubicOut),
            ProgressSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideProgressSheetAsync()
    {
        if (!_isProgressSheetOpen)
            return;

        _isProgressSheetOpen = false;
        ProgressSheet.CancelAnimations();
        ProgressSheetOverlay.CancelAnimations();

        await Task.WhenAll(
            ProgressSheet.FadeToAsync(0, 140, Easing.CubicIn),
            ProgressSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            ProgressSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        ProgressSheetOverlay.IsVisible = false;
        _activeProgressEntry = null;
    }

    private void UpdateProgressSheetLabels(int progress)
    {
        ProgressSheetPercentLabel.Text = $"{progress}%";
        ProgressSheetPercentLabel.SetDynamicResource(
            Label.TextColorProperty, progress >= 100 ? "Success" : "AccentLight");

        if (progress <= 0)
        {
            ProgressSheetStatusLabel.Text = "Unread";
            ProgressSheetStatusLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        }
        else if (progress >= 100)
        {
            ProgressSheetStatusLabel.Text = "Completed";
            ProgressSheetStatusLabel.SetDynamicResource(Label.TextColorProperty, "Success");
        }
        else
        {
            ProgressSheetStatusLabel.Text = "Reading";
            ProgressSheetStatusLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");
        }
    }

    private void ApplyProgressToControls(int progress, bool updateSlider, int? explicitChapter = null)
    {
        progress = Math.Clamp(progress, 0, 100);
        _updatingProgressControls = true;
        try
        {
            if (updateSlider)
                ProgressSlider.Value = progress;
            UpdateProgressSheetLabels(progress);

            if (_activeProgressEntry is { ChapterCount: > 0 } entry)
            {
                int ch = explicitChapter is > 0
                    ? Math.Clamp(explicitChapter.Value, 0, entry.ChapterCount)
                    : (int)Math.Round(progress * entry.ChapterCount / 100.0);
                ProgressChapterEntry.Text = ch > 0 ? ch.ToString() : "";
            }
        }
        finally
        {
            _updatingProgressControls = false;
        }
    }

    private void OnProgressSliderChanged(object sender, ValueChangedEventArgs e)
    {
        if (_updatingProgressControls) return;
        ApplyProgressToControls((int)Math.Round(e.NewValue), updateSlider: false);
    }

    private void OnProgressPresetTapped(object sender, TappedEventArgs e)
    {
        if (sender is not Element el || !int.TryParse(el.ClassId, out int preset))
            return;

        ApplyProgressToControls(preset, updateSlider: true);
    }

    private void OnProgressChapterTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingProgressControls || _activeProgressEntry is not { ChapterCount: > 0 } entry)
            return;

        int ch = 0;
        if (!string.IsNullOrWhiteSpace(e.NewTextValue) && !int.TryParse(e.NewTextValue.Trim(), out ch))
            return;

        ch = Math.Clamp(ch, 0, entry.ChapterCount);
        int pct = ch == 0
            ? 0
            : Math.Clamp((int)Math.Round(ch * 100.0 / entry.ChapterCount), 1, 100);

        _updatingProgressControls = true;
        try
        {
            ProgressSlider.Value = pct;
            UpdateProgressSheetLabels(pct);
        }
        finally
        {
            _updatingProgressControls = false;
        }
    }

    private async void OnProgressSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HideProgressSheetAsync();

    private void OnProgressSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnProgressSheetCloseTapped(object sender, TappedEventArgs e)
        => await HideProgressSheetAsync();

    private async void OnProgressSaveTapped(object sender, TappedEventArgs e)
    {
        if (_activeProgressEntry is not { } entry) return;

        int pct = Math.Clamp((int)Math.Round(ProgressSlider.Value), 0, 100);
        entry.ReadProgress = pct;

        if (entry.ChapterCount > 0 &&
            int.TryParse(ProgressChapterEntry.Text?.Trim(), out int ch))
        {
            entry.LastReadChapter = Math.Clamp(ch, 0, entry.ChapterCount);
        }
        else
        {
            entry.LastReadChapter = 0;
        }

        NotifyDisplayEntry(entry.Id, d => d.NotifyProgressChanged());

        await HideProgressSheetAsync();
        _ = HistoryService.Instance.SaveAsync();
    }

    private void NotifyDisplayEntry(Guid entryId, Action<HistoryDisplayEntry> notify)
    {
        foreach (var display in _displayEntries)
        {
            if (display.Entry.Id == entryId)
            {
                notify(display);
                break;
            }
        }
    }

    private async Task SyncMatchingHistoryEntriesCoverAsync(
        string pickedPath,
        string pickedFileName,
        string pickedTitle,
        byte[]? coverBytes,
        string? coverMime,
        string? newCoverUrl)
    {
        string pickedResolved = pickedPath;
#if ANDROID
        try { pickedResolved = EpubOpener.PreferFilesystemPath(pickedPath); } catch { }
#endif

        var snapshot = MainThread.IsMainThread
            ? HistoryService.Instance.Entries.ToList()
            : await MainThread.InvokeOnMainThreadAsync(() => HistoryService.Instance.Entries.ToList());

        foreach (var item in snapshot)
        {
            string? entryResolved = item.EpubPath;
#if ANDROID
            if (!string.IsNullOrWhiteSpace(item.EpubPath))
            {
                try { entryResolved = EpubOpener.PreferFilesystemPath(item.EpubPath); } catch { }
            }
#endif
            if (!Shuka.Core.EpubPathHelpers.MatchesEpubTarget(
                    item.EpubPath, entryResolved, item.Title,
                    pickedPath, pickedResolved, pickedFileName, pickedTitle))
            {
                continue;
            }

            await HistoryService.Instance.ReplaceCoverAsync(item, coverBytes, coverMime, newCoverUrl);
            NotifyDisplayEntry(item.Id, d => d.NotifyCoverChanged());
        }
    }

    private async void OnOptionsSheetRedownloadTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();
        OnRedownloadRequested(entry);
    }

    private async void OnOptionsSheetLocateTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();
        await LocateAndAdoptEpubAsync(entry);
    }

    private async void OnOptionsSheetScanTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();

        await ReconcileMissingFilesAsync(force: true);

        string? resolved = await Task.Run(() =>
            EpubOpener.ResolveAccessiblePath(entry.EpubPath, entry.Title, entry.Url));

        if (resolved != null)
        {
            entry.EpubPath = resolved;
            entry.IsFileAvailable = true;
            NotifyDisplayEntry(entry.Id, d => d.NotifyFileStatusChanged());
            _ = HistoryService.Instance.SaveAsync();
            await DisplayAlertAsync("File Found",
                $"\"{entry.Title}\" was found at:\n{resolved}", "OK");
        }
        else
        {
            entry.IsFileAvailable = false;
            NotifyDisplayEntry(entry.Id, d => d.NotifyFileStatusChanged());
            await DisplayAlertAsync("File Not Found",
                $"Could not find \"{entry.Title}\" in the scanned folders. Use \"Select File Location\" to pick it manually.",
                "OK");
        }
    }

    private async void OnOptionsSheetRemoveTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        await HideOptionsSheetAsync();
        OnDeleteRequested(entry);
    }

    private void UpdateOptionsSheetBookmarkButton(HistoryEntry entry)
    {
        bool bookmarked = BookmarkService.Instance.IsBookmarked(entry.Url);
        OptionsSheetBookmarkIcon.Text  = bookmarked ? "\uE866" : "\uE867";
        OptionsSheetBookmarkLabel.Text = bookmarked ? "Remove from Bookmarks" : "Add to Bookmarks";
    }

    private async void OnOptionsSheetBookmarkTapped(object sender, TappedEventArgs e)
    {
        if (_activeOptionsEntry == null) return;
        var entry = _activeOptionsEntry;
        bool bookmarked = BookmarkService.Instance.IsBookmarked(entry.Url);
        await HideOptionsSheetAsync();

        if (bookmarked)
        {
            BookmarkService.Instance.RemoveBookmark(entry.Url);
            await DisplayAlertAsync("Bookmark Removed",
                $"\"{entry.Title}\" was removed from Bookmarks.", "OK");
        }
        else
        {
            BookmarkService.Instance.AddBookmark(
                entry.Url,
                entry.Title,
                string.IsNullOrWhiteSpace(entry.Author) ? "Unknown" : entry.Author,
                ResolveBookmarkSiteName(entry.Url),
                entry.ChapterCount,
                entry.CoverUrl);
            await DisplayAlertAsync("Bookmarked",
                $"\"{entry.Title}\" was added to Bookmarks.", "OK");
        }
    }

    /// <summary>
    /// Resolves the site name used to group a bookmark in the Bookmarks page, falling back to
    /// the URL host when the novel's source is not a known adapter.
    /// </summary>
    private static string ResolveBookmarkSiteName(string url)
    {
        string? site = WebBrowserSiteHelper.DetectSite(url);
        if (!string.IsNullOrWhiteSpace(site))
            return site!;

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : "";
    }

    /// <summary>
    /// Opens the system file picker so the user can manually locate a moved EPUB.
    /// On success, heals the history entry's path and immediately opens the file.
    /// </summary>
    private async Task LocateAndAdoptEpubAsync(HistoryEntry entry)
    {
        try
        {
#if ANDROID
            var activity = MainActivity.Instance;
            if (activity == null)
            {
                await DisplayAlertAsync("Error", "Cannot open file picker right now.", "OK");
                return;
            }

            // Open system file picker filtered to EPUB (or all files as fallback).
            // Use 'var' to let the compiler resolve the correct Android.Net.Uri type.
            var uri = await activity.PickOpenFileAsync("application/epub+zip");
            if (uri is null)
            {
                // User cancelled — try again with */* in case the picker filtered out EPUBs.
                uri = await activity.PickOpenFileAsync("*/*");
                if (uri is null) return;
            }

            // Convert the SAF URI to a real filesystem path where possible.
            string uriString   = uri.ToString() ?? string.Empty;
            string? resolvedPath = EpubOpener.SafContentUriToRealPath(uriString);
            if (string.IsNullOrWhiteSpace(resolvedPath))
                resolvedPath = uriString; // fall back to raw SAF URI for SAF-only access

            System.Diagnostics.Debug.WriteLine(
                $"[HistoryPage] LocateAndAdopt: user picked '{resolvedPath}' for '{entry.Title}'");

            // Heal the entry in history.
            entry.EpubPath        = resolvedPath;
            entry.IsFileAvailable = true;
            await HistoryService.Instance.SaveAsync();

            // Refresh cards to remove the "File missing" badge.
            RebuildCards();

            // Open the file immediately.
            if (!string.IsNullOrWhiteSpace(resolvedPath))
            {
                try
                {
                    string openPath = EpubOpener.PreferFilesystemPath(resolvedPath);
                    EpubOpener.Open(openPath);
                }
                catch (InvalidOperationException)
                {
                    // No EPUB reader installed — fall back to share sheet.
                    try { EpubOpener.Share(resolvedPath, entry.Title); } catch { }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[HistoryPage] LocateAndAdopt open error: {ex.Message}");
                }
            }
#else
            await DisplayAlertAsync("Not supported", "File picking is only available on Android.", "OK");
#endif
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[HistoryPage] LocateAndAdoptEpubAsync error: {ex.Message}");
            await DisplayAlertAsync("Error",
                "Could not locate the file. Please try again.", "OK");
        }
    }

    private void UpdateSheetBottomMargins()
    {
        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif

        if (_optionsSheetLoaded)
            OptionsSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_progressSheetLoaded)
            ProgressSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_rebuildCoverSheetLoaded)
            RebuildCoverSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_sortFilterSheetLoaded)
            SortFilterSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_tagFilterPickerLoaded)
            TagFilterPickerSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_tagSheetLoaded)
            TagSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_removeSheetLoaded)
            RemoveSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        if (_pageActionsSheetLoaded)
            PageActionsSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        SelectionActionBar.Margin = new Thickness(12, 0, 12, bottomInset);
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateSheetBottomMargins();

        if (width > 0 && Math.Abs(_lastWidth - width) > 0.1)
        {
            _lastWidth = width;
            UpdateGridCardHeight();
        }
    }

    /// <summary>Re-reads history and re-binds the CollectionViews (no skeleton flash).</summary>
    private void RebuildCards()
    {
        MainThread.BeginInvokeOnMainThread(() => _ = LoadInitialBatch());
    }

    private void RefreshToggleViewPill()
    {
        if (_isCompactView)
        {
            ToggleViewPill.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            ToggleViewPill.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            ToggleViewIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            ToggleViewIcon.Text = "\uE9B0"; // grid_view
            ToggleViewLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            ToggleViewLabel.Text = "Grid";
        }
        else
        {
            ToggleViewPill.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            ToggleViewPill.SetDynamicResource(Border.StrokeProperty, "Stroke");
            ToggleViewIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            ToggleViewIcon.Text = "\uE8EF"; // view_list
            ToggleViewLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            ToggleViewLabel.Text = "List";
        }
    }

    private async void OnToggleViewTapped(object sender, TappedEventArgs e)
    {
        var btn = (Border)sender;
        await btn.ScaleToAsync(0.95, 70, Easing.CubicOut);
        await btn.ScaleToAsync(1.0, 70, Easing.SpringOut);

        _isCompactView = !_isCompactView;
        Preferences.Default.Set(PrefKeyViewMode, _isCompactView);

        RefreshToggleViewPill();
        UpdateLayoutVisibility();
    }
}
