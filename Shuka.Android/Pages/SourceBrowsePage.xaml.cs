using Shuka.Android.Behaviors;
using Shuka.Android.Controls;
using Shuka.Android.Platform;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Pages;

public partial class SourceBrowsePage : ContentPage
{
    private readonly IBrowsableAdapter _source;
    private readonly DiscoverService _service;
    private readonly SourceBrowseSheetsController _sheets;

    private enum BrowseMode { Recent, Popular, Top500, Search }
    private BrowseMode _mode = BrowseMode.Recent;
    private int _page = 1;
    private int _isLoadingPage = 0;
    private bool _hasMore = true;
    private string _query = "";

    private readonly bool _cardViewMode = true;
    private bool _translateTitles;
    private double _pageWidth;
    private CancellationTokenSource? _browseCts;
    private long _lastScrollCheckTicks;
    private bool _openedWebViewForCf;

    private readonly List<NovelEntry> _loadedNovels = new();
    private readonly Dictionary<string, string> _translatedTitles = new(StringComparer.OrdinalIgnoreCase);

    private SourceFilter? _activeFilter;
    private readonly List<(Border Pill, SourceFilter Filter)> _customFilterPills = new();

    // Internal UI accessors for SourceBrowseSheetsController
    internal Grid UiImageContextMenuOverlay => ImageContextMenuOverlay;
    internal Border UiImageContextMenuSheet => ImageContextMenuSheet;
    internal Label UiImageContextMenuTitleLabel => ImageContextMenuTitleLabel;
    internal Label UiImageContextMenuUrlLabel => ImageContextMenuUrlLabel;
    internal Border UiImageContextMenuOpenNewTabBtn => ImageContextMenuOpenNewTabBtn;
    internal Border UiImageContextMenuCopyImageBtn => ImageContextMenuCopyImageBtn;
    internal Border UiImageContextMenuCopyUrlBtn => ImageContextMenuCopyUrlBtn;
    internal Border UiImageContextMenuCopyTitleBtn => ImageContextMenuCopyTitleBtn;
    internal Border UiImageContextMenuFetchBtn => ImageContextMenuFetchBtn;
    internal Border UiImageContextMenuCopyNovelUrlBtn => ImageContextMenuCopyNovelUrlBtn;
    internal Border UiImageActionToast => ImageActionToast;
    internal Label UiImageActionToastLabel => ImageActionToastLabel;
    internal Grid UiNovelDetailOverlay => NovelDetailOverlay;
    internal Border UiNovelDetailSheet => NovelDetailSheet;
    internal Border UiTranslateBtn => TranslateBtn;
    internal Label UiTranslateBtnLabel => TranslateBtnLabel;
    internal Label UiTranslateBtnIcon => TranslateBtnIcon;
    internal ActivityIndicator UiTranslateSpinner => TranslateSpinner;
    internal Label UiDetailTitleEnLabel => DetailTitleEnLabel;
    internal Label UiDetailAuthorEnLabel => DetailAuthorEnLabel;
    internal Label UiDetailSummaryEnLabel => DetailSummaryEnLabel;
    internal Border UiDetailCoverBorder => DetailCoverBorder;
    internal Border UiDetailCoverFallback => DetailCoverFallback;
    internal Image UiDetailCoverImage => DetailCoverImage;
    internal Label UiDetailTitleLabel => DetailTitleLabel;
    internal Label UiDetailAuthorLabel => DetailAuthorLabel;
    internal Label UiDetailChapterLabel => DetailChapterLabel;
    internal Label UiDetailSummaryLabel => DetailSummaryLabel;
    internal Label UiDetailNoSummaryLabel => DetailNoSummaryLabel;
    internal Label UiDetailBookmarkIcon => DetailBookmarkIcon;

    public SourceBrowsePage(IBrowsableAdapter source, string? initialQuery = null)
    {
        InitializeComponent();
        _source = source;
        _service = new DiscoverService(new WebViewCloudflareBypass());
        _sheets = new SourceBrowseSheetsController(this, source, OnDownloadTapped);

        TitleLabel.Text = source.SiteName;
        SearchEntry.TextChanged += (_, e) =>
            SearchClearBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);

        bool isEnglishSource = source.SiteName.Contains("noveldex.io", StringComparison.OrdinalIgnoreCase);
        TranslateToggleBtn.IsVisible = !isEnglishSource;

        if (source.Filters != null && source.Filters.Count > 0)
        {
            FilterPillsStack.Children.Clear();
            _customFilterPills.Clear();
            _activeFilter = source.Filters[0];

            foreach (var filter in source.Filters)
            {
                var pill = BuildFilterPill(filter);
                _customFilterPills.Add((pill, filter));
                FilterPillsStack.Children.Add(pill);
            }
        }
        else
        {
            PillTop500.IsVisible = source is ShukuBrowse;
        }

        if (!string.IsNullOrWhiteSpace(initialQuery))
        {
            _query = initialQuery;
            _mode = BrowseMode.Search;
            SearchEntry.Text = initialQuery;
            SearchClearBtn.IsVisible = true;
        }

        RefreshPills();
        RefreshViewToggle();
        RefreshTranslateToggle();
        ListScroll.Scrolled += OnListScrolled;
        _ = LoadPageAsync(reset: true);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        MainActivity.Instance?.SetTabBarVisible(false);

        if (_openedWebViewForCf)
        {
            _openedWebViewForCf = false;
            _ = LoadPageAsync(reset: true);
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        var navStack = Navigation?.NavigationStack ?? Shell.Current?.Navigation?.NavigationStack;
        bool isPopped = Navigation == null || !Navigation.NavigationStack.Contains(this);
        if (!isPopped) return;

        try
        {
            _browseCts?.Cancel();
            _browseCts?.Dispose();
            _browseCts = null;
        }
        catch { }

        var previousPage = navStack?.LastOrDefault(p => p != this);
        if (previousPage == null ||
            (previousPage is not AboutPage &&
             previousPage is not SourceBrowsePage &&
             previousPage is not WebBrowsePage &&
             previousPage is not ShukaQuestPage))
        {
            MainActivity.Instance?.SetTabBarVisible(true);
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (_sheets.IsDetailSheetOpen)
        {
            _ = _sheets.HideNovelDetailAsync();
            return true;
        }
        _ = Shell.Current.Navigation.PopAsync();
        return true;
    }

    private async void OnBackTapped(object sender, TappedEventArgs e)
        => await Shell.Current.Navigation.PopAsync();

    private void OnViewToggleTapped(object sender, TappedEventArgs e)
    {
        var homeUrl = _source?.HomeUrl ?? _source?.GetRecentUrl(1);
        if (string.IsNullOrWhiteSpace(homeUrl)) return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var nav = Shell.Current?.Navigation;
                if (nav == null || nav.NavigationStack?.LastOrDefault() is WebBrowsePage) return;
                var page = new WebBrowsePage(homeUrl)
                {
                    OnUrlFetched = url => MainPage.Instance?.FillUrlFromWebView(url)
                };
                await nav.PushAsync(page, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SourceBrowsePage] ViewToggle open web error: {ex.Message}");
            }
        });
    }

    private void RefreshViewToggle()
    {
        ViewToggleIcon.Text = "\uE157";
        ViewToggleBtn.AutomationId = "Open in Web Browser";
    }

    private void RefreshTranslateToggle()
    {
        if (_translateTitles)
        {
            TranslateToggleIcon.TextColor = Colors.White;
            TranslateToggleIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");
        }
        else
        {
            TranslateToggleIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        }
    }

    private async void OnTranslateToggleTapped(object sender, TappedEventArgs e)
    {
        _translateTitles = !_translateTitles;
        RefreshTranslateToggle();

        if (_translateTitles)
            await TranslateAllTitlesAsync();
        else
            RebuildNovelGrid();
    }

    private async Task TranslateAllTitlesAsync()
    {
        if (_loadedNovels.Count == 0) return;

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var translator = new Translator(http);

        var untranslated = _loadedNovels
            .Where(n => !string.IsNullOrWhiteSpace(n.Title) && !_translatedTitles.ContainsKey(n.Title))
            .ToList();

        if (untranslated.Count == 0) return;

        foreach (var novel in untranslated)
        {
            if (!_translateTitles) break;
            try
            {
                var translated = await translator.TranslateTitle(novel.Title);
                if (!string.IsNullOrWhiteSpace(translated) &&
                    !string.Equals(translated, novel.Title, StringComparison.OrdinalIgnoreCase))
                {
                    _translatedTitles[novel.Title] = translated;
                }
            }
            catch { }
            await Task.Delay(50);
        }

        RebuildNovelGrid();
    }

    // ── Adaptive grid layout ─────────────────────────────────────────────────

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width > 0 && Math.Abs(width - _pageWidth) > 1)
        {
            _pageWidth = width;
            if (NovelList.Children.Count > 0)
                RebuildNovelGrid();
        }
    }

    private void RebuildNovelGrid()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            NovelList.BatchBegin();
            try
            {
                NovelList.Children.Clear();
                RenderNovelsIntoGrid(new List<NovelEntry>(_loadedNovels));
                if (_hasMore)
                    NovelList.Children.Add(BuildLoadMoreButton());
            }
            finally
            {
                NovelList.BatchCommit();
            }
        });
    }

    private static double GetFallbackDisplayWidth()
    {
        try
        {
            double density = DeviceDisplay.Current.MainDisplayInfo.Density;
            if (density <= 0) density = 1.0;
            double w = DeviceDisplay.Current.MainDisplayInfo.Width / density;
            return w > 0 ? w : 360;
        }
        catch
        {
            return 360;
        }
    }

    private void RenderNovelsIntoGrid(IEnumerable<NovelEntry> novels)
    {
        double effectiveWidth = _pageWidth > 0
            ? _pageWidth
            : (Width > 0 ? Width : (ListScroll.Width > 0 ? ListScroll.Width : GetFallbackDisplayWidth()));

        int cols = effectiveWidth switch
        {
            > 750 => 6,
            > 550 => 5,
            > 420 => 4,
            _ => 3,
        };

        const double colSpacing = 6;
        const double horizontalPadding = 32; // NovelList Padding="16,12,16,40"
        double? cardWidth = effectiveWidth > horizontalPadding
            ? Math.Max(60, (effectiveWidth - horizontalPadding - (cols - 1) * colSpacing) / cols)
            : null;

        var list = novels.ToList();
        var token = _browseCts?.Token ?? CancellationToken.None;
        var rows = NovelCardBuilder.BuildAdaptiveGridRows(
            list,
            cols,
            columnSpacing: colSpacing,
            novel =>
            {
                string? translated = _translateTitles && !string.IsNullOrWhiteSpace(novel.Title) &&
                                     _translatedTitles.TryGetValue(novel.Title, out var tr)
                    ? tr
                    : null;

                return NovelCardBuilder.BuildCompactBrowseCard(
                    novel,
                    translated,
                    _source.HomeUrl,
                    token,
                    HandleCardTapAsync,
                    n => _ = _sheets.ShowImageContextMenuAsync(
                        string.IsNullOrWhiteSpace(n.CoverUrl) ? null : n.CoverUrl.Trim(),
                        n.Title,
                        n.Url),
                    cardWidth);
            },
            padLastRowWithFiller: false);

        NovelList.BatchBegin();
        try
        {
            foreach (var r in rows)
                NovelList.Children.Add(r);
        }
        finally
        {
            NovelList.BatchCommit();
        }
    }

    // ── Filter pills & Search ────────────────────────────────────────────────

    private async void OnRecentTapped(object sender, TappedEventArgs e)
        => await SwitchBrowseModeAsync(BrowseMode.Recent);

    private async void OnPopularTapped(object sender, TappedEventArgs e)
        => await SwitchBrowseModeAsync(BrowseMode.Popular);

    private async void OnTop500Tapped(object sender, TappedEventArgs e)
        => await SwitchBrowseModeAsync(BrowseMode.Top500);

    private async Task SwitchBrowseModeAsync(BrowseMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        _query = "";
        SearchEntry.Text = "";
        RefreshPills();
        await LoadPageAsync(reset: true);
    }

    private Border BuildFilterPill(SourceFilter filter)
    {
        var label = new Label { Text = filter.Name, FontSize = 12, FontAttributes = FontAttributes.Bold };
        var pill = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            Padding = new Thickness(14, 6),
            Content = label
        };

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (_activeFilter == filter && _mode != BrowseMode.Search) return;
            _activeFilter = filter;
            _mode = BrowseMode.Recent;
            _query = "";
            SearchEntry.Text = "";
            RefreshPills();
            await LoadPageAsync(reset: true);
        };

        label.GestureRecognizers.Add(tap);
        pill.GestureRecognizers.Add(tap);
        return pill;
    }

    private void RefreshPills()
    {
        if (_source.Filters != null && _source.Filters.Count > 0)
        {
            foreach (var (pill, filter) in _customFilterPills)
                SetPillActive(pill, filter == _activeFilter && _mode != BrowseMode.Search);
        }
        else
        {
            SetPillActive(PillRecent, _mode == BrowseMode.Recent);
            SetPillActive(PillPopular, _mode == BrowseMode.Popular);
            if (PillTop500 != null)
                SetPillActive(PillTop500, _mode == BrowseMode.Top500);
        }
    }

    private static void SetPillActive(Border pill, bool active)
    {
        pill.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgInput");
        pill.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        if (pill.Content is Label lbl)
            lbl.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
    }

    private async void OnSearchCompleted(object sender, EventArgs e)
    {
        string q = SearchEntry.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(q)) return;
        _query = q;
        _mode = BrowseMode.Search;
        RefreshPills();
        await LoadPageAsync(reset: true);
    }

    private async void OnSearchClearTapped(object sender, TappedEventArgs e)
    {
        SearchEntry.Text = "";
        _query = "";
        SearchClearBtn.IsVisible = false;
        _mode = BrowseMode.Recent;
        if (_source.Filters != null && _source.Filters.Count > 0)
            _activeFilter = _source.Filters[0];
        RefreshPills();
        await LoadPageAsync(reset: true);
    }

    // ── Pagination & Loading ─────────────────────────────────────────────────

    private async Task LoadPageAsync(bool reset = false)
    {
        if (Interlocked.CompareExchange(ref _isLoadingPage, 1, 0) != 0) return;
        if (!reset && !_hasMore)
        {
            Interlocked.Exchange(ref _isLoadingPage, 0);
            return;
        }

        if (reset)
        {
            _page = 1;
            _hasMore = true;
            try
            {
                _browseCts?.Cancel();
                _browseCts?.Dispose();
            }
            catch { }
            _browseCts = new CancellationTokenSource();

            MainThread.BeginInvokeOnMainThread(() =>
            {
                _loadedNovels.Clear();
                NovelList.Children.Clear();
                LoadingState.IsVisible = true;
                EmptyState.IsVisible = false;
                ListRefreshView.IsVisible = false;
            });
        }
        else if (_browseCts == null || _browseCts.IsCancellationRequested)
        {
            _browseCts = new CancellationTokenSource();
        }

        bool dispatchedToMain = false;
        try
        {
            int timeoutSec = _source.RequiresCfBypass ? 30 : 90;
            using var browseTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(browseTimeoutCts.Token, _browseCts.Token);

            ListingPage result = _mode switch
            {
                BrowseMode.Popular => await _service.GetPopularAsync(_source, _page, ct: linkedCts.Token),
                BrowseMode.Top500 => await GetTop500PageAsync(_source, _page),
                BrowseMode.Search => await _service.SearchAsync(_source, _query, _page, ct: linkedCts.Token),
                _ => _activeFilter != null
                    ? await _service.FetchPageAsync(_source, _activeFilter.UrlGenerator(_page), ct: linkedCts.Token)
                    : await _service.GetRecentAsync(_source, _page, ct: linkedCts.Token),
            };

            _hasMore = result.HasNextPage;
            _page++;

            dispatchedToMain = true;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    LoadingState.IsVisible = false;

                    if (result.Novels.Count == 0 && reset)
                    {
                        EmptyState.IsVisible = true;
                        ListRefreshView.IsVisible = false;
                        return;
                    }

                    ListRefreshView.IsVisible = true;
                    EmptyState.IsVisible = false;

                    NovelList.BatchBegin();
                    try
                    {
                        var oldLoadMore = NovelList.Children.LastOrDefault(
                            c => c is Border b && b.AutomationId == "LoadMoreBtn");
                        if (oldLoadMore != null) NovelList.Children.Remove(oldLoadMore);

                        _loadedNovels.AddRange(result.Novels);
                        RenderNovelsIntoGrid(result.Novels);

                        if (_hasMore)
                            NovelList.Children.Add(BuildLoadMoreButton());
                    }
                    finally
                    {
                        NovelList.BatchCommit();
                    }

                    if (_translateTitles)
                        _ = TranslateAllTitlesAsync();
                }
                finally
                {
                    Interlocked.Exchange(ref _isLoadingPage, 0);
                }
            });
        }
        catch (Exception ex)
        {
            dispatchedToMain = true;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    LoadingState.IsVisible = false;
                    if ((ex is CloudflareExpiredException || ex.InnerException is CloudflareExpiredException) &&
                        NovelList.Children.Count == 0)
                    {
                        ShowWebViewOnlyState();
                        return;
                    }

                    EmptyState.IsVisible = NovelList.Children.Count == 0;
                    ListRefreshView.IsVisible = NovelList.Children.Count > 0;
                    if (NovelList.Children.Count == 0)
                    {
                        var errLabel = new Label
                        {
                            Text = $"Failed to load: {ex.Message}",
                            FontSize = 12,
                            HorizontalOptions = LayoutOptions.Center,
                            Margin = new Thickness(16),
                        };
                        errLabel.SetDynamicResource(Label.TextColorProperty, "Danger");
                        NovelList.Children.Add(errLabel);
                        ListRefreshView.IsVisible = true;
                        EmptyState.IsVisible = false;
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _isLoadingPage, 0);
                }
            });
        }
        finally
        {
            if (!dispatchedToMain)
                Interlocked.Exchange(ref _isLoadingPage, 0);
        }
    }

    private async Task<ListingPage> GetTop500PageAsync(IBrowsableAdapter source, int page)
    {
        if (source is ShukuBrowse shuku)
            return await _service.FetchPageAsync(source, shuku.GetTop500Url(page));
        return await _service.GetPopularAsync(source, page);
    }

    private void ShowWebViewOnlyState()
    {
        EmptyState.IsVisible = false;
        ListRefreshView.IsVisible = true;
        NovelList.Children.Clear();

        var icon = new Label
        {
            Text = "\uE894",
            FontFamily = "MaterialSymbols",
            FontSize = 48,
            HorizontalOptions = LayoutOptions.Center,
        };
        icon.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var heading = new Label
        {
            Text = "Browse in WebView",
            FontSize = 16,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
        };
        heading.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var sub = new Label
        {
            Text = $"{_source.SiteName} is protected by Cloudflare.\n" +
                   "Open it in WebView to pass the security check,\n" +
                   "then tap Retry to load the browse list.",
            FontSize = 13,
            HorizontalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center,
        };
        sub.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var btnLabel = new Label
        {
            Text = "Open in WebView",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        btnLabel.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        var openBtn = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            HeightRequest = 46,
            Padding = new Thickness(24, 0),
            HorizontalOptions = LayoutOptions.Center,
            Content = btnLabel,
        };
        openBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        openBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await openBtn.ScaleToAsync(0.95, 60, Easing.CubicOut);
                await openBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                var homeUrl = _source.HomeUrl;
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    try
                    {
                        var nav = Shell.Current?.Navigation;
                        if (nav == null) return;
                        _openedWebViewForCf = true;
                        var page = new WebBrowsePage(homeUrl)
                        {
                            OnUrlFetched = url => MainPage.Instance?.FillUrlFromWebView(url)
                        };
                        await nav.PushAsync(page, true);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[SourceBrowsePage] WebViewOnly open error: {ex.Message}");
                    }
                });
            })
        });

        var retryBtnLabel = new Label
        {
            Text = "Retry",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        retryBtnLabel.SetDynamicResource(Label.TextColorProperty, "Accent");

        var retryBtn = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            HeightRequest = 46,
            Padding = new Thickness(24, 0),
            HorizontalOptions = LayoutOptions.Center,
            BackgroundColor = Colors.Transparent,
            Content = retryBtnLabel,
        };
        retryBtn.SetDynamicResource(Border.StrokeProperty, "Accent");
        retryBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await retryBtn.ScaleToAsync(0.95, 60, Easing.CubicOut);
                await retryBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                await LoadPageAsync(reset: true);
            })
        });

        NovelList.Children.Add(new VerticalStackLayout
        {
            Spacing = 14,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Margin = new Thickness(24, 60),
            Children = { icon, heading, sub, openBtn, retryBtn },
        });
    }

    private async Task HandleCardTapAsync(NovelEntry novel)
    {
        if (_cardViewMode)
        {
            await _sheets.ShowNovelDetailAsync(novel, _browseCts?.Token ?? CancellationToken.None);
            return;
        }

        if (Shell.Current?.Navigation == null) return;
        if (Shell.Current.Navigation.NavigationStack?.LastOrDefault() is WebBrowsePage) return;

        var novelUrl = novel.Url;
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var nav = Shell.Current?.Navigation;
                if (nav != null)
                    await nav.PushAsync(new WebBrowsePage(novelUrl)
                    {
                        OnUrlFetched = url => MainPage.Instance?.FillUrlFromWebView(url)
                    }, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SourceBrowsePage] WebView nav error: {ex.Message}");
            }
        });
    }

    private void OnListScrolled(object? sender, ScrolledEventArgs e)
    {
        if (Interlocked.CompareExchange(ref _isLoadingPage, 0, 0) != 0 || !_hasMore) return;

        long now = Environment.TickCount64;
        if (now - _lastScrollCheckTicks < 80) return;
        _lastScrollCheckTicks = now;

        double scrollBottom = e.ScrollY + ListScroll.Height;
        double contentHeight = ListScroll.ContentSize.Height;
        if (contentHeight > 0 && scrollBottom >= contentHeight - 500)
            _ = LoadPageAsync(reset: false);
    }

    private async void OnListRefreshing(object? sender, EventArgs e)
    {
        await LoadPageAsync(reset: true);
        ListRefreshView.IsRefreshing = false;
    }

    private View BuildLoadMoreButton()
    {
        var lbl = new Label
        {
            Text = "Load more",
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        lbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var btn = new Border
        {
            AutomationId = "LoadMoreBtn",
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            HeightRequest = 44,
            HorizontalOptions = LayoutOptions.Fill,
            Content = lbl,
        };
        btn.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        btn.SetDynamicResource(Border.StrokeProperty, "Stroke");

        btn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                NovelList.Children.Remove(btn);
                await LoadPageAsync(reset: false);
            })
        });

        return btn;
    }

    private void OnDownloadTapped(NovelEntry novel)
    {
        LongPressBehavior.TriggerLightHaptic();

        bool isEnglishSource = _source.SiteName.Contains("noveldex.io", StringComparison.OrdinalIgnoreCase);
        bool? translateOverride = isEnglishSource ? false : null;

        var existing = Services.DownloadManager.Instance.FindExisting(novel.Url);
        if (existing != null)
        {
            switch (existing.Status)
            {
                case Services.DownloadStatus.Downloading:
                case Services.DownloadStatus.Resuming:
                case Services.DownloadStatus.Pending:
                    return;

                case Services.DownloadStatus.Paused:
                    Services.DownloadManager.Instance.Retry(existing);
                    return;

                case Services.DownloadStatus.Completed:
                    Services.DownloadManager.Instance.Dismiss(existing);
                    break;
            }
        }

        Services.DownloadManager.Instance.Enqueue(novel.Url, 0,
            string.IsNullOrWhiteSpace(novel.CoverUrl) ? null : novel.CoverUrl,
            translate: translateOverride);
    }

    // ── Bottom sheet XAML event forwarding ───────────────────────────────────

    private async void OnImageContextMenuOverlayTapped(object sender, TappedEventArgs e)
        => await _sheets.HideImageContextMenuSheetAsync();

    private void OnImageContextMenuSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnImageContextMenuCloseTapped(object sender, TappedEventArgs e)
        => await _sheets.HideImageContextMenuSheetAsync();

    private async void OnImageContextMenuOpenNewTabTapped(object sender, TappedEventArgs e)
        => await _sheets.OpenContextImageInNewTabAsync();

    private async void OnImageContextMenuCopyImageTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextImageAsync();

    private async void OnImageContextMenuCopyTitleTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextTitleAsync();

    private async void OnImageContextMenuFetchTapped(object sender, TappedEventArgs e)
        => await _sheets.FetchContextNovelUrlAsync();

    private async void OnImageContextMenuCopyNovelUrlTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextNovelUrlAsync();

    private async void OnImageContextMenuCopyUrlTapped(object sender, TappedEventArgs e)
        => await _sheets.CopyContextImageUrlAsync();

    private void OnNovelDetailOverlayTapped(object sender, TappedEventArgs e)
        => _ = _sheets.HideNovelDetailAsync();

    private void OnNovelDetailSheetTapped(object sender, TappedEventArgs e) { }

    private void OnNovelDetailCloseTapped(object sender, TappedEventArgs e)
        => _ = _sheets.HideNovelDetailAsync();

    private async void OnTranslateTapped(object sender, TappedEventArgs e)
        => await _sheets.ToggleDetailTranslationAsync();

    private void OnDetailOpenWebTapped(object sender, TappedEventArgs e)
        => _sheets.OpenDetailInWeb();

    private async void OnDetailMenuTapped(object sender, TappedEventArgs e)
        => await _sheets.OpenDetailMenuAsync();

    private void OnDetailBookmarkTapped(object sender, TappedEventArgs e)
        => _sheets.ToggleDetailBookmark();

    private async void OnDetailDownloadTapped(object sender, TappedEventArgs e)
        => await _sheets.DownloadFromDetailAsync();
}
