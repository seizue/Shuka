using Shuka.Android.Behaviors;
using Shuka.Android.Controls;
using Shuka.Android.Platforms.Android;
using Shuka.Android.Services;
using Shuka.Core;

namespace Shuka.Android.Pages;

public partial class MainPage : ContentPage
{
    public static MainPage? Instance { get; private set; }

    /// <summary>Outcome of the first-launch file-access prompt.</summary>
    public enum FileAccessChoice
    {
        /// <summary>Open the SAF folder picker (no storage permission required).</summary>
        ChooseFolder,
        /// <summary>Send the user to the All Files Access system settings page.</summary>
        OpenSettings,
        /// <summary>Dismiss and continue without choosing.</summary>
        Skip,
    }

    private TaskCompletionSource<FileAccessChoice>? _fileAccessSheetTcs;
    private readonly DiscoverService _discoverService;
    private readonly DiscoverSourcesController _sourcesController;
    private readonly DiscoverSearchController _searchController;
    private bool _discoverBuilt;
    private bool _discoverPanelLoaded;
    private bool _fileAccessSheetLoaded;
    private bool _sourceSelectModalLoaded;
    private bool _sourcesDirty = true;
    private bool _tabInitialized;
    private bool _firstFrameSignaled;
    private bool _suppressDraftWrites;
    private int _panelAnimGeneration;
    private double _lastDiscoverBottomInset = -1;

    // Lazy-inflated DiscoverPanel controls
    private Grid DiscoverPanel = null!;
    private Entry GlobalSearchEntry = null!;
    private Label GlobalSearchClearBtn = null!;
    private Border ChipGlobal = null!;
    private Border ChipSelected = null!;
    private Label ChipSelectedLabel = null!;
    private Border ChipPinned = null!;
    private ScrollView DiscoverSourceScrollView = null!;
    private VerticalStackLayout DiscoverSourceList = null!;
    private Grid SearchResultsView = null!;
    private Border JjwxcBackBanner = null!;
    private Label JjwxcBackBannerLabel = null!;
    private Label SearchResultsLabel = null!;
    private CollectionView SearchResultsCollectionView = null!;
    private BoxView SearchResultsFooterSpacer = null!;
    private ScrollView SearchProgressScrollView = null!;
    private Label SearchProgressHeader = null!;
    private ActivityIndicator SearchProgressSpinner = null!;
    private VerticalStackLayout SearchProgressList = null!;
    private Border DiscoverQueuedBanner = null!;
    private Label DiscoverQueuedBannerTitle = null!;
    private Label DiscoverQueuedBannerSub = null!;

    // Lazy-inflated FileAccessSheetOverlay controls
    private Grid FileAccessSheetOverlay = null!;
    private Border FileAccessSheet = null!;

    // Lazy-inflated SourceSelectModal controls
    private Grid SourceSelectModal = null!;
    private Border SourceSelectBottomSheet = null!;
    private VerticalStackLayout SourceSelectOptionsContainer = null!;
    private Label SourceSelectAllLabel = null!;
    private Border SourceSelectApplyBtn = null!;
    private Label SourceSelectApplyLabel = null!;

    private CancellationTokenSource? _discoverQueuedCts;

    internal DiscoverSearchScope CurrentSearchScope => _searchController.CurrentScope;
    internal string? SelectedDiscoverSourceName => _sourcesController.SelectedSource?.SiteName;
    internal string SelectedDiscoverSourcesSummary => _sourcesController.GetSelectedChipSummary();
    internal bool IsOnlySelectedDiscoverSource(string siteName)
        => _sourcesController.SelectedSources.Count == 1 &&
           string.Equals(_sourcesController.SelectedSources[0].SiteName, siteName, StringComparison.OrdinalIgnoreCase);

    // Internal UI accessors for DiscoverSourcesController & DiscoverSearchController
    internal VerticalStackLayout UiDiscoverSourceList => DiscoverSourceList;
    internal ScrollView UiDiscoverSourceScrollView => DiscoverSourceScrollView;
    internal ScrollView UiSearchProgressScrollView => SearchProgressScrollView;
    internal ActivityIndicator UiSearchProgressSpinner => SearchProgressSpinner;
    internal Label UiSearchProgressHeader => SearchProgressHeader;
    internal VerticalStackLayout UiSearchProgressList => SearchProgressList;
    internal Grid UiSearchResultsView => SearchResultsView;
    internal Label UiSearchResultsLabel => SearchResultsLabel;
    internal CollectionView UiSearchResultsCollectionView => SearchResultsCollectionView;
    internal Entry UiGlobalSearchEntry => GlobalSearchEntry;
    internal Border UiChipGlobal => ChipGlobal;
    internal Border UiChipSelected => ChipSelected;
    internal Label UiChipSelectedLabel => ChipSelectedLabel;
    internal Border UiChipPinned => ChipPinned;
    internal Border UiJjwxcBackBanner => JjwxcBackBanner;
    internal Label UiJjwxcBackBannerLabel => JjwxcBackBannerLabel;
    internal Grid UiSourceSelectModal => SourceSelectModal;
    internal Border UiSourceSelectBottomSheet => SourceSelectBottomSheet;
    internal VerticalStackLayout UiSourceSelectOptionsContainer => SourceSelectOptionsContainer;
    internal Label UiSourceSelectAllLabel => SourceSelectAllLabel;
    internal Border UiSourceSelectApplyBtn => SourceSelectApplyBtn;
    internal Label UiSourceSelectApplyLabel => SourceSelectApplyLabel;

    public MainPage()
    {
        InitializeComponent();
        Instance = this;
        _discoverService = new DiscoverService(new Platform.WebViewCloudflareBypass());
        _sourcesController = new DiscoverSourcesController(this);
        _searchController = new DiscoverSearchController(this, _discoverService, _sourcesController);

        UpdateBookmarksBadge();

        WireEntryHandlers();
        SetActiveTab(download: true);
    }

    private void EnsureDiscoverPanel()
    {
        if (_discoverPanelLoaded) return;
        _discoverPanelLoaded = true;

        var panel = (Grid)((DataTemplate)Resources["DiscoverPanelTemplate"]).CreateContent();
        DiscoverPanel = panel;
        GlobalSearchEntry = (Entry)panel.FindByName("GlobalSearchEntry");
        GlobalSearchClearBtn = (Label)panel.FindByName("GlobalSearchClearBtn");
        ChipGlobal = (Border)panel.FindByName("ChipGlobal");
        ChipSelected = (Border)panel.FindByName("ChipSelected");
        ChipSelectedLabel = (Label)panel.FindByName("ChipSelectedLabel");
        ChipPinned = (Border)panel.FindByName("ChipPinned");
        DiscoverSourceScrollView = (ScrollView)panel.FindByName("DiscoverSourceScrollView");
        DiscoverSourceList = (VerticalStackLayout)panel.FindByName("DiscoverSourceList");
        SearchResultsView = (Grid)panel.FindByName("SearchResultsView");
        JjwxcBackBanner = (Border)panel.FindByName("JjwxcBackBanner");
        JjwxcBackBannerLabel = (Label)panel.FindByName("JjwxcBackBannerLabel");
        SearchResultsLabel = (Label)panel.FindByName("SearchResultsLabel");
        SearchResultsCollectionView = (CollectionView)panel.FindByName("SearchResultsCollectionView");
        SearchResultsFooterSpacer = (BoxView)panel.FindByName("SearchResultsFooterSpacer");
        SearchProgressScrollView = (ScrollView)panel.FindByName("SearchProgressScrollView");
        SearchProgressHeader = (Label)panel.FindByName("SearchProgressHeader");
        SearchProgressSpinner = (ActivityIndicator)panel.FindByName("SearchProgressSpinner");
        SearchProgressList = (VerticalStackLayout)panel.FindByName("SearchProgressList");
        DiscoverQueuedBanner = (Border)panel.FindByName("DiscoverQueuedBanner");
        DiscoverQueuedBannerTitle = (Label)panel.FindByName("DiscoverQueuedBannerTitle");
        DiscoverQueuedBannerSub = (Label)panel.FindByName("DiscoverQueuedBannerSub");

        GlobalSearchEntry.TextChanged += (_, e) =>
            GlobalSearchClearBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);

        BodyGrid.Children.Add(panel);
        _searchController.AttachDiscoverPanel();
        UpdateDiscoverBottomInset();
    }

    private void EnsureFileAccessSheet()
    {
        if (_fileAccessSheetLoaded) return;
        _fileAccessSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["FileAccessSheetTemplate"]).CreateContent();
        FileAccessSheetOverlay = overlay;
        FileAccessSheet = (Border)overlay.FindByName("FileAccessSheet");
        RootGrid.Children.Add(overlay);
    }

    internal void EnsureSourceSelectModal()
    {
        if (_sourceSelectModalLoaded) return;
        _sourceSelectModalLoaded = true;

        var modal = (Grid)((DataTemplate)Resources["SourceSelectModalTemplate"]).CreateContent();
        SourceSelectModal = modal;
        SourceSelectBottomSheet = (Border)modal.FindByName("SourceSelectBottomSheet");
        SourceSelectOptionsContainer = (VerticalStackLayout)modal.FindByName("SourceSelectOptionsContainer");
        SourceSelectAllLabel = (Label)modal.FindByName("SourceSelectAllLabel");
        SourceSelectApplyBtn = (Border)modal.FindByName("SourceSelectApplyBtn");
        SourceSelectApplyLabel = (Label)modal.FindByName("SourceSelectApplyLabel");
        RootGrid.Children.Add(modal);
    }

    private void WireEntryHandlers()
    {
        UrlEntry.TextChanged += (_, e) =>
        {
            UrlClearBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);
            if (string.IsNullOrEmpty(e.NewTextValue))
                PreviewInfoCard.IsVisible = false;

            if (!string.IsNullOrEmpty(e.NewTextValue) &&
                BookService.IsEnglishOnlySource(e.NewTextValue))
            {
                TranslateSwitch.IsToggled = false;
                UpdateTranslateOptionUi(false);
            }

            if (!_suppressDraftWrites)
                Preferences.Default.Set("draft_url", e.NewTextValue ?? "");
        };

        CoverEntry.TextChanged += (_, e) =>
        {
            CoverClearBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);
            if (!_suppressDraftWrites)
                Preferences.Default.Set("draft_cover", e.NewTextValue ?? "");
        };

        ChaptersEntry.TextChanged += (_, e) =>
        {
            if (!_suppressDraftWrites)
                Preferences.Default.Set("draft_chapters", e.NewTextValue ?? "0");
        };
    }

    private void OnBookmarksChanged(object? sender, EventArgs e)
        => MainThread.BeginInvokeOnMainThread(UpdateBookmarksBadge);

    private void UpdateBookmarksBadge()
    {
        int count = BookmarkService.Instance.Bookmarks.Count;
        BookmarksBadge.Opacity = count > 0 ? 1 : 0;
        if (count > 0)
            BookmarksBadgeLabel.Text = count.ToString();
    }

    private void OnSourceStatusUpdated(object? sender, EventArgs e)
    {
        if (_discoverPanelLoaded && _discoverBuilt && DiscoverPanel.IsVisible)
            _sourcesController.RebuildSourceList();
        else
            _sourcesDirty = true;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Re-subscribe only while visible: the services are process-scoped singletons, so a
        // constructor subscription would pin this page — and every page created by a
        // recreated AppShell (Activity recreation) — for the app's lifetime.
        SourceStatusService.Instance.StatusUpdated -= OnSourceStatusUpdated;
        SourceStatusService.Instance.StatusUpdated += OnSourceStatusUpdated;
        BookmarkService.Instance.BookmarksChanged -= OnBookmarksChanged;
        BookmarkService.Instance.BookmarksChanged += OnBookmarksChanged;
        MainActivity.Instance?.SetTabBarVisible(true);
        TabTransition.Prepare(RootGrid, myTabIndex: 0);

        _suppressDraftWrites = true;
        try
        {
            string savedUrl = Preferences.Default.Get("draft_url", "");
            string savedCover = Preferences.Default.Get("draft_cover", "");
            string savedChapters = Preferences.Default.Get("draft_chapters", "0");

            if (!string.IsNullOrEmpty(savedUrl) && string.IsNullOrEmpty(UrlEntry.Text))
                UrlEntry.Text = savedUrl;
            if (!string.IsNullOrEmpty(savedCover) && string.IsNullOrEmpty(CoverEntry.Text))
                CoverEntry.Text = savedCover;
            if (ChaptersEntry.Text == "0" || string.IsNullOrEmpty(ChaptersEntry.Text))
                ChaptersEntry.Text = savedChapters;

            bool translate = Preferences.Default.Get("translate_to_english_enabled", true);
            if (TranslateSwitch.IsToggled != translate)
                TranslateSwitch.IsToggled = translate;
            UpdateTranslateOptionUi(translate);

            SetActiveTab(DownloadPanel.IsVisible);
            UpdateBookmarksBadge();
            if (_discoverPanelLoaded)
                UpdateDiscoverBottomInset();
            RefreshDiscoverSourcesState();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainPage] OnAppearing setup error: {ex.Message}");
        }
        finally
        {
            _suppressDraftWrites = false;
        }

        await TabTransition.SlideInAsync(RootGrid);

        if (!_firstFrameSignaled)
        {
            _firstFrameSignaled = true;
#if ANDROID
            if (RootGrid.Handler?.PlatformView is global::Android.Views.View rootPv)
                rootPv.PostOnAnimation(new Java.Lang.Runnable(AppShell.NotifyMainPageFirstFrame));
            else
                AppShell.NotifyMainPageFirstFrame();
#else
            AppShell.NotifyMainPageFirstFrame();
#endif
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            SourceStatusService.Instance.RefreshChecks();
        });
    }

    internal void PrewarmDiscover()
    {
        if (Handler == null || !DownloadPanel.IsVisible)
            return;

        if (!_discoverBuilt || _sourcesDirty)
            EnsureDiscoverBuilt();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width > 0) _searchController.UpdatePageWidth(width);
        UpdateDiscoverBottomInset();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        var prev = Interlocked.Exchange(ref _discoverQueuedCts, null);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        TabTransition.PrepareForTabLeave(myTabIndex: 0, RootGrid);
        SourceStatusService.Instance.StatusUpdated -= OnSourceStatusUpdated;
        BookmarkService.Instance.BookmarksChanged -= OnBookmarksChanged;
        Preferences.Default.Set("draft_url", UrlEntry.Text ?? "");
        Preferences.Default.Set("draft_cover", CoverEntry.Text ?? "");
        Preferences.Default.Set("draft_chapters", ChaptersEntry.Text ?? "0");
    }

    // ── Top tab switching ────────────────────────────────────────────────────

    private void EnsureDiscoverBuilt()
    {
        EnsureDiscoverPanel();
        if (_discoverBuilt && !_sourcesDirty)
            return;

        _discoverBuilt = true;
        _sourcesDirty = false;
        _sourcesController.RebuildSourceList();
    }

    private void OnTabDownloadTapped(object sender, TappedEventArgs e) => SetActiveTab(download: true);

    private void OnTabDiscoverTapped(object sender, TappedEventArgs e)
    {
        // Build before starting the panel slide so layout work never stalls the animation mid-flight.
        EnsureDiscoverBuilt();
        SetActiveTab(download: false);
    }

    private async void OnAllBookmarksTapped(object sender, TappedEventArgs e)
    {
        try
        {
            var nav = Shell.Current?.Navigation;
            if (nav == null || nav.NavigationStack?.LastOrDefault() is BookmarksPage)
                return;

            // Fire the tap feedback concurrently: awaiting it here delayed the
            // navigation by ~180ms before the page even started building.
            _ = AnimateBookmarksIconPressAsync();
            await nav.PushAsync(new BookmarksPage(filterSiteName: null));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainPage] AllBookmarks tap error: {ex.Message}");
        }
    }

    private async Task AnimateBookmarksIconPressAsync()
    {
        try
        {
            await AllBookmarksBtn.ScaleToAsync(0.85, 70, Easing.CubicOut);
            await AllBookmarksBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);
        }
        catch
        {
            // Ignore animation failures (e.g. view detached mid-animation).
        }
    }

    private void SetActiveTab(bool download)
    {
        if (!download)
            EnsureDiscoverPanel();

        bool wasOnDownload = DownloadPanel.IsVisible;
        bool switched = _tabInitialized && wasOnDownload != download;

        DownloadPanel.IsVisible = download;
        if (_discoverPanelLoaded)
            DiscoverPanel.IsVisible = !download;
        if (!download)
            UpdateDiscoverBottomInset();

        Color accent = (Color)(Application.Current!.Resources["AccentLight"]);
        Color textPrimary = (Color)(Application.Current!.Resources["TextPrimary"]);
        Color textMuted = (Color)(Application.Current!.Resources["TextMuted"]);

        TabDownloadLabel.TextColor = download ? textPrimary : textMuted;
        TabDownloadBar.Color = download ? accent : Colors.Transparent;
        TabDiscoverLabel.TextColor = download ? textMuted : textPrimary;
        TabDiscoverBar.Color = download ? Colors.Transparent : accent;

        if (switched)
            _ = AnimatePanelSwitchAsync(download);
        else
            _tabInitialized = true;
    }

    /// <summary>
    /// Slides the incoming Download/Discover panel in so the in-page tab switch matches the
    /// sliding transitions used between the bottom-nav tabs instead of snapping instantly.
    /// </summary>
    private async Task AnimatePanelSwitchAsync(bool download)
    {
        var incoming = download ? (View)DownloadPanel : DiscoverPanel;
        var outgoing = download ? (View)DiscoverPanel : DownloadPanel;
        int gen = ++_panelAnimGeneration;

        CancelPanelAnimator(outgoing);
        CancelPanelAnimator(incoming);
        outgoing.Opacity = 1.0;
        outgoing.TranslationX = 0;

        // Download sits to the left of Discover, so the incoming panel travels in from its side.
        double travel = 36;
        try
        {
            var info = DeviceDisplay.Current.MainDisplayInfo;
            double widthDp = info.Width / info.Density;
            travel = Math.Clamp(widthDp * 0.10, 28, 52);
        }
        catch { }

        double from = download ? -travel : travel;

        try
        {
            incoming.Opacity = 0;
            incoming.TranslationX = from;

#if ANDROID
            if (incoming.Handler?.PlatformView is global::Android.Views.View pv)
            {
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pv.Post(() =>
                {
                    if (_panelAnimGeneration != gen)
                    {
                        tcs.TrySetResult();
                        return;
                    }

                    try
                    {
                        pv.Animate()?.Cancel();
                        pv.Alpha = 0.55f;

                        var anim = pv.Animate();
                        if (anim == null)
                        {
                            tcs.TrySetResult();
                            return;
                        }

                        anim.TranslationX(0f)
                            .Alpha(1f)
                            .SetDuration(TabTransition.SlideDurationMs)
                            .SetInterpolator(new global::Android.Views.Animations.DecelerateInterpolator(1.25f))
                            .WithEndAction(new Java.Lang.Runnable(() =>
                            {
                                if (_panelAnimGeneration == gen)
                                {
                                    incoming.Opacity = 1.0;
                                    incoming.TranslationX = 0;
                                }
                                tcs.TrySetResult();
                            }))
                            .Start();
                    }
                    catch
                    {
                        tcs.TrySetResult();
                    }
                });

                var completed = await Task.WhenAny(tcs.Task, Task.Delay((int)TabTransition.SlideDurationMs + 150));
                if (completed != tcs.Task)
                    tcs.TrySetResult();
                return;
            }
#endif

            incoming.Opacity = 0.4;
            await Task.WhenAll(
                incoming.TranslateToAsync(0, 0, TabTransition.SlideDurationMs, Easing.CubicOut),
                incoming.FadeToAsync(1.0, TabTransition.SlideDurationMs, Easing.CubicOut));
        }
        catch
        {
            // Ignore animation failures (e.g. view detached mid-slide).
        }
        finally
        {
            if (_panelAnimGeneration == gen)
            {
                incoming.Opacity = 1.0;
                incoming.TranslationX = 0;
            }
        }
    }

    private static void CancelPanelAnimator(View view)
    {
        view.CancelAnimations();
#if ANDROID
        if (view.Handler?.PlatformView is global::Android.Views.View pv)
        {
            try { pv.Animate()?.SetListener(null)?.Cancel(); } catch { }
        }
#endif
    }

    private void UpdateDiscoverBottomInset()
    {
        if (!_discoverPanelLoaded)
            return;

        double bottomInset = 40;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(8));
#endif
        if (Math.Abs(_lastDiscoverBottomInset - bottomInset) < 0.1)
            return;

        _lastDiscoverBottomInset = bottomInset;
        var sourcePad = DiscoverSourceList.Padding;
        DiscoverSourceList.Padding = new Thickness(sourcePad.Left, sourcePad.Top, sourcePad.Right, bottomInset);

        SearchResultsFooterSpacer.HeightRequest = bottomInset;
        DiscoverQueuedBanner.Margin = new Thickness(16, 0, 16, bottomInset);
    }

    /// <summary>
    /// Called by <see cref="WebBrowsePage"/> / <see cref="ShukaQuestPage"/> when the user taps Fetch.
    /// Switches to the Download tab and pre-fills the URL entry.
    /// </summary>
    public void FillUrlFromWebView(string url)
    {
        SetActiveTab(download: true);
        UrlEntry.Text = url;
        _ = DownloadPanel.ScrollToAsync(0, 0, false);
    }

    internal void RefreshDiscoverSourcesState()
    {
        _sourcesController.EnsureValidSelectedSource();
        if (_discoverPanelLoaded)
            _searchController.UpdateScopeUi();

        if (_discoverPanelLoaded && _discoverBuilt && DiscoverPanel.IsVisible)
            _sourcesController.RebuildSourceList();
        else
            _sourcesDirty = true;
    }

    internal async Task SearchDiscoverFromDetailAsync(string query, DiscoverSearchScope scope)
    {
        if (string.IsNullOrWhiteSpace(query)) return;

        EnsureDiscoverBuilt();
        SetActiveTab(download: false);

        await _searchController.SearchFromExternalAsync(query, scope);
    }

    // ── Discover search forwarding ───────────────────────────────────────────

    private async void OnGlobalSearchCompleted(object sender, EventArgs e)
    {
        string query = GlobalSearchEntry.Text?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(query))
            await _searchController.RunGlobalSearchAsync(query);
    }

    private void OnGlobalSearchClearTapped(object sender, TappedEventArgs e)
    {
        GlobalSearchEntry.Text = "";
        GlobalSearchClearBtn.IsVisible = false;
        _searchController.CancelPendingSearch();
        _searchController.ShowSourceList();
    }

    private async void OnBrowserIconTapped(object sender, TappedEventArgs e)
    {
        try
        {
            var nav = Shell.Current?.Navigation;
            if (nav == null || nav.NavigationStack?.LastOrDefault() is ShukaQuestPage)
                return;

            var page = new ShukaQuestPage("https://www.google.com") { OnUrlFetched = FillUrlFromWebView };
            await nav.PushAsync(page);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[MainPage] Browser icon tap error: {ex.Message}");
        }
    }

    private async void OnChipGlobalTapped(object sender, EventArgs e)
        => await _searchController.SetScopeAsync(DiscoverSearchScope.Global);

    private async void OnChipSelectedTapped(object sender, EventArgs e)
        => await _searchController.SetScopeAsync(DiscoverSearchScope.SelectedSource);

    private async void OnChipPinnedTapped(object sender, EventArgs e)
        => await _searchController.SetScopeAsync(DiscoverSearchScope.PinnedSources);

    private void OnJjwxcBackBannerTapped(object sender, TappedEventArgs e)
        => _searchController.ReturnToJjwxcResults();

    private async void OnSourceSelectModalBackgroundTapped(object sender, TappedEventArgs e)
        => await _sourcesController.CloseSourceSelectModalAsync();

    private async void OnCloseSourceSelectModalTapped(object sender, TappedEventArgs e)
        => await _sourcesController.CloseSourceSelectModalAsync();

    private void OnSourceSelectAllTapped(object sender, TappedEventArgs e)
        => _sourcesController.SelectAllPendingSources();

    private void OnSourceSelectClearTapped(object sender, TappedEventArgs e)
        => _sourcesController.ClearPendingSources();

    private async void OnSourceSelectApplyTapped(object sender, TappedEventArgs e)
        => await _sourcesController.ApplyPendingSourceSelectionAsync();

    // ── Download tab handlers ────────────────────────────────────────────────

    private async void OnUrlPreviewTapped(object sender, TappedEventArgs e)
    {
        await AnimateButtonPress(UrlPreviewBtn);

        string url = UrlEntry.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url))
        {
            await DisplayAlertAsync("Missing URL", "Please enter a novel URL first.", "OK");
            return;
        }

        PreviewInfoCard.IsVisible = true;
        PreviewTitle.Text = "Loading...";
        PreviewAuthor.Text = "";
        PreviewChapters.Text = "";

        try
        {
            using var service = new BookService(new Platform.WebViewCloudflareBypass(interactiveOnChallenge: true));
            var book = await Task.Run(() => service.GatherBookInfo(url, 0, null, _ => { }, CancellationToken.None, 0));

            MainThread.BeginInvokeOnMainThread(() =>
            {
                PreviewTitle.Text = book.TitleEn ?? book.Title;
                PreviewAuthor.Text = $"by {book.AuthorEn ?? book.Author}";
                PreviewChapters.Text = $"{book.Total} Chapters Available";

                PreviewInfoCard.Opacity = 0;
                PreviewInfoCard.TranslationY = -10;
                _ = Task.WhenAll(
                    PreviewInfoCard.FadeToAsync(1.0, 250, Easing.CubicOut),
                    PreviewInfoCard.TranslateToAsync(0, 0, 250, Easing.CubicOut));
            });
        }
        catch (Exception ex)
        {
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                PreviewInfoCard.IsVisible = false;
                await DisplayAlertAsync("Preview Failed", $"Could not fetch novel information:\n{ex.Message}", "OK");
            });
        }
    }

    private async void OnDownloadClicked(object sender, TappedEventArgs e)
    {
        await AnimateButtonPress(DownloadBtn);

        string url = UrlEntry.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(url))
        {
            await DisplayAlertAsync("Missing URL", "Please enter a novel URL.", "OK");
            return;
        }

        int chapters = 0, chapterFrom = 0;
        string chapText = ChaptersEntry.Text?.Trim() ?? "0";
        if (chapText.Contains('-'))
        {
            var parts = chapText.Split('-');
            if (parts.Length == 2 &&
                int.TryParse(parts[0].Trim(), out int from) &&
                int.TryParse(parts[1].Trim(), out int to) &&
                from >= 1 && to >= from)
            {
                chapterFrom = from;
                chapters = to - from + 1;
            }
            else
            {
                await DisplayAlertAsync("Invalid Range", "Use format: 100-200 (from chapter 100 to 200)", "OK");
                return;
            }
        }
        else
        {
            chapters = int.TryParse(chapText, out int n) ? n : 0;
        }

        string? coverUrl = string.IsNullOrWhiteSpace(CoverEntry.Text) ? null : CoverEntry.Text.Trim();

        UrlEntry.IsEnabled = CoverEntry.IsEnabled = ChaptersEntry.IsEnabled = false;
        await Task.Delay(50);
        UrlEntry.IsEnabled = CoverEntry.IsEnabled = ChaptersEntry.IsEnabled = true;

        bool translate = TranslateSwitch.IsToggled;
        var existing = DownloadManager.Instance.FindExisting(url, chapters, chapterFrom, translate);
        bool forceRebuild = false;
        if (existing != null)
        {
            if (!await HandleDuplicate(existing)) return;
            forceRebuild = true;
        }
        else
        {
            var historyEntry = HistoryService.Instance.FindMatching(url, chapters, chapterFrom, translate);
            bool historyAccessible = historyEntry != null &&
                await Task.Run(() => EpubOpener.IsAccessible(historyEntry.EpubPath));
            if (historyEntry != null && historyAccessible)
            {
                var tempItem = new DownloadItem
                {
                    Url = url,
                    Title = historyEntry.Title,
                    Chapters = historyEntry.ChapterLimit,
                    ChapterFrom = historyEntry.ChapterFrom,
                    Translate = historyEntry.Translate,
                    Status = DownloadStatus.Completed,
                    EpubPath = historyEntry.EpubPath
                };
                if (!await HandleDuplicate(tempItem)) return;
                forceRebuild = true;
            }
        }

        DownloadManager.Instance.Enqueue(url, chapters, coverUrl, chapterFrom, translate, forceRebuild);
        Preferences.Default.Remove("draft_url");
        Preferences.Default.Remove("draft_cover");
        Preferences.Default.Set("draft_chapters", "0");
        await AnimateClearInputs();
        await ShowQueuedBanner();
    }

    private static async Task AnimateButtonPress(Border button)
    {
        await button.ScaleToAsync(0.95, 80, Easing.CubicOut);
        await button.ScaleToAsync(1.0, 80, Easing.SpringOut);
    }

    private async Task AnimateClearInputs()
    {
        var entries = new[] { UrlEntry, CoverEntry, ChaptersEntry };
        await Task.WhenAll(entries.Select(e => e.FadeToAsync(0.5, 150)));
        UrlEntry.Text = "";
        CoverEntry.Text = "";
        ChaptersEntry.Text = "0";
        await Task.WhenAll(entries.Select(e => e.FadeToAsync(1.0, 150)));
    }

    internal Task ShowQueuedBannerPublic(string? title = null, string? subtitle = null)
    {
        if (_discoverPanelLoaded && DiscoverPanel.IsVisible)
            return ShowDiscoverQueuedBannerAsync(title, subtitle);

        return ShowQueuedBanner();
    }

    private async Task ShowDiscoverQueuedBannerAsync(string? title, string? subtitle)
    {
        var prev = Interlocked.Exchange(ref _discoverQueuedCts, null);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        var cts = new CancellationTokenSource();
        _discoverQueuedCts = cts;

        try
        {
            DiscoverQueuedBanner.CancelAnimations();
            DiscoverQueuedBannerTitle.Text = string.IsNullOrWhiteSpace(title) ? "Download started!" : title;
            DiscoverQueuedBannerSub.Text = string.IsNullOrWhiteSpace(subtitle)
                ? "Tap to view in Downloads"
                : subtitle;
            DiscoverQueuedBanner.Opacity = 0;
            DiscoverQueuedBanner.TranslationY = 20;
            DiscoverQueuedBanner.IsVisible = true;

            await Task.WhenAll(
                DiscoverQueuedBanner.FadeToAsync(1.0, 220, Easing.CubicOut),
                DiscoverQueuedBanner.TranslateToAsync(0, 0, 220, Easing.CubicOut));

            await Task.Delay(3000, cts.Token);

            if (cts.IsCancellationRequested) return;

            await Task.WhenAll(
                DiscoverQueuedBanner.FadeToAsync(0, 220, Easing.CubicIn),
                DiscoverQueuedBanner.TranslateToAsync(0, 20, 220, Easing.CubicIn));

            if (!cts.IsCancellationRequested)
                DiscoverQueuedBanner.IsVisible = false;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (Interlocked.CompareExchange(ref _discoverQueuedCts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private async void OnDiscoverQueuedBannerTapped(object sender, TappedEventArgs e)
    {
        var prev = Interlocked.Exchange(ref _discoverQueuedCts, null);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        DiscoverQueuedBanner.CancelAnimations();
        DiscoverQueuedBanner.IsVisible = false;
        await Shell.Current.GoToAsync("//DownloadsPage", animate: false);
    }

    private async Task ShowQueuedBanner()
    {
        QueuedBanner.Opacity = 0;
        QueuedBanner.TranslationY = -20;
        QueuedBanner.IsVisible = true;
        await Task.WhenAll(
            QueuedBanner.FadeToAsync(1.0, 300, Easing.CubicOut),
            QueuedBanner.TranslateToAsync(0, 0, 300, Easing.CubicOut));
        await Task.Delay(3000);
        await Task.WhenAll(
            QueuedBanner.FadeToAsync(0, 300, Easing.CubicIn),
            QueuedBanner.TranslateToAsync(0, -20, 300, Easing.CubicIn));
        QueuedBanner.IsVisible = false;
    }

    private async Task<bool> HandleDuplicate(DownloadItem existing)
    {
        string title = string.IsNullOrWhiteSpace(existing.Title) || existing.Title == "Loading..."
            ? "this novel" : $"\"{existing.Title}\"";

        switch (existing.Status)
        {
            case DownloadStatus.Downloading:
            case DownloadStatus.Pending:
            case DownloadStatus.Resuming:
            case DownloadStatus.Paused:
            case DownloadStatus.WaitingForCF:
            {
                string? choice = await DisplayActionSheetAsync($"Already downloading {title}", "Cancel", null,
                    "Go to Downloads tab", "Download again anyway");
                if (choice == "Go to Downloads tab") { await Shell.Current.GoToAsync("//DownloadsPage", animate: false); return false; }
                if (choice == "Download again anyway") { DownloadManager.Instance.CancelAndDismiss(existing); return true; }
                return false;
            }
            case DownloadStatus.Completed:
            {
                string? choice = await DisplayActionSheetAsync($"{title} was already downloaded", "Cancel", null,
                    "Download again (re-translate)", "Open existing EPUB", "Go to Downloads tab");
                if (choice == "Download again (re-translate)") { DownloadManager.Instance.CancelAndDismiss(existing); return true; }
                if (choice == "Open existing EPUB" && existing.EpubPath != null && EpubOpener.IsAccessible(existing.EpubPath))
                {
                    try { EpubOpener.Open(existing.EpubPath); }
                    catch (InvalidOperationException)
                    {
                        try { EpubOpener.Share(existing.EpubPath, existing.Title); } catch { }
                    }
                    catch { }
                    return false;
                }
                if (choice == "Go to Downloads tab") { await Shell.Current.GoToAsync("//DownloadsPage", animate: false); return false; }
                return false;
            }
            case DownloadStatus.Failed:
            case DownloadStatus.Cancelled:
            {
                string statusWord = existing.Status == DownloadStatus.Failed ? "failed" : "cancelled";
                string? choice = await DisplayActionSheetAsync($"A previous download of {title} {statusWord}",
                    "Cancel", null, "Download again", "Go to Downloads tab");
                if (choice == "Download again") { DownloadManager.Instance.CancelAndDismiss(existing); return true; }
                if (choice == "Go to Downloads tab") { await Shell.Current.GoToAsync("//DownloadsPage", animate: false); return false; }
                return false;
            }
            default:
                return true;
        }
    }

    private async void OnUrlPasteTapped(object sender, TappedEventArgs e)
    {
        string? text = await Clipboard.Default.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text)) UrlEntry.Text = text.Trim();
    }

    private void OnUrlClearTapped(object sender, TappedEventArgs e) => UrlEntry.Text = "";

    private async void OnCoverPasteTapped(object sender, TappedEventArgs e)
    {
        string? text = await Clipboard.Default.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text)) CoverEntry.Text = text.Trim();
    }

    private void OnCoverClearTapped(object sender, TappedEventArgs e) => CoverEntry.Text = "";

    private void OnTranslateToggled(object sender, ToggledEventArgs e)
    {
        if (!_suppressDraftWrites)
            Preferences.Default.Set("translate_to_english_enabled", e.Value);
        UpdateTranslateOptionUi(e.Value);
    }

    private void UpdateTranslateOptionUi(bool translate)
    {
        TranslateOptionSub.Text = translate
            ? "Translates title, author, and chapters to English using Google Translate"
            : "Skipping translation; EPUB will be in the original language";
        DownloadBtnLabel.Text = translate ? "Download & Translate" : "Download Original";
    }

    // ── File Access Required bottom sheet ────────────────────────────────────

    public async Task<FileAccessChoice> ShowFileAccessRequiredSheetAsync()
    {
        EnsureFileAccessSheet();
        _fileAccessSheetTcs = new TaskCompletionSource<FileAccessChoice>();

#if ANDROID
        if (MainActivity.Instance is { } activity)
            FileAccessSheet.Margin = new Thickness(12, 0, 12, activity.GetOverlayBottomInsetDip(14));
#endif

        FileAccessSheetOverlay.CancelAnimations();
        FileAccessSheet.CancelAnimations();
        FileAccessSheetOverlay.IsVisible = true;
        FileAccessSheet.IsVisible = true;
        FileAccessSheet.TranslationY = 300;
        FileAccessSheet.Opacity = 0;
        FileAccessSheetOverlay.Opacity = 0;

        await Task.WhenAll(
            FileAccessSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            FileAccessSheet.FadeToAsync(1, 180, Easing.CubicOut),
            FileAccessSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));

        return await _fileAccessSheetTcs.Task;
    }

    private async Task HideFileAccessSheetAsync()
    {
        FileAccessSheetOverlay.CancelAnimations();
        FileAccessSheet.CancelAnimations();
        await Task.WhenAll(
            FileAccessSheetOverlay.FadeToAsync(0, 160, Easing.CubicIn),
            FileAccessSheet.FadeToAsync(0, 160, Easing.CubicIn),
            FileAccessSheet.TranslateToAsync(0, 300, 180, Easing.CubicIn));
        FileAccessSheetOverlay.IsVisible = false;
        FileAccessSheet.IsVisible = false;
    }

    private async void OnFileAccessSheetOverlayTapped(object sender, TappedEventArgs e)
    {
        await HideFileAccessSheetAsync();
        _fileAccessSheetTcs?.TrySetResult(FileAccessChoice.Skip);
    }

    private async void OnFileAccessSheetCloseTapped(object sender, TappedEventArgs e)
    {
        await HideFileAccessSheetAsync();
        _fileAccessSheetTcs?.TrySetResult(FileAccessChoice.Skip);
    }

    private async void OnFileAccessChooseFolderTapped(object sender, TappedEventArgs e)
    {
        await HideFileAccessSheetAsync();
        _fileAccessSheetTcs?.TrySetResult(FileAccessChoice.ChooseFolder);
    }

    private async void OnFileAccessOpenSettingsTapped(object sender, TappedEventArgs e)
    {
        await HideFileAccessSheetAsync();
        _fileAccessSheetTcs?.TrySetResult(FileAccessChoice.OpenSettings);
    }

    private async void OnFileAccessSkipTapped(object sender, TappedEventArgs e)
    {
        await HideFileAccessSheetAsync();
        _fileAccessSheetTcs?.TrySetResult(FileAccessChoice.Skip);
    }
}
