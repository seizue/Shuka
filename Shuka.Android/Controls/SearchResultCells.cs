using System.ComponentModel;
using System.Runtime.CompilerServices;
using Shuka.Android.Pages;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

internal abstract class SearchDisplayItem
{
}

internal sealed class SearchResultRowItem : SearchDisplayItem
{
    public IReadOnlyList<(NovelEntry Novel, IBrowsableAdapter Source)> Cards { get; }
    public int Columns { get; }
    public double CardWidth { get; }

    public SearchResultRowItem(
        IReadOnlyList<(NovelEntry Novel, IBrowsableAdapter Source)> cards,
        int columns,
        double cardWidth)
    {
        Cards = cards;
        Columns = columns;
        CardWidth = cardWidth;
    }

    public bool HasSameCards(SearchResultRowItem other)
    {
        if (Columns != other.Columns ||
            Math.Abs(CardWidth - other.CardWidth) > 0.1 ||
            Cards.Count != other.Cards.Count)
            return false;

        for (int i = 0; i < Cards.Count; i++)
        {
            if (!string.Equals(Cards[i].Novel.Url, other.Cards[i].Novel.Url, StringComparison.Ordinal) ||
                !string.Equals(Cards[i].Source.SiteName, other.Cards[i].Source.SiteName, StringComparison.Ordinal))
                return false;
        }

        return true;
    }
}

internal sealed class SearchPendingHeaderItem : SearchDisplayItem, INotifyPropertyChanged
{
    private int _remainingCount;

    public int TotalCount { get; }

    public int RemainingCount
    {
        get => _remainingCount;
        set
        {
            if (_remainingCount == value) return;
            _remainingCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Text));
        }
    }

    public string Text => $"Still searching ({_remainingCount} of {TotalCount} remaining)...";

    public SearchPendingHeaderItem(int remainingCount, int totalCount)
    {
        _remainingCount = remainingCount;
        TotalCount = totalCount;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class SearchPendingSourceItem : SearchDisplayItem, INotifyPropertyChanged
{
    private string _status;
    private bool _isSearching;

    public IBrowsableAdapter Source { get; }

    public string Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
        }
    }

    public bool IsSearching
    {
        get => _isSearching;
        set
        {
            if (_isSearching == value) return;
            _isSearching = value;
            OnPropertyChanged();
        }
    }

    public SearchPendingSourceItem(IBrowsableAdapter source, string status, bool isSearching)
    {
        Source = source;
        _status = status;
        _isSearching = isSearching;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class SearchJjwxcHintItem : SearchDisplayItem, INotifyPropertyChanged
{
    private string _text;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value) return;
            _text = value;
            OnPropertyChanged();
        }
    }

    public SearchJjwxcHintItem(string text) => _text = text;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class SearchJjwxcCardItem : SearchDisplayItem, INotifyPropertyChanged
{
    private string _scopeLabel;

    public NovelEntry Novel { get; }
    public string MirrorQuery { get; }

    public string ScopeLabel
    {
        get => _scopeLabel;
        set
        {
            if (_scopeLabel == value) return;
            _scopeLabel = value;
            OnPropertyChanged();
        }
    }

    public SearchJjwxcCardItem(NovelEntry novel, string mirrorQuery, string scopeLabel)
    {
        Novel = novel;
        MirrorQuery = mirrorQuery;
        _scopeLabel = scopeLabel;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class SearchFailedSourceItem : SearchDisplayItem, INotifyPropertyChanged
{
    private bool _isRetrying;

    public IBrowsableAdapter Source { get; }
    public string? ErrorMessage { get; }
    public string Query { get; }

    public bool IsRetrying
    {
        get => _isRetrying;
        set
        {
            if (_isRetrying == value) return;
            _isRetrying = value;
            OnPropertyChanged();
        }
    }

    public SearchFailedSourceItem(IBrowsableAdapter source, string? errorMessage, string query)
    {
        Source = source;
        ErrorMessage = errorMessage;
        Query = query;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class SearchLoadMoreItem : SearchDisplayItem, INotifyPropertyChanged
{
    private bool _isLoading;

    public string Text { get; }
    public bool IsJjwxc { get; }

    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (_isLoading == value) return;
            _isLoading = value;
            OnPropertyChanged();
        }
    }

    public SearchLoadMoreItem(string text, bool isJjwxc)
    {
        Text = text;
        IsJjwxc = isJjwxc;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class SearchResultTemplateSelector : DataTemplateSelector
{
    private readonly DataTemplate _row3Template;
    private readonly DataTemplate _row4Template;
    private readonly DataTemplate _jjwxcHintTemplate;
    private readonly DataTemplate _jjwxcCardTemplate;
    private readonly DataTemplate _pendingHeaderTemplate;
    private readonly DataTemplate _pendingSourceTemplate;
    private readonly DataTemplate _failedSourceTemplate;
    private readonly DataTemplate _loadMoreTemplate;

    public SearchResultTemplateSelector(
        Func<string?, string?, Task> onQueuedAsync,
        Action<string> onUrlFetched,
        Func<string, Task> onJjwxcSearchMirrorAsync,
        Func<SearchFailedSourceItem, Task> onRetryFailedSourceAsync,
        Func<SearchLoadMoreItem, Task> onLoadMoreAsync)
    {
        _row3Template = new DataTemplate(() => new SearchResultRowView(3, onQueuedAsync, onUrlFetched));
        _row4Template = new DataTemplate(() => new SearchResultRowView(4, onQueuedAsync, onUrlFetched));
        _jjwxcHintTemplate = new DataTemplate(() => new SearchJjwxcHintView());
        _jjwxcCardTemplate = new DataTemplate(() => new SearchJjwxcCardView(onJjwxcSearchMirrorAsync, onUrlFetched));
        _pendingHeaderTemplate = new DataTemplate(() => new SearchPendingHeaderView());
        _pendingSourceTemplate = new DataTemplate(() => new SearchPendingSourceView());
        _failedSourceTemplate = new DataTemplate(() => new SearchFailedSourceView(onRetryFailedSourceAsync));
        _loadMoreTemplate = new DataTemplate(() => new SearchLoadMoreView(onLoadMoreAsync));
    }

    protected override DataTemplate OnSelectTemplate(object item, BindableObject container) => item switch
    {
        SearchResultRowItem row when row.Columns >= 4 => _row4Template,
        SearchResultRowItem => _row3Template,
        SearchJjwxcHintItem => _jjwxcHintTemplate,
        SearchJjwxcCardItem => _jjwxcCardTemplate,
        SearchPendingHeaderItem => _pendingHeaderTemplate,
        SearchPendingSourceItem => _pendingSourceTemplate,
        SearchFailedSourceItem => _failedSourceTemplate,
        SearchLoadMoreItem => _loadMoreTemplate,
        _ => _jjwxcHintTemplate,
    };
}

internal sealed class SearchResultRowView : ContentView
{
    private readonly SearchResultCardView[] _cards;

    public SearchResultRowView(
        int columns,
        Func<string?, string?, Task> onQueuedAsync,
        Action<string> onUrlFetched)
    {
        var colDefs = new ColumnDefinitionCollection();
        for (int c = 0; c < columns; c++)
            colDefs.Add(new ColumnDefinition { Width = GridLength.Star });

        var rowGrid = new Grid
        {
            ColumnDefinitions = colDefs,
            ColumnSpacing = 8,
            RowSpacing = 0,
        };

        _cards = new SearchResultCardView[columns];
        for (int c = 0; c < columns; c++)
        {
            var card = new SearchResultCardView(onQueuedAsync, onUrlFetched);
            _cards[c] = card;
            rowGrid.Add(card, c, 0);
        }

        Content = rowGrid;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        var row = BindingContext as SearchResultRowItem;
        for (int c = 0; c < _cards.Length; c++)
        {
            if (row != null && c < row.Cards.Count)
            {
                var (novel, source) = row.Cards[c];
                _cards[c].Bind(novel, source, row.CardWidth);
            }
            else
            {
                _cards[c].Bind(null, null, 0);
            }
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null)
        {
            for (int c = 0; c < _cards.Length; c++)
                _cards[c].Bind(null, null, 0);
        }
    }
}

internal sealed class SearchResultCardView : ContentView
{
    private const double CoverHeight = 95;
    private static readonly ImageSource PlaceholderLilySource = ImageSource.FromFile("lily.png");

    private readonly Func<string?, string?, Task> _onQueuedAsync;
    private readonly Action<string> _onUrlFetched;

    private readonly Border _card;
    private readonly Grid _coverContainer;
    private readonly Image _lilyImg;
    private readonly Image _coverImg;
    private readonly Border _savedBadge;
    private readonly Label _sourceBadgeLbl;
    private readonly Label _titleLbl;
    private readonly Label _authorLbl;
    private readonly Label _chapterLbl;
    private readonly Border _dlBtn;
    private readonly Label _dlIcon;

    private NovelEntry? _novel;
    private IBrowsableAdapter? _source;
    private CancellationTokenSource? _coverCts;
    private string? _activeCoverUrl;
    private bool _suppressCardTap;

    public SearchResultCardView(Func<string?, string?, Task> onQueuedAsync, Action<string> onUrlFetched)
    {
        _onQueuedAsync = onQueuedAsync;
        _onUrlFetched = onUrlFetched;

        _lilyImg = new Image
        {
            Aspect = Aspect.AspectFit,
            WidthRequest = 36,
            HeightRequest = 36,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Opacity = 0.35,
        };

        _coverImg = new Image
        {
            Aspect = Aspect.AspectFill,
            HeightRequest = CoverHeight,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Opacity = 0,
        };

        var coverGrid = new Grid
        {
            HeightRequest = CoverHeight,
            HorizontalOptions = LayoutOptions.Fill,
        };
        coverGrid.Add(_lilyImg);
        coverGrid.Add(_coverImg);

        var coverBorder = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle
            {
                CornerRadius = new CornerRadius(12, 12, 0, 0)
            },
            HeightRequest = CoverHeight,
            HorizontalOptions = LayoutOptions.Fill,
            Content = coverGrid,
        };
        coverBorder.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");

        var savedIcon = new Label
        {
            Text = "\uE866",
            FontFamily = "MaterialSymbols",
            FontSize = 9,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        savedIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        _savedBadge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 },
            Padding = new Thickness(4, 2),
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, 4, 4, 0),
            Opacity = 0,
            InputTransparent = true,
            Content = savedIcon,
        };
        _savedBadge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        _coverContainer = new Grid { HeightRequest = CoverHeight };
        _coverContainer.Add(coverBorder);
        _coverContainer.Add(_savedBadge);

        _sourceBadgeLbl = new Label
        {
            FontSize = 8,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1,
        };
        _sourceBadgeLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var sourceBadge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 },
            Padding = new Thickness(5, 2),
            HorizontalOptions = LayoutOptions.Start,
            Content = _sourceBadgeLbl,
        };
        sourceBadge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        _titleLbl = new Label
        {
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        _titleLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _authorLbl = new Label
        {
            FontSize = 9,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1,
        };
        _authorLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _chapterLbl = new Label
        {
            FontSize = 9,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1,
        };
        _chapterLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _dlIcon = new Label
        {
            Text = "\uF090",
            FontFamily = "MaterialSymbols",
            FontSize = 11,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
        };
        _dlIcon.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        _dlBtn = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
            WidthRequest = 26,
            HeightRequest = 26,
            Padding = new Thickness(0),
            Content = _dlIcon,
        };
        _dlBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        _dlBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_novel is not { } novel) return;
                _suppressCardTap = true;
                await _dlBtn.ScaleToAsync(0.93, 70, Easing.CubicOut);
                await _dlBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);

                bool translate = Preferences.Default.Get("translate_to_english_enabled", true);
                var existing = DownloadManager.Instance.FindExisting(novel.Url);
                string bannerTitle;
                if (existing != null &&
                    existing.Status is DownloadStatus.Downloading
                                    or DownloadStatus.Pending
                                    or DownloadStatus.Resuming)
                {
                    UpdateDownloadButtonVisual(existing);
                    bannerTitle = $"Already downloading: {novel.Title}";
                    await _onQueuedAsync(bannerTitle, "Tap to view progress in Downloads");
                    await Task.Delay(80);
                    _suppressCardTap = false;
                    return;
                }

                if (existing != null &&
                    existing.Status is DownloadStatus.Paused
                                    or DownloadStatus.WaitingForCF)
                {
                    DownloadManager.Instance.Resume(existing,
                        interactiveCf: existing.Status == DownloadStatus.WaitingForCF);
                    UpdateDownloadButtonVisual(existing);
                    bannerTitle = $"Download resumed: {novel.Title}";
                    await _onQueuedAsync(bannerTitle, "Tap to view progress in Downloads");
                    await Task.Delay(80);
                    _suppressCardTap = false;
                    return;
                }

                if (existing != null &&
                    existing.Status is DownloadStatus.Failed
                                    or DownloadStatus.Cancelled)
                {
                    DownloadManager.Instance.CancelAndDismiss(existing);
                }

                var enqueued = DownloadManager.Instance.Enqueue(novel.Url, 0,
                    string.IsNullOrWhiteSpace(novel.CoverUrl) ? null : novel.CoverUrl, 0, translate);
                UpdateDownloadButtonVisual(enqueued);

                bannerTitle = enqueued.Status == DownloadStatus.Completed
                    ? $"Already downloaded: {novel.Title}"
                    : $"Download started: {novel.Title}";
                await _onQueuedAsync(bannerTitle, "Tap to view in Downloads");
                await Task.Delay(80);
                _suppressCardTap = false;
            })
        });

        var infoRows = new VerticalStackLayout
        {
            Spacing = 0,
            Children = { sourceBadge, _titleLbl, _authorLbl, _chapterLbl },
        };

        var bottomSection = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Padding = new Thickness(8, 6),
            ColumnSpacing = 4,
        };
        bottomSection.Add(infoRows, 0, 0);
        bottomSection.Add(new HorizontalStackLayout
        {
            Spacing = 4,
            HorizontalOptions = LayoutOptions.End,
            Children = { _dlBtn },
        }, 1, 0);

        _card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(0),
            HorizontalOptions = LayoutOptions.Fill,
            Content = new VerticalStackLayout
            {
                Spacing = 0,
                Children = { _coverContainer, bottomSection },
            },
        };
        _card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        _card.SetDynamicResource(Border.StrokeProperty, "Stroke");
        _card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_suppressCardTap || _novel is not { } novel) return;

                await _card.ScaleToAsync(0.95, 50, Easing.CubicOut);
                await _card.ScaleToAsync(1.0, 100, Easing.SpringOut);

                var nav = Shell.Current?.Navigation;
                if (nav != null && !(nav.NavigationStack?.LastOrDefault() is WebBrowsePage))
                {
                    var webPage = new WebBrowsePage(novel.Url) { OnUrlFetched = _onUrlFetched };
                    await nav.PushAsync(webPage);
                }
            })
        });

        Content = _card;
    }

    public void Bind(NovelEntry? novel, IBrowsableAdapter? source, double cardWidth)
    {
        CancelCoverLoad();

        _novel = novel;
        _source = source;

        if (novel == null || source == null)
        {
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
            _lilyImg.Source = null;
            Opacity = 0;
            InputTransparent = true;
            return;
        }

        Opacity = 1;
        InputTransparent = false;

        if (cardWidth > 2)
        {
            double innerW = cardWidth - 2;
            if (Math.Abs(_coverImg.WidthRequest - innerW) > 0.1)
                _coverImg.WidthRequest = innerW;
        }

        if (_sourceBadgeLbl.Text != source.SiteName)
            _sourceBadgeLbl.Text = source.SiteName;
        if (_titleLbl.Text != novel.Title)
            _titleLbl.Text = novel.Title;

        string author = string.IsNullOrWhiteSpace(novel.Author) ? "Unknown" : novel.Author;
        if (_authorLbl.Text != author)
            _authorLbl.Text = author;

        string chapterSummary = NovelCardBuilder.GetChapterSummary(novel);
        string chapterText = string.IsNullOrWhiteSpace(chapterSummary) ? "" : $"Ch. {chapterSummary}";
        if (_chapterLbl.Text != chapterText)
            _chapterLbl.Text = chapterText;

        _savedBadge.Opacity = BookmarkService.Instance.IsBookmarked(novel.Url, source.SiteName) ? 1 : 0;
        UpdateDownloadButtonVisual(FindMatchingDownloadFast(novel.Url));

        LoadCover(novel, source.HomeUrl);
    }

    private static DownloadItem? FindMatchingDownloadFast(string url)
    {
        var downloads = DownloadManager.Instance.Downloads;
        if (downloads.Count == 0) return null;

        bool translate = Preferences.Default.Get("translate_to_english_enabled", true);
        for (int i = 0; i < downloads.Count; i++)
        {
            var d = downloads[i];
            if (HistoryService.Matches(d.Url, d.ChapterFrom, d.Chapters, d.Translate,
                                       url, 0, 0, translate))
            {
                return d;
            }
        }
        return null;
    }

    private void UpdateDownloadButtonVisual(DownloadItem? item)
    {
        if (item != null &&
            item.Status is DownloadStatus.Pending
                        or DownloadStatus.Downloading
                        or DownloadStatus.Resuming
                        or DownloadStatus.WaitingForCF)
        {
            _dlIcon.Text = "\uE2C4";
            _dlIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            _dlBtn.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            _dlBtn.StrokeThickness = 1;
            _dlBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            return;
        }

        if (item != null && item.Status == DownloadStatus.Completed)
        {
            _dlIcon.Text = "\uE876";
            _dlIcon.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            _dlBtn.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            _dlBtn.StrokeThickness = 1;
            _dlBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            return;
        }

        _dlIcon.Text = "\uF090";
        _dlIcon.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");
        _dlBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        _dlBtn.StrokeThickness = 0;
    }

    private void LoadCover(NovelEntry novel, string? referrerUrl)
    {
        string? coverUrl = novel.CoverUrl;
        if (string.IsNullOrWhiteSpace(coverUrl) || !Uri.TryCreate(coverUrl, UriKind.Absolute, out _))
        {
            _activeCoverUrl = null;
            if (_coverImg.Source != null)
                _coverImg.Source = null;
            _coverImg.Opacity = 0;
            if (!ReferenceEquals(_lilyImg.Source, PlaceholderLilySource))
                _lilyImg.Source = PlaceholderLilySource;
            _lilyImg.Opacity = 0.45;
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
            return;
        }

        if (_coverImg.Source != null)
            _coverImg.Source = null;
        _coverImg.Opacity = 0;
        if (!ReferenceEquals(_lilyImg.Source, PlaceholderLilySource))
            _lilyImg.Source = PlaceholderLilySource;
        _lilyImg.Opacity = 0.35;

        CancelCoverLoad();
        var cts = new CancellationTokenSource();
        _coverCts = cts;
        var token = cts.Token;
        var expectedNovel = novel;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(20, token);
                var thumbSource = await CoverImageCacheService.GetOrFetchThumbnailImageAsync(
                    coverUrl, referrerUrl, token);
                if (thumbSource == null || token.IsCancellationRequested)
                    return;

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (token.IsCancellationRequested ||
                        !ReferenceEquals(_novel, expectedNovel) ||
                        !string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal))
                        return;

                    if (!ReferenceEquals(_coverImg.Source, thumbSource))
                        _coverImg.Source = thumbSource;
                    _coverImg.Opacity = 1;
                    _lilyImg.Source = null;
                });
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                if (Interlocked.CompareExchange(ref _coverCts, null, cts) == cts)
                    cts.Dispose();
            }
        }, token);
    }

    private void CancelCoverLoad()
    {
        var cts = Interlocked.Exchange(ref _coverCts, null);
        if (cts == null) return;
        try
        {
            if (!cts.IsCancellationRequested)
                cts.Cancel();
            cts.Dispose();
        }
        catch { }
    }
}

internal sealed class SearchJjwxcHintView : ContentView
{
    private readonly Label _label;
    private SearchJjwxcHintItem? _item;

    public SearchJjwxcHintView()
    {
        _label = new Label
        {
            FontSize = 11,
            Margin = new Thickness(4, 0, 4, 4),
        };
        _label.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        Content = _label;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;
        _item = BindingContext as SearchJjwxcHintItem;
        if (_item != null)
        {
            _item.PropertyChanged += OnItemChanged;
            _label.Text = _item.Text;
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null && _item != null)
        {
            _item.PropertyChanged -= OnItemChanged;
            _item = null;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchJjwxcHintItem.Text) && _item != null)
            MainThread.BeginInvokeOnMainThread(() => _label.Text = _item.Text);
    }
}

internal sealed class SearchJjwxcCardView : ContentView
{
    private readonly Func<string, Task> _onSearchMirrorAsync;
    private readonly Action<string> _onUrlFetched;

    private readonly Label _metaLbl;
    private readonly Label _titleLbl;
    private readonly Label _authorLbl;
    private readonly Label _tagsLbl;
    private readonly Label _descLbl;
    private readonly Label _searchScopeLbl;
    private readonly Border _authorBtn;

    private SearchJjwxcCardItem? _item;

    public SearchJjwxcCardView(
        Func<string, Task> onSearchMirrorAsync,
        Action<string> onUrlFetched)
    {
        _onSearchMirrorAsync = onSearchMirrorAsync;
        _onUrlFetched = onUrlFetched;

        var badgeLbl = new Label
        {
            Text = "主攻",
            FontSize = 9,
            FontAttributes = FontAttributes.Bold,
        };
        badgeLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var badge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 5 },
            Padding = new Thickness(6, 2),
            VerticalOptions = LayoutOptions.Center,
            Content = badgeLbl,
        };
        badge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        _metaLbl = new Label
        {
            FontSize = 10,
            VerticalOptions = LayoutOptions.Center,
        };
        _metaLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var headerRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { badge, _metaLbl },
        };

        _titleLbl = new Label
        {
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        _titleLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _authorLbl = new Label
        {
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1,
        };
        _authorLbl.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        _tagsLbl = new Label
        {
            FontSize = 10,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        _tagsLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        _descLbl = new Label
        {
            FontSize = 11,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 3,
        };
        _descLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var searchIcon = new Label
        {
            Text = "\uE8B6",
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
        };
        searchIcon.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        _searchScopeLbl = new Label
        {
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        _searchScopeLbl.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        var primaryBtn = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(12, 8),
            Content = new HorizontalStackLayout
            {
                Spacing = 5,
                HorizontalOptions = LayoutOptions.Center,
                Children = { searchIcon, _searchScopeLbl },
            },
        };
        primaryBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        primaryBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_item == null) return;
                await primaryBtn.ScaleToAsync(0.95, 60, Easing.CubicOut);
                await primaryBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                await _onSearchMirrorAsync(_item.MirrorQuery);
            })
        });

        var authorBtnLbl = new Label
        {
            Text = "By Author",
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        authorBtnLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        _authorBtn = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 8),
            Content = authorBtnLbl,
        };
        _authorBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
        _authorBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
        _authorBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_item?.Novel.Author is not { Length: > 0 } author) return;
                await _authorBtn.ScaleToAsync(0.95, 60, Easing.CubicOut);
                await _authorBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                await _onSearchMirrorAsync(author);
            })
        });

        var openWebLbl = new Label
        {
            Text = "JJWXC",
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        openWebLbl.SetDynamicResource(Label.TextColorProperty, "TextSecondary");

        var openWebBtn = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 8),
            Content = openWebLbl,
        };
        openWebBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
        openWebBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
        openWebBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_item == null) return;
                var nav = Shell.Current?.Navigation;
                if (nav != null && !(nav.NavigationStack?.LastOrDefault() is WebBrowsePage))
                    await nav.PushAsync(new WebBrowsePage(_item.Novel.Url) { OnUrlFetched = _onUrlFetched });
            })
        });

        var actionsRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { primaryBtn, _authorBtn, openWebBtn },
        };

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(14, 12),
            Content = new VerticalStackLayout
            {
                Spacing = 4,
                Children = { headerRow, _titleLbl, _authorLbl, _tagsLbl, _descLbl, actionsRow },
            },
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");
        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_item == null) return;
                await card.ScaleToAsync(0.97, 50, Easing.CubicOut);
                await card.ScaleToAsync(1.0, 80, Easing.SpringOut);
                await _onSearchMirrorAsync(_item.MirrorQuery);
            })
        });

        Content = card;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;

        _item = BindingContext as SearchJjwxcCardItem;
        if (_item == null) return;

        _item.PropertyChanged += OnItemChanged;
        Apply();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null && _item != null)
        {
            _item.PropertyChanged -= OnItemChanged;
            _item = null;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchJjwxcCardItem.ScopeLabel) && _item != null)
            MainThread.BeginInvokeOnMainThread(() => _searchScopeLbl.Text = $"Search in {_item.ScopeLabel}");
    }

    private void Apply()
    {
        if (_item == null) return;
        var novel = _item.Novel;

        _metaLbl.Text = novel.ChapterText ?? "";
        _metaLbl.IsVisible = !string.IsNullOrWhiteSpace(novel.ChapterText);

        _titleLbl.Text = novel.Title;

        bool hasAuthor = !string.IsNullOrWhiteSpace(novel.Author);
        _authorLbl.Text = hasAuthor ? $"by {novel.Author}" : "";
        _authorLbl.IsVisible = hasAuthor;
        _authorBtn.IsVisible = hasAuthor;

        bool hasTags = !string.IsNullOrWhiteSpace(novel.Tags);
        _tagsLbl.Text = novel.Tags ?? "";
        _tagsLbl.IsVisible = hasTags;

        bool hasDesc = !string.IsNullOrWhiteSpace(novel.Description);
        _descLbl.Text = novel.Description ?? "";
        _descLbl.IsVisible = hasDesc;

        _searchScopeLbl.Text = $"Search in {_item.ScopeLabel}";
    }
}

internal sealed class SearchFailedSourceView : ContentView
{
    private readonly Func<SearchFailedSourceItem, Task> _onRetryAsync;
    private readonly Label _msgLbl;
    private readonly Label _detailLbl;
    private readonly Border _retryBtn;
    private readonly ActivityIndicator _spinner;

    private SearchFailedSourceItem? _item;

    public SearchFailedSourceView(Func<SearchFailedSourceItem, Task> onRetryAsync)
    {
        _onRetryAsync = onRetryAsync;

        _msgLbl = new Label { FontSize = 11, FontAttributes = FontAttributes.Bold };
        _msgLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _detailLbl = new Label
        {
            FontSize = 10,
            MaxLines = 2,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        _detailLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var retryLabel = new Label
        {
            Text = "Retry",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        retryLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        _retryBtn = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            HeightRequest = 28,
            Padding = new Thickness(12, 0),
            HorizontalOptions = LayoutOptions.Start,
            Content = retryLabel,
        };
        _retryBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        _retryBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
        _retryBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_item == null || _item.IsRetrying) return;
                await _retryBtn.ScaleToAsync(0.93, 70, Easing.CubicOut);
                await _retryBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);
                await _onRetryAsync(_item);
            })
        });

        _spinner = new ActivityIndicator
        {
            IsRunning = false,
            IsVisible = false,
            HeightRequest = 28,
            HorizontalOptions = LayoutOptions.Start,
        };
        _spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "AccentLight");

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 8),
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children = { _msgLbl, _detailLbl, _retryBtn, _spinner },
            },
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");
        Content = card;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;

        _item = BindingContext as SearchFailedSourceItem;
        if (_item == null) return;

        _item.PropertyChanged += OnItemChanged;
        Apply();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null && _item != null)
        {
            _item.PropertyChanged -= OnItemChanged;
            _item = null;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchFailedSourceItem.IsRetrying))
            MainThread.BeginInvokeOnMainThread(ApplyRetrying);
    }

    private void Apply()
    {
        if (_item == null) return;
        bool likelyCloudflare =
            _item.Source.RequiresCfBypass ||
            (!string.IsNullOrWhiteSpace(_item.ErrorMessage) &&
             (_item.ErrorMessage.Contains("403", StringComparison.OrdinalIgnoreCase) ||
              _item.ErrorMessage.Contains("cloudflare", StringComparison.OrdinalIgnoreCase) ||
              _item.ErrorMessage.Contains("forbidden", StringComparison.OrdinalIgnoreCase)));

        _msgLbl.Text = likelyCloudflare
            ? $"Source temporarily blocked ({_item.Source.SiteName})"
            : $"Source unavailable right now ({_item.Source.SiteName})";

        string secondary = likelyCloudflare
            ? "Cloudflare/site protection blocked this request. You can retry."
            : "The source failed to respond. Tap to retry.";
        _detailLbl.Text = string.IsNullOrWhiteSpace(_item.ErrorMessage)
            ? secondary
            : $"{secondary}\n{_item.ErrorMessage}";

        ApplyRetrying();
    }

    private void ApplyRetrying()
    {
        bool retrying = _item?.IsRetrying == true;
        _retryBtn.IsVisible = !retrying;
        _spinner.IsVisible = retrying;
        _spinner.IsRunning = retrying;
    }
}

internal sealed class SearchLoadMoreView : ContentView
{
    private readonly Func<SearchLoadMoreItem, Task> _onLoadMoreAsync;
    private readonly Label _lbl;
    private readonly ActivityIndicator _spinner;

    private SearchLoadMoreItem? _item;

    public SearchLoadMoreView(Func<SearchLoadMoreItem, Task> onLoadMoreAsync)
    {
        _onLoadMoreAsync = onLoadMoreAsync;

        _lbl = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        _lbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        _spinner = new ActivityIndicator
        {
            IsRunning = false,
            IsVisible = false,
            WidthRequest = 20,
            HeightRequest = 20,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        _spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "AccentLight");

        var btn = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            HeightRequest = 44,
            HorizontalOptions = LayoutOptions.Fill,
            Content = new Grid { Children = { _lbl, _spinner } },
        };
        btn.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        btn.SetDynamicResource(Border.StrokeProperty, "Stroke");
        btn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_item == null || _item.IsLoading) return;
                await _onLoadMoreAsync(_item);
            })
        });

        Content = btn;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;

        _item = BindingContext as SearchLoadMoreItem;
        if (_item == null) return;

        _item.PropertyChanged += OnItemChanged;
        Apply();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null && _item != null)
        {
            _item.PropertyChanged -= OnItemChanged;
            _item = null;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SearchLoadMoreItem.IsLoading))
            MainThread.BeginInvokeOnMainThread(Apply);
    }

    private void Apply()
    {
        if (_item == null) return;
        _lbl.Text = _item.Text;
        _lbl.IsVisible = !_item.IsLoading;
        _spinner.IsVisible = _item.IsLoading;
        _spinner.IsRunning = _item.IsLoading;
    }
}

internal sealed class SearchPendingHeaderView : ContentView
{
    private readonly Label _lbl;
    private readonly ActivityIndicator _spinner;
    private SearchPendingHeaderItem? _item;

    public SearchPendingHeaderView()
    {
        _lbl = new Label
        {
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        _lbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _spinner = new ActivityIndicator
        {
            IsRunning = true,
            IsVisible = true,
            WidthRequest = 14,
            HeightRequest = 14,
            VerticalOptions = LayoutOptions.Center,
        };
        _spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "AccentLight");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
            Padding = new Thickness(4, 10, 4, 2),
        };
        grid.Add(_lbl, 0, 0);
        grid.Add(_spinner, 1, 0);

        Content = grid;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;

        _item = BindingContext as SearchPendingHeaderItem;
        if (_item == null) return;

        _item.PropertyChanged += OnItemChanged;
        Apply();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null && _item != null)
        {
            _item.PropertyChanged -= OnItemChanged;
            _item = null;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SearchPendingHeaderItem.RemainingCount) or nameof(SearchPendingHeaderItem.Text))
            MainThread.BeginInvokeOnMainThread(Apply);
    }

    private void Apply()
    {
        if (_item == null) return;
        _lbl.Text = _item.Text;
        _spinner.IsRunning = _item.RemainingCount > 0;
        _spinner.IsVisible = _item.RemainingCount > 0;
    }
}

internal sealed class SearchPendingSourceView : ContentView
{
    private readonly Label _iconLbl;
    private readonly Label _nameLbl;
    private readonly Label _statusLbl;
    private readonly ActivityIndicator _spinner;
    private SearchPendingSourceItem? _item;

    public SearchPendingSourceView()
    {
        _iconLbl = new Label
        {
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
        };
        _iconLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        _nameLbl = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        _nameLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _statusLbl = new Label
        {
            FontSize = 11,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
        };
        _statusLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _spinner = new ActivityIndicator
        {
            IsRunning = false,
            IsVisible = false,
            WidthRequest = 14,
            HeightRequest = 14,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center,
        };
        _spinner.SetDynamicResource(ActivityIndicator.ColorProperty, "AccentLight");

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 10,
            Padding = new Thickness(12, 8),
        };
        rowGrid.Add(_iconLbl, 0, 0);
        rowGrid.Add(_nameLbl, 1, 0);
        rowGrid.Add(_spinner, 2, 0);
        rowGrid.Add(_statusLbl, 3, 0);

        var border = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Content = rowGrid,
        };
        border.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        border.SetDynamicResource(Border.StrokeProperty, "Stroke");
        Content = border;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (_item != null)
            _item.PropertyChanged -= OnItemChanged;

        _item = BindingContext as SearchPendingSourceItem;
        if (_item == null) return;

        _item.PropertyChanged += OnItemChanged;
        Apply();
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null && _item != null)
        {
            _item.PropertyChanged -= OnItemChanged;
            _item = null;
        }
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SearchPendingSourceItem.Status) or nameof(SearchPendingSourceItem.IsSearching))
            MainThread.BeginInvokeOnMainThread(Apply);
    }

    private void Apply()
    {
        if (_item == null) return;
        _iconLbl.Text = _item.Source.IconGlyph;
        _nameLbl.Text = _item.Source.SiteName;
        _statusLbl.Text = _item.Status;
        _spinner.IsVisible = _item.IsSearching;
        _spinner.IsRunning = _item.IsSearching;
    }
}
