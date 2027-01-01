using System.ComponentModel;
using System.Runtime.CompilerServices;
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
    private volatile bool _pendingLoadMore;
    private const int MinViewportFillCount = 20;
    private bool _hasMore = true;
    private string _query = "";

    private static readonly HttpClient _translateHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly bool _cardViewMode = true;
    private bool _translateTitles;
    private bool _isVisible;
    private double _pageWidth;
    private double _cardWidth = 106;
    private double _cardHeight = 160;
    private CancellationTokenSource? _browseCts;
    private bool _openedWebViewForCf;
    private View? _loadMoreButton;

    private readonly ObservableCollectionEx<BrowseNovelDisplayItem> _displayNovels = new();
    private readonly List<NovelEntry> _loadedNovels = new();
    private readonly Dictionary<string, string> _translatedTitles = new(StringComparer.OrdinalIgnoreCase);

    private sealed class BrowseNovelDisplayItem : INotifyPropertyChanged
    {
        private string _displayTitle;
        private double _cardWidth;
        private double _cardHeight;

        public NovelEntry Novel { get; }

        public string DisplayTitle
        {
            get => _displayTitle;
            set
            {
                if (_displayTitle == value) return;
                _displayTitle = value;
                OnPropertyChanged();
            }
        }

        public double CardWidth
        {
            get => _cardWidth;
            set
            {
                if (Math.Abs(_cardWidth - value) < 0.1) return;
                _cardWidth = value;
                OnPropertyChanged();
            }
        }

        public double CardHeight
        {
            get => _cardHeight;
            set
            {
                if (Math.Abs(_cardHeight - value) < 0.1) return;
                _cardHeight = value;
                OnPropertyChanged();
            }
        }

        public BrowseNovelDisplayItem(NovelEntry novel, string displayTitle, double cardWidth, double cardHeight)
        {
            Novel = novel;
            _displayTitle = displayTitle;
            _cardWidth = cardWidth;
            _cardHeight = cardHeight;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private sealed class BrowseNovelCard : ContentView
    {
        private static readonly ImageSource PlaceholderLilySource = ImageSource.FromFile("lily.png");

        private readonly Border _card;
        private readonly Image _coverImg;
        private readonly Image _lilyImg;
        private readonly Grid _placeholderGrid;
        private readonly Label _titleLbl;
        private readonly bool _isMetadataOnlySource;
        private readonly Label? _metaTopLbl;
        private readonly Label? _metaAuthorLbl;
        private readonly Label? _metaTagsLbl;
        private readonly Label? _metaDescLbl;
        private readonly string? _referrerUrl;
        private readonly Func<NovelEntry, Task> _onTapAsync;
        private readonly Action<NovelEntry> _onLongPress;
        private BrowseNovelDisplayItem? _item;
        private CancellationTokenSource? _coverCts;
        private string? _activeCoverUrl;

        public BrowseNovelCard(
            string? referrerUrl,
            double initialWidth,
            double initialHeight,
            bool isMetadataOnlySource,
            Func<NovelEntry, Task> onTapAsync,
            Action<NovelEntry> onLongPress)
        {
            _referrerUrl = referrerUrl;
            _isMetadataOnlySource = isMetadataOnlySource;
            _onTapAsync = onTapAsync;
            _onLongPress = onLongPress;

            _lilyImg = new Image
            {
                Aspect = Aspect.AspectFit,
                WidthRequest = 28,
                HeightRequest = 28,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
                Opacity = 0.4,
            };

            _placeholderGrid = new Grid
            {
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
            };
            _placeholderGrid.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
            if (isMetadataOnlySource)
            {
                var badgeLbl = new Label
                {
                    Text = "JJWXC",
                    FontSize = 8.5,
                    FontAttributes = FontAttributes.Bold,
                };
                badgeLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

                var badge = new Border
                {
                    StrokeThickness = 0,
                    StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 4 },
                    Padding = new Thickness(4, 1),
                    VerticalOptions = LayoutOptions.Center,
                    Content = badgeLbl,
                };
                badge.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");

                _metaTopLbl = new Label
                {
                    FontSize = 8.5,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1,
                    VerticalOptions = LayoutOptions.Center,
                };
                _metaTopLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

                var topRow = new HorizontalStackLayout
                {
                    Spacing = 4,
                    Children = { badge, _metaTopLbl },
                };

                _metaAuthorLbl = new Label
                {
                    FontSize = 9.5,
                    FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1,
                };
                _metaAuthorLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

                _metaTagsLbl = new Label
                {
                    FontSize = 8.5,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 1,
                };
                _metaTagsLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

                _metaDescLbl = new Label
                {
                    FontSize = 8.5,
                    LineBreakMode = LineBreakMode.TailTruncation,
                    MaxLines = 3,
                };
                _metaDescLbl.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

                var metaStack = new VerticalStackLayout
                {
                    Spacing = 2,
                    Padding = new Thickness(6, 6, 6, 36),
                    VerticalOptions = LayoutOptions.Start,
                    Children = { topRow, _metaAuthorLbl, _metaTagsLbl, _metaDescLbl },
                };
                _placeholderGrid.Add(metaStack);
            }
            else
            {
                _placeholderGrid.Add(_lilyImg);
            }

            _coverImg = new Image
            {
                Aspect = Aspect.AspectFill,
                WidthRequest = Math.Max(40, initialWidth - 2),
                HeightRequest = Math.Max(60, initialHeight - 2),
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
                Opacity = 0,
            };

            _titleLbl = new Label
            {
                FontSize = 10,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 2,
                Margin = new Thickness(4, 2),
            };

            // Plain Grid clipped by _card's outer RoundRectangle(10) avoids nested Path clipping on every cell.
            var titleOverlay = new Grid
            {
                BackgroundColor = Color.FromRgba(0, 0, 0, 170),
                VerticalOptions = LayoutOptions.End,
                HorizontalOptions = LayoutOptions.Fill,
                Children = { _titleLbl },
            };

            var cardGrid = new Grid
            {
                HorizontalOptions = LayoutOptions.Fill,
                VerticalOptions = LayoutOptions.Fill,
            };
            cardGrid.Add(_placeholderGrid);
            cardGrid.Add(_coverImg);
            cardGrid.Add(titleOverlay);

            _card = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(0),
                HeightRequest = initialHeight,
                HorizontalOptions = LayoutOptions.Fill,
                Content = cardGrid,
            };
            _card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
            _card.SetDynamicResource(Border.StrokeProperty, "Stroke");

            var longPress = _card.AttachLongPress(() =>
            {
                if (_item != null)
                    _onLongPress(_item.Novel);
            }, delayMs: 500);

            _card.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    if (longPress.ConsumeLongPress() || _item == null) return;
                    var novel = _item.Novel;
                    await _card.ScaleToAsync(0.95, 55, Easing.CubicOut);
                    await _card.ScaleToAsync(1.0, 55, Easing.SpringOut);
                    await _onTapAsync(novel);
                })
            });

            Content = _card;
        }

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();

            var next = BindingContext as BrowseNovelDisplayItem;
            if (ReferenceEquals(_item, next))
                return;

            if (_item != null)
                _item.PropertyChanged -= OnItemPropertyChanged;

            _coverCts?.Cancel();
            _coverCts?.Dispose();
            _coverCts = null;

            _item = next;
            if (_item == null)
            {
                _activeCoverUrl = null;
                _coverImg.Source = null;
                _coverImg.Opacity = 0;
                _lilyImg.Source = null;
                _placeholderGrid.Opacity = 1;
                return;
            }

            _item.PropertyChanged += OnItemPropertyChanged;
            ApplySize();
            ApplyTitle();
            LoadCover();
        }

        protected override void OnHandlerChanging(HandlerChangingEventArgs args)
        {
            base.OnHandlerChanging(args);
            if (args.NewHandler == null)
            {
                if (_item != null)
                {
                    _item.PropertyChanged -= OnItemPropertyChanged;
                    _item = null;
                }
                var cts = Interlocked.Exchange(ref _coverCts, null);
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                    try { cts.Dispose(); } catch { }
                }
                _activeCoverUrl = null;
                _coverImg.Source = null;
                _coverImg.Opacity = 0;
            }
        }

        private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_item == null) return;
                if (e.PropertyName == nameof(BrowseNovelDisplayItem.DisplayTitle))
                    ApplyTitle();
                else if (e.PropertyName == nameof(BrowseNovelDisplayItem.CardWidth) ||
                         e.PropertyName == nameof(BrowseNovelDisplayItem.CardHeight))
                    ApplySize();
            });
        }

        private void ApplyTitle()
        {
            if (_item != null && _titleLbl.Text != _item.DisplayTitle)
                _titleLbl.Text = _item.DisplayTitle;

            if (_isMetadataOnlySource && _item?.Novel is { } novel)
            {
                if (_metaTopLbl != null)
                {
                    string top = novel.ChapterText ?? "";
                    if (_metaTopLbl.Text != top)
                        _metaTopLbl.Text = top;
                }
                if (_metaAuthorLbl != null)
                {
                    string author = string.IsNullOrWhiteSpace(novel.Author) ? "" : novel.Author;
                    if (_metaAuthorLbl.Text != author)
                        _metaAuthorLbl.Text = author;
                }
                if (_metaTagsLbl != null)
                {
                    string tags = novel.Tags ?? "";
                    if (_metaTagsLbl.Text != tags)
                        _metaTagsLbl.Text = tags;
                }
                if (_metaDescLbl != null)
                {
                    string desc = novel.Description ?? "";
                    if (_metaDescLbl.Text != desc)
                        _metaDescLbl.Text = desc;
                }
            }
        }

        private void ApplySize()
        {
            if (_item == null) return;
            if (_item.CardHeight > 0 && Math.Abs(_card.HeightRequest - _item.CardHeight) > 0.1)
                _card.HeightRequest = _item.CardHeight;

            if (_item.CardWidth > 2 && _item.CardHeight > 2)
            {
                double innerW = _item.CardWidth - 2;
                double innerH = _item.CardHeight - 2;
                if (Math.Abs(_coverImg.WidthRequest - innerW) > 0.1)
                    _coverImg.WidthRequest = innerW;
                if (Math.Abs(_coverImg.HeightRequest - innerH) > 0.1)
                    _coverImg.HeightRequest = innerH;
            }
        }

        private void LoadCover()
        {
            var novel = _item?.Novel;
            string? coverUrl = novel?.CoverUrl;
            if (string.IsNullOrWhiteSpace(coverUrl) || !Uri.TryCreate(coverUrl, UriKind.Absolute, out _))
            {
                _activeCoverUrl = null;
                if (_coverImg.Source != null)
                    _coverImg.Source = null;
                _coverImg.Opacity = 0;
                if (_isMetadataOnlySource)
                    _lilyImg.Source = null;
                else if (!ReferenceEquals(_lilyImg.Source, PlaceholderLilySource))
                    _lilyImg.Source = PlaceholderLilySource;
                _placeholderGrid.Opacity = 1;
                return;
            }

            if (string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal) && _coverImg.Source != null)
                return;

            _activeCoverUrl = coverUrl;

            var cached = CoverImageCacheService.GetCachedThumbnailImage(coverUrl);
            if (cached != null)
            {
                if (!ReferenceEquals(_coverImg.Source, cached))
                    _coverImg.Source = cached;
                _coverImg.Opacity = 1;
                _lilyImg.Source = null;
                _placeholderGrid.Opacity = 0;
                return;
            }

            if (_coverImg.Source != null)
                _coverImg.Source = null;
            _coverImg.Opacity = 0;
            if (!ReferenceEquals(_lilyImg.Source, PlaceholderLilySource))
                _lilyImg.Source = PlaceholderLilySource;
            _placeholderGrid.Opacity = 1;

            var prevCts = Interlocked.Exchange(ref _coverCts, null);
            if (prevCts != null)
            {
                try { prevCts.Cancel(); } catch { }
                try { prevCts.Dispose(); } catch { }
            }

            var cts = new CancellationTokenSource();
            _coverCts = cts;
            var token = cts.Token;
            var expectedNovel = novel;

            _ = Task.Run(async () =>
            {
                try
                {
                    // Brief yield lets fast fling scrolls cancel off-screen cards before
                    // claiming a network/decode slot.
                    await Task.Delay(20, token);
                    var thumbSource = await CoverImageCacheService.GetOrFetchThumbnailImageAsync(
                        coverUrl, _referrerUrl, token);
                    if (thumbSource == null || token.IsCancellationRequested)
                        return;

                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (token.IsCancellationRequested ||
                            !ReferenceEquals(_item?.Novel, expectedNovel) ||
                            !string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal))
                            return;

                        if (!ReferenceEquals(_coverImg.Source, thumbSource))
                            _coverImg.Source = thumbSource;
                        _coverImg.Opacity = 1;
                        _lilyImg.Source = null;
                        _placeholderGrid.Opacity = 0;
                    });
                }
                catch (OperationCanceledException) { }
                catch { }
                finally
                {
                    if (Interlocked.CompareExchange(ref _coverCts, null, cts) == cts)
                    {
                        try { cts.Dispose(); } catch { }
                    }
                }
            }, token);
        }
    }

    private SourceFilter? _activeFilter;
    private readonly List<(Border Pill, SourceFilter Filter)> _customFilterPills = new();
    private readonly JjwxcFilterState? _jjwxcFilterState;
    private readonly JjwxcFilterSheetController? _jjwxcFilterController;
    private readonly MtlNovelFilterState? _mtlNovelFilterState;
    private readonly MtlNovelFilterSheetController? _mtlNovelFilterController;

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
    internal Label UiDetailTagsLabel => DetailTagsLabel;
    internal Label UiDetailSummaryLabel => DetailSummaryLabel;
    internal Label UiDetailNoSummaryLabel => DetailNoSummaryLabel;
    internal Label UiDetailBookmarkIcon => DetailBookmarkIcon;
    internal VerticalStackLayout UiDetailFindScopeRow => DetailFindScopeRow;
    internal Border UiDetailScopeGlobalChip => DetailScopeGlobalChip;
    internal Label UiDetailScopeGlobalLabel => DetailScopeGlobalLabel;
    internal Border UiDetailScopeSelectedChip => DetailScopeSelectedChip;
    internal Label UiDetailScopeSelectedLabel => DetailScopeSelectedLabel;
    internal Border UiDetailScopePinnedChip => DetailScopePinnedChip;
    internal Label UiDetailScopePinnedLabel => DetailScopePinnedLabel;
    internal Border UiDetailDownloadBtn => DetailDownloadBtn;
    internal Border UiDetailFindInSourcesBtn => DetailFindInSourcesBtn;
    internal Label UiDetailFindInSourcesLabel => DetailFindInSourcesLabel;
    internal Grid UiJjwxcFilterSheetOverlay => JjwxcFilterSheetOverlay;
    internal Border UiJjwxcFilterSheet => JjwxcFilterSheet;
    internal Label UiJjwxcFilterTitleLabel => JjwxcFilterTitleLabel;
    internal Label UiJjwxcFilterSubtitleLabel => JjwxcFilterSubtitleLabel;
    internal Label UiJjwxcFilterResetLabel => JjwxcFilterResetLabel;
    internal VerticalStackLayout UiJjwxcFilterGroupsHost => JjwxcFilterGroupsHost;
    internal Label UiJjwxcFilterApplyLabel => JjwxcFilterApplyLabel;

    public SourceBrowsePage(IBrowsableAdapter source, string? initialQuery = null)
    {
        InitializeComponent();
        _source = source;
        _service = new DiscoverService(new WebViewCloudflareBypass());
        _sheets = new SourceBrowseSheetsController(this, source, OnDownloadTapped);

        TitleLabel.Text = source.SiteName;
        if (source is JjwxcBrowse)
            SearchEntry.Placeholder = "Search JJWXC (title, author, tags)...";
        SearchEntry.TextChanged += (_, e) =>
            SearchClearBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);

        bool isEnglishSource = BookService.IsEnglishOnlySource(source.SiteName);
        TranslateToggleBtn.IsVisible = !isEnglishSource;

        if (source is JjwxcBrowse)
        {
            _jjwxcFilterState = new JjwxcFilterState();
            _jjwxcFilterController = new JjwxcFilterSheetController(
                this,
                _jjwxcFilterState,
                async () =>
                {
                    _jjwxcFilterController?.BuildTopBarPills(FilterPillsStack);
                    await LoadPageAsync(reset: true);
                });
            _jjwxcFilterController.BuildTopBarPills(FilterPillsStack);
            _jjwxcFilterController.PreloadLiveTags();
        }
        else if (source is MtlNovelBrowse)
        {
            _mtlNovelFilterState = new MtlNovelFilterState();
            _mtlNovelFilterController = new MtlNovelFilterSheetController(
                this,
                _mtlNovelFilterState,
                async () =>
                {
                    _mode = BrowseMode.Recent;
                    _query = "";
                    SearchEntry.Text = "";
                    RefreshPills();
                    await LoadPageAsync(reset: true);
                });
            _mtlNovelFilterController.BuildTopBarPills(FilterPillsStack, isSearchMode: false);
        }
        else if (source.Filters != null && source.Filters.Count > 0)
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

        UpdateGridMetrics(GetFallbackDisplayWidth());

        ConfigureNovelCollectionViewRecycler(NovelCollectionView, itemCacheSize: 8, maxPoolPerType: 28, prewarmPoolCount: 14);

        NovelCollectionView.ItemTemplate = new DataTemplate(() => new BrowseNovelCard(
            _source.HomeUrl,
            _cardWidth,
            _cardHeight,
            _source is JjwxcBrowse,
            HandleCardTapAsync,
            n => _ = _sheets.ShowImageContextMenuAsync(
                string.IsNullOrWhiteSpace(n.CoverUrl) ? null : n.CoverUrl.Trim(),
                n.Title,
                n.Url)));
        NovelCollectionView.ItemsSource = _displayNovels;

        _ = LoadPageAsync(reset: true);
    }

    private void ConfigureNovelCollectionViewRecycler(
        CollectionView collectionView,
        int itemCacheSize,
        int maxPoolPerType,
        int prewarmPoolCount)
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
                rv.HasFixedSize = true;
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
            await Task.Delay(120);

            int batch = 0;
            while (_isVisible && rv.IsAttachedToWindow)
            {
                var adapter = rv.GetAdapter();
                if (adapter == null || adapter.ItemCount <= 6)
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
            System.Diagnostics.Debug.WriteLine($"[SourceBrowsePage] PrewarmRecyclerPoolAsync error: {ex.Message}");
        }
    }
#endif

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _isVisible = true;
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
        _isVisible = false;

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

        _sheets.Cleanup();
        try { _service.Dispose(); } catch { }
        _displayNovels.Reset(Array.Empty<BrowseNovelDisplayItem>());
        _loadedNovels.Clear();
        _translatedTitles.Clear();

        var previousPage = navStack?.LastOrDefault(p => p != this);
        if (previousPage == null ||
            (previousPage is not AboutPage &&
             previousPage is not BookmarksPage &&
             previousPage is not SourceBrowsePage &&
             previousPage is not WebBrowsePage &&
             previousPage is not ShukaQuestPage))
        {
            MainActivity.Instance?.SetTabBarVisible(true);
        }
    }

    protected override bool OnBackButtonPressed()
    {
        if (_jjwxcFilterController?.IsOpen == true)
        {
            _ = _jjwxcFilterController.HideAsync();
            return true;
        }
        if (_mtlNovelFilterController?.IsOpen == true)
        {
            _ = _mtlNovelFilterController.HideAsync();
            return true;
        }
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
            UpdateDisplayTitles();
    }

    private async Task TranslateAllTitlesAsync()
    {
        if (_loadedNovels.Count == 0) return;

        var translator = new Translator(_translateHttp);

        var untranslated = _loadedNovels
            .Where(n => !string.IsNullOrWhiteSpace(n.Title) && !_translatedTitles.ContainsKey(n.Title))
            .ToList();

        if (untranslated.Count == 0)
        {
            UpdateDisplayTitles();
            return;
        }

        bool anyTranslated = false;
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
                    anyTranslated = true;
                }
            }
            catch { }
            await Task.Delay(50);
        }

        if (anyTranslated)
            UpdateDisplayTitles();
    }

    private string GetDisplayTitle(NovelEntry novel)
    {
        string? translated = _translateTitles && !string.IsNullOrWhiteSpace(novel.Title) &&
                             _translatedTitles.TryGetValue(novel.Title, out var tr)
            ? tr
            : null;
        return NovelCardBuilder.CleanDisplayTitle(novel.Title, translated);
    }

    private void UpdateDisplayTitles()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            foreach (var item in _displayNovels)
                item.DisplayTitle = GetDisplayTitle(item.Novel);
        });
    }

    // ── Adaptive grid layout ─────────────────────────────────────────────────

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (width > 0 && Math.Abs(width - _pageWidth) > 1)
        {
            _pageWidth = width;
            UpdateGridMetrics(width);
        }
    }

    private void UpdateGridMetrics(double effectiveWidth)
    {
        int cols = effectiveWidth switch
        {
            > 750 => 6,
            > 550 => 5,
            > 420 => 4,
            _ => 3,
        };

        const double colSpacing = 6;
        const double horizontalPadding = 32;
        double cardWidth = effectiveWidth > horizontalPadding
            ? Math.Max(60, (effectiveWidth - horizontalPadding - (cols - 1) * colSpacing) / cols)
            : 100;
        double newHeight = Math.Round(cardWidth * 1.5);

        NovelGridLayout.Span = cols;
        if (Math.Abs(_cardHeight - newHeight) > 0.5 || Math.Abs(_cardWidth - cardWidth) > 0.5)
        {
            _cardWidth = cardWidth;
            _cardHeight = newHeight;
            foreach (var item in _displayNovels)
            {
                item.CardWidth = cardWidth;
                item.CardHeight = newHeight;
            }
        }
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
        if (_jjwxcFilterController != null)
        {
            _jjwxcFilterController.BuildTopBarPills(FilterPillsStack);
            return;
        }

        if (_mtlNovelFilterController != null)
        {
            _mtlNovelFilterController.BuildTopBarPills(FilterPillsStack, _mode == BrowseMode.Search);
            return;
        }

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
        if (_jjwxcFilterController == null && _mtlNovelFilterController == null && _source.Filters != null && _source.Filters.Count > 0)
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
            _pendingLoadMore = false;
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
                _displayNovels.Reset(Array.Empty<BrowseNovelDisplayItem>());
                LoadMoreFooter.Content = null;
                FallbackStateHost.Children.Clear();
                FallbackStateScroll.IsVisible = false;
                LoadingState.IsVisible = true;
                EmptyState.IsVisible = false;
                ListRefreshView.IsVisible = false;
            });
        }
        else if (_browseCts == null || _browseCts.IsCancellationRequested)
        {
            _browseCts = new CancellationTokenSource();
        }

        var activeCts = _browseCts;
        bool dispatchedToMain = false;
        try
        {
            int timeoutSec = _source.RequiresCfBypass ? 30 : 90;
            using var browseTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(browseTimeoutCts.Token, activeCts.Token);

            ListingPage result;
            if (_source is JjwxcBrowse && _jjwxcFilterState != null)
            {
                string filterUrl = JjwxcBrowse.BuildFilterUrl(
                    _jjwxcFilterState,
                    _mode == BrowseMode.Search ? _query : "",
                    _page);
                result = await _service.FetchPageAsync(_source, filterUrl, ct: linkedCts.Token);
            }
            else if (_source is MtlNovelBrowse && _mtlNovelFilterState != null && _mode != BrowseMode.Search)
            {
                string filterUrl = _mtlNovelFilterState.BuildUrl(_page);
                result = await _service.FetchPageAsync(_source, filterUrl, ct: linkedCts.Token);
            }
            else
            {
                result = _mode switch
                {
                    BrowseMode.Popular => await _service.GetPopularAsync(_source, _page, ct: linkedCts.Token),
                    BrowseMode.Top500 => await GetTop500PageAsync(_source, _page, linkedCts.Token),
                    BrowseMode.Search => await _service.SearchAsync(_source, _query, _page, ct: linkedCts.Token),
                    _ => _activeFilter != null
                        ? await _service.FetchPageAsync(_source, _activeFilter.UrlGenerator(_page), ct: linkedCts.Token)
                        : await _service.GetRecentAsync(_source, _page, ct: linkedCts.Token),
                };
            }

            _hasMore = result.HasNextPage;
            _page++;

            dispatchedToMain = true;
            MainThread.BeginInvokeOnMainThread(() =>
            {
                bool shouldAutoLoadNext = false;
                try
                {
                    LoadingState.IsVisible = false;

                    if (result.Novels.Count == 0 && reset)
                    {
                        EmptyState.IsVisible = true;
                        ListRefreshView.IsVisible = false;
                        FallbackStateScroll.IsVisible = false;
                        return;
                    }

                    FallbackStateScroll.IsVisible = false;
                    ListRefreshView.IsVisible = true;
                    EmptyState.IsVisible = false;

                    _loadedNovels.AddRange(result.Novels);
                    var newItems = result.Novels
                        .Select(n => new BrowseNovelDisplayItem(n, GetDisplayTitle(n), _cardWidth, _cardHeight))
                        .ToList();

                    if (reset)
                        _displayNovels.Reset(newItems);
                    else
                        _displayNovels.AddRange(newItems);

                    var targetFooter = _hasMore ? (_loadMoreButton ??= BuildLoadMoreButton()) : null;
                    if (!ReferenceEquals(LoadMoreFooter.Content, targetFooter))
                        LoadMoreFooter.Content = targetFooter;

                    if (_translateTitles)
                        _ = TranslateAllTitlesAsync();

                    shouldAutoLoadNext = _isVisible &&
                        _hasMore &&
                        result.Novels.Count > 0 &&
                        ReferenceEquals(_browseCts, activeCts) &&
                        (_pendingLoadMore || (!_source.RequiresCfBypass && _displayNovels.Count < MinViewportFillCount));
                }
                finally
                {
                    Interlocked.Exchange(ref _isLoadingPage, 0);
                }

                if (shouldAutoLoadNext)
                {
                    _pendingLoadMore = false;
                    _ = LoadPageAsync(reset: false);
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
                        _displayNovels.Count == 0)
                    {
                        ShowWebViewOnlyState();
                        return;
                    }

                    EmptyState.IsVisible = _displayNovels.Count == 0;
                    ListRefreshView.IsVisible = _displayNovels.Count > 0;
                    if (_displayNovels.Count == 0)
                    {
                        var errLabel = new Label
                        {
                            Text = $"Failed to load: {ex.Message}",
                            FontSize = 12,
                            HorizontalOptions = LayoutOptions.Center,
                            Margin = new Thickness(16),
                        };
                        errLabel.SetDynamicResource(Label.TextColorProperty, "Danger");
                        FallbackStateHost.Children.Clear();
                        FallbackStateHost.Children.Add(errLabel);
                        FallbackStateScroll.IsVisible = true;
                        ListRefreshView.IsVisible = false;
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

    private async Task<ListingPage> GetTop500PageAsync(IBrowsableAdapter source, int page, CancellationToken ct)
    {
        if (source is ShukuBrowse shuku)
            return await _service.FetchPageAsync(source, shuku.GetTop500Url(page), ct: ct);
        return await _service.GetPopularAsync(source, page, ct: ct);
    }

    private void ShowWebViewOnlyState()
    {
        EmptyState.IsVisible = false;
        ListRefreshView.IsVisible = false;
        FallbackStateScroll.IsVisible = true;
        FallbackStateHost.Children.Clear();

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

        FallbackStateHost.Children.Add(new VerticalStackLayout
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

    private void OnRemainingItemsThresholdReached(object? sender, EventArgs e)
    {
        if (!_hasMore) return;
        if (Interlocked.CompareExchange(ref _isLoadingPage, 0, 0) != 0)
        {
            _pendingLoadMore = true;
            return;
        }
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
                LoadMoreFooter.Content = null;
                await LoadPageAsync(reset: false);
            })
        });

        return btn;
    }

    private void OnDownloadTapped(NovelEntry novel)
    {
        LongPressBehavior.TriggerLightHaptic();

        bool isEnglishSource = BookService.IsEnglishOnlySource(_source.SiteName);
        bool? translateOverride = isEnglishSource ? false : null;

        var existing = Services.DownloadManager.Instance.FindExisting(novel.Url);
        bool forceRebuild = false;
        if (existing != null)
        {
            switch (existing.Status)
            {
                case Services.DownloadStatus.Downloading:
                case Services.DownloadStatus.Resuming:
                case Services.DownloadStatus.Pending:
                    return;

                case Services.DownloadStatus.Paused:
                case Services.DownloadStatus.WaitingForCF:
                    Services.DownloadManager.Instance.Resume(existing,
                        interactiveCf: existing.Status == Services.DownloadStatus.WaitingForCF);
                    return;

                case Services.DownloadStatus.Completed:
                    Services.DownloadManager.Instance.CancelAndDismiss(existing);
                    forceRebuild = true;
                    break;

                case Services.DownloadStatus.Failed:
                case Services.DownloadStatus.Cancelled:
                    Services.DownloadManager.Instance.CancelAndDismiss(existing);
                    break;
            }
        }

        Services.DownloadManager.Instance.Enqueue(novel.Url, 0,
            string.IsNullOrWhiteSpace(novel.CoverUrl) ? null : novel.CoverUrl,
            translate: translateOverride,
            forceRebuild: forceRebuild);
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

    private void OnDetailScopeGlobalTapped(object sender, TappedEventArgs e)
        => _sheets.SetFindScope(DiscoverSearchScope.Global);

    private void OnDetailScopeSelectedTapped(object sender, TappedEventArgs e)
        => _sheets.SetFindScope(DiscoverSearchScope.SelectedSource);

    private void OnDetailScopePinnedTapped(object sender, TappedEventArgs e)
        => _sheets.SetFindScope(DiscoverSearchScope.PinnedSources);

    private async void OnDetailFindInSourcesTapped(object sender, TappedEventArgs e)
        => await _sheets.FindInSourcesFromDetailAsync();

    private async void OnJjwxcFilterOverlayTapped(object sender, TappedEventArgs e)
    {
        if (_jjwxcFilterController != null)
            await _jjwxcFilterController.HideAsync();
        else if (_mtlNovelFilterController != null)
            await _mtlNovelFilterController.HideAsync();
    }

    private void OnJjwxcFilterSheetTapped(object sender, TappedEventArgs e) { }

    private async void OnJjwxcFilterCloseTapped(object sender, TappedEventArgs e)
    {
        if (_jjwxcFilterController != null)
            await _jjwxcFilterController.HideAsync();
        else if (_mtlNovelFilterController != null)
            await _mtlNovelFilterController.HideAsync();
    }

    private void OnJjwxcFilterResetTapped(object sender, TappedEventArgs e)
    {
        _jjwxcFilterController?.ResetDraftToZhugong();
        _mtlNovelFilterController?.ResetDraft();
    }

    private void OnJjwxcFilterClearTapped(object sender, TappedEventArgs e)
    {
        _jjwxcFilterController?.ClearDraft();
        _mtlNovelFilterController?.ResetDraft();
    }

    private async void OnJjwxcFilterApplyTapped(object sender, TappedEventArgs e)
    {
        if (_jjwxcFilterController != null)
            await _jjwxcFilterController.ApplyDraftAsync();
        else if (_mtlNovelFilterController != null)
            await _mtlNovelFilterController.ApplyDraftAsync();
    }
}
