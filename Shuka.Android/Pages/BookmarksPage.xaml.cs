using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Shuka.Android.Behaviors;
using Shuka.Android.Platforms.Android;
using Shuka.Android.Services;
using Shuka.Core.Adapters;

namespace Shuka.Android.Pages;

/// <summary>
/// Displays all bookmarked novels organized by source site.
/// Supports search, filtering, list/grid views, multi-select, tagging, and batch operations.
/// </summary>
public partial class BookmarksPage : ContentPage
{
    private const string PrefKeyViewMode = "bookmarks_view_mode";
    private const string UntaggedFilterKey = "__untagged__";
    private const int InitialBatchSize = 40;
    private const int IncrementalBatchSize = 40;
    private const int MaxCachedCovers = 150;

    private string? _filterSiteName;  // Changed to non-readonly to allow dynamic filtering
    private string? _filterTag;       // null = All Tags, UntaggedFilterKey = Untagged, else tag name
    private bool _selectMode = false;
    private readonly HashSet<string> _selectedUrls = new(StringComparer.OrdinalIgnoreCase);
    private string _searchQuery = "";
    private string _sortFilter = "latest"; // latest, chapters
    private bool _isCompactView;
    private double _lastWidth = -1;
    private double _gridCardHeight = 120;
    private bool _isTagSheetOpen;
    private bool _isGlobalTagManagerMode;
    private bool _isTagFilterPickerOpen;
    private List<BookmarkItem> _tagSheetBookmarks = new();
    private bool _isRemoveBookmarkSheetOpen;
    private BookmarkItem? _removeBookmarkTarget;
    private bool _isCardActionSheetOpen;
    private BookmarkItem? _cardActionTarget;

    // CollectionView & incremental rendering state
    private readonly ObservableCollectionEx<BookmarkDisplayEntry> _displayedEntries = new();
    private List<BookmarkItem> _allFilteredBookmarks = new();
    private List<BookmarkDisplayEntry> _allDisplayEntries = new();
    private int _loadedEntryCount = 0;
    private bool _isAppendingBatch = false;
    private long _renderGeneration = 0;
    private long _loadedMutationVersion = -1;
    private bool _hasLoadedOnce = false;
    private CancellationTokenSource? _searchDebounceCts;

    // ── Cover image loading (with header support for hotlink-protected CDNs) ─
    private static readonly HttpClient _coverHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 5,
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestHeaders =
        {
            { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36" },
            { "Accept", "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8" }
        }
    };
    private static readonly Dictionary<string, byte[]> _coverBytesCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> _coverCacheOrder = new();
    private static readonly object _coverCacheLock = new();
    private static readonly SemaphoreSlim _coverHttpSemaphore = new(4, 4);


    /// <summary>
    /// Creates a bookmarks page showing all bookmarks or filtered by site.
    /// </summary>
    /// <param name="filterSiteName">If provided, only shows bookmarks from this site</param>
    public BookmarksPage(string? filterSiteName = null)
    {
        InitializeComponent();

        _filterSiteName = filterSiteName;

        if (!string.IsNullOrEmpty(filterSiteName))
        {
            TitleLabel.Text = $"{filterSiteName} Bookmarks";
        }

        _isCompactView = Preferences.Default.Get(PrefKeyViewMode, false);
        _gridCardHeight = ComputeGridCardHeight(-1);

        BookmarksListCollectionView.ItemTemplate = new BookmarkListTemplateSelector(
            OnOpenBookmarkRequested,
            OnToggleSelectionRequested,
            OnLongPressBookmarkRequested,
            OnBookmarkMenuRequested);

        BookmarksGridCollectionView.ItemTemplate = new DataTemplate(() => new BookmarkGridCard(
            OnOpenBookmarkRequested,
            OnToggleSelectionRequested,
            OnLongPressBookmarkRequested,
            OnBookmarkMenuRequested));

        RefreshToggleViewPill();
        UpdateTagFilterSelectorUI();
        BuildFilterChips();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        MainActivity.Instance?.SetTabBarVisible(true);
        UpdateSheetBottomMargins();

        long currentVersion = BookmarkService.Instance.MutationVersion;
        if (!_hasLoadedOnce || currentVersion != _loadedMutationVersion)
        {
            // Yield one frame so the Shell push transition starts before we build the source
            // chips and the card list on the UI thread. Building inline on the first appearance
            // stalled the transition; deferred by a single message-loop turn it stays smooth.
            await Task.Yield();

            try
            {
                BuildFilterChips();   // refresh source chips in case bookmarks changed
                BuildBookmarksList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BookmarksPage] OnAppearing build error: {ex.Message}");
            }
        }
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateSheetBottomMargins();

        if (width > 0 && Math.Abs(_lastWidth - width) > 0.5)
        {
            _lastWidth = width;
            double newHeight = ComputeGridCardHeight(width);
            if (Math.Abs(newHeight - _gridCardHeight) > 0.5)
            {
                _gridCardHeight = newHeight;
                foreach (var entry in _allDisplayEntries)
                {
                    if (entry is BookmarkRowEntry row)
                        row.GridCardHeight = newHeight;
                }
            }
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (_isCardActionSheetOpen)
        {
            _ = HideCardActionSheetAsync();
            return true;
        }
        if (_isRemoveBookmarkSheetOpen)
        {
            _ = HideRemoveBookmarkSheetAsync();
            return true;
        }
        if (_isTagFilterPickerOpen)
        {
            _ = HideTagFilterPickerAsync();
            return true;
        }
        if (_isTagSheetOpen)
        {
            _ = HideTagSheetAsync();
            return true;
        }
        if (PageActionSheetOverlay.IsVisible)
        {
            HidePageActionSheet();
            return true;
        }
        if (_selectMode)
        {
            ExitSelectMode();
            return true;
        }
        return base.OnBackButtonPressed();
    }

    private async void OnBackTapped(object sender, TappedEventArgs e)
    {
        if (_selectMode)
        {
            // Exit select mode instead of going back
            ExitSelectMode();
        }
        else
        {
            await Shell.Current.Navigation.PopAsync();
        }
    }

    private void OnPageActionTapped(object sender, TappedEventArgs e)
    {
        if (_selectMode)
            ExitSelectMode();
        else
            ShowPageActionSheet();
    }

    private async void ShowPageActionSheet()
    {
        PageActionSheetOverlay.IsVisible = true;
        await Task.WhenAll(
            PageActionSheet.TranslateToAsync(0, 0, 220, Easing.CubicOut),
            PageActionSheet.FadeToAsync(1, 180, Easing.CubicOut)
        );
    }

    private async void HidePageActionSheet()
    {
        await Task.WhenAll(
            PageActionSheet.TranslateToAsync(0, 28, 200, Easing.CubicIn),
            PageActionSheet.FadeToAsync(0, 160, Easing.CubicIn)
        );
        PageActionSheetOverlay.IsVisible = false;
    }

    private void OnPageActionSheetOverlayTapped(object sender, TappedEventArgs e)
    {
        HidePageActionSheet();
    }

    private void OnPageActionSheetTapped(object sender, TappedEventArgs e)
    {
        // Consume tap so overlay backdrop doesn't close sheet
    }

    private void OnPageActionSheetCloseTapped(object sender, TappedEventArgs e)
    {
        HidePageActionSheet();
    }

    private void OnPageActionSelectTapped(object sender, TappedEventArgs e)
    {
        HidePageActionSheet();
        EnterSelectMode();
    }

    private async void OnPageActionManageTagsTapped(object sender, TappedEventArgs e)
    {
        HidePageActionSheet();
        await Task.Delay(180);
        _tagSheetBookmarks = new List<BookmarkItem>();
        _isGlobalTagManagerMode = true;
        await ShowTagSheetAsync();
    }

    private async void OnPageActionClearAllTapped(object sender, TappedEventArgs e)
    {
        HidePageActionSheet();
        // Small delay so the sheet closes before the dialog appears
        await Task.Delay(220);
        OnClearAllTapped(sender, e);
    }

    private void OnSelectModeTapped(object sender, TappedEventArgs e)
    {
        if (_selectMode)
            ExitSelectMode();
        else
            EnterSelectMode();
    }

    private void EnterSelectMode(BookmarkItem? initialSelection = null)
    {
        _selectMode = true;
        _selectedUrls.Clear();
        if (initialSelection != null)
            _selectedUrls.Add(initialSelection.Url);

        System.Diagnostics.Debug.WriteLine("[BookmarksPage] Entering select mode");

        // Switch the 3-dots icon to a close (X) icon to cancel select mode
        PageActionIcon.Text = "\uE5CD";
        PageActionIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        // Change title to show we're in select mode
        TitleLabel.Text = "Select Bookmarks";

        SelectionActionBar.SetDynamicResource(Border.StrokeProperty, "Stroke");

        RefreshAllRowSelectionStates();
        UpdateSelectionCount();
    }

    private void ExitSelectMode()
    {
        _selectMode = false;
        _selectedUrls.Clear();

        System.Diagnostics.Debug.WriteLine("[BookmarksPage] Exiting select mode");

        // Restore 3-dots icon
        PageActionIcon.Text = "\uE5D4";
        PageActionIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        // Restore original title
        TitleLabel.Text = !string.IsNullOrEmpty(_filterSiteName)
            ? $"{_filterSiteName} Bookmarks"
            : "Bookmarks";

        SelectionActionBar.IsVisible = false;

        RefreshAllRowSelectionStates();
    }

    private void OnSelectAllTapped(object sender, TappedEventArgs e)
    {
        if (!_selectMode || _allFilteredBookmarks.Count == 0)
            return;

        bool allSelected = _allFilteredBookmarks.All(b => _selectedUrls.Contains(b.Url));
        if (allSelected)
        {
            foreach (var b in _allFilteredBookmarks)
                _selectedUrls.Remove(b.Url);
        }
        else
        {
            foreach (var b in _allFilteredBookmarks)
                _selectedUrls.Add(b.Url);
        }

        RefreshAllRowSelectionStates();
        UpdateSelectionCount();
    }

    private void OnCancelSelectionTapped(object sender, TappedEventArgs e)
    {
        ExitSelectMode();
    }

    private void RefreshAllRowSelectionStates()
    {
        foreach (var entry in _allDisplayEntries)
        {
            if (entry is BookmarkRowEntry row)
            {
                row.IsSelectMode = _selectMode;
                row.IsSelected = _selectMode && _selectedUrls.Contains(row.Bookmark.Url);
            }
        }
    }

    private void OnActionButtonTapped(object sender, TappedEventArgs e)
    {
        // Legacy - kept for compatibility; real entry point is OnPageActionClearAllTapped
        OnClearAllTapped(sender, e);
    }

    private async void OnClearAllTapped(object sender, TappedEventArgs e)
    {
        bool confirm = await DisplayAlertAsync("Clear All Bookmarks",
            "Are you sure you want to remove all bookmarks? This cannot be undone.",
            "Clear All", "Cancel");

        if (confirm)
        {
            if (!string.IsNullOrEmpty(_filterSiteName))
            {
                // Clear only bookmarks for this site in a single batch
                var bookmarks = BookmarkService.Instance.GetBookmarksForSite(_filterSiteName);
                BookmarkService.Instance.RemoveBookmarks(bookmarks.Select(b => b.Url));
            }
            else
            {
                // Clear all bookmarks
                BookmarkService.Instance.ClearAll();
            }
            BuildFilterChips();
            BuildBookmarksList();
        }
    }

    // ── Search ────────────────────────────────────────────────────────────────

    private async void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = e.NewTextValue?.Trim() ?? "";
        SearchClearBtn.IsVisible = !string.IsNullOrEmpty(_searchQuery);

        _searchDebounceCts?.Cancel();
        _searchDebounceCts = new CancellationTokenSource();
        var token = _searchDebounceCts.Token;

        try
        {
            await Task.Delay(200, token);
            if (!token.IsCancellationRequested)
                BuildBookmarksList();
        }
        catch (TaskCanceledException)
        {
            // Superseded by newer keystroke
        }
    }

    private void OnSearchClearTapped(object sender, TappedEventArgs e)
    {
        _searchDebounceCts?.Cancel();
        SearchEntry.Text = "";
        _searchQuery = "";
        SearchClearBtn.IsVisible = false;
        BuildBookmarksList();
    }

    // ── Filter chips ──────────────────────────────────────────────────────────

    private void BuildFilterChips()
    {
        FilterChips.Clear();

        // ── Sort chips ───────────────────────────────────────────────────────
        var latestChip = CreateFilterChip("Latest", "latest", true);
        FilterChips.Add(latestChip);

        // ── Divider ──────────────────────────────────────────────────────────
        var divider = new BoxView
        {
            WidthRequest = 1,
            HeightRequest = 20,
            VerticalOptions = LayoutOptions.Center,
        };
        divider.SetDynamicResource(BoxView.ColorProperty, "Stroke");
        FilterChips.Add(divider);


        // ── Source filter chips ──────────────────────────────────────────────
        // Collect distinct site names that actually have bookmarks
        var siteGroups = BookmarkService.Instance.Bookmarks
            .Where(b => !string.IsNullOrWhiteSpace(b.SiteName))
            .GroupBy(b => b.SiteName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key)
            .ToList();

        if (siteGroups.Count > 1)
        {
            // "All" chip — no source filter
            var totalCount = siteGroups.Sum(g => g.Count());
            var allChip = CreateSourceChip("All", null, _filterSiteName == null, totalCount);
            FilterChips.Add(allChip);

            foreach (var group in siteGroups)
            {
                var siteChip = CreateSourceChip(group.Key, group.Key,
                    string.Equals(_filterSiteName, group.Key, StringComparison.OrdinalIgnoreCase),
                    group.Count());
                FilterChips.Add(siteChip);
            }
        }
    }

    private Border CreateSourceChip(string label, string? siteValue, bool isActive, int count = -1)
    {
        var chipLabel = new Label
        {
            Text = label,
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };

        var chip = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(10, 6),
        };

        if (isActive)
        {
            chip.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            chip.SetDynamicResource(Border.StrokeProperty, "TextMuted");
            chipLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
        }
        else
        {
            chip.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
            chip.SetDynamicResource(Border.StrokeProperty, "Stroke");
            chipLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        }

        // Build chip content: label + optional count badge
        if (count >= 0)
        {
            var countBadge = new Border
            {
                Padding = new Thickness(5, 1),
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
                VerticalOptions = LayoutOptions.Center,
            };

            var countLabel = new Label
            {
                Text = count.ToString(),
                FontSize = 9,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
            };

            if (isActive)
            {
                countBadge.SetDynamicResource(Border.BackgroundColorProperty, "Stroke");
                countLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            }
            else
            {
                countBadge.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
                countLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            }

            countBadge.Content = countLabel;

            var row = new HorizontalStackLayout
            {
                Spacing = 5,
                VerticalOptions = LayoutOptions.Center,
                Children = { chipLabel, countBadge }
            };

            chip.Content = row;
        }
        else
        {
            chip.Content = chipLabel;
        }

        chip.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await chip.ScaleToAsync(0.92, 70, Easing.CubicOut);
                await chip.ScaleToAsync(1.0, 70, Easing.SpringOut);

                _filterSiteName = siteValue;

                // Update title unless in select mode or a fixed single-source view
                if (!_selectMode)
                    TitleLabel.Text = siteValue == null ? "Bookmarks" : $"{siteValue} Bookmarks";

                BuildFilterChips();
                BuildBookmarksList();
            })
        });

        return chip;
    }

    private Border CreateFilterChip(string label, string filterValue, bool isActive)
    {
        var chipLabel = new Label
        {
            Text = label,
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };

        var chip = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(12, 6),
        };

        if (isActive)
        {
            chip.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            chip.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            chipLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");
        }
        else
        {
            chip.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
            chip.SetDynamicResource(Border.StrokeProperty, "Stroke");
            chipLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        }

        chip.Content = chipLabel;
        chip.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await chip.ScaleToAsync(0.92, 70, Easing.CubicOut);
                await chip.ScaleToAsync(1.0, 70, Easing.SpringOut);

                _sortFilter = filterValue;
                BuildFilterChips();
                BuildBookmarksList();
            })
        });

        return chip;
    }

    // ── View mode toggle ──────────────────────────────────────────────────────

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
        RebuildDisplayEntriesOnly();
    }

    private double ComputeGridCardHeight(double pageWidth)
    {
        double width = pageWidth > 0 ? pageWidth : _lastWidth;
        if (width <= 0)
        {
            try
            {
                double density = DeviceDisplay.Current.MainDisplayInfo.Density;
                if (density <= 0) density = 1.0;
                width = DeviceDisplay.Current.MainDisplayInfo.Width / density;
            }
            catch
            {
                width = 360;
            }
        }
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
            width = 360;

        double cardWidth = width > 48 ? (width - 48) / 4.0 : 80;
        return Math.Round(cardWidth * 1.5);
    }

    // ── Build list & incremental rendering ────────────────────────────────────

    private List<BookmarkItem> GetSiteFilteredBookmarks()
    {
        var allBookmarks = BookmarkService.Instance.Bookmarks.ToList();
        if (!string.IsNullOrEmpty(_filterSiteName))
        {
            allBookmarks = allBookmarks
                .Where(b => string.Equals(b.SiteName, _filterSiteName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        return allBookmarks;
    }

    private void BuildBookmarksList()
    {
        try
        {
            _loadedMutationVersion = BookmarkService.Instance.MutationVersion;
            _hasLoadedOnce = true;

            var allBookmarks = GetSiteFilteredBookmarks();

            // Filter by tag if selected
            if (string.Equals(_filterTag, UntaggedFilterKey, StringComparison.Ordinal))
            {
                allBookmarks = allBookmarks
                    .Where(b => b.Tags == null || b.Tags.Count == 0)
                    .ToList();
            }
            else if (!string.IsNullOrEmpty(_filterTag))
            {
                allBookmarks = allBookmarks
                    .Where(b => b.Tags != null && b.Tags.Contains(_filterTag, StringComparer.OrdinalIgnoreCase))
                    .ToList();
            }

            // Filter by search query
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                allBookmarks = allBookmarks
                    .Where(b =>
                        b.Title.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                        b.Author.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ||
                        b.Tags.Any(t => t.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
            }

            // Apply sorting
            _allFilteredBookmarks = _sortFilter switch
            {
                "chapters" => allBookmarks.OrderByDescending(b => b.ChapterCount).ToList(),
                _ => allBookmarks.OrderByDescending(b => b.BookmarkedAt).ToList() // latest
            };

            UpdateTagFilterSelectorUI();
            RebuildDisplayEntriesOnly();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Error in BuildBookmarksList: {ex.Message}");
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Stack trace: {ex.StackTrace}");
        }
    }

    private void RebuildDisplayEntriesOnly()
    {
        long gen = ++_renderGeneration;
        _isAppendingBatch = false;

        if (_allFilteredBookmarks.Count == 0)
        {
            _allDisplayEntries.Clear();
            _displayedEntries.Clear();
            _loadedEntryCount = 0;

            BookmarksListCollectionView.ItemsSource = null;
            BookmarksGridCollectionView.ItemsSource = null;
            BookmarksListCollectionView.IsVisible = false;
            BookmarksGridCollectionView.IsVisible = false;
            EmptyState.IsVisible = true;
            if (!string.IsNullOrEmpty(_searchQuery))
                EmptyStateTitle.Text = "No results found";
            else if (string.Equals(_filterTag, UntaggedFilterKey, StringComparison.Ordinal))
                EmptyStateTitle.Text = "No untagged bookmarks";
            else if (!string.IsNullOrEmpty(_filterTag))
                EmptyStateTitle.Text = $"No bookmarks tagged \"{_filterTag}\"";
            else
                EmptyStateTitle.Text = "No bookmarks yet";

            UpdateSelectionCount();
            return;
        }

        EmptyState.IsVisible = false;
        _gridCardHeight = ComputeGridCardHeight(_lastWidth);

        var entries = new List<BookmarkDisplayEntry>(_allFilteredBookmarks.Count + 8);
        if (_isCompactView)
        {
            foreach (var bookmark in _allFilteredBookmarks)
                entries.Add(CreateRowEntry(bookmark));
        }
        else
        {
            var groupedBookmarks = _allFilteredBookmarks
                .GroupBy(b => b.SiteName)
                .OrderBy(g => g.Key);

            bool isFirstGroup = true;
            foreach (var group in groupedBookmarks)
            {
                entries.Add(new BookmarkGroupHeaderEntry(group.Key, group.Count(), isFirstGroup));
                isFirstGroup = false;

                foreach (var bookmark in group)
                    entries.Add(CreateRowEntry(bookmark));
            }
        }

        if (gen != _renderGeneration)
            return;

        _allDisplayEntries = entries;

        int initialCount = Math.Min(InitialBatchSize, _allDisplayEntries.Count);
        _loadedEntryCount = initialCount;

        // Bind only the active CollectionView to avoid unnecessary off-screen adapter work
        if (_isCompactView)
        {
            BookmarksListCollectionView.IsVisible = false;
            BookmarksListCollectionView.ItemsSource = null;

            _displayedEntries.Clear();
            _displayedEntries.AddRange(_allDisplayEntries.Take(initialCount));

            if (!ReferenceEquals(BookmarksGridCollectionView.ItemsSource, _displayedEntries))
                BookmarksGridCollectionView.ItemsSource = _displayedEntries;
            BookmarksGridCollectionView.IsVisible = true;
        }
        else
        {
            BookmarksGridCollectionView.IsVisible = false;
            BookmarksGridCollectionView.ItemsSource = null;

            _displayedEntries.Clear();
            _displayedEntries.AddRange(_allDisplayEntries.Take(initialCount));

            if (!ReferenceEquals(BookmarksListCollectionView.ItemsSource, _displayedEntries))
                BookmarksListCollectionView.ItemsSource = _displayedEntries;
            BookmarksListCollectionView.IsVisible = true;
        }

        UpdateSelectionCount();
    }

    private BookmarkRowEntry CreateRowEntry(BookmarkItem bookmark)
    {
        return new BookmarkRowEntry(
            bookmark,
            NormalizeBookmarkCoverUrl(bookmark.CoverUrl, bookmark.SiteName, bookmark.Url),
            FormatDate(bookmark.BookmarkedAt),
            _selectMode,
            _selectMode && _selectedUrls.Contains(bookmark.Url),
            _gridCardHeight);
    }

    private void OnRemainingItemsThresholdReached(object? sender, EventArgs e)
    {
        if (_isAppendingBatch || _loadedEntryCount >= _allDisplayEntries.Count)
            return;

        _isAppendingBatch = true;
        long gen = _renderGeneration;

        try
        {
            if (gen != _renderGeneration)
                return;

            int remaining = _allDisplayEntries.Count - _loadedEntryCount;
            int toAdd = Math.Min(IncrementalBatchSize, remaining);
            if (toAdd <= 0)
                return;

            int start = _loadedEntryCount;
            for (int i = 0; i < toAdd; i++)
            {
                _displayedEntries.Add(_allDisplayEntries[start + i]);
            }
            _loadedEntryCount += toAdd;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] OnRemainingItemsThresholdReached error: {ex.Message}");
        }
        finally
        {
            _isAppendingBatch = false;
        }
    }

    private async void OnOpenBookmarkRequested(BookmarkItem bookmark)
    {
        try
        {
            var webPage = new WebBrowsePage(bookmark.Url);
            var nav = Shell.Current?.Navigation;
            if (nav != null && !(nav.NavigationStack?.LastOrDefault() is WebBrowsePage))
                await nav.PushAsync(webPage);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] OpenWebView: {ex.Message}");
        }
    }

    private void OnToggleSelectionRequested(BookmarkItem bookmark)
    {
        if (!_selectMode)
            return;

        bool isSelected;
        if (!_selectedUrls.Add(bookmark.Url))
        {
            _selectedUrls.Remove(bookmark.Url);
            isSelected = false;
        }
        else
        {
            isSelected = true;
        }

        foreach (var entry in _allDisplayEntries)
        {
            if (entry is BookmarkRowEntry row &&
                string.Equals(row.Bookmark.Url, bookmark.Url, StringComparison.OrdinalIgnoreCase))
            {
                row.IsSelected = isSelected;
                break;
            }
        }

        UpdateSelectionCount();
    }

    private void OnLongPressBookmarkRequested(BookmarkItem bookmark)
    {
        if (!_selectMode)
        {
            EnterSelectMode(bookmark);
            return;
        }

        if (_selectedUrls.Add(bookmark.Url))
        {
            foreach (var entry in _allDisplayEntries)
            {
                if (entry is BookmarkRowEntry row &&
                    string.Equals(row.Bookmark.Url, bookmark.Url, StringComparison.OrdinalIgnoreCase))
                {
                    row.IsSelected = true;
                    break;
                }
            }
            UpdateSelectionCount();
        }
    }

    private async void OnBookmarkMenuRequested(BookmarkItem bookmark)
    {
        if (_selectMode)
        {
            OnToggleSelectionRequested(bookmark);
            return;
        }

        await ShowCardActionSheetAsync(bookmark);
    }

    private static string? NormalizeBookmarkCoverUrl(string? coverUrl, string? siteName, string? novelUrl)
    {
        if (string.IsNullOrWhiteSpace(coverUrl)) return null;
        string url = coverUrl.Trim();

        // Extract and decode Next.js proxy url query param (e.g. /_next/image?url=https%3A%2F%2Fmedia.noveldex.io...)
        if (url.Contains("/_next/image") && url.Contains("url="))
        {
            var m = System.Text.RegularExpressions.Regex.Match(url, @"[?&]url=([^&]+)", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (m.Success)
            {
                string inner = Uri.UnescapeDataString(m.Groups[1].Value);
                if (inner.Contains('?')) inner = inner.Substring(0, inner.IndexOf('?'));
                if (!string.IsNullOrWhiteSpace(inner)) url = inner;
            }
        }

        if (url.StartsWith("//"))
            url = "https:" + url;
        else if (url.StartsWith("/"))
        {
            if (!string.IsNullOrWhiteSpace(novelUrl) && Uri.TryCreate(novelUrl, UriKind.Absolute, out var nUri))
                url = $"{nUri.Scheme}://{nUri.Host}" + url;
            else if (!string.IsNullOrWhiteSpace(siteName) && siteName.Contains("noveldex", StringComparison.OrdinalIgnoreCase))
                url = "https://noveldex.io" + url;
            else
                url = "https://" + url.TrimStart('/');
        }

        return Uri.IsWellFormedUriString(url, UriKind.Absolute) ? url : null;
    }

    private static byte[]? TryGetCachedCoverBytes(string coverUrl)
    {
        lock (_coverCacheLock)
        {
            if (_coverBytesCache.TryGetValue(coverUrl, out var bytes))
            {
                _coverCacheOrder.Remove(coverUrl);
                _coverCacheOrder.AddLast(coverUrl);
                return bytes;
            }
            return null;
        }
    }

    private static void CacheCoverBytes(string coverUrl, byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0)
            return;

        lock (_coverCacheLock)
        {
            if (_coverBytesCache.ContainsKey(coverUrl))
            {
                _coverCacheOrder.Remove(coverUrl);
                _coverCacheOrder.AddLast(coverUrl);
                _coverBytesCache[coverUrl] = bytes;
                return;
            }

            while (_coverCacheOrder.Count >= MaxCachedCovers)
            {
                var oldest = _coverCacheOrder.First?.Value;
                if (oldest != null)
                {
                    _coverCacheOrder.RemoveFirst();
                    _coverBytesCache.Remove(oldest);
                }
                else
                {
                    break;
                }
            }

            _coverCacheOrder.AddLast(coverUrl);
            _coverBytesCache[coverUrl] = bytes;
        }
    }

    /// <summary>
    /// Downloads a cover image with proper browser headers so hotlink-protected
    /// CDNs (e.g. media.noveldex.io) return the real image instead of a 403.
    /// Uses a bounded LRU memory cache + disk cache and respects cell-recycling cancellation.
    /// </summary>
    internal static void LoadBookmarkCoverAsync(
        Image targetImg,
        string? coverUrl,
        View? placeholderView = null,
        string? siteName = null,
        CancellationToken cancellationToken = default,
        Func<bool>? isStillValid = null)
    {
        if (string.IsNullOrWhiteSpace(coverUrl) ||
            !Uri.TryCreate(coverUrl, UriKind.Absolute, out var uri))
        {
            targetImg.IsVisible = false;
            if (placeholderView != null) placeholderView.IsVisible = true;
            return;
        }

        // Check bounded LRU memory cache first
        var cached = TryGetCachedCoverBytes(coverUrl);
        if (cached != null)
        {
            if (isStillValid == null || isStillValid())
            {
                targetImg.Source = ImageSource.FromStream(() => new MemoryStream(cached));
                targetImg.IsVisible = true;
                if (placeholderView != null) placeholderView.IsVisible = false;
            }
            return;
        }

        // Show placeholder while loading
        targetImg.IsVisible = false;
        if (placeholderView != null) placeholderView.IsVisible = true;

        _ = Task.Run(async () =>
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            // Check disk cache before hitting the network
            var diskBytes = TryLoadFromDiskCache(coverUrl);
            if (diskBytes != null)
            {
                var downsampledDisk = CoverImageCacheService.DownsampleBytes(diskBytes);
                CacheCoverBytes(coverUrl, downsampledDisk);

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (cancellationToken.IsCancellationRequested || (isStillValid != null && !isStillValid()))
                        return;
                    targetImg.Source = ImageSource.FromStream(() => new MemoryStream(downsampledDisk));
                    targetImg.IsVisible = true;
                    if (placeholderView != null) placeholderView.IsVisible = false;
                });
                return;
            }

            bool acquired = false;
            try
            {
                await _coverHttpSemaphore.WaitAsync(cancellationToken);
                acquired = true;

                if (cancellationToken.IsCancellationRequested)
                    return;

                // Re-check memory cache after waiting in queue
                var queuedCached = TryGetCachedCoverBytes(coverUrl);
                if (queuedCached != null)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (cancellationToken.IsCancellationRequested || (isStillValid != null && !isStillValid()))
                            return;
                        targetImg.Source = ImageSource.FromStream(() => new MemoryStream(queuedCached));
                        targetImg.IsVisible = true;
                        if (placeholderView != null) placeholderView.IsVisible = false;
                    });
                    return;
                }

                using var req = new HttpRequestMessage(HttpMethod.Get, uri);

                // Set Referer to the page origin so CDN hotlink checks pass.
                // For noveldex CDN (media.noveldex.io), referer must be https://noveldex.io/
                string referer = (siteName?.Contains("noveldex", StringComparison.OrdinalIgnoreCase) == true ||
                                  uri.Host.Contains("noveldex", StringComparison.OrdinalIgnoreCase))
                    ? "https://noveldex.io/"
                    : $"{uri.Scheme}://{uri.Host}/";

                try { req.Headers.Referrer = new Uri(referer); } catch { }

                using var resp = await _coverHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    var data = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
                    if (data != null && data.Length > 0)
                    {
                        var downsampled = CoverImageCacheService.DownsampleBytes(data);
                        CacheCoverBytes(coverUrl, downsampled);
                        SaveToDiskCache(coverUrl, downsampled);

                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            if (cancellationToken.IsCancellationRequested || (isStillValid != null && !isStillValid()))
                                return;
                            targetImg.Source = ImageSource.FromStream(() => new MemoryStream(downsampled));
                            targetImg.IsVisible = true;
                            if (placeholderView != null) placeholderView.IsVisible = false;
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Card recycled or page closed before download completed
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Cover load failed for {coverUrl}: {ex.Message}");
            }
            finally
            {
                if (acquired)
                    _coverHttpSemaphore.Release();
            }
        }, cancellationToken);
    }

    /// <summary>Returns the full file path for a cached cover, keyed by MD5 of the URL.</summary>
    private static string GetCoverCacheFilePath(string coverUrl)
    {
        var hash = MD5.HashData(System.Text.Encoding.UTF8.GetBytes(coverUrl));
        var hex = Convert.ToHexString(hash).ToLowerInvariant();

        string ext = ".jpg";
        try
        {
            var path = new Uri(coverUrl).AbsolutePath;
            var dot = path.LastIndexOf('.');
            if (dot >= 0)
            {
                var candidate = path.Substring(dot).ToLowerInvariant();
                if (candidate == ".jpg" || candidate == ".jpeg" || candidate == ".webp" || candidate == ".png")
                    ext = candidate == ".jpeg" ? ".jpg" : candidate;
            }
        }
        catch { }

        return Path.Combine(FileSystem.AppDataDirectory, "covers", hex + ext);
    }

    /// <summary>Returns cached bytes from disk, or null on a miss.</summary>
    private static byte[]? TryLoadFromDiskCache(string coverUrl)
    {
        try
        {
            var path = GetCoverCacheFilePath(coverUrl);
            if (File.Exists(path))
                return File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Disk cache read failed for {coverUrl}: {ex.Message}");
        }
        return null;
    }

    /// <summary>Writes cover bytes to disk atomically (write-then-move).</summary>
    private static void SaveToDiskCache(string coverUrl, byte[] data)
    {
        try
        {
            var path = GetCoverCacheFilePath(coverUrl);
            Directory.CreateDirectory(Path.Combine(FileSystem.AppDataDirectory, "covers"));
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Disk cache write failed for {coverUrl}: {ex.Message}");
        }
    }

    /// <summary>Deletes all files in the cover disk cache directory.</summary>
    public static void ClearCoverDiskCache()
    {
        try
        {
            var dir = Path.Combine(FileSystem.AppDataDirectory, "covers");
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                try { File.Delete(file); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Could not delete cover cache file {file}: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] ClearCoverDiskCache failed: {ex.Message}");
        }
    }



    private Border CreateActionButton(string icon, string label, Func<Task> action, bool isDestructive = false)
    {
        var iconLabel = new Label
        {
            Text = icon,
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
        };

        var textLabel = new Label
        {
            Text = label.ToUpper(),
            FontSize = 9,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };

        if (isDestructive)
        {
            iconLabel.SetDynamicResource(Label.TextColorProperty, "Warning");
            textLabel.SetDynamicResource(Label.TextColorProperty, "Warning");
        }
        else
        {
            iconLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
            textLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        }

        var stack = new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children = { iconLabel, textLabel },
        };

        var button = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(10, 6),
            Content = stack,
        };
        button.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        button.SetDynamicResource(Border.StrokeProperty, "Stroke");

        button.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                try
                {
                    await button.ScaleToAsync(0.85, 70, Easing.CubicOut);
                    await button.ScaleToAsync(1.0, 70, Easing.SpringOut);
                    await action();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Error in action button: {ex.Message}");
                }
            })
        });

        return button;
    }

    internal static Border CreateTagBadge(string tag)
    {
        var tagLabel = new Label
        {
            Text = tag,
            FontSize = 9,
            FontAttributes = FontAttributes.Bold,
        };
        tagLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var badge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(6, 2),
            Content = tagLabel,
        };
        badge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        return badge;
    }

    private Border CreateActionButton(string icon, string label, bool isDestructive = false)
    {
        var iconLabel = new Label
        {
            Text = icon,
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
        };

        var textLabel = new Label
        {
            Text = label.ToUpper(),
            FontSize = 9,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };

        if (isDestructive)
        {
            iconLabel.SetDynamicResource(Label.TextColorProperty, "Warning");
            textLabel.SetDynamicResource(Label.TextColorProperty, "Warning");
        }
        else
        {
            iconLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
            textLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
        }

        var stack = new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Children = { iconLabel, textLabel },
        };

        var button = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(10, 6),
            Content = stack,
        };
        button.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        button.SetDynamicResource(Border.StrokeProperty, "Stroke");

        return button;
    }

    // ── Selection actions ─────────────────────────────────────────────────────

    private void UpdateSelectionCount()
    {
        int count = _selectedUrls.Count;
        SelectionCountLabel.Text = count == 1 ? "1 selected" : $"{count} selected";

        bool allSelected = _allFilteredBookmarks.Count > 0 &&
                           _allFilteredBookmarks.All(b => _selectedUrls.Contains(b.Url));
        SelectAllLabel.Text = allSelected ? "Deselect All" : "Select All";

        SelectionActionBar.IsVisible = _selectMode;
    }

    private async void OnDownloadSelectedTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if (_selectedUrls.Count == 0)
            {
                await DisplayAlertAsync("No Selection", "Please select bookmarks to download.", "OK");
                return;
            }

            var selectedBookmarks = BookmarkService.Instance.Bookmarks
                .Where(b => _selectedUrls.Contains(b.Url))
                .ToList();

            string message;
            if (selectedBookmarks.Count == 1)
            {
                message = $"Download \"{selectedBookmarks[0].Title}\"?";
            }
            else
            {
                message = $"Download {selectedBookmarks.Count} novels?\n\nNote: 2 novels will download simultaneously. Others will be queued.";
            }

            bool confirm = await DisplayAlertAsync("Download Selected",
                message,
                "Download", "Cancel");

            if (confirm)
            {
                foreach (var bookmark in selectedBookmarks)
                {
                    DownloadManager.Instance.Enqueue(bookmark.Url, 0, null);
                }

                string resultMessage = selectedBookmarks.Count == 1
                    ? $"\"{selectedBookmarks[0].Title}\" queued for download!"
                    : $"{selectedBookmarks.Count} novel(s) queued for download!\n\n2 will start immediately, others are queued.";

                await DisplayAlertAsync("Queued", resultMessage, "OK");

                ExitSelectMode();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Error in OnDownloadSelectedTapped: {ex.Message}");
            await DisplayAlertAsync("Error", "An error occurred while downloading selected items.", "OK");
        }
    }

    private async void OnDeleteSelectedTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if (_selectedUrls.Count == 0)
            {
                await DisplayAlertAsync("No Selection", "Please select bookmarks to delete.", "OK");
                return;
            }

            bool confirm = await DisplayAlertAsync("Delete Selected",
                $"Delete {_selectedUrls.Count} bookmark(s)? This cannot be undone.",
                "Delete", "Cancel");

            if (confirm)
            {
                BookmarkService.Instance.RemoveBookmarks(_selectedUrls.ToList());

                ExitSelectMode();
                BuildFilterChips();
                BuildBookmarksList();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Error in OnDeleteSelectedTapped: {ex.Message}");
            await DisplayAlertAsync("Error", "An error occurred while deleting selected items.", "OK");
        }
    }

    private async void OnTagSelectedTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if (_selectedUrls.Count == 0)
            {
                await DisplayAlertAsync("No Selection", "Please select bookmarks to tag.", "OK");
                return;
            }

            var selectedBookmarks = BookmarkService.Instance.Bookmarks
                .Where(b => _selectedUrls.Contains(b.Url))
                .ToList();

            if (selectedBookmarks.Count == 0)
                return;

            await ShowTagDialogAsync(selectedBookmarks);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Error in OnTagSelectedTapped: {ex.Message}");
            await DisplayAlertAsync("Error", "An error occurred while opening tags.", "OK");
        }
    }

    // ── Tag dialog ────────────────────────────────────────────────────────────

    private async Task ShowTagDialogAsync(BookmarkItem bookmark)
        => await ShowTagDialogAsync(new List<BookmarkItem> { bookmark });

    private async Task ShowTagDialogAsync(List<BookmarkItem> bookmarks)
    {
        _isGlobalTagManagerMode = false;
        _tagSheetBookmarks = bookmarks;
        await ShowTagSheetAsync();
    }

    // ── Download helper ───────────────────────────────────────────────────────

    private async Task DownloadBookmarkAsync(BookmarkItem bookmark)
    {
        var existing = DownloadManager.Instance.FindExisting(bookmark.Url);
        if (existing != null)
        {
            string title = string.IsNullOrWhiteSpace(existing.Title) || existing.Title == "Loading..."
                ? "this novel" : $"\"{existing.Title}\"";

            bool alreadyActive = existing.Status is DownloadStatus.Downloading or DownloadStatus.Pending or DownloadStatus.Resuming or DownloadStatus.Paused;
            string message = alreadyActive
                ? $"Already downloading {title}."
                : $"{title} was already downloaded.";

            string? choice = await DisplayActionSheetAsync(message, "Cancel", null,
                "Download again", "Go to Downloads");

            if (choice == "Go to Downloads")
            {
                await Shell.Current.GoToAsync("//DownloadsPage", animate: false);
                return;
            }
            if (choice != "Download again") return;

            if (existing.IsFinished)
                DownloadManager.Instance.Dismiss(existing);
        }

        DownloadManager.Instance.Enqueue(bookmark.Url, 0, null);
        await DisplayAlertAsync("Queued", $"\"{bookmark.Title}\" queued for download!", "OK");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private string FormatDate(DateTime date)
    {
        var now = DateTime.Now;
        var diff = now - date;

        if (diff.TotalMinutes < 1)
            return "Just now";
        if (diff.TotalMinutes < 60)
            return $"{(int)diff.TotalMinutes}m ago";
        if (diff.TotalHours < 24)
            return $"{(int)diff.TotalHours}h ago";
        if (diff.TotalDays < 7)
            return $"{(int)diff.TotalDays}d ago";
        if (diff.TotalDays < 30)
            return $"{(int)(diff.TotalDays / 7)}w ago";

        return date.ToString("MMM d, yyyy");
    }

    private void BuildTagSheetOptions()
    {
        if (!_isGlobalTagManagerMode && _tagSheetBookmarks.Count == 0)
            return;

        TagSheetOptionsList.Clear();
        int totalCount = _tagSheetBookmarks.Count;
        TagSheetSubtitle.Text = _isGlobalTagManagerMode
            ? "Create, rename, or delete tags"
            : (totalCount == 1
                ? _tagSheetBookmarks[0].Title
                : $"{totalCount} selected bookmarks");
        TagSheetClearAllBtn.IsVisible = !_isGlobalTagManagerMode && _tagSheetBookmarks.Any(b => b.Tags.Count > 0);

        // Include persisted tags plus any custom tags already present on any bookmark.
        var availableTags = BookmarkService.Instance.GetAllTags();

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

        foreach (var tag in availableTags)
        {
            int matchCount = _isGlobalTagManagerMode
                ? 0
                : _tagSheetBookmarks.Count(b =>
                    b.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
            bool allSelected = !_isGlobalTagManagerMode && matchCount == totalCount;
            bool someSelected = !_isGlobalTagManagerMode && matchCount > 0 && !allSelected;

            var row = new Border
            {
                StrokeThickness = 1,
                Padding = new Thickness(12, 8),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            };
            row.SetDynamicResource(Border.BackgroundColorProperty,
                allSelected ? "AccentContainer" : "BgInput");
            row.SetDynamicResource(Border.StrokeProperty,
                (allSelected || someSelected) ? "AccentLight" : "Stroke");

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

            // Left area: icon + tag name + optional selection/usage count badge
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
            title.SetDynamicResource(Label.TextColorProperty,
                allSelected ? "AccentLight" : "TextPrimary");

            toggleGrid.Add(icon, 0, 0);
            toggleGrid.Add(title, 1, 0);

            if (_isGlobalTagManagerMode)
            {
                int usageCount = BookmarkService.Instance.Bookmarks.Count(b =>
                    b.Tags != null && b.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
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
                    Command = new Command(() =>
                    {
                        try
                        {
                            ToggleTag(tag);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"[BookmarksPage] Error in tag toggle: {ex.Message}");
                        }
                    })
                });
            }

            var editBtn = CreateTagActionButton("\uE3C9", "TextMuted", () => _ = EditTagAsync(tag));
            var deleteBtn = CreateTagActionButton("\uE872", "Warning", () => _ = DeleteTagAsync(tag));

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

    private async Task EditTagAsync(string tag)
    {
        string? newName = await DisplayPromptAsync("Edit Tag",
            $"Rename \"{tag}\" to:",
            "Save", "Cancel",
            initialValue: tag,
            maxLength: 20);

        if (string.IsNullOrWhiteSpace(newName))
            return;

        string trimmed = newName.Trim();
        if (string.Equals(trimmed, tag, StringComparison.Ordinal))
            return;

        BookmarkService.Instance.RenameTag(tag, trimmed);
        if (string.Equals(_filterTag, tag, StringComparison.OrdinalIgnoreCase))
            _filterTag = trimmed;
        RefreshTagSheetTargets();
        BuildTagSheetOptions();
        RefreshBookmarkMetadataAfterTagChange();
    }

    private async Task DeleteTagAsync(string tag)
    {
        bool confirm = await DisplayAlertAsync("Delete Tag",
            $"Delete \"{tag}\" from tags and remove it from all bookmarks?",
            "Delete", "Cancel");

        if (!confirm)
            return;

        BookmarkService.Instance.DeleteTag(tag);
        if (string.Equals(_filterTag, tag, StringComparison.OrdinalIgnoreCase))
            _filterTag = null;
        RefreshTagSheetTargets();
        BuildTagSheetOptions();
        RefreshBookmarkMetadataAfterTagChange();
    }

    private void RefreshBookmarkMetadataAfterTagChange()
    {
        _loadedMutationVersion = BookmarkService.Instance.MutationVersion;

        if (!string.IsNullOrEmpty(_searchQuery) || !string.IsNullOrEmpty(_filterTag))
        {
            BuildBookmarksList();
            return;
        }

        UpdateTagFilterSelectorUI();
        foreach (var entry in _allDisplayEntries)
        {
            if (entry is BookmarkRowEntry row)
                row.NotifyMetadataChanged();
        }
    }

    private void RefreshTagSheetTargets()
    {
        var targetUrls = _tagSheetBookmarks
            .Select(b => b.Url)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _tagSheetBookmarks = BookmarkService.Instance.Bookmarks
            .Where(b => targetUrls.Contains(b.Url))
            .ToList();
    }

    private void ToggleTag(string tag)
    {
        if (_tagSheetBookmarks.Count == 0)
            return;

        bool allSelected = _tagSheetBookmarks.All(b =>
            b.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
        var urls = _tagSheetBookmarks.Select(b => b.Url).ToList();

        if (allSelected)
            BookmarkService.Instance.RemoveTagFromBookmarks(urls, tag);
        else
            BookmarkService.Instance.AddTagToBookmarks(urls, tag);

        RefreshTagSheetTargets();
        BuildTagSheetOptions();
        RefreshBookmarkMetadataAfterTagChange();
    }

    private async Task ShowTagSheetAsync()
    {
        if (_isTagSheetOpen || (!_isGlobalTagManagerMode && _tagSheetBookmarks.Count == 0))
            return;

        _isTagSheetOpen = true;
        BuildTagSheetOptions();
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
        if (!_isTagSheetOpen)
            return;

        _isTagSheetOpen = false;
        _isGlobalTagManagerMode = false;
        await Task.WhenAll(
            TagSheet.FadeToAsync(0, 140, Easing.CubicIn),
            TagSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            TagSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        TagSheetOverlay.IsVisible = false;
        _tagSheetBookmarks.Clear();
    }

    private async void OnTagSheetOverlayTapped(object sender, TappedEventArgs e)
    {
        await HideTagSheetAsync();
    }

    private void OnTagSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnTagSheetCloseTapped(object sender, TappedEventArgs e)
    {
        await HideTagSheetAsync();
    }

    private void OnTagSheetClearAllTapped(object sender, TappedEventArgs e)
    {
        if (_tagSheetBookmarks.Count == 0)
            return;

        BookmarkService.Instance.ClearTagsForBookmarks(
            _tagSheetBookmarks.Select(b => b.Url).ToList());
        RefreshTagSheetTargets();
        BuildTagSheetOptions();
        RefreshBookmarkMetadataAfterTagChange();
    }

    private async void OnTagSheetAddCustomTapped(object sender, TappedEventArgs e)
    {
        if (!_isGlobalTagManagerMode && _tagSheetBookmarks.Count == 0)
            return;

        string? customTag = await DisplayPromptAsync("Add Tag",
            "Enter a custom tag:",
            "Add", "Cancel",
            maxLength: 20);

        if (string.IsNullOrWhiteSpace(customTag))
            return;

        string trimmed = customTag.Trim();
        BookmarkService.Instance.AddTagDefinition(trimmed);

        if (!_isGlobalTagManagerMode && _tagSheetBookmarks.Count > 0)
        {
            BookmarkService.Instance.AddTagToBookmarks(
                _tagSheetBookmarks.Select(b => b.Url).ToList(),
                trimmed);
            RefreshTagSheetTargets();
        }

        BuildTagSheetOptions();
        RefreshBookmarkMetadataAfterTagChange();
    }

    private async Task ShowRemoveBookmarkSheetAsync(BookmarkItem bookmark)
    {
        if (_isRemoveBookmarkSheetOpen)
            return;

        _isRemoveBookmarkSheetOpen = true;
        _removeBookmarkTarget = bookmark;
        RemoveBookmarkSheetSubtitle.Text = $"Remove \"{bookmark.Title}\" from bookmarks?";

        RemoveBookmarkSheetOverlay.IsVisible = true;
        RemoveBookmarkSheetOverlay.Opacity = 0;
        RemoveBookmarkSheet.Opacity = 0;
        RemoveBookmarkSheet.TranslationY = 28;

        await Task.WhenAll(
            RemoveBookmarkSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            RemoveBookmarkSheet.FadeToAsync(1, 180, Easing.CubicOut),
            RemoveBookmarkSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideRemoveBookmarkSheetAsync()
    {
        if (!_isRemoveBookmarkSheetOpen)
            return;

        _isRemoveBookmarkSheetOpen = false;
        await Task.WhenAll(
            RemoveBookmarkSheet.FadeToAsync(0, 140, Easing.CubicIn),
            RemoveBookmarkSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            RemoveBookmarkSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        RemoveBookmarkSheetOverlay.IsVisible = false;
        _removeBookmarkTarget = null;
    }

    private async void OnRemoveBookmarkSheetOverlayTapped(object sender, TappedEventArgs e)
    {
        await HideRemoveBookmarkSheetAsync();
    }

    private void OnRemoveBookmarkSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnRemoveBookmarkCancelTapped(object sender, TappedEventArgs e)
    {
        await HideRemoveBookmarkSheetAsync();
    }

    private async void OnRemoveBookmarkConfirmTapped(object sender, TappedEventArgs e)
    {
        if (_removeBookmarkTarget != null)
        {
            _selectedUrls.Remove(_removeBookmarkTarget.Url);
            BookmarkService.Instance.RemoveBookmark(_removeBookmarkTarget.Url);
            BuildFilterChips();
            BuildBookmarksList();
        }
        await HideRemoveBookmarkSheetAsync();
    }

    private void UpdateSheetBottomMargins()
    {
        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif

        TagSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        TagFilterPickerSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        RemoveBookmarkSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        CardActionSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        PageActionSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        SelectionActionBar.Margin = new Thickness(16, 0, 16, bottomInset);
    }

    // ── Tag Filter Picker Sheet (matches DownloadsPage CategoryPickerSheet) ───

    private void UpdateTagFilterSelectorUI()
    {
        var siteBookmarks = GetSiteFilteredBookmarks();
        int activeCount;

        if (string.IsNullOrEmpty(_filterTag))
        {
            TagFilterSelectorIcon.Text = "\uE893"; // label
            TagFilterSelectorText.Text = "All Tags";
            TagFilterSelectorBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
            activeCount = siteBookmarks.Count;
        }
        else if (string.Equals(_filterTag, UntaggedFilterKey, StringComparison.Ordinal))
        {
            TagFilterSelectorIcon.Text = "\uE893";
            TagFilterSelectorText.Text = "Untagged";
            TagFilterSelectorBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            activeCount = siteBookmarks.Count(b => b.Tags == null || b.Tags.Count == 0);
        }
        else
        {
            TagFilterSelectorIcon.Text = "\uE893";
            TagFilterSelectorText.Text = _filterTag;
            TagFilterSelectorBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            activeCount = siteBookmarks.Count(b =>
                b.Tags != null && b.Tags.Contains(_filterTag, StringComparer.OrdinalIgnoreCase));
        }

        TagFilterSelectorCount.Text = activeCount.ToString();
        TagFilterSelectorBadge.IsVisible = activeCount > 0 || !string.IsNullOrEmpty(_filterTag);
    }

    private void BuildTagFilterOptions()
    {
        TagFilterOptionsList.Clear();

        var siteBookmarks = GetSiteFilteredBookmarks();
        var allTags = BookmarkService.Instance.GetAllTags();

        // All Bookmarks row
        TagFilterOptionsList.Add(CreateTagFilterRow(
            label: "All Tags",
            iconGlyph: "\uE866",
            count: siteBookmarks.Count,
            tagValue: null,
            isActive: string.IsNullOrEmpty(_filterTag)));

        // Individual tag rows
        foreach (var tag in allTags)
        {
            int count = siteBookmarks.Count(b =>
                b.Tags != null && b.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
            bool isActive = string.Equals(_filterTag, tag, StringComparison.OrdinalIgnoreCase);

            TagFilterOptionsList.Add(CreateTagFilterRow(
                label: tag,
                iconGlyph: "\uE893",
                count: count,
                tagValue: tag,
                isActive: isActive));
        }

        // Untagged row
        int untaggedCount = siteBookmarks.Count(b => b.Tags == null || b.Tags.Count == 0);
        TagFilterOptionsList.Add(CreateTagFilterRow(
            label: "Untagged",
            iconGlyph: "\uE892",
            count: untaggedCount,
            tagValue: UntaggedFilterKey,
            isActive: string.Equals(_filterTag, UntaggedFilterKey, StringComparison.Ordinal)));
    }

    private Border CreateTagFilterRow(
        string label,
        string iconGlyph,
        int count,
        string? tagValue,
        bool isActive)
    {
        var icon = new Label
        {
            Text = iconGlyph,
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
        };
        icon.SetDynamicResource(Label.TextColorProperty, isActive ? "AccentLight" : "TextSecondary");

        var title = new Label
        {
            Text = label,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            VerticalOptions = LayoutOptions.Center,
        };
        title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var countLabel = new Label
        {
            Text = count.ToString(),
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
        };
        countLabel.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        var badge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            Padding = new Thickness(6, 2),
            VerticalOptions = LayoutOptions.Center,
            Content = countLabel,
        };
        badge.SetDynamicResource(Border.BackgroundColorProperty, "Stroke");

        var check = new Label
        {
            Text = "\uE876",
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
            IsVisible = isActive,
        };
        check.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var rowGrid = new Grid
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
        rowGrid.Add(icon, 0, 0);
        rowGrid.Add(title, 1, 0);
        rowGrid.Add(badge, 2, 0);
        rowGrid.Add(check, 3, 0);

        var row = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(14, 10),
            Content = rowGrid,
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
                    BuildBookmarksList();
                }
            })
        });

        return row;
    }

    private void OnTagFilterSelectorTapped(object sender, TappedEventArgs e)
        => _ = ShowTagFilterPickerAsync();

    private async Task ShowTagFilterPickerAsync()
    {
        if (_isTagFilterPickerOpen)
            return;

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
        if (!_isTagFilterPickerOpen)
            return;

        _isTagFilterPickerOpen = false;
        await Task.WhenAll(
            TagFilterPickerSheet.FadeToAsync(0, 140, Easing.CubicIn),
            TagFilterPickerSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            TagFilterPickerOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        TagFilterPickerOverlay.IsVisible = false;
    }

    private async void OnTagFilterPickerOverlayTapped(object sender, TappedEventArgs e)
        => await HideTagFilterPickerAsync();

    private void OnTagFilterPickerSheetTapped(object sender, TappedEventArgs e)
    {
        // Swallow tap so overlay handler does not close it.
    }

    private async void OnTagFilterPickerCloseTapped(object sender, TappedEventArgs e)
        => await HideTagFilterPickerAsync();

    // ── Card action sheet ─────────────────────────────────────────────────────

    private async Task ShowCardActionSheetAsync(BookmarkItem bookmark)
    {
        if (_isCardActionSheetOpen) return;
        _isCardActionSheetOpen = true;
        _cardActionTarget = bookmark;

        CardActionSheetTitle.Text = bookmark.Title;

        CardActionSheetOverlay.IsVisible = true;
        CardActionSheetOverlay.Opacity = 0;
        CardActionSheet.Opacity = 0;
        CardActionSheet.TranslationY = 28;

        await Task.WhenAll(
            CardActionSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            CardActionSheet.FadeToAsync(1, 180, Easing.CubicOut),
            CardActionSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideCardActionSheetAsync()
    {
        if (!_isCardActionSheetOpen) return;
        _isCardActionSheetOpen = false;
        await Task.WhenAll(
            CardActionSheet.FadeToAsync(0, 140, Easing.CubicIn),
            CardActionSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            CardActionSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        CardActionSheetOverlay.IsVisible = false;
        _cardActionTarget = null;
    }

    private async void OnCardActionSheetOverlayTapped(object sender, TappedEventArgs e)
        => await HideCardActionSheetAsync();

    private void OnCardActionSheetTapped(object sender, TappedEventArgs e) { /* swallow */ }

    private async void OnCardActionSheetCloseTapped(object sender, TappedEventArgs e)
        => await HideCardActionSheetAsync();

    private async void OnCardActionDownloadTapped(object sender, TappedEventArgs e)
    {
        var target = _cardActionTarget;
        await HideCardActionSheetAsync();
        if (target != null) await DownloadBookmarkAsync(target);
    }

    private async void OnCardActionFetchTapped(object sender, TappedEventArgs e)
    {
        var target = _cardActionTarget;
        await HideCardActionSheetAsync();
        if (target == null) return;
        MainPage.Instance?.FillUrlFromWebView(target.Url);
        await Shell.Current.GoToAsync("//MainPage", animate: false);
    }

    private async void OnCardActionTagTapped(object sender, TappedEventArgs e)
    {
        var target = _cardActionTarget;
        await HideCardActionSheetAsync();
        if (target != null) await ShowTagDialogAsync(target);
    }

    private async void OnCardActionRemoveTapped(object sender, TappedEventArgs e)
    {
        var target = _cardActionTarget;
        await HideCardActionSheetAsync();
        if (target != null) await ShowRemoveBookmarkSheetAsync(target);
    }
}

