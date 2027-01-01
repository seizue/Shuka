using Shuka.Android.Platform;
using Shuka.Android.Services;
using Shuka.Core;

namespace Shuka.Android.Controls;

/// <summary>
/// Reusable full-screen WebView browser control shared by <see cref="Pages.ShukaQuestPage"/>
/// and <see cref="Pages.WebBrowsePage"/>. Manages navigation, tabs, history, ad blocking,
/// Google Translate proxy sessions, FABs, and bottom sheets.
/// </summary>
public partial class WebBrowserView : ContentView
{
    private const int NavBarUpdateThrottleMs = 100;
    private const int MaxBackSkipAttempts = 10;

    private ContentPage? _hostPage;
    private string _logTag = nameof(WebBrowserView);
    private string _homeUrl = "https://www.google.com";
    private string _currentUrl = string.Empty;
    private bool _isLoading;
    private bool _fabMenuExpanded;
    private bool _longClickListenerAttached;
    private bool _isNavigatingBack;
    private int _backSkipCount;
    private bool _webViewCleanedUp;
    private CancellationTokenSource? _lifecycleCts;

    private DateTime _lastNavBarUpdate = DateTime.MinValue;
    private string? _pendingNavBarUpdateUrl;
    private bool _isNavBarUpdateScheduled;
    private readonly object _navBarUpdateLock = new();
    private readonly object _siteDetectionCacheLock = new();
    private string? _cachedSiteDetectionUrl;
    private string? _cachedSiteDetectionResult;
    private bool? _cachedNovelPageResult;

    private readonly WebBrowserTabManager _tabManager = new();
    private readonly WebViewTranslationController _translator = new();
    private readonly WebBrowserSheetsController _sheets;

    public string CurrentUrl => _currentUrl;
    public WebView WebView => SiteWebView;
    public bool IsTranslateActive => _translator.IsActive;

    public View? TopExtraContent
    {
        get => TopExtraHost.Content;
        set
        {
            TopExtraHost.Content = value;
            TopExtraHost.IsVisible = value != null;
        }
    }

    public View? WebOverlayContent
    {
        get => WebOverlayHost.Content;
        set
        {
            WebOverlayHost.Content = value;
            WebOverlayHost.IsVisible = value != null;
        }
    }

    public View? BrowserMenuExtraContent
    {
        get => BrowserMenuExtraHost.Content;
        set
        {
            BrowserMenuExtraHost.Content = value;
            BrowserMenuExtraHost.IsVisible = value != null;
        }
    }

    public Func<string, Task>? FetchRequested { get; set; }
    public Func<string, string?, Task>? PageNavigatedAsync { get; set; }
    public Action<string, bool, bool>? NavigationStateUpdated { get; set; }
    public Func<Task>? BrowserMenuOpeningAsync { get; set; }

    // Internal accessors for WebBrowserSheetsController
    internal Grid SheetTabOverviewOverlay => TabOverviewOverlay;
    internal VerticalStackLayout SheetTabOverviewList => TabOverviewList;
    internal Label SheetTabOverviewCountLabel => TabOverviewCountLabel;
    internal Grid SheetBrowserMenuOverlay => BrowserMenuOverlay;
    internal Border SheetBrowserMenuSheet => BrowserMenuSheet;
    internal Border SheetBrowserMenuAdBlockRow => BrowserMenuAdBlockRow;
    internal Label SheetBrowserMenuAdBlockIcon => BrowserMenuAdBlockIcon;
    internal Label SheetBrowserMenuAdBlockSubtitle => BrowserMenuAdBlockSubtitle;
    internal Label SheetBrowserMenuAdBlockState => BrowserMenuAdBlockState;
    internal Grid SheetRecentLinksOverlay => RecentLinksOverlay;
    internal Border SheetRecentLinksSheet => RecentLinksSheet;
    internal VerticalStackLayout SheetRecentLinksList => RecentLinksList;
    internal Label SheetRecentLinksCountLabel => RecentLinksCountLabel;
    internal Grid SheetImageContextMenuOverlay => ImageContextMenuOverlay;
    internal Border SheetImageContextMenuSheet => ImageContextMenuSheet;
    internal Label SheetImageContextMenuTitleLabel => ImageContextMenuTitleLabel;
    internal Label SheetImageContextMenuUrlLabel => ImageContextMenuUrlLabel;
    internal VerticalStackLayout SheetImageOptionsSection => ImageOptionsSection;
    internal VerticalStackLayout SheetLinkOptionsSection => LinkOptionsSection;
    internal Label SheetLinkSectionHeaderLabel => LinkSectionHeaderLabel;
    internal Grid SheetCloudflareOverlay => CloudflareSheetOverlay;
    internal Border SheetCloudflareSheet => CloudflareSheet;
    internal Label SheetCloudflareSubtitle => CloudflareSheetSubtitle;

    public WebBrowserView()
    {
        InitializeComponent();
        _sheets = new WebBrowserSheetsController(this, _tabManager);
    }

    public void Initialize(ContentPage hostPage, string startUrl, string logTag)
    {
        _hostPage = hostPage;
        _logTag = logTag;

        if (string.IsNullOrWhiteSpace(startUrl))
            startUrl = "https://www.google.com";

        _currentUrl = startUrl;
        _homeUrl = startUrl;
        UrlBarLabel.Text = startUrl;

        WebRecentHistoryService.Instance.Reload();
        _tabManager.AddTab(startUrl, switchToTab: true);
        UpdateTabCountBadge();

        SiteWebView.HandlerChanged += OnWebViewHandlerChanged;

        _lifecycleCts?.Cancel();
        _lifecycleCts?.Dispose();
        _lifecycleCts = new CancellationTokenSource();
        var lifeCt = _lifecycleCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(50, lifeCt);
                if (!lifeCt.IsCancellationRequested)
                    await MainThread.InvokeOnMainThreadAsync(() => Navigate(startUrl));
            }
            catch (OperationCanceledException) { }
        }, lifeCt);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(15000, lifeCt);
                if (lifeCt.IsCancellationRequested) return;
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (_webViewCleanedUp) return;
                    if (InitialLoadingOverlay?.IsVisible == true)
                    {
                        InitialLoadingOverlay.IsVisible = false;
                        InitialLoadingSpinner.IsRunning = false;
                    }
                    if (UrlLoadingIndicator?.IsVisible == true)
                    {
                        UrlLoadingIndicator.IsVisible = false;
                        UrlLoadingIndicator.IsRunning = false;
                    }
                });
            }
            catch (OperationCanceledException) { }
        }, lifeCt);
    }

    public bool HandleBackButtonPressed()
    {
        if (_sheets.HasAnySheetOpen)
            return false;

        if (_webViewCleanedUp)
            return false;

        if (SiteWebView.CanGoBack)
        {
            _isNavigatingBack = true;
            _backSkipCount = 0;
            SiteWebView.GoBack();
            return true;
        }

        return false;
    }

    public void HandleAppearing()
    {
        MainActivity.Instance?.SetTabBarVisible(false);
        _sheets.UpdateBottomSheetMargins();
    }

    public void HandleSizeAllocated() => _sheets.UpdateBottomSheetMargins();

    public void HandleDisappearing()
    {
        if (_hostPage == null) return;

        var navStack = _hostPage.Navigation?.NavigationStack ?? Shell.Current?.Navigation?.NavigationStack;
        bool isPopped = _hostPage.Navigation == null || !_hostPage.Navigation.NavigationStack.Contains(_hostPage);
        if (isPopped)
        {
            var previousPage = navStack?.LastOrDefault(p => p != _hostPage);
            if (previousPage == null ||
                (previousPage is not Pages.AboutPage &&
                 previousPage is not Pages.BookmarksPage &&
                 previousPage is not Pages.SourceBrowsePage &&
                 previousPage is not Pages.WebBrowsePage &&
                 previousPage is not Pages.ShukaQuestPage))
            {
                MainActivity.Instance?.SetTabBarVisible(true);
            }
        }

        if (!IsStillOnNavigationStack())
        {
            CleanupWebView();
        }
        else
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    if (!_webViewCleanedUp && !IsStillOnNavigationStack())
                        CleanupWebView();
                }
                catch { }
            });
        }
    }

    public void HandleNavigatedFrom()
    {
        if (!IsStillOnNavigationStack())
            CleanupWebView();
    }

    private bool IsStillOnNavigationStack()
    {
        if (_hostPage == null) return false;
        try
        {
            var pageNav = _hostPage.Navigation?.NavigationStack;
            if (pageNav != null && pageNav.Contains(_hostPage))
                return true;

            var shellNav = Shell.Current?.Navigation?.NavigationStack;
            if (shellNav != null && shellNav.Contains(_hostPage))
                return true;
        }
        catch { }
        return false;
    }

    public void CleanupWebView()
    {
        if (_webViewCleanedUp)
            return;
        _webViewCleanedUp = true;
        _isLoading = false;

        var lifeCts = Interlocked.Exchange(ref _lifecycleCts, null);
        if (lifeCts != null)
        {
            try { lifeCts.Cancel(); } catch { }
            try { lifeCts.Dispose(); } catch { }
        }

        try
        {
            if (SiteWebView != null)
            {
                SiteWebView.Navigating -= OnNavigating!;
                SiteWebView.Navigated -= OnNavigated!;
                SiteWebView.HandlerChanged -= OnWebViewHandlerChanged;
                WebViewScriptController.CleanupNativeWebView(SiteWebView, flushCookies: true);
            }

            _longClickListenerAttached = false;

            if (_hostPage != null)
            {
                try
                {
                    Microsoft.Maui.Controls.Internals.NameScope.SetNameScope(
                        _hostPage, new Microsoft.Maui.Controls.Internals.NameScope());
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[{_logTag}] CleanupWebView error: {ex.Message}");
        }
    }

    private void OnWebViewHandlerChanged(object? sender, EventArgs e)
    {
        if (_webViewCleanedUp) return;

        if (SiteWebView.Handler?.PlatformView == null)
        {
            _longClickListenerAttached = false;
            return;
        }

        WebViewScriptController.ConfigureWebViewForBrowser(
            SiteWebView,
            () => _webViewCleanedUp,
            ref _longClickListenerAttached,
            (kind, extra) => kind switch
            {
                WebViewScriptController.LongPressHitKind.ImageAndLink =>
                    _sheets.ShowImageAndLinkContextMenuAsync(extra, SiteWebView),
                WebViewScriptController.LongPressHitKind.LinkOnly =>
                    _sheets.ShowLinkContextMenuAsync(extra),
                _ => _sheets.ShowImageContextMenuAsync(extra)
            });
    }

    // ── Navigation ───────────────────────────────────────────────────────────

    public void Navigate(string url)
    {
        try
        {
            if (_webViewCleanedUp) return;

            if (string.IsNullOrWhiteSpace(url))
            {
                ShowNavigationError("Invalid URL", "The URL cannot be empty.");
                return;
            }

            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                ShowNavigationError("Invalid URL", $"The URL format is invalid:\n{url}");
                return;
            }

            if (uri.Scheme != "http" && uri.Scheme != "https")
            {
                ShowNavigationError("Unsupported Protocol", $"Only HTTP and HTTPS URLs are supported.\n{url}");
                return;
            }

            _currentUrl = url;
            _tabManager.UpdateActiveTab(url, null);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    SiteWebView.Source = new UrlWebViewSource { Url = url };
                }
                catch
                {
                    ShowNavigationError("Navigation Error", "Failed to load the page.");
                }
            });

            UpdateNavigationBar(url);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[{_logTag}] Navigate error: {ex.Message}");
            ShowNavigationError("Navigation Error", $"Failed to navigate to URL:\n{ex.Message}");
        }
    }

    internal void OpenInNewTab(string url)
    {
        _tabManager.AddTab(url, switchToTab: true);
        UpdateTabCountBadge();
        Navigate(url);
    }

    internal void SwitchToTab(Guid tabId)
    {
        var tab = _tabManager.SwitchToTab(tabId);
        if (tab == null) return;
        Navigate(tab.Url);
        UpdateTabCountBadge();
    }

    internal void UpdateTabCountBadge()
    {
        TabCountLabel.Text = Math.Max(1, _tabManager.Count).ToString();
        if (_sheets.IsTabOverviewOpen)
            _sheets.RebuildTabOverviewList();
    }

    public Task HideBrowserMenuAsync() => _sheets.HideBrowserMenuAsync();

    private async void ShowNavigationError(string title, string message)
    {
        await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            try
            {
                if (_hostPage != null)
                    await _hostPage.DisplayAlertAsync(title, message, "OK");
            }
            catch
            {
                await ShowInvalidUrlBannerAsync(message);
            }
        });
    }

    private void OnNavigating(object sender, WebNavigatingEventArgs e)
    {
        try
        {
            if (_webViewCleanedUp) return;

            if (_fabMenuExpanded)
                CollapseFabMenu();

            _isLoading = true;
            LoadingBar.IsVisible = true;
            LoadingBar.Progress = 0;
            _ = AnimateLoadingBarAsync();

            UrlLoadingIndicator.IsVisible = true;
            UrlLoadingIndicator.IsRunning = true;

            _currentUrl = e.Url ?? string.Empty;
            _tabManager.UpdateActiveTab(_currentUrl, null);
            UpdateNavigationBar(_currentUrl);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[{_logTag}] OnNavigating error: {ex.Message}");
            e.Cancel = true;
            ShowNavigationError("Navigation Error", "An error occurred while navigating.");
        }
    }

    private async void OnNavigated(object sender, WebNavigatedEventArgs e)
    {
        try
        {
            if (_webViewCleanedUp) return;

#if ANDROID
            try { global::Android.Webkit.CookieManager.Instance?.Flush(); } catch { }
#endif

            _isLoading = false;
            LoadingBar.IsVisible = false;
            LoadingBar.Progress = 0;
            UrlLoadingIndicator.IsVisible = false;
            UrlLoadingIndicator.IsRunning = false;

            if (InitialLoadingOverlay.IsVisible)
            {
                InitialLoadingOverlay.IsVisible = false;
                InitialLoadingSpinner.IsRunning = false;
            }

            if (e.Result == WebNavigationResult.Failure)
            {
                ShowNavigationError("Page Load Failed",
                    "The page could not be loaded. Please check your internet connection and try again.");
                return;
            }
            if (e.Result == WebNavigationResult.Timeout)
            {
                ShowNavigationError("Connection Timeout",
                    "The page took too long to load. Please try again.");
                return;
            }

            _currentUrl = e.Url ?? string.Empty;

            if (_isNavigatingBack && WebBrowserSiteHelper.IsBlankUrl(_currentUrl))
            {
                if (_backSkipCount < MaxBackSkipAttempts && SiteWebView.CanGoBack)
                {
                    _backSkipCount++;
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        try
                        {
                            if (!_webViewCleanedUp && SiteWebView?.CanGoBack == true)
                                SiteWebView.GoBack();
                        }
                        catch { }
                    });
                    return;
                }

                _isNavigatingBack = false;
                _backSkipCount = 0;
                Navigate(_homeUrl);
                return;
            }

            _isNavigatingBack = false;
            _backSkipCount = 0;

            string? title = null;
            try
            {
                title = WebBrowserSiteHelper.UnwrapJsResultJsonString(
                    await SiteWebView.EvaluateJavaScriptAsync("document.title").ConfigureAwait(true));
            }
            catch { }

            _tabManager.UpdateActiveTab(_currentUrl, title);
            WebRecentHistoryService.Instance.AddVisit(_currentUrl, title);

            if (_translator.Mode == WebTranslateMode.GoogleProxy)
                _translator.ScheduleEmbeddedOriginalSync(SiteWebView, () => _currentUrl);

            UpdateNavigationBar(_currentUrl);

            _ = WebViewScriptController.InjectAdBlockerAsync(SiteWebView, () => _webViewCleanedUp);

            if (PageNavigatedAsync != null)
                await PageNavigatedAsync(_currentUrl, title);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[{_logTag}] OnNavigated error: {ex.Message}");
            _isLoading = false;
            LoadingBar.IsVisible = false;
            UrlLoadingIndicator.IsVisible = false;
            UrlLoadingIndicator.IsRunning = false;
            InitialLoadingOverlay.IsVisible = false;
            InitialLoadingSpinner.IsRunning = false;
        }
    }

    private void UpdateNavigationBar(string url)
    {
        lock (_navBarUpdateLock)
        {
            _pendingNavBarUpdateUrl = url;
            var timeSinceLastUpdate = DateTime.Now - _lastNavBarUpdate;
            if (timeSinceLastUpdate.TotalMilliseconds < NavBarUpdateThrottleMs && !_isNavBarUpdateScheduled)
            {
                _isNavBarUpdateScheduled = true;
                _ = Task.Run(async () =>
                {
                    await Task.Delay(NavBarUpdateThrottleMs - (int)timeSinceLastUpdate.TotalMilliseconds);
                    lock (_navBarUpdateLock)
                    {
                        _isNavBarUpdateScheduled = false;
                        if (_pendingNavBarUpdateUrl != null)
                        {
                            var pendingUrl = _pendingNavBarUpdateUrl;
                            _pendingNavBarUpdateUrl = null;
                            ExecuteNavigationBarUpdate(pendingUrl);
                        }
                    }
                });
                return;
            }

            if (!_isNavBarUpdateScheduled)
            {
                _pendingNavBarUpdateUrl = null;
                ExecuteNavigationBarUpdate(url);
            }
        }
    }

    private void ExecuteNavigationBarUpdate(string url)
    {
        _lastNavBarUpdate = DateTime.Now;

        _ = Task.Run(() =>
        {
            bool onNovelPage;
            bool cachedHit = false;
            bool cachedValue = false;
            lock (_siteDetectionCacheLock)
            {
                if (_cachedSiteDetectionUrl == url)
                {
                    cachedHit = true;
                    cachedValue = _cachedNovelPageResult ?? false;
                }
            }

            if (cachedHit)
            {
                onNovelPage = cachedValue;
            }
            else
            {
                var siteResult = WebBrowserSiteHelper.DetectSite(url);
                onNovelPage = WebBrowserSiteHelper.IsNovelPage(url);
                lock (_siteDetectionCacheLock)
                {
                    _cachedSiteDetectionUrl = url;
                    _cachedSiteDetectionResult = siteResult;
                    _cachedNovelPageResult = onNovelPage;
                }
            }

            bool isTranslateActive = IsTranslateActive;
            bool canGoForward = SiteWebView.CanGoForward;
            int tabCount = Math.Max(1, _tabManager.Count);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    UrlBarLabel.Text = url;
                    BackButton.Opacity = 1.0;
                    ForwardButton.Opacity = canGoForward ? 1.0 : 0.4;
                    TabCountLabel.Text = tabCount.ToString();

                    bool isEnglishSource = BookService.IsEnglishOnlySource(url);
                    FabTranslate.IsVisible = !isEnglishSource;

                    if (isTranslateActive)
                    {
                        FabDownload.IsVisible = false;
                        FabFetch.IsVisible = false;
                        FabBookmark.IsVisible = false;
                    }
                    else
                    {
                        FabDownload.IsVisible = onNovelPage;
                        FabFetch.IsVisible = onNovelPage;
                        FabBookmark.IsVisible = onNovelPage;

                        if (onNovelPage)
                            UpdateBookmarkFabAppearance();
                    }

                    NavigationStateUpdated?.Invoke(url, onNovelPage, isTranslateActive);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[{_logTag}] Navigation bar update error: {ex.Message}");
                }
            });
        });
    }

    private async Task AnimateLoadingBarAsync()
    {
        await LoadingBar.ProgressTo(0.85, 1200, Easing.CubicOut);
        while (_isLoading && !_webViewCleanedUp)
            await Task.Delay(200);
        if (!_webViewCleanedUp)
            await LoadingBar.ProgressTo(1.0, 200, Easing.Linear);
    }

    // ── Top bar handlers ─────────────────────────────────────────────────────

    private async void OnBackTapped(object sender, TappedEventArgs e)
    {
        try
        {
            if (_webViewCleanedUp)
            {
                if (Shell.Current?.Navigation != null)
                    await Shell.Current.Navigation.PopAsync();
                return;
            }

            if (SiteWebView.CanGoBack)
            {
                _isNavigatingBack = true;
                _backSkipCount = 0;
                SiteWebView.GoBack();
            }
            else if (Shell.Current?.Navigation != null)
            {
                await Shell.Current.Navigation.PopAsync();
            }
        }
        catch { }
    }

    private void OnForwardTapped(object sender, TappedEventArgs e)
    {
        try { if (SiteWebView.CanGoForward) SiteWebView.GoForward(); }
        catch { }
    }

    private void OnReloadTapped(object sender, TappedEventArgs e)
    {
        try { SiteWebView.Reload(); }
        catch
        {
            ShowNavigationError("Reload Failed", "Could not reload the page. Please try again.");
        }
    }

    private async void OnTabsTapped(object sender, TappedEventArgs e)
    {
        try { await _sheets.ShowTabOverviewAsync(); }
        catch { }
    }

    private async void OnMoreTapped(object sender, TappedEventArgs e)
        => await _sheets.ShowBrowserMenuAsync(BrowserMenuOpeningAsync);

    private async void OnOpenInBrowserTapped(object sender, TappedEventArgs e)
    {
        try { await Launcher.Default.OpenAsync(new Uri(_currentUrl)); }
        catch { }
    }

    // ── Translate ────────────────────────────────────────────────────────────

    private async void OnTranslateTapped(object sender, TappedEventArgs e)
    {
        try
        {
            await FabTranslate.ScaleToAsync(0.92, 70, Easing.CubicOut);
            await FabTranslate.ScaleToAsync(1.0, 70, Easing.SpringOut);

            if (IsTranslateActive)
            {
                string? leaveUrl = await _translator.LeaveTranslateAndPickUrlAsync(
                    SiteWebView, _currentUrl, UrlBarLabel.Text).ConfigureAwait(true);
                UpdateTranslateFabAppearance();

                if (!string.IsNullOrWhiteSpace(leaveUrl))
                    await ReloadReaderInWebViewAsync(leaveUrl).ConfigureAwait(true);
                else
                    await ShowQueuedToastAsync("Could not leave translate. Try Back or reload the site.");
                return;
            }

            if (string.IsNullOrWhiteSpace(_currentUrl))
            {
                if (_hostPage != null)
                    await _hostPage.DisplayAlertAsync("Cannot Translate", "No page is currently loaded.", "OK");
                return;
            }

            string? site = WebBrowserSiteHelper.DetectSite(_currentUrl);
            if (WebBrowserSiteHelper.IsCloudflareTranslateBlockedSite(site))
            {
                string? choiceCf = await _sheets.ShowCloudflareTranslateSheetAsync(site!);
                if (choiceCf == WebBrowserSheetsController.CloudflareChoiceTranslateBrowser)
                {
                    string translateUrl = $"https://translate.google.com/translate?sl=auto&tl=en&u={Uri.EscapeDataString(_currentUrl)}";
                    await OpenExternalUrlAsync(translateUrl);
                }
                else if (choiceCf == WebBrowserSheetsController.CloudflareChoiceCopyUrl)
                {
                    await Clipboard.Default.SetTextAsync(_currentUrl);
                    await ShowQueuedToastAsync("URL copied to clipboard!");
                }
                else if (choiceCf == WebBrowserSheetsController.CloudflareChoiceOpenBrowser)
                {
                    await OpenExternalUrlAsync(_currentUrl);
                }
                return;
            }

            string? proxyUrl = await _translator.BuildTranslateProxyUrlAsync(SiteWebView, _currentUrl).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(proxyUrl))
            {
                UpdateTranslateFabAppearance();
                Navigate(proxyUrl);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[{_logTag}] Translate error: {ex.Message}");
            if (_hostPage != null)
                await _hostPage.DisplayAlertAsync("Translation Error",
                    $"An error occurred while translating:\n{ex.Message}", "OK");
        }
    }

    private async Task OpenExternalUrlAsync(string url)
    {
        try { await Launcher.Default.OpenAsync(new Uri(url)); }
        catch (Exception ex)
        {
            if (_hostPage != null)
                await _hostPage.DisplayAlertAsync("Error", $"Could not open browser:\n{ex.Message}", "OK");
        }
    }

    private async Task ReloadReaderInWebViewAsync(string url)
    {
        url = BookService.EnsureHttpsIfKnownReaderSite(url.Trim());
        LeaveOriginalSpinner.IsRunning = false;
        LeaveOriginalOverlay.IsVisible = false;
        LeaveOriginalSubtitle.Text = "";

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            try
            {
                LoadingBar.IsVisible = true;
                LoadingBar.Progress = 0;
                _ = AnimateLoadingBarAsync();

#if ANDROID
                if (SiteWebView.Handler?.PlatformView is global::Android.Webkit.WebView wv)
                {
                    try
                    {
                        wv.StopLoading();
                        wv.LoadUrl(url);
                    }
                    catch { }
                }
#endif
                SiteWebView.Source = new UrlWebViewSource { Url = url };
                _currentUrl = url;
                UpdateNavigationBar(url);
            }
            catch
            {
                ShowNavigationError("Navigation Error", "Could not reload reader.");
            }
        }).ConfigureAwait(true);

        await ShowQueuedToastAsync("Left translate — showing the original page here.");
    }

    private void UpdateTranslateFabAppearance()
    {
        bool active = IsTranslateActive;
        FabTranslate.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgCard");
        FabTranslate.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        FabTranslateIcon.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextSecondary");
        FabTranslateLabel.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextSecondary");
        FabTranslateLabel.Text = active ? "DON'T TRANSLATE" : "TRANSLATE";
    }

    // ── FAB actions ──────────────────────────────────────────────────────────

    private async void OnFabToggleTapped(object sender, TappedEventArgs e)
    {
        await FabToggle.ScaleToAsync(0.92, 70, Easing.CubicOut);
        await FabToggle.ScaleToAsync(1.0, 70, Easing.SpringOut);

        _fabMenuExpanded = !_fabMenuExpanded;
        if (_fabMenuExpanded)
        {
            FabMenuItems.IsVisible = true;
            await Task.WhenAll(
                FabToggleIcon.RotateToAsync(180, 250, Easing.CubicOut),
                FabMenuItems.FadeToAsync(1.0, 200, Easing.CubicOut),
                FabMenuItems.TranslateToAsync(0, 0, 200, Easing.CubicOut));
        }
        else
        {
            await Task.WhenAll(
                FabToggleIcon.RotateToAsync(0, 250, Easing.CubicOut),
                FabMenuItems.FadeToAsync(0, 200, Easing.CubicIn),
                FabMenuItems.TranslateToAsync(0, 20, 200, Easing.CubicIn));
            FabMenuItems.IsVisible = false;
        }
    }

    private void CollapseFabMenu()
    {
        _fabMenuExpanded = false;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _ = Task.WhenAll(
                FabToggleIcon.RotateToAsync(0, 250, Easing.CubicOut),
                FabMenuItems.FadeToAsync(0, 200, Easing.CubicIn));
            FabMenuItems.IsVisible = false;
        });
    }

    private async Task<bool> ValidateNovelPageActionAsync()
    {
        string site = WebBrowserSiteHelper.DetectSite(_currentUrl) ?? "";
        if (string.IsNullOrEmpty(site))
        {
            await ShowInvalidUrlBannerAsync("This site is not a supported novel source.");
            return false;
        }

        if (!WebBrowserSiteHelper.IsNovelPage(_currentUrl))
        {
            await ShowInvalidUrlBannerAsync(WebBrowserSiteHelper.GetExampleUrlHint(site));
            return false;
        }

        return true;
    }

    private async void OnFetchFabTapped(object sender, TappedEventArgs e)
    {
        await FabFetch.ScaleToAsync(0.92, 70, Easing.CubicOut);
        await FabFetch.ScaleToAsync(1.0, 70, Easing.SpringOut);
        if (_fabMenuExpanded) CollapseFabMenu();

        if (!await ValidateNovelPageActionAsync()) return;

        if (FetchRequested != null)
            await FetchRequested(_currentUrl);
        if (Shell.Current?.Navigation != null)
            await Shell.Current.Navigation.PopAsync();
    }

    private async void OnDownloadFabTapped(object sender, TappedEventArgs e)
    {
        await FabDownload.ScaleToAsync(0.92, 70, Easing.CubicOut);
        await FabDownload.ScaleToAsync(1.0, 70, Easing.SpringOut);
        if (_fabMenuExpanded) CollapseFabMenu();

        if (!await ValidateNovelPageActionAsync()) return;

        string url = _currentUrl;
        var existing = DownloadManager.Instance.FindExisting(url);
        bool forceRebuild = false;
        if (existing != null && _hostPage != null)
        {
            string title = string.IsNullOrWhiteSpace(existing.Title) || existing.Title == "Loading..."
                ? "this novel" : $"\"{existing.Title}\"";
            bool alreadyActive = existing.Status is DownloadStatus.Downloading
                or DownloadStatus.Pending or DownloadStatus.Resuming
                or DownloadStatus.Paused or DownloadStatus.WaitingForCF;
            string message = alreadyActive
                ? $"Already downloading {title}."
                : $"{title} was already downloaded.";

            string? choice = await _hostPage.DisplayActionSheetAsync(
                message, "Stay here", null, "Download again", "Go to Downloads");

            if (choice == "Go to Downloads")
            {
                await Shell.Current.GoToAsync("//DownloadsPage", animate: false);
                return;
            }
            if (choice != "Download again") return;
            DownloadManager.Instance.CancelAndDismiss(existing);
            forceRebuild = true;
        }

        DownloadManager.Instance.Enqueue(url, 0, null, forceRebuild: forceRebuild);
        await ShowQueuedToastAsync();
    }

    private async void OnBookmarkTapped(object sender, TappedEventArgs e)
    {
        try
        {
            await FabBookmark.ScaleToAsync(0.92, 70, Easing.CubicOut);
            await FabBookmark.ScaleToAsync(1.0, 70, Easing.SpringOut);

            string url = _currentUrl;
            if (!WebBrowserSiteHelper.IsNovelPage(url))
            {
                if (_hostPage != null)
                    await _hostPage.DisplayAlertAsync("Cannot Bookmark",
                        "Navigate to a specific novel's index page first.", "OK");
                return;
            }

            string? site = WebBrowserSiteHelper.DetectSite(url);
            if (site == null)
            {
                if (_hostPage != null)
                    await _hostPage.DisplayAlertAsync("Cannot Bookmark",
                        "This site is not supported for bookmarks.", "OK");
                return;
            }

            if (BookmarkService.Instance.IsBookmarked(url))
            {
                BookmarkService.Instance.RemoveBookmark(url);
                UpdateBookmarkFabAppearance();
                await ShowQueuedToastAsync("Bookmark removed!");
            }
            else
            {
                await AddBookmarkAsync(url, site);
            }
        }
        catch (Exception ex)
        {
            if (_hostPage != null)
                await _hostPage.DisplayAlertAsync("Bookmark Error", $"An error occurred:\n{ex.Message}", "OK");
        }
    }

    private async Task AddBookmarkAsync(string url, string siteName)
    {
        try
        {
            FabBookmarkLabel.Text = "LOADING...";
            FabBookmark.IsEnabled = false;

            using var bookService = new BookService(new WebViewCloudflareBypass());
            var bookInfo = await bookService.GatherBookInfo(url, 0, null);

            if (bookInfo == null || string.IsNullOrWhiteSpace(bookInfo.Title))
            {
                if (_hostPage != null)
                    await _hostPage.DisplayAlertAsync("Error",
                        "Could not fetch novel information. Please try again.", "OK");
                return;
            }

            BookmarkService.Instance.AddBookmark(
                url, bookInfo.Title, bookInfo.Author ?? "Unknown",
                siteName, bookInfo.Total, bookInfo.CoverUrl);

            UpdateBookmarkFabAppearance();
            await ShowQueuedToastAsync($"Bookmarked: {bookInfo.Title}");
        }
        catch (Exception ex)
        {
            if (_hostPage != null)
                await _hostPage.DisplayAlertAsync("Error", $"Could not add bookmark:\n{ex.Message}", "OK");
        }
        finally
        {
            FabBookmark.IsEnabled = true;
            UpdateBookmarkFabAppearance();
        }
    }

    private void UpdateBookmarkFabAppearance()
    {
        bool isBookmarked = BookmarkService.Instance.IsBookmarked(_currentUrl);
        FabBookmark.SetDynamicResource(Border.BackgroundColorProperty, isBookmarked ? "AccentContainer" : "BgCard");
        FabBookmark.SetDynamicResource(Border.StrokeProperty, isBookmarked ? "AccentLight" : "Stroke");
        FabBookmarkIcon.Text = isBookmarked ? "\uE866" : "\uE867";
        FabBookmarkIcon.SetDynamicResource(Label.TextColorProperty, isBookmarked ? "AccentLight" : "TextSecondary");
        FabBookmarkLabel.SetDynamicResource(Label.TextColorProperty, isBookmarked ? "AccentLight" : "TextSecondary");
        FabBookmarkLabel.Text = isBookmarked ? "BOOKMARKED" : "BOOKMARK";
    }

    public async Task ShowInvalidUrlBannerAsync(string hint)
    {
        InvalidUrlHintLabel.Text = hint;
        InvalidUrlBanner.Opacity = 0;
        InvalidUrlBanner.TranslationY = 30;
        InvalidUrlBanner.IsVisible = true;

        await Task.WhenAll(
            InvalidUrlBanner.FadeToAsync(1.0, 250, Easing.CubicOut),
            InvalidUrlBanner.TranslateToAsync(0, 0, 250, Easing.CubicOut));

        await Task.Delay(4000);

        await Task.WhenAll(
            InvalidUrlBanner.FadeToAsync(0, 250, Easing.CubicIn),
            InvalidUrlBanner.TranslateToAsync(0, 30, 250, Easing.CubicIn));
        InvalidUrlBanner.IsVisible = false;
    }

    public async Task ShowQueuedToastAsync(string message = "Queued for download!")
    {
        QueuedToastLabel.Text = message;
        QueuedToast.Opacity = 0;
        QueuedToast.TranslationY = 20;
        QueuedToast.IsVisible = true;

        await Task.WhenAll(
            QueuedToast.FadeToAsync(1.0, 250, Easing.CubicOut),
            QueuedToast.TranslateToAsync(0, 0, 250, Easing.CubicOut));

        await Task.Delay(2500);

        await Task.WhenAll(
            QueuedToast.FadeToAsync(0, 250, Easing.CubicIn),
            QueuedToast.TranslateToAsync(0, 20, 250, Easing.CubicIn));
        QueuedToast.IsVisible = false;
    }

    // ── Sheet XAML event forwarding ──────────────────────────────────────────

    private async void OnTabOverviewNewTabTapped(object sender, TappedEventArgs e)
    {
        OpenInNewTab(_homeUrl);
        await _sheets.HideTabOverviewAsync();
    }

    private void OnTabOverviewCloseOthersTapped(object sender, TappedEventArgs e)
    {
        _tabManager.CloseOtherTabs();
        UpdateTabCountBadge();
        _sheets.RebuildTabOverviewList();
    }

    private async void OnTabOverviewRecentTapped(object sender, TappedEventArgs e)
    {
        await _sheets.ShowRecentLinksSheetAsync();
        _sheets.RebuildTabOverviewList();
    }

    private async void OnTabOverviewDoneTapped(object sender, TappedEventArgs e)
        => await _sheets.HideTabOverviewAsync();

    private async void OnBrowserMenuOverlayTapped(object sender, TappedEventArgs e)
        => await _sheets.HideBrowserMenuAsync();

    private void OnBrowserMenuSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnBrowserMenuCloseTapped(object sender, TappedEventArgs e)
        => await _sheets.HideBrowserMenuAsync();

    private async void OnBrowserMenuRecentTapped(object sender, TappedEventArgs e)
    {
        await _sheets.HideBrowserMenuAsync();
        await _sheets.ShowRecentLinksSheetAsync();
    }

    private async void OnBrowserMenuAdBlockTapped(object sender, TappedEventArgs e)
    {
        AdBlockerService.Instance.IsEnabled = !AdBlockerService.Instance.IsEnabled;
        _sheets.RefreshBrowserMenuState();
        await _sheets.HideBrowserMenuAsync();

        string message = AdBlockerService.Instance.IsEnabled ? "Ad Blocker: ON" : "Ad Blocker: OFF";
        await ShowQueuedToastAsync(message);

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (!string.IsNullOrWhiteSpace(_currentUrl))
                Navigate(_currentUrl);
            else
                SiteWebView.Reload();
        });
    }

    private async void OnBrowserMenuRefreshTapped(object sender, TappedEventArgs e)
    {
        SiteWebView.Reload();
        await _sheets.HideBrowserMenuAsync();
    }

    private async void OnBrowserMenuHomeTapped(object sender, TappedEventArgs e)
    {
        if (IsTranslateActive)
        {
            _translator.Reset();
            UpdateTranslateFabAppearance();
        }
        Navigate(_homeUrl);
        await _sheets.HideBrowserMenuAsync();
    }

    private async void OnBrowserMenuOpenInBrowserTapped(object sender, TappedEventArgs e)
    {
        try { await Launcher.Default.OpenAsync(new Uri(_currentUrl)); }
        catch { }
        await _sheets.HideBrowserMenuAsync();
    }

    private async void OnRecentLinksOverlayTapped(object sender, TappedEventArgs e)
        => await _sheets.HideRecentLinksSheetAsync();

    private void OnRecentLinksSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnRecentLinksCloseTapped(object sender, TappedEventArgs e)
        => await _sheets.HideRecentLinksSheetAsync();

    private async void OnRecentLinksClearTapped(object sender, TappedEventArgs e)
    {
        await WebRecentHistoryService.Instance.ClearAsync();
        _sheets.RebuildRecentLinksList();
        await ShowQueuedToastAsync("Recent links cleared.");
    }

    private async void OnCloudflareSheetOverlayTapped(object sender, TappedEventArgs e)
        => await _sheets.HideCloudflareTranslateSheetAsync();

    private void OnCloudflareSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnCloudflareSheetCancelTapped(object sender, TappedEventArgs e)
        => await _sheets.HideCloudflareTranslateSheetAsync();

    private async void OnCloudflareTranslateBrowserTapped(object sender, TappedEventArgs e)
        => await _sheets.HideCloudflareTranslateSheetAsync(WebBrowserSheetsController.CloudflareChoiceTranslateBrowser);

    private async void OnCloudflareCopyUrlTapped(object sender, TappedEventArgs e)
        => await _sheets.HideCloudflareTranslateSheetAsync(WebBrowserSheetsController.CloudflareChoiceCopyUrl);

    private async void OnCloudflareOpenBrowserTapped(object sender, TappedEventArgs e)
        => await _sheets.HideCloudflareTranslateSheetAsync(WebBrowserSheetsController.CloudflareChoiceOpenBrowser);

    private async void OnImageContextMenuOverlayTapped(object sender, TappedEventArgs e)
        => await _sheets.HideImageContextMenuSheetAsync();

    private void OnImageContextMenuSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnImageContextMenuCloseTapped(object sender, TappedEventArgs e)
        => await _sheets.HideImageContextMenuSheetAsync();

    private async void OnImageContextMenuOpenNewTabTapped(object sender, TappedEventArgs e)
        => await _sheets.OpenContextImageInNewTabAsync();

    private async void OnImageContextMenuCopyImageTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextImageAsync();

    private async void OnImageContextMenuCopyUrlTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextImageUrlAsync();

    private async void OnLinkContextMenuOpenNewTabTapped(object sender, TappedEventArgs e)
        => await _sheets.OpenContextLinkInNewTabAsync();

    private async void OnLinkContextMenuCopyUrlTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextLinkUrlAsync();
}
