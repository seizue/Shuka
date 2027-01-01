using System.ComponentModel;
using System.Runtime.CompilerServices;
using Shuka.Android.Behaviors;
using Shuka.Android.Services;

namespace Shuka.Android.Pages;

public abstract class BookmarkDisplayEntry
{
}

public sealed class BookmarkGroupHeaderEntry : BookmarkDisplayEntry
{
    public string SiteName { get; }
    public int Count { get; }
    public bool IsFirst { get; }
    public string HeaderText => $"{SiteName} ({Count})";

    public BookmarkGroupHeaderEntry(string siteName, int count, bool isFirst)
    {
        SiteName = siteName;
        Count = count;
        IsFirst = isFirst;
    }
}

public sealed class BookmarkRowEntry : BookmarkDisplayEntry, INotifyPropertyChanged
{
    private bool _isSelectMode;
    private bool _isSelected;
    private double _gridCardWidth;
    private double _gridCardHeight;

    public BookmarkItem Bookmark { get; }
    public string? NormalizedCoverUrl { get; }
    public string FormattedDate { get; }

    public bool IsSelectMode
    {
        get => _isSelectMode;
        set
        {
            if (_isSelectMode == value) return;
            _isSelectMode = value;
            OnPropertyChanged();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public double GridCardWidth
    {
        get => _gridCardWidth;
        set
        {
            if (Math.Abs(_gridCardWidth - value) < 0.1) return;
            _gridCardWidth = value;
            OnPropertyChanged();
        }
    }

    public double GridCardHeight
    {
        get => _gridCardHeight;
        set
        {
            if (Math.Abs(_gridCardHeight - value) < 0.1) return;
            _gridCardHeight = value;
            OnPropertyChanged();
        }
    }

    public BookmarkRowEntry(
        BookmarkItem bookmark,
        string? normalizedCoverUrl,
        string formattedDate,
        bool isSelectMode,
        bool isSelected,
        double gridCardHeight,
        double gridCardWidth = 0)
    {
        Bookmark = bookmark;
        NormalizedCoverUrl = normalizedCoverUrl;
        FormattedDate = formattedDate;
        _isSelectMode = isSelectMode;
        _isSelected = isSelected;
        _gridCardWidth = gridCardWidth;
        _gridCardHeight = gridCardHeight;
    }

    public void NotifyMetadataChanged()
    {
        OnPropertyChanged(string.Empty);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed class BookmarkListTemplateSelector : DataTemplateSelector
{
    private readonly DataTemplate _headerTemplate;
    private readonly DataTemplate _cardTemplate;

    public BookmarkListTemplateSelector(
        Action<BookmarkItem> onOpenRequested,
        Action<BookmarkItem> onToggleSelectionRequested,
        Action<BookmarkItem> onLongPressRequested,
        Action<BookmarkItem> onMenuRequested)
    {
        _headerTemplate = new DataTemplate(() => new BookmarkGroupHeaderView());
        _cardTemplate = new DataTemplate(() => new BookmarkListCard(
            onOpenRequested,
            onToggleSelectionRequested,
            onLongPressRequested,
            onMenuRequested));
    }

    protected override DataTemplate OnSelectTemplate(object item, BindableObject container)
        => item is BookmarkGroupHeaderEntry ? _headerTemplate : _cardTemplate;
}

internal sealed class BookmarkGroupHeaderView : ContentView
{
    private readonly Label _label;

    public BookmarkGroupHeaderView()
    {
        _label = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            CharacterSpacing = 1.2,
            Margin = new Thickness(4, 10, 0, 0),
        };
        _label.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        Content = _label;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (BindingContext is not BookmarkGroupHeaderEntry header)
            return;

        _label.Text = header.HeaderText;
        _label.Margin = header.IsFirst
            ? new Thickness(4, 2, 0, 0)
            : new Thickness(4, 10, 0, 0);
    }
}

internal sealed class BookmarkListCard : ContentView
{
    private static readonly ImageSource PlaceholderLilySource = ImageSource.FromFile("lily.png");

    private readonly Action<BookmarkItem> _onOpenRequested;
    private readonly Action<BookmarkItem> _onToggleSelectionRequested;
    private readonly Action<BookmarkItem> _onLongPressRequested;
    private readonly Action<BookmarkItem> _onMenuRequested;

    private readonly Border _card;
    private readonly Border _coverBorder;
    private readonly Image _placeholderLily;
    private readonly Image _coverImg;
    private readonly Label _titleLabel;
    private readonly Label _infoLabel;
    private readonly Label _dateLabel;
    private readonly HorizontalStackLayout _tagsStack;
    private readonly Label _checkIcon;
    private readonly Grid _menuBtn;

    private BookmarkRowEntry? _entry;
    private CancellationTokenSource? _coverLoadCts;
    private string? _activeCoverUrl;
    private string? _lastTagsKey;
    private string? _lastStrokeKey;

    public BookmarkListCard(
        Action<BookmarkItem> onOpenRequested,
        Action<BookmarkItem> onToggleSelectionRequested,
        Action<BookmarkItem> onLongPressRequested,
        Action<BookmarkItem> onMenuRequested)
    {
        _onOpenRequested = onOpenRequested;
        _onToggleSelectionRequested = onToggleSelectionRequested;
        _onLongPressRequested = onLongPressRequested;
        _onMenuRequested = onMenuRequested;

        // Keep exact 44x62 cover size from BookmarksPage
        _placeholderLily = new Image
        {
            Aspect = Aspect.AspectFit,
            WidthRequest = 20,
            HeightRequest = 20,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Opacity = 0.35,
        };

        _coverImg = new Image
        {
            Aspect = Aspect.AspectFill,
            WidthRequest = 44,
            HeightRequest = 62,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Opacity = 0,
        };

        var coverGrid = new Grid
        {
            WidthRequest = 44,
            HeightRequest = 62,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        coverGrid.Add(_placeholderLily);
        coverGrid.Add(_coverImg);

        _coverBorder = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            WidthRequest = 44,
            HeightRequest = 62,
            VerticalOptions = LayoutOptions.Center,
            Content = coverGrid,
        };
        _coverBorder.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");

        _titleLabel = new Label
        {
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        _titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _infoLabel = new Label
        {
            FontSize = 10,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        _infoLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _dateLabel = new Label { FontSize = 9 };
        _dateLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _tagsStack = new HorizontalStackLayout
        {
            Spacing = 4,
            Margin = new Thickness(0, 3, 0, 0),
            IsVisible = false,
        };

        var textStack = new VerticalStackLayout
        {
            Spacing = 3,
            VerticalOptions = LayoutOptions.Center,
            Children = { _titleLabel, _infoLabel, _dateLabel, _tagsStack },
        };

        _checkIcon = new Label
        {
            Text = "\uE835",
            FontFamily = "MaterialSymbols",
            FontSize = 22,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
            IsVisible = false,
        };
        _checkIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var menuIcon = new Label
        {
            Text = "\uE5D4",
            FontFamily = "MaterialSymbols",
            FontSize = 22,
            VerticalOptions = LayoutOptions.Center,
            HorizontalOptions = LayoutOptions.Center,
        };
        menuIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _menuBtn = new Grid
        {
            WidthRequest = 36,
            HeightRequest = 36,
            VerticalOptions = LayoutOptions.Center,
        };
        _menuBtn.Add(menuIcon);
        _menuBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_entry == null) return;
                await _menuBtn.ScaleToAsync(0.85, 60, Easing.CubicOut);
                await _menuBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                _onMenuRequested(_entry.Bookmark);
            })
        });

        var rightSlot = new Grid
        {
            WidthRequest = 36,
            HeightRequest = 36,
            VerticalOptions = LayoutOptions.Center,
        };
        rightSlot.Add(_menuBtn);
        rightSlot.Add(_checkIcon);

        var mainContent = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 12,
        };
        mainContent.Add(_coverBorder, 0, 0);
        mainContent.Add(textStack, 1, 0);
        mainContent.Add(rightSlot, 2, 0);

        _card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(12, 10),
            Content = mainContent,
        };
        _card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        _card.SetDynamicResource(Border.StrokeProperty, "Stroke");

        var longPress = _card.AttachLongPress(() =>
        {
            if (_entry != null)
                _onLongPressRequested(_entry.Bookmark);
        });

        _card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (longPress.ConsumeLongPress() || _entry == null)
                    return;

                if (_entry.IsSelectMode)
                {
                    _onToggleSelectionRequested(_entry.Bookmark);
                    return;
                }

                await _card.ScaleToAsync(0.95, 50, Easing.CubicOut);
                await _card.ScaleToAsync(1.0, 100, Easing.SpringOut);
                _onOpenRequested(_entry.Bookmark);
            })
        });

        Content = _card;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        var newEntry = BindingContext as BookmarkRowEntry;
        if (ReferenceEquals(_entry, newEntry))
        {
            Refresh();
            return;
        }

        if (_entry != null)
            _entry.PropertyChanged -= OnEntryPropertyChanged;

        _entry = newEntry;

        if (_entry != null)
        {
            _entry.PropertyChanged += OnEntryPropertyChanged;
            Refresh();
        }
        else
        {
            CancelCoverLoad();
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
            _placeholderLily.Source = null;
            _placeholderLily.Opacity = 0;
        }
    }

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (e.PropertyName == nameof(BookmarkRowEntry.IsSelected) ||
                e.PropertyName == nameof(BookmarkRowEntry.IsSelectMode))
            {
                RefreshSelectionState();
            }
            else
            {
                Refresh();
            }
        });
    }

    private void Refresh()
    {
        if (_entry == null) return;
        var bm = _entry.Bookmark;

        _titleLabel.Text = bm.Title;
        _infoLabel.Text = bm.ChapterCount > 0
            ? $"{bm.Author} \u2022 {bm.ChapterCount} ch"
            : bm.Author;
        _dateLabel.Text = _entry.FormattedDate;

        RefreshTags(bm.Tags);
        RefreshCover(bm);
        RefreshSelectionState();
    }

    private void RefreshTags(List<string>? tags)
    {
        if (tags == null || tags.Count == 0)
        {
            if (_lastTagsKey != string.Empty)
            {
                _lastTagsKey = string.Empty;
                _tagsStack.Clear();
                _tagsStack.IsVisible = false;
            }
            return;
        }

        string tagsKey = string.Join("\u001F", tags);
        if (string.Equals(_lastTagsKey, tagsKey, StringComparison.Ordinal))
            return;

        _lastTagsKey = tagsKey;
        _tagsStack.Clear();
        foreach (var tag in tags.Take(3))
            _tagsStack.Add(BookmarksPage.CreateTagBadge(tag));

        if (tags.Count > 3)
        {
            var ml = new Label
            {
                Text = $"+{tags.Count - 3}",
                FontSize = 9,
                VerticalOptions = LayoutOptions.Center,
            };
            ml.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            _tagsStack.Add(ml);
        }
        _tagsStack.IsVisible = true;
    }

    private void RefreshCover(BookmarkItem bm)
    {
        string? coverUrl = _entry?.NormalizedCoverUrl;
        bool hasValidUrl = !string.IsNullOrWhiteSpace(coverUrl) &&
                           Uri.TryCreate(coverUrl, UriKind.Absolute, out _);

        if (!hasValidUrl)
        {
            CancelCoverLoad();
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
            _placeholderLily.Source = PlaceholderLilySource;
            _placeholderLily.WidthRequest = 22;
            _placeholderLily.HeightRequest = 22;
            _placeholderLily.Opacity = 0.45;
            _coverBorder.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            return;
        }

        if (string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal) && _coverImg.Source != null)
            return;

        CancelCoverLoad();
        _activeCoverUrl = coverUrl;

        var cachedThumb = CoverImageCacheService.GetCachedThumbnailImage(coverUrl);
        if (cachedThumb != null)
        {
            if (!ReferenceEquals(_coverImg.Source, cachedThumb))
                _coverImg.Source = cachedThumb;
            _coverImg.Opacity = 1;
            _placeholderLily.Source = null;
            _placeholderLily.Opacity = 0;
            _coverBorder.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            return;
        }

        _coverImg.Source = null;
        _coverImg.Opacity = 0;
        _placeholderLily.Source = PlaceholderLilySource;
        _placeholderLily.WidthRequest = 20;
        _placeholderLily.HeightRequest = 20;
        _placeholderLily.Opacity = 0.35;
        _coverBorder.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");

        var cts = new CancellationTokenSource();
        _coverLoadCts = cts;
        var expectedEntry = _entry;
        var token = cts.Token;

        BookmarksPage.LoadBookmarkCoverAsync(
            _coverImg,
            coverUrl,
            _placeholderLily,
            bm.SiteName,
            token,
            () => !token.IsCancellationRequested &&
                  ReferenceEquals(_entry, expectedEntry) &&
                  string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal));
    }

    private void RefreshSelectionState()
    {
        if (_entry == null) return;
        bool isSelectMode = _entry.IsSelectMode;
        bool isSelected = isSelectMode && _entry.IsSelected;

        _checkIcon.IsVisible = isSelectMode;
        _menuBtn.IsVisible = !isSelectMode;

        if (isSelectMode)
        {
            _checkIcon.Text = isSelected ? "\uE876" : "\uE835";
            _checkIcon.SetDynamicResource(Label.TextColorProperty, isSelected ? "AccentLight" : "TextMuted");
        }

        _card.StrokeThickness = isSelected ? 3 : 1;
        string strokeKey = isSelected ? "AccentLight" : "Stroke";
        if (_lastStrokeKey != strokeKey)
        {
            _lastStrokeKey = strokeKey;
            _card.SetDynamicResource(Border.StrokeProperty, strokeKey);
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null)
        {
            if (_entry != null)
            {
                _entry.PropertyChanged -= OnEntryPropertyChanged;
                _entry = null;
            }
            CancelCoverLoad();
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
        }
    }

    private void CancelCoverLoad()
    {
        var cts = Interlocked.Exchange(ref _coverLoadCts, null);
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

internal sealed class BookmarkGridCard : ContentView
{
    private static readonly ImageSource PlaceholderLilySource = ImageSource.FromFile("lily.png");

    private readonly Action<BookmarkItem> _onOpenRequested;
    private readonly Action<BookmarkItem> _onToggleSelectionRequested;
    private readonly Action<BookmarkItem> _onLongPressRequested;
    private readonly Action<BookmarkItem> _onMenuRequested;

    private readonly Border _card;
    private readonly Grid _coverFallbackBg;
    private readonly Image _placeholderLily;
    private readonly Image _coverImg;
    private readonly Label _titleLabel;
    private readonly Border _moreBtn;
    private readonly Border _checkOverlay;

    private BookmarkRowEntry? _entry;
    private CancellationTokenSource? _coverLoadCts;
    private string? _activeCoverUrl;
    private string? _lastStrokeKey;

    public BookmarkGridCard(
        Action<BookmarkItem> onOpenRequested,
        Action<BookmarkItem> onToggleSelectionRequested,
        Action<BookmarkItem> onLongPressRequested,
        Action<BookmarkItem> onMenuRequested)
    {
        _onOpenRequested = onOpenRequested;
        _onToggleSelectionRequested = onToggleSelectionRequested;
        _onLongPressRequested = onLongPressRequested;
        _onMenuRequested = onMenuRequested;

        _placeholderLily = new Image
        {
            Aspect = Aspect.AspectFit,
            WidthRequest = 28,
            HeightRequest = 28,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Opacity = 0.45,
        };

        _coverFallbackBg = new Grid();
        _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
        _coverFallbackBg.Add(_placeholderLily);

        _coverImg = new Image
        {
            Aspect = Aspect.AspectFill,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill,
            Opacity = 0,
        };

        _titleLabel = new Label
        {
            FontSize = 10.5,
            FontAttributes = FontAttributes.Bold,
            TextColor = Colors.White,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
            Margin = new Thickness(6, 4),
            VerticalOptions = LayoutOptions.Center,
        };

        // Plain Grid clipped by _card's outer RoundRectangle(12) avoids nested Path clipping on every grid card.
        var titleOverlay = new Grid
        {
            BackgroundColor = Color.FromRgba(0, 0, 0, 160),
            VerticalOptions = LayoutOptions.End,
            Children = { _titleLabel },
        };

        var moreIcon = new Label
        {
            Text = "\uE5D4",
            FontFamily = "MaterialSymbols",
            FontSize = 16,
            TextColor = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };

        _moreBtn = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Color.FromRgba(0, 0, 0, 120),
            StrokeShape = new Microsoft.Maui.Controls.Shapes.Ellipse(),
            WidthRequest = 24,
            HeightRequest = 24,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(4),
            Content = moreIcon,
        };

        _moreBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_entry == null) return;
                if (_entry.IsSelectMode)
                {
                    _onToggleSelectionRequested(_entry.Bookmark);
                    return;
                }
                await _moreBtn.ScaleToAsync(0.85, 70, Easing.CubicOut);
                await _moreBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);
                _onMenuRequested(_entry.Bookmark);
            })
        });

        var checkLabel = new Label
        {
            Text = "\uE876",
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            TextColor = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };

        _checkOverlay = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.Ellipse(),
            WidthRequest = 24,
            HeightRequest = 24,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(4),
            Content = checkLabel,
            Opacity = 0,
            InputTransparent = true,
        };
        _checkOverlay.SetDynamicResource(Border.BackgroundColorProperty, "Accent");

        var cardGrid = new Grid();
        cardGrid.Add(_coverFallbackBg);
        cardGrid.Add(_coverImg);
        cardGrid.Add(titleOverlay);
        cardGrid.Add(_moreBtn);
        cardGrid.Add(_checkOverlay);

        _card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding = new Thickness(0),
            HorizontalOptions = LayoutOptions.Fill,
            HeightRequest = 120,
            Content = cardGrid,
        };
        _card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        _card.SetDynamicResource(Border.StrokeProperty, "Stroke");

        var longPress = _card.AttachLongPress(() =>
        {
            if (_entry != null)
                _onLongPressRequested(_entry.Bookmark);
        });

        _card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (longPress.ConsumeLongPress() || _entry == null)
                    return;

                if (_entry.IsSelectMode)
                {
                    _onToggleSelectionRequested(_entry.Bookmark);
                    return;
                }

                await _card.ScaleToAsync(0.95, 60, Easing.CubicOut);
                await _card.ScaleToAsync(1.0, 60, Easing.SpringOut);
                _onOpenRequested(_entry.Bookmark);
            })
        });

        Content = _card;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        var newEntry = BindingContext as BookmarkRowEntry;
        if (ReferenceEquals(_entry, newEntry))
        {
            Refresh();
            return;
        }

        if (_entry != null)
            _entry.PropertyChanged -= OnEntryPropertyChanged;

        _entry = newEntry;

        if (_entry != null)
        {
            _entry.PropertyChanged += OnEntryPropertyChanged;
            Refresh();
        }
        else
        {
            CancelCoverLoad();
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
            _placeholderLily.Source = null;
            _coverFallbackBg.Opacity = 1;
        }
    }

    private void OnEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (e.PropertyName == nameof(BookmarkRowEntry.IsSelected) ||
                e.PropertyName == nameof(BookmarkRowEntry.IsSelectMode))
            {
                RefreshSelectionState();
            }
            else if (e.PropertyName == nameof(BookmarkRowEntry.GridCardWidth) ||
                     e.PropertyName == nameof(BookmarkRowEntry.GridCardHeight))
            {
                ApplyGridSize();
            }
            else
            {
                Refresh();
            }
        });
    }

    private void ApplyGridSize()
    {
        if (_entry == null) return;
        if (_entry.GridCardHeight > 0 && Math.Abs(_card.HeightRequest - _entry.GridCardHeight) > 0.1)
            _card.HeightRequest = _entry.GridCardHeight;

        if (_entry.GridCardWidth > 2 && _entry.GridCardHeight > 2)
        {
            double innerW = _entry.GridCardWidth - 2;
            double innerH = _entry.GridCardHeight - 2;
            if (Math.Abs(_coverImg.WidthRequest - innerW) > 0.1)
                _coverImg.WidthRequest = innerW;
            if (Math.Abs(_coverImg.HeightRequest - innerH) > 0.1)
                _coverImg.HeightRequest = innerH;
        }
    }

    private void Refresh()
    {
        if (_entry == null) return;
        var bm = _entry.Bookmark;

        ApplyGridSize();

        if (_titleLabel.Text != bm.Title)
            _titleLabel.Text = bm.Title;
        RefreshCover(bm);
        RefreshSelectionState();
    }

    private void RefreshCover(BookmarkItem bm)
    {
        string? coverUrl = _entry?.NormalizedCoverUrl;
        bool hasValidUrl = !string.IsNullOrWhiteSpace(coverUrl) &&
                           Uri.TryCreate(coverUrl, UriKind.Absolute, out _);

        if (!hasValidUrl)
        {
            CancelCoverLoad();
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
            _placeholderLily.Source = PlaceholderLilySource;
            _coverFallbackBg.Opacity = 1;
            _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
            return;
        }

        if (string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal) && _coverImg.Source != null)
            return;

        CancelCoverLoad();
        _activeCoverUrl = coverUrl;

        var cachedThumb = CoverImageCacheService.GetCachedThumbnailImage(coverUrl);
        if (cachedThumb != null)
        {
            if (!ReferenceEquals(_coverImg.Source, cachedThumb))
                _coverImg.Source = cachedThumb;
            _coverImg.Opacity = 1;
            _placeholderLily.Source = null;
            _coverFallbackBg.Opacity = 0;
            return;
        }

        _coverImg.Source = null;
        _coverImg.Opacity = 0;
        _placeholderLily.Source = PlaceholderLilySource;
        _coverFallbackBg.Opacity = 1;
        _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "BgInput");

        var cts = new CancellationTokenSource();
        _coverLoadCts = cts;
        var expectedEntry = _entry;
        var token = cts.Token;

        BookmarksPage.LoadBookmarkCoverAsync(
            _coverImg,
            coverUrl,
            _coverFallbackBg,
            bm.SiteName,
            token,
            () => !token.IsCancellationRequested &&
                  ReferenceEquals(_entry, expectedEntry) &&
                  string.Equals(_activeCoverUrl, coverUrl, StringComparison.Ordinal));
    }

    private void RefreshSelectionState()
    {
        if (_entry == null) return;
        bool isSelected = _entry.IsSelectMode && _entry.IsSelected;

        _checkOverlay.Opacity = isSelected ? 1 : 0;
        _card.StrokeThickness = isSelected ? 3 : 1;

        string strokeKey = isSelected ? "AccentLight" : "Stroke";
        if (_lastStrokeKey != strokeKey)
        {
            _lastStrokeKey = strokeKey;
            _card.SetDynamicResource(Border.StrokeProperty, strokeKey);
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null)
        {
            if (_entry != null)
            {
                _entry.PropertyChanged -= OnEntryPropertyChanged;
                _entry = null;
            }
            CancelCoverLoad();
            _activeCoverUrl = null;
            _coverImg.Source = null;
            _coverImg.Opacity = 0;
        }
    }

    private void CancelCoverLoad()
    {
        var cts = Interlocked.Exchange(ref _coverLoadCts, null);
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
