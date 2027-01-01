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
    private double _gridCardWidth;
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

    public int ReadProgress => Entry.ReadProgress;

    public bool IsFileAvailable => Entry.IsFileAvailable;

    public void NotifyProgressChanged() => OnPropertyChanged(nameof(ReadProgress));

    public void NotifyFileStatusChanged() => OnPropertyChanged(nameof(IsFileAvailable));

    public void NotifyCoverChanged() => OnPropertyChanged(nameof(Entry));

    public void NotifyTagsChanged() => OnPropertyChanged(nameof(TagsSummary));

    public string TagsSummary =>
        Entry.Tags is { Count: > 0 } ? string.Join(" · ", Entry.Tags) : "";

    public HistoryDisplayEntry(
        HistoryEntry entry,
        bool isSelectMode,
        bool isSelected,
        double gridCardHeight,
        double gridCardWidth = 0)
    {
        Entry = entry;
        _isSelectMode = isSelectMode;
        _isSelected = isSelected;
        _gridCardWidth = gridCardWidth;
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
    private Image? _lilyImg;
    private Label? _titleLabel;
    private Grid? _coverFallbackBg;

    // List-only parts.
    private Border? _coverBorder;
    private Label? _authorLabel;
    private Label? _metaLabel;
    private Label? _tagsLabel;

    // Shared across all recycled cards so each cell doesn't allocate a new FileImageSource.
    private static readonly ImageSource PlaceholderLilySource = ImageSource.FromFile("lily.png");

    // Shared file-availability indicator dot (top-left on both Grid and List cards).
    private static readonly Color MissingFileOrange = Color.FromArgb("#FB923C");
    private Border? _fileStatusDot;
    private bool? _appliedFileAvailable;

    // Reading progress parts (shared bar + grid badge / list row).
    private Grid? _progressTrackGrid;
    private BoxView? _progressFillBar;
    private Border? _gridProgressBadge;
    private Label? _gridProgressLabel;
    private Grid? _listProgressRow;
    private Label? _listProgressLabel;

    private HistoryDisplayEntry? _display;
    private string? _appliedStrokeKey;
    private string? _appliedCoverBgKey;
    private string? _appliedProgressColorKey;
    private bool? _appliedHasProgress;
    private int _appliedProgressPct = -1;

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

        _lilyImg = new Image
        {
            Aspect            = Aspect.AspectFit,
            WidthRequest      = 28,
            HeightRequest     = 28,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
            Opacity           = 0.45,
        };

        _coverFallbackBg = new Grid();
        _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
        _coverFallbackBg.Add(_lilyImg);

        _titleLabel = new Label
        {
            FontSize       = 10.5,
            FontAttributes = FontAttributes.Bold,
            TextColor      = Colors.White,
            LineBreakMode  = LineBreakMode.TailTruncation,
            MaxLines       = 2,
            Margin         = new Thickness(6, 4, 6, 5),
            VerticalOptions = LayoutOptions.Center,
        };

        CreateProgressBarTrack(height: 3, translucentTrack: true);
        _progressTrackGrid!.VerticalOptions = LayoutOptions.End;

        // Plain Grid instead of nested asymmetric-radius Border: outer _card Border already clips
        // the bottom corners to CornerRadius=12, avoiding a second Path clip on ~24 visible cards.
        var titleOverlay = new Grid
        {
            BackgroundColor = Color.FromRgba(0, 0, 0, 160),
            VerticalOptions = LayoutOptions.End,
            Children        = { _titleLabel, _progressTrackGrid },
        };

        _gridProgressLabel = new Label
        {
            FontSize          = 9.5,
            FontAttributes    = FontAttributes.Bold,
            TextColor         = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
        };

        _gridProgressBadge = new Border
        {
            StrokeThickness   = 0,
            BackgroundColor   = Color.FromRgba(0, 0, 0, 180),
            StrokeShape       = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            Padding           = new Thickness(6, 2),
            VerticalOptions   = LayoutOptions.Center,
            Opacity           = 0,
            InputTransparent  = true,
            Content           = _gridProgressLabel,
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

        _fileStatusDot = CreateFileStatusDot(9);
        _fileStatusDot.VerticalOptions = LayoutOptions.Center;

        var topLeftCluster = new HorizontalStackLayout
        {
            Spacing           = 4,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions   = LayoutOptions.Start,
            Margin            = new Thickness(5),
            InputTransparent  = true,
            Children          = { _fileStatusDot, _gridProgressBadge },
        };

        var cardGrid = new Grid();
        cardGrid.Add(_coverFallbackBg);
        cardGrid.Add(_coverImg);
        cardGrid.Add(titleOverlay);
        cardGrid.Add(topLeftCluster);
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

        _lilyImg = new Image
        {
            Aspect            = Aspect.AspectFit,
            WidthRequest      = 32,
            HeightRequest     = 32,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions   = LayoutOptions.Center,
            Opacity           = 0.45,
        };

        _coverFallbackBg = new Grid();
        _coverFallbackBg.SetDynamicResource(Grid.BackgroundColorProperty, "AccentContainer");
        _coverFallbackBg.Add(_lilyImg);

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

        _tagsLabel = new Label
        {
            FontSize       = 10.5,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode  = LineBreakMode.TailTruncation,
            MaxLines       = 1,
            IsVisible      = false,
        };
        _tagsLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        CreateProgressBarTrack(height: 4, translucentTrack: false);

        var trackContainer = new Border
        {
            StrokeThickness = 0,
            StrokeShape     = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 2 },
            HeightRequest   = 4,
            VerticalOptions = LayoutOptions.Center,
            Content         = _progressTrackGrid!,
        };
        trackContainer.SetDynamicResource(Border.BackgroundColorProperty, "ProgressTrack");

        _listProgressLabel = new Label
        {
            FontSize        = 10.5,
            FontAttributes  = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };

        _listProgressRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
            IsVisible     = false,
            Children      = { trackContainer, _listProgressLabel },
        };
        Grid.SetColumn(trackContainer, 0);
        Grid.SetColumn(_listProgressLabel, 1);

        _fileStatusDot = CreateFileStatusDot(10);
        _fileStatusDot.Margin = new Thickness(4);

        var textStack = new VerticalStackLayout
        {
            Spacing         = 3,
            VerticalOptions = LayoutOptions.Center,
            Children        = { _titleLabel, _authorLabel, _metaLabel, _tagsLabel, _listProgressRow }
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
        coverContainer.Add(_fileStatusDot);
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
        {
            _display.PropertyChanged += OnDisplayPropertyChanged;
            Apply();
        }
        else
        {
            if (_coverImg != null)
            {
                _coverImg.Source = null;
                _coverImg.Opacity = 0;
            }
            if (_lilyImg != null)
                _lilyImg.Source = null;
            if (_coverFallbackBg != null)
                _coverFallbackBg.Opacity = 1;
        }
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        base.OnHandlerChanging(args);
        if (args.NewHandler == null)
        {
            if (_display != null)
            {
                _display.PropertyChanged -= OnDisplayPropertyChanged;
                _display = null;
            }
            if (_coverImg != null)
            {
                _coverImg.Source = null;
                _coverImg.Opacity = 0;
            }
            if (_lilyImg != null)
                _lilyImg.Source = null;
        }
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
                case nameof(HistoryDisplayEntry.GridCardWidth):
                case nameof(HistoryDisplayEntry.GridCardHeight):
                    ApplyGridHeight();
                    break;
                case nameof(HistoryDisplayEntry.ReadProgress):
                    ApplyProgress();
                    break;
                case nameof(HistoryDisplayEntry.IsFileAvailable):
                    ApplyFileStatus();
                    break;
                case nameof(HistoryDisplayEntry.TagsSummary):
                    ApplyTags();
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

        // Only bind the fallback lily icon when the novel actually lacks a cover so cards
        // with covers don't decode/draw an extra Image on initial pool inflation.
        if (_lilyImg != null)
        {
            var targetLily = hasCover ? null : PlaceholderLilySource;
            if (!ReferenceEquals(_lilyImg.Source, targetLily))
                _lilyImg.Source = targetLily;
        }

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
        }

        ApplyFileStatus();
        ApplyTags();
        ApplyProgress();
        ApplySelection();
    }

    private void ApplyTags()
    {
        if (_tagsLabel == null) return;
        string summary = _display?.TagsSummary ?? "";
        if (_tagsLabel.Text != summary)
            _tagsLabel.Text = summary;
        bool show = summary.Length > 0;
        if (_tagsLabel.IsVisible != show)
            _tagsLabel.IsVisible = show;
    }

    private static Border CreateFileStatusDot(double size)
    {
        var dot = new Border
        {
            StrokeThickness   = 1.5,
            StrokeShape       = new Microsoft.Maui.Controls.Shapes.Ellipse(),
            WidthRequest      = size,
            HeightRequest     = size,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions   = LayoutOptions.Start,
            InputTransparent  = true,
        };
        dot.SetDynamicResource(Border.StrokeProperty, "BgCard");
        return dot;
    }

    private void ApplyFileStatus()
    {
        var entry = _display?.Entry;
        if (entry == null || _fileStatusDot == null) return;

        bool exists = entry.IsFileAvailable;
        if (_appliedFileAvailable == exists)
            return;

        _appliedFileAvailable = exists;
        if (exists)
        {
            _fileStatusDot.SetDynamicResource(Border.BackgroundColorProperty, "Success");
        }
        else
        {
            _fileStatusDot.RemoveDynamicResource(Border.BackgroundColorProperty);
            _fileStatusDot.BackgroundColor = MissingFileOrange;
        }
    }

    private void CreateProgressBarTrack(double height, bool translucentTrack)
    {
        // Size the fill bar via ScaleX (AnchorX = 0) instead of mutating Star ColumnDefinitions
        // or IsVisible inside the card, so recycling never triggers a measure/layout pass.
        _progressFillBar = new BoxView
        {
            HeightRequest     = height,
            VerticalOptions   = LayoutOptions.Fill,
            HorizontalOptions = LayoutOptions.Fill,
            AnchorX           = 0,
            ScaleX            = 0,
        };

        _progressTrackGrid = new Grid
        {
            HeightRequest = height,
            Opacity       = translucentTrack ? 0 : 1,
        };
        if (translucentTrack)
            _progressTrackGrid.BackgroundColor = Color.FromRgba(255, 255, 255, 45);

        _progressTrackGrid.Add(_progressFillBar);
    }

    private void ApplyProgress()
    {
        var entry = _display?.Entry;
        if (entry == null) return;

        int progress = Math.Clamp(entry.ReadProgress, 0, 100);
        bool hasProgress = progress > 0;

        if (_progressFillBar != null && _appliedProgressPct != progress)
        {
            _appliedProgressPct = progress;
            _progressFillBar.ScaleX = progress / 100.0;
        }

        string colorKey = progress >= 100 ? "Success" : "AccentLight";
        if (_appliedProgressColorKey != colorKey)
        {
            _appliedProgressColorKey = colorKey;
            _progressFillBar?.SetDynamicResource(BoxView.ColorProperty, colorKey);
            _listProgressLabel?.SetDynamicResource(Label.TextColorProperty, colorKey);
        }

        if (_appliedHasProgress != hasProgress)
        {
            _appliedHasProgress = hasProgress;
            if (_isCompact && _progressTrackGrid != null)
                _progressTrackGrid.Opacity = hasProgress ? 1 : 0;
            if (!_isCompact && _listProgressRow != null)
                _listProgressRow.IsVisible = hasProgress;
        }

        if (_isCompact)
        {
            if (_gridProgressLabel != null)
            {
                string badgeText = progress >= 100 ? "100%" : $"{progress}%";
                if (_gridProgressLabel.Text != badgeText)
                    _gridProgressLabel.Text = badgeText;
            }
            UpdateGridProgressBadgeOpacity();
        }
        else if (_listProgressLabel != null)
        {
            string text = progress >= 100 ? "100%" : $"{progress}%";
            if (_listProgressLabel.Text != text)
                _listProgressLabel.Text = text;
        }
    }

    private void UpdateGridProgressBadgeOpacity()
    {
        bool isSelected = _display != null && _display.IsSelectMode && _display.IsSelected;
        if (_fileStatusDot != null)
            _fileStatusDot.Opacity = isSelected ? 0 : 1;

        if (!_isCompact || _gridProgressBadge == null) return;
        int progress = Math.Clamp(_display?.Entry.ReadProgress ?? 0, 0, 100);
        _gridProgressBadge.Opacity = (progress > 0 && !isSelected) ? 1 : 0;
    }

    private void ApplyGridHeight()
    {
        if (!_isCompact || _display == null) return;
        if (_display.GridCardHeight > 0 && Math.Abs(_card.HeightRequest - _display.GridCardHeight) > 0.1)
            _card.HeightRequest = _display.GridCardHeight;

        // Lock the compact cover Image dimensions to the inner card size (matching List mode's
        // fixed 60x90 cover) so async Glide bitmap delivery does not trigger relayout passes.
        if (_coverImg != null && _display.GridCardWidth > 2 && _display.GridCardHeight > 2)
        {
            double innerW = _display.GridCardWidth - 2;
            double innerH = _display.GridCardHeight - 2;
            if (Math.Abs(_coverImg.WidthRequest - innerW) > 0.1)
                _coverImg.WidthRequest = innerW;
            if (Math.Abs(_coverImg.HeightRequest - innerH) > 0.1)
                _coverImg.HeightRequest = innerH;
        }
    }

    private void ApplySelection()
    {
        bool isSelected = _display != null && _display.IsSelectMode && _display.IsSelected;

        // The selection visuals only change when a cell enters/leaves select mode. Applying them
        // on every recycle would re-issue a SetDynamicResource (resource-system churn) for each
        // cell bound during a scroll, so skip the work unless the resulting stroke actually differs.
        string strokeKey = isSelected ? "AccentLight" : "Stroke";

        if (_appliedStrokeKey == strokeKey)
            return;

        _appliedStrokeKey = strokeKey;

        _checkOverlay.Opacity = isSelected ? 1 : 0;
        _card.StrokeThickness = isSelected ? 3 : 1;
        _card.SetDynamicResource(Border.StrokeProperty, strokeKey);
        UpdateGridProgressBadgeOpacity();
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
            Opacity           = 0,
            InputTransparent  = true,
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
