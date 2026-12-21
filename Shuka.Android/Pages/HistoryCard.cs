using System.ComponentModel;
using System.Runtime.CompilerServices;
using Shuka.Android.Behaviors;
using Shuka.Android.Services;

namespace Shuka.Android.Pages;

/// <summary>
/// Bindable CollectionView item wrapping a <see cref="HistoryEntry"/>. Selection / select-mode
/// state is pushed to realized cells through <see cref="INotifyPropertyChanged"/> so they update
/// in place instead of being rebuilt while scrolling.
/// </summary>
public sealed class HistoryDisplayEntry : INotifyPropertyChanged
{
    private bool _isSelectMode;
    private bool _isSelected;
    private double _gridCardHeight;

    public HistoryEntry Entry { get; }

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

    public HistoryDisplayEntry(HistoryEntry entry, bool isSelectMode, bool isSelected, double gridCardHeight)
    {
        Entry = entry;
        _isSelectMode = isSelectMode;
        _isSelected = isSelected;
        _gridCardHeight = gridCardHeight;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>
/// Self-updating CollectionView cell for the History page (compact grid or list layout).
/// The visual tree is built once and only its bound data is refreshed on rebind, so the
/// CollectionView can recycle the cell during scrolling instead of rebuilding cards.
/// </summary>
public class HistoryCard : ContentView
{
    public event Action<HistoryEntry>? OpenRequested;
    public event Action<HistoryEntry>? OptionsRequested;
    public event Action<HistoryEntry>? LongPressRequested;

    private readonly bool _isCompact;
    private Border _card = null!;
    private readonly Border _checkOverlay;

    // Parts whose content changes per bound entry.
    private Image? _coverImg;
    private Label? _titleLabel;
    private Grid? _coverFallbackBg;

    // List-only parts.
    private Border? _coverBorder;
    private Label? _authorLabel;
    private Label? _metaLabel;
    private Label? _fileLabel;
    private Span? _fileIconSpan;
    private Span? _fileTextSpan;

    private HistoryDisplayEntry? _display;
    private bool _fileExists;
    private string? _appliedStrokeKey;
    private string? _appliedCoverBgKey;
    private string? _appliedFileColorKey;

    public HistoryCard(bool isCompact)
    {
        _isCompact = isCompact;
        _checkOverlay = CreateCheckOverlay();

        if (isCompact)
        {
            BuildCompactCard();
        }
        else
        {
            BuildListCard();
        }
    }

    // ── Layout construction (runs once per recycled cell) ─────────────────────

    private void BuildCompactCard()
    {
        // ―― Grid view (Compact Grid style like Tachiyomi) ――
        // Always laid out; the cover/fallback swap is done via Opacity in Apply() so rebinding a
        // recycled cell never triggers a measure/layout pass.
        _coverImg = new Image
        {
            Aspect            = Aspect.AspectFill,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions   = LayoutOptions.Fill,
        };

        var lilyImg = new Image
        {
            Source            = ImageSource.FromFile("lily.png"),
            Aspect            = Aspect.AspectFit,
            WidthRequest      = 28,
            HeightRequest     = 28,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
            Opacity           = 0.45,
        };

        _coverFallbackBg = new Grid();
        _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
        _coverFallbackBg.Add(lilyImg);

        _titleLabel = new Label
        {
            FontSize       = 10.5,
            FontAttributes = FontAttributes.Bold,
            TextColor      = Colors.White,
            LineBreakMode  = LineBreakMode.TailTruncation,
            MaxLines       = 2,
            Margin         = new Thickness(6, 4),
            VerticalOptions = LayoutOptions.Center,
        };

        var titleOverlay = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Color.FromRgba(0, 0, 0, 160), // semi-transparent black
            StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle
            {
                CornerRadius = new CornerRadius(0, 0, 12, 12)
            },
            VerticalOptions = LayoutOptions.End,
            Content         = _titleLabel,
        };

        var moreIcon = new Label
        {
            Text            = "\uE5D4", // more_vert
            FontFamily      = "MaterialSymbols",
            FontSize        = 16,
            TextColor       = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
        };

        var moreBtn = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Color.FromRgba(0, 0, 0, 120),
            StrokeShape     = new Microsoft.Maui.Controls.Shapes.Ellipse(),
            WidthRequest    = 24,
            HeightRequest   = 24,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions   = LayoutOptions.Start,
            Margin          = new Thickness(4),
            Content         = moreIcon,
        };

        moreBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_display?.Entry is not { } e) return;
                await moreBtn.ScaleToAsync(0.85, 70, Easing.CubicOut);
                await moreBtn.ScaleToAsync(1.0,  70, Easing.SpringOut);
                OptionsRequested?.Invoke(e);
            })
        });

        var cardGrid = new Grid();
        cardGrid.Add(_coverFallbackBg);
        cardGrid.Add(_coverImg);
        cardGrid.Add(titleOverlay);
        cardGrid.Add(moreBtn);
        cardGrid.Add(_checkOverlay);

        _card = new Border
        {
            StrokeShape       = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Padding           = new Thickness(0),
            HorizontalOptions = LayoutOptions.Fill,
            Content           = cardGrid,
        };
        _card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");

        AttachCardGestures(_card);
        Content = _card;
    }

    private void BuildListCard()
    {
        // ―― List view (standard layout) ――
        _coverImg = new Image
        {
            Aspect            = Aspect.AspectFill,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions   = LayoutOptions.Fill,
            Opacity           = 0,
        };

        var lilyImg = new Image
        {
            Source            = ImageSource.FromFile("lily.png"),
            Aspect            = Aspect.AspectFit,
            WidthRequest      = 32,
            HeightRequest     = 32,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
            Opacity           = 0.45,
        };

        _coverFallbackBg = new Grid();
        _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
        _coverFallbackBg.Add(lilyImg);

        var coverGrid = new Grid
        {
            WidthRequest  = 60,
            HeightRequest = 90,
        };
        coverGrid.Add(_coverFallbackBg);
        coverGrid.Add(_coverImg);

        _coverBorder = new Border
        {
            StrokeThickness = 0,
            StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            WidthRequest    = 60,
            HeightRequest   = 90,
            Content         = coverGrid,
        };
        _coverBorder.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");

        _titleLabel = new Label
        {
            FontSize       = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode  = LineBreakMode.TailTruncation,
            MaxLines       = 2,
        };
        _titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        _authorLabel = new Label
        {
            FontSize      = 12,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines      = 1,
        };
        _authorLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _metaLabel = new Label { FontSize = 11 };
        _metaLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        _fileLabel = new Label { FontSize = 11 };
        _fileLabel.SetDynamicResource(Label.TextColorProperty, "Success");

        _fileIconSpan = new Span
        {
            FontFamily = "MaterialSymbols",
            FontSize   = 12,
        };
        _fileTextSpan = new Span
        {
            // No FontFamily → inherits app default font
        };
        _fileLabel.FormattedText = new FormattedString
        {
            Spans = { _fileIconSpan, _fileTextSpan }
        };

        var textStack = new VerticalStackLayout
        {
            Spacing         = 4,
            VerticalOptions = LayoutOptions.Center,
            Children        = { _titleLabel, _authorLabel, _metaLabel, _fileLabel }
        };

        var moreIcon = new Label
        {
            Text            = "\uE5D4", // more_vert
            FontFamily      = "MaterialSymbols",
            FontSize        = 20,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
        };
        moreIcon.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var moreBtn = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            WidthRequest    = 40,
            HeightRequest   = 40,
            VerticalOptions = LayoutOptions.Center,
            Content         = moreIcon,
        };

        moreBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (_display?.Entry is not { } e) return;
                await moreBtn.ScaleToAsync(0.85, 70, Easing.CubicOut);
                await moreBtn.ScaleToAsync(1.0,  70, Easing.SpringOut);
                OptionsRequested?.Invoke(e);
            })
        });

        var coverContainer = new Grid
        {
            WidthRequest    = 60,
            HeightRequest   = 90,
            VerticalOptions = LayoutOptions.Center,
        };
        coverContainer.Add(_coverBorder);
        coverContainer.Add(_checkOverlay);

        var contentGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Auto }, // coverView
                new ColumnDefinition { Width = GridLength.Star }, // textStack
                new ColumnDefinition { Width = GridLength.Auto }, // moreBtn
            },
            ColumnSpacing = 14,
            Padding       = new Thickness(12),
        };
        contentGrid.Add(coverContainer, 0, 0);
        contentGrid.Add(textStack,      1, 0);
        contentGrid.Add(moreBtn,        2, 0);

        _card = new Border
        {
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            Padding     = new Thickness(0),
            Content     = contentGrid,
        };
        _card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");

        AttachCardGestures(_card);
        Content = _card;
    }

    // ── Data binding ──────────────────────────────────────────────────────────

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();

        var newDisplay = BindingContext as HistoryDisplayEntry;
        if (ReferenceEquals(_display, newDisplay))
        {
            Apply();
            return;
        }

        if (_display != null)
            _display.PropertyChanged -= OnDisplayPropertyChanged;

        _display = newDisplay;

        if (_display != null)
            _display.PropertyChanged += OnDisplayPropertyChanged;

        Apply();
    }

    private void OnDisplayPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            switch (e.PropertyName)
            {
                case nameof(HistoryDisplayEntry.IsSelected):
                case nameof(HistoryDisplayEntry.IsSelectMode):
                    ApplySelection();
                    break;
                case nameof(HistoryDisplayEntry.GridCardHeight):
                    ApplyGridHeight();
                    break;
                default:
                    Apply();
                    break;
            }
        });
    }

    private void Apply()
    {
        var entry = _display?.Entry;
        if (entry == null) return;

        var coverSource = entry.IsCoverAvailable
            ? HistoryService.TryGetCoverImageSource(entry.CoverLocalPath)
            : null;
        bool hasCover = coverSource != null;

        if (_coverImg != null && !ReferenceEquals(_coverImg.Source, coverSource))
            _coverImg.Source = coverSource;

        // Swap the fallback/cover by Opacity instead of IsVisible in both grid and list modes.
        // Visibility changes force a measure/layout pass of the whole cell subtree during scroll;
        // opacity is a paint-only change.
        if (_coverImg != null)
            _coverImg.Opacity = hasCover ? 1 : 0;
        if (_coverFallbackBg != null)
            _coverFallbackBg.Opacity = hasCover ? 0 : 1;

        if (_titleLabel != null && _titleLabel.Text != entry.Title)
            _titleLabel.Text = entry.Title;

        if (_isCompact)
        {
            ApplyGridHeight();
        }
        else
        {
            string coverBgKey = hasCover ? "BgInput" : "AccentContainer";
            if (_coverBorder != null && _appliedCoverBgKey != coverBgKey)
            {
                _appliedCoverBgKey = coverBgKey;
                _coverBorder.SetDynamicResource(Border.BackgroundColorProperty, coverBgKey);
            }

            if (_authorLabel != null)
            {
                string author = string.IsNullOrWhiteSpace(entry.Author) ? "" : entry.Author;
                if (_authorLabel.Text != author)
                    _authorLabel.Text = author;
                bool showAuthor = author.Length > 0;
                if (_authorLabel.IsVisible != showAuthor)
                    _authorLabel.IsVisible = showAuthor;
            }

            if (_metaLabel != null)
            {
                string meta = $"{entry.ChapterCount} chapters  ·  {entry.CompletedAt:MMM d, yyyy}";
                if (_metaLabel.Text != meta)
                    _metaLabel.Text = meta;
            }

            _fileExists = entry.IsFileAvailable;
            string fileColorKey = _fileExists ? "Success" : "Warning";
            if (_fileLabel != null && _appliedFileColorKey != fileColorKey)
            {
                _appliedFileColorKey = fileColorKey;
                _fileLabel.SetDynamicResource(Label.TextColorProperty, fileColorKey);
            }
            if (_fileIconSpan != null)
            {
                string iconText = _fileExists ? "\uE876" : "\uE5CD";
                if (_fileIconSpan.Text != iconText)
                    _fileIconSpan.Text = iconText;
            }
            if (_fileTextSpan != null)
            {
                string fileText = _fileExists ? " File available" : " File missing / moved";
                if (_fileTextSpan.Text != fileText)
                    _fileTextSpan.Text = fileText;
            }
        }

        ApplySelection();
    }

    private void ApplyGridHeight()
    {
        if (!_isCompact || _display == null) return;
        if (_display.GridCardHeight > 0 && Math.Abs(_card.HeightRequest - _display.GridCardHeight) > 0.1)
            _card.HeightRequest = _display.GridCardHeight;
    }

    private void ApplySelection()
    {
        bool isSelected = _display != null && _display.IsSelectMode && _display.IsSelected;

        // The selection visuals only change when a cell enters/leaves select mode. Applying them
        // on every recycle would re-issue a SetDynamicResource (resource-system churn) for each
        // cell bound during a scroll, so skip the work unless the resulting stroke actually differs.
        string strokeKey = isSelected
            ? "AccentLight"
            : (_isCompact || _fileExists) ? "Stroke" : "Warning";

        if (_appliedStrokeKey == strokeKey)
            return;

        _appliedStrokeKey = strokeKey;

        _checkOverlay.IsVisible = isSelected;
        _card.StrokeThickness   = isSelected ? 3 : 1;
        _card.SetDynamicResource(Border.StrokeProperty, strokeKey);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static Border CreateCheckOverlay()
    {
        var checkLabel = new Label
        {
            Text              = "\uE876",
            FontFamily        = "MaterialSymbols",
            FontSize          = 14,
            TextColor         = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
        };

        var overlay = new Border
        {
            StrokeThickness   = 0,
            StrokeShape       = new Microsoft.Maui.Controls.Shapes.Ellipse(),
            WidthRequest      = 24,
            HeightRequest     = 24,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions   = LayoutOptions.Start,
            Margin            = new Thickness(4),
            Content           = checkLabel,
            IsVisible         = false,
        };
        overlay.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        return overlay;
    }

    private void AttachCardGestures(Border card)
    {
        var longPress = card.AttachLongPress(() =>
        {
            if (_display?.Entry is { } e)
                LongPressRequested?.Invoke(e);
        });

        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                if (longPress.ConsumeLongPress()) return;
                if (_display?.Entry is not { } e) return;

                await card.ScaleToAsync(_isCompact ? 0.95 : 0.97, 60, Easing.CubicOut);
                await card.ScaleToAsync(1.0, 60, Easing.SpringOut);
                OpenRequested?.Invoke(e);
            })
        });
    }
}
