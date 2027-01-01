using Microsoft.Maui.Layouts;
using Shuka.Android.Pages;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages the combinable filter bar and bottom sheet for <see cref="MtlNovelBrowse"/> on
/// <see cref="SourceBrowsePage"/>, matching the Order by, Order, Status, and Genre filters
/// on <c>https://mtl-novel.com/novel/</c>, plus quick Recent / Popular / Daily Rank pills.
/// </summary>
internal sealed class MtlNovelFilterSheetController
{
    public enum FilterGroup
    {
        All,
        OrderBy,
        Order,
        Status,
        Genre,
    }

    private sealed class GroupSection
    {
        public FilterGroup Group { get; init; }
        public string Title { get; init; } = "";
        public Label SummaryLabel { get; init; } = null!;
        public Label ChevronLabel { get; init; } = null!;
        public VerticalStackLayout BodyHost { get; init; } = null!;
        public Action? BuildBody { get; set; }
        public Action SyncUi { get; set; } = static () => { };
        public bool IsBuilt { get; set; }
    }

    private readonly SourceBrowsePage _page;
    private readonly MtlNovelFilterState _appliedState;
    private readonly Func<Task> _onApplyAsync;

    private MtlNovelFilterState _draftState;
    private readonly HashSet<FilterGroup> _expandedGroups = new()
    {
        FilterGroup.Status,
        FilterGroup.Genre,
    };

    private bool _sheetBuilt;
    private readonly Dictionary<FilterGroup, GroupSection> _sections = new();
    private bool _isOpen;

    public bool IsOpen => _isOpen;
    public MtlNovelFilterState State => _appliedState;

    public MtlNovelFilterSheetController(
        SourceBrowsePage page,
        MtlNovelFilterState initialState,
        Func<Task> onApplyAsync)
    {
        _page = page;
        _appliedState = initialState;
        _draftState = initialState.Clone();
        _onApplyAsync = onApplyAsync;
    }

    public void BuildTopBarPills(HorizontalStackLayout host, bool isSearchMode)
    {
        host.Children.Clear();

        int activeCount = _appliedState.ActiveFilterCount;
        host.Children.Add(MakeTopPill(
            activeCount > 0 ? $"Filters ({activeCount})" : "Filters",
            active: !isSearchMode && activeCount > 0,
            iconGlyph: "\uE152",
            () => _ = OpenAsync(FilterGroup.All)));

        bool isRecent = !isSearchMode && _appliedState.IsDefault;
        host.Children.Add(MakeTopPill(
            "Recent",
            active: isRecent,
            iconGlyph: null,
            () => _ = ApplyPresetAsync(state => state.Reset())));

        bool isPopular = !isSearchMode &&
            !_appliedState.IsDailyRank &&
            string.Equals(_appliedState.OrderBy, "view", StringComparison.Ordinal) &&
            string.Equals(_appliedState.Order, "desc", StringComparison.Ordinal) &&
            string.Equals(_appliedState.Status, "all", StringComparison.Ordinal) &&
            string.IsNullOrEmpty(_appliedState.Genre);
        host.Children.Add(MakeTopPill(
            "Popular",
            active: isPopular,
            iconGlyph: null,
            () => _ = ApplyPresetAsync(state =>
            {
                state.Reset();
                state.OrderBy = "view";
            })));

        bool isDailyRank = !isSearchMode && _appliedState.IsDailyRank;
        host.Children.Add(MakeTopPill(
            "Daily Rank",
            active: isDailyRank,
            iconGlyph: null,
            () => _ = ApplyPresetAsync(state =>
            {
                state.Reset();
                state.IsDailyRank = true;
            })));

        string statusLabel = LookupLabel(MtlNovelBrowse.StatusOptions, _appliedState.Status, "All");
        bool statusActive = !isSearchMode && !_appliedState.IsDailyRank &&
            !string.Equals(_appliedState.Status, "all", StringComparison.Ordinal);
        host.Children.Add(MakeTopPill(
            statusActive ? $"Status: {statusLabel}" : "Status",
            active: statusActive,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Status)));

        string genreLabel = LookupLabel(MtlNovelBrowse.GenreOptions, _appliedState.Genre, "All");
        bool genreActive = !isSearchMode && !_appliedState.IsDailyRank &&
            !string.IsNullOrEmpty(_appliedState.Genre);
        host.Children.Add(MakeTopPill(
            genreActive ? $"Genre: {genreLabel}" : "Genre",
            active: genreActive,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Genre)));

        string orderByLabel = LookupLabel(MtlNovelBrowse.OrderByOptions, _appliedState.OrderBy, "Date");
        string orderArrow = string.Equals(_appliedState.Order, "asc", StringComparison.Ordinal) ? "↑" : "↓";
        bool sortActive = !isSearchMode && !_appliedState.IsDailyRank &&
            (!string.Equals(_appliedState.OrderBy, "date", StringComparison.Ordinal) ||
             !string.Equals(_appliedState.Order, "desc", StringComparison.Ordinal));
        host.Children.Add(MakeTopPill(
            $"Sort: {orderByLabel} {orderArrow}",
            active: sortActive,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.OrderBy)));
    }

    private async Task ApplyPresetAsync(Action<MtlNovelFilterState> mutate)
    {
        mutate(_appliedState);
        await _onApplyAsync();
    }

    public async Task OpenAsync(FilterGroup focusGroup)
    {
        if (_isOpen) return;
        _isOpen = true;

        _draftState = _appliedState.Clone();
        _draftState.IsDailyRank = false;

        if (focusGroup != FilterGroup.All)
        {
            _expandedGroups.Clear();
            _expandedGroups.Add(focusGroup);
            if (focusGroup == FilterGroup.OrderBy)
                _expandedGroups.Add(FilterGroup.Order);
        }
        else
        {
            _expandedGroups.Clear();
            _expandedGroups.Add(FilterGroup.OrderBy);
            _expandedGroups.Add(FilterGroup.Order);
            _expandedGroups.Add(FilterGroup.Status);
            _expandedGroups.Add(FilterGroup.Genre);
        }

        if (!_sheetBuilt)
        {
            BuildSheetStructureOnce();
            _sheetBuilt = true;
        }

        _page.UiJjwxcFilterTitleLabel.Text = "MTL-Novel Filters";
        _page.UiJjwxcFilterResetLabel.Text = "Reset";

        SyncAllSectionsFromDraft();
        UpdateDraftSummary();

        _page.UiJjwxcFilterSheetOverlay.IsVisible = true;
        _page.UiJjwxcFilterSheetOverlay.Opacity = 0;
        _page.UiJjwxcFilterSheet.TranslationY = 620;
        _page.UiJjwxcFilterSheet.Opacity = 1;

        await Task.WhenAll(
            _page.UiJjwxcFilterSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            _page.UiJjwxcFilterSheet.TranslateToAsync(0, 0, 210, Easing.CubicOut));
    }

    public async Task HideAsync()
    {
        if (!_isOpen) return;
        _isOpen = false;

        await Task.WhenAll(
            _page.UiJjwxcFilterSheet.TranslateToAsync(0, 620, 180, Easing.CubicIn),
            _page.UiJjwxcFilterSheetOverlay.FadeToAsync(0, 160, Easing.CubicIn));
        _page.UiJjwxcFilterSheetOverlay.IsVisible = false;
    }

    public void ResetDraft()
    {
        _draftState.Reset();
        SyncAllSectionsFromDraft();
        UpdateDraftSummary();
    }

    public async Task ApplyDraftAsync()
    {
        _draftState.IsDailyRank = false;
        _appliedState.CopyFrom(_draftState);
        await HideAsync();
        await _onApplyAsync();
    }

    private void BuildSheetStructureOnce()
    {
        var host = _page.UiJjwxcFilterGroupsHost;
        host.Children.Clear();
        _sections.Clear();

        host.Children.Add(CreateSingleChoiceSection(
            FilterGroup.OrderBy,
            "Order By",
            MtlNovelBrowse.OrderByOptions,
            () => _draftState.OrderBy,
            v => _draftState.OrderBy = v,
            defaultVal: "date"));

        host.Children.Add(CreateSingleChoiceSection(
            FilterGroup.Order,
            "Order",
            MtlNovelBrowse.OrderOptions,
            () => _draftState.Order,
            v => _draftState.Order = v,
            defaultVal: "desc"));

        host.Children.Add(CreateSingleChoiceSection(
            FilterGroup.Status,
            "Status",
            MtlNovelBrowse.StatusOptions,
            () => _draftState.Status,
            v => _draftState.Status = v,
            defaultVal: "all"));

        host.Children.Add(CreateSingleChoiceSection(
            FilterGroup.Genre,
            "Genres",
            MtlNovelBrowse.GenreOptions,
            () => _draftState.Genre,
            v => _draftState.Genre = v,
            defaultVal: ""));
    }

    private void SyncAllSectionsFromDraft()
    {
        foreach (var section in _sections.Values)
            SyncSection(section);
    }

    private void SyncSection(GroupSection section)
    {
        bool expanded = _expandedGroups.Contains(section.Group);
        if (expanded && !section.IsBuilt)
        {
            section.IsBuilt = true;
            section.BuildBody?.Invoke();
        }

        section.BodyHost.IsVisible = expanded;
        section.ChevronLabel.Text = expanded ? "\uE5CE" : "\uE5CF";
        section.SyncUi();
    }

    private View CreateSingleChoiceSection(
        FilterGroup group,
        string title,
        IReadOnlyList<MtlNovelFilterOption> options,
        Func<string> getValue,
        Action<string> setValue,
        string defaultVal)
    {
        var section = new GroupSection
        {
            Group = group,
            Title = title,
            SummaryLabel = new Label
            {
                Text = "All",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
            },
            ChevronLabel = new Label
            {
                Text = "\uE5CF",
                FontFamily = "MaterialSymbols",
                FontSize = 18,
                VerticalOptions = LayoutOptions.Center,
            },
            BodyHost = new VerticalStackLayout { IsVisible = false },
        };
        section.SummaryLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        section.ChevronLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var chipRefs = new List<(string Value, Action<bool> UpdateVisual)>();

        section.BuildBody = () =>
        {
            var flex = new FlexLayout
            {
                Wrap = FlexWrap.Wrap,
                Direction = FlexDirection.Row,
                Margin = new Thickness(0, 6, 0, 0),
            };

            foreach (var opt in options)
            {
                string val = opt.Value;
                bool isSelected = string.Equals(getValue(), val, StringComparison.Ordinal);
                var (chip, updateVisual) = BuildRadioChip(opt.Label, isSelected, () =>
                {
                    setValue(val);
                    foreach (var (v, upd) in chipRefs)
                        upd(string.Equals(v, val, StringComparison.Ordinal));
                    UpdateGroupSummary(section, opt.Label, !string.Equals(val, defaultVal, StringComparison.Ordinal));
                    UpdateDraftSummary();
                });
                chipRefs.Add((val, updateVisual));
                flex.Children.Add(chip);
            }

            section.BodyHost.Children.Add(flex);
        };

        section.SyncUi = () =>
        {
            string current = getValue();
            if (section.IsBuilt)
            {
                foreach (var (v, upd) in chipRefs)
                    upd(string.Equals(v, current, StringComparison.Ordinal));
            }
            string label = LookupLabel(options, current, options[0].Label);
            UpdateGroupSummary(section, label, !string.Equals(current, defaultVal, StringComparison.Ordinal));
        };

        _sections[group] = section;
        return WrapSectionCard(section);
    }

    private View WrapSectionCard(GroupSection section)
    {
        var titleLbl = new Label
        {
            Text = section.Title,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        titleLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 8,
        };
        headerGrid.Add(titleLbl, 0, 0);
        headerGrid.Add(section.SummaryLabel, 1, 0);
        headerGrid.Add(section.ChevronLabel, 2, 0);
        headerGrid.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                if (!_expandedGroups.Add(section.Group))
                    _expandedGroups.Remove(section.Group);
                SyncSection(section);
            })
        });

        var container = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(12, 10),
            Content = new VerticalStackLayout
            {
                Children = { headerGrid, section.BodyHost }
            }
        };
        container.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
        container.SetDynamicResource(Border.StrokeProperty, "Stroke");
        return container;
    }

    private static void UpdateGroupSummary(GroupSection section, string text, bool isHighlight)
    {
        section.SummaryLabel.Text = text;
        section.SummaryLabel.SetDynamicResource(
            Label.TextColorProperty,
            isHighlight ? "AccentLight" : "TextMuted");
    }

    private static (Border Chip, Action<bool> UpdateVisual) BuildRadioChip(
        string text,
        bool isSelected,
        Action onTap)
    {
        var icon = new Label
        {
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
        };

        var lbl = new Label
        {
            Text = text,
            FontSize = 11.5,
            VerticalOptions = LayoutOptions.Center,
        };

        var chip = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
            Padding = new Thickness(10, 6),
            Margin = new Thickness(0, 0, 6, 6),
            Content = new HorizontalStackLayout
            {
                Spacing = 5,
                VerticalOptions = LayoutOptions.Center,
                Children = { icon, lbl },
            },
        };

        bool? appliedState = null;
        void ApplyVisual(bool selected)
        {
            if (appliedState == selected) return;
            appliedState = selected;

            icon.Text = selected ? "\uE837" : "\uE836";
            icon.SetDynamicResource(Label.TextColorProperty, selected ? "AccentLight" : "TextMuted");
            lbl.FontAttributes = selected ? FontAttributes.Bold : FontAttributes.None;
            lbl.SetDynamicResource(Label.TextColorProperty, selected ? "AccentLight" : "TextPrimary");
            chip.SetDynamicResource(Border.BackgroundColorProperty, selected ? "AccentContainer" : "BgCard");
            chip.SetDynamicResource(Border.StrokeProperty, selected ? "AccentLight" : "Stroke");
        }

        ApplyVisual(isSelected);
        chip.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(onTap) });
        return (chip, ApplyVisual);
    }

    private static Border MakeTopPill(string text, bool active, string? iconGlyph, Action onTap)
    {
        var stack = new HorizontalStackLayout
        {
            Spacing = 5,
            VerticalOptions = LayoutOptions.Center,
        };

        if (!string.IsNullOrEmpty(iconGlyph))
        {
            var icon = new Label
            {
                Text = iconGlyph,
                FontFamily = "MaterialSymbols",
                FontSize = 14,
                VerticalOptions = LayoutOptions.Center,
            };
            icon.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
            stack.Children.Add(icon);
        }

        var lbl = new Label
        {
            Text = text,
            FontSize = 12,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        lbl.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
        stack.Children.Add(lbl);

        var pill = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            Padding = new Thickness(12, 6),
            Content = stack,
        };
        pill.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgInput");
        pill.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        pill.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(onTap) });
        return pill;
    }

    private void UpdateDraftSummary()
    {
        int total = _draftState.ActiveFilterCount;
        string genre = LookupLabel(MtlNovelBrowse.GenreOptions, _draftState.Genre, "All");
        string status = LookupLabel(MtlNovelBrowse.StatusOptions, _draftState.Status, "All");
        string sort = LookupLabel(MtlNovelBrowse.OrderByOptions, _draftState.OrderBy, "Date");
        string dir = string.Equals(_draftState.Order, "asc", StringComparison.Ordinal) ? "Asc" : "Desc";

        _page.UiJjwxcFilterSubtitleLabel.Text = $"{sort} ({dir}) · {status} · {genre}";
        _page.UiJjwxcFilterApplyLabel.Text = total > 0
            ? $"Apply Filters ({total})"
            : "Apply Filters";
    }

    private static string LookupLabel(
        IReadOnlyList<MtlNovelFilterOption> options,
        string value,
        string fallback)
    {
        foreach (var opt in options)
        {
            if (string.Equals(opt.Value, value, StringComparison.Ordinal))
                return opt.Label;
        }
        return fallback;
    }
}
