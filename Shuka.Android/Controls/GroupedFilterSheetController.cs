using Microsoft.Maui.Layouts;
using Shuka.Android.Pages;
using Shuka.Core;

namespace Shuka.Android.Controls;

/// <summary>
/// Common contract for source filter bar and bottom-sheet controllers on <see cref="SourceBrowsePage"/>.
/// </summary>
internal interface ISourceFilterSheetController
{
    bool IsOpen { get; }
    bool SupportsSearchWithFilters { get; }
    void BuildTopBarPills(HorizontalStackLayout host, bool isSearchMode);
    Task HideAsync();
    void ResetDraft();
    void ClearDraft();
    Task ApplyDraftAsync();
    string BuildBrowseUrl(string? query, int page);
}

internal sealed class FilterGroupSpec
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public bool IsMultiSelect { get; init; }
    public bool Searchable { get; init; }
    public bool DefaultExpanded { get; init; }
    public IReadOnlyList<BrowseFilterOption> Options { get; init; } = Array.Empty<BrowseFilterOption>();
    public string DefaultSingleValue { get; init; } = "";
    public Func<string>? GetSingleValue { get; init; }
    public Action<string>? SetSingleValue { get; init; }
    public Func<HashSet<string>>? GetMultiSet { get; init; }
}

internal sealed record TopBarPresetSpec(
    string Label,
    Func<bool> IsActive,
    Action ApplyPreset);

internal sealed record TopBarGroupPillSpec(
    string GroupKey,
    Func<string> GetLabel,
    Func<bool> IsActive,
    IReadOnlyList<string>? FocusKeys = null);

/// <summary>
/// Reusable data-driven filter pill bar and bottom sheet controller for browsable sources
/// with combinable single-select and multi-select filter groups.
/// </summary>
internal sealed class GroupedFilterSheetController<TState> : ISourceFilterSheetController
    where TState : class
{
    private sealed class GroupSection
    {
        public FilterGroupSpec Spec { get; init; } = null!;
        public Label SummaryLabel { get; init; } = null!;
        public Label ChevronLabel { get; init; } = null!;
        public VerticalStackLayout BodyHost { get; init; } = null!;
        public Action? BuildBody { get; set; }
        public Action SyncUi { get; set; } = static () => { };
        public bool IsBuilt { get; set; }
    }

    private readonly SourceBrowsePage _page;
    private readonly string _sheetTitle;
    private readonly TState _appliedState;
    private TState _draftState;
    private readonly Func<TState, TState> _cloneState;
    private readonly Action<TState, TState> _copyState;
    private readonly Action<TState> _resetState;
    private readonly Func<TState, int> _countActive;
    private readonly Func<TState, string> _formatDraftSubtitle;
    private readonly Func<TState, string?, int, string> _buildUrl;
    private readonly Func<TState, IReadOnlyList<FilterGroupSpec>> _buildGroupSpecs;
    private readonly Func<TState, IReadOnlyList<TopBarPresetSpec>> _buildPresets;
    private readonly Func<TState, IReadOnlyList<TopBarGroupPillSpec>> _buildGroupPills;
    private readonly Action<TState>? _prepareDraftForOpen;
    private readonly Action<TState>? _prepareDraftForApply;
    private readonly Func<Task> _onApplyAsync;

    private readonly HashSet<string> _expandedGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GroupSection> _sections = new(StringComparer.Ordinal);
    private IReadOnlyList<FilterGroupSpec>? _draftSpecs;
    private bool _sheetBuilt;
    private bool _isOpen;

    public bool IsOpen => _isOpen;
    public bool SupportsSearchWithFilters { get; }

    public GroupedFilterSheetController(
        SourceBrowsePage page,
        string sheetTitle,
        TState initialState,
        bool supportsSearchWithFilters,
        Func<TState, TState> cloneState,
        Action<TState, TState> copyState,
        Action<TState> resetState,
        Func<TState, int> countActive,
        Func<TState, string> formatDraftSubtitle,
        Func<TState, string?, int, string> buildUrl,
        Func<TState, IReadOnlyList<FilterGroupSpec>> buildGroupSpecs,
        Func<TState, IReadOnlyList<TopBarPresetSpec>> buildPresets,
        Func<TState, IReadOnlyList<TopBarGroupPillSpec>> buildGroupPills,
        Func<Task> onApplyAsync,
        Action<TState>? prepareDraftForOpen = null,
        Action<TState>? prepareDraftForApply = null)
    {
        _page = page;
        _sheetTitle = sheetTitle;
        _appliedState = initialState;
        _draftState = cloneState(initialState);
        SupportsSearchWithFilters = supportsSearchWithFilters;
        _cloneState = cloneState;
        _copyState = copyState;
        _resetState = resetState;
        _countActive = countActive;
        _formatDraftSubtitle = formatDraftSubtitle;
        _buildUrl = buildUrl;
        _buildGroupSpecs = buildGroupSpecs;
        _buildPresets = buildPresets;
        _buildGroupPills = buildGroupPills;
        _onApplyAsync = onApplyAsync;
        _prepareDraftForOpen = prepareDraftForOpen;
        _prepareDraftForApply = prepareDraftForApply;
    }

    public string BuildBrowseUrl(string? query, int page)
        => _buildUrl(_appliedState, query, page);

    public void BuildTopBarPills(HorizontalStackLayout host, bool isSearchMode)
    {
        host.Children.Clear();

        bool allowHighlight = SupportsSearchWithFilters || !isSearchMode;
        int activeCount = _countActive(_appliedState);

        host.Children.Add(MakeTopPill(
            activeCount > 0 ? $"Filters ({activeCount})" : "Filters",
            active: allowHighlight && activeCount > 0,
            iconGlyph: "\uE152",
            () => _ = OpenAsync(focusKeys: null)));

        foreach (var preset in _buildPresets(_appliedState))
        {
            var captured = preset;
            host.Children.Add(MakeTopPill(
                captured.Label,
                active: allowHighlight && captured.IsActive(),
                iconGlyph: null,
                () => _ = ApplyPresetAsync(captured.ApplyPreset)));
        }

        foreach (var pillSpec in _buildGroupPills(_appliedState))
        {
            var captured = pillSpec;
            var focusKeys = captured.FocusKeys ?? [captured.GroupKey];
            host.Children.Add(MakeTopPill(
                captured.GetLabel(),
                active: allowHighlight && captured.IsActive(),
                iconGlyph: null,
                () => _ = OpenAsync(focusKeys)));
        }
    }

    private async Task ApplyPresetAsync(Action applyPreset)
    {
        applyPreset();
        await _onApplyAsync();
    }

    public async Task OpenAsync(IReadOnlyList<string>? focusKeys)
    {
        if (_isOpen) return;
        _isOpen = true;

        _copyState(_appliedState, _draftState);
        _prepareDraftForOpen?.Invoke(_draftState);

        _draftSpecs ??= _buildGroupSpecs(_draftState);

        _expandedGroups.Clear();
        if (focusKeys != null && focusKeys.Count > 0)
        {
            foreach (var k in focusKeys)
                _expandedGroups.Add(k);
        }
        else
        {
            foreach (var spec in _draftSpecs)
            {
                if (spec.DefaultExpanded)
                    _expandedGroups.Add(spec.Key);
            }
        }

        if (!_sheetBuilt)
        {
            BuildSheetStructureOnce();
            _sheetBuilt = true;
        }

        _page.UiJjwxcFilterTitleLabel.Text = _sheetTitle;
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
        _resetState(_draftState);
        SyncAllSectionsFromDraft();
        UpdateDraftSummary();
    }

    public void ClearDraft() => ResetDraft();

    public async Task ApplyDraftAsync()
    {
        _prepareDraftForApply?.Invoke(_draftState);
        _copyState(_draftState, _appliedState);
        await HideAsync();
        await _onApplyAsync();
    }

    private void BuildSheetStructureOnce()
    {
        var host = _page.UiJjwxcFilterGroupsHost;
        host.Children.Clear();
        _sections.Clear();

        _draftSpecs ??= _buildGroupSpecs(_draftState);
        foreach (var spec in _draftSpecs)
        {
            host.Children.Add(spec.IsMultiSelect
                ? CreateMultiChoiceSection(spec)
                : CreateSingleChoiceSection(spec));
        }
    }

    private void SyncAllSectionsFromDraft()
    {
        foreach (var section in _sections.Values)
            SyncSection(section);
    }

    private void SyncSection(GroupSection section)
    {
        bool expanded = _expandedGroups.Contains(section.Spec.Key);
        if (expanded && !section.IsBuilt)
        {
            section.IsBuilt = true;
            section.BuildBody?.Invoke();
        }

        section.BodyHost.IsVisible = expanded;
        section.ChevronLabel.Text = expanded ? "\uE5CE" : "\uE5CF";
        section.SyncUi();
    }

    private View CreateSingleChoiceSection(FilterGroupSpec spec)
    {
        var section = CreateSectionShell(spec);
        var chipEntries = new List<(BrowseFilterOption Option, Border Chip, Action<bool> UpdateVisual)>();

        section.BuildBody = () =>
        {
            var flex = new FlexLayout
            {
                Wrap = FlexWrap.Wrap,
                Direction = FlexDirection.Row,
                Margin = new Thickness(0, 6, 0, 0),
            };

            if (spec.Searchable)
                AttachSearchBox(section.BodyHost, spec.Title, chipEntries);

            foreach (var opt in spec.Options)
            {
                string val = opt.Value;
                bool isSelected = string.Equals(spec.GetSingleValue?.Invoke() ?? "", val, StringComparison.Ordinal);
                var (chip, updateVisual) = BuildChip(opt.Label, isSelected, radioStyle: true, () =>
                {
                    spec.SetSingleValue?.Invoke(val);
                    SyncAllSectionsFromDraft();
                    UpdateDraftSummary();
                });
                chipEntries.Add((opt, chip, updateVisual));
                flex.Children.Add(chip);
            }

            section.BodyHost.Children.Add(flex);
        };

        section.SyncUi = () =>
        {
            string current = spec.GetSingleValue?.Invoke() ?? "";
            bool belongsToSection = spec.Options.Any(o => string.Equals(o.Value, current, StringComparison.Ordinal));
            if (section.IsBuilt)
            {
                foreach (var (opt, _, upd) in chipEntries)
                    upd(string.Equals(opt.Value, current, StringComparison.Ordinal));
            }
            string label = belongsToSection
                ? LookupLabel(spec.Options, current, spec.Options[0].Label)
                : "—";
            UpdateGroupSummary(
                section,
                label,
                belongsToSection && !string.Equals(current, spec.DefaultSingleValue, StringComparison.Ordinal));
        };

        _sections[spec.Key] = section;
        return WrapSectionCard(section);
    }

    private View CreateMultiChoiceSection(FilterGroupSpec spec)
    {
        var section = CreateSectionShell(spec);
        var chipEntries = new List<(BrowseFilterOption Option, Border Chip, Action<bool> UpdateVisual)>();

        section.BuildBody = () =>
        {
            var flex = new FlexLayout
            {
                Wrap = FlexWrap.Wrap,
                Direction = FlexDirection.Row,
                Margin = new Thickness(0, 6, 0, 0),
            };

            if (spec.Searchable)
                AttachSearchBox(section.BodyHost, spec.Title, chipEntries);

            foreach (var opt in spec.Options)
            {
                string val = opt.Value;
                var set = spec.GetMultiSet?.Invoke();
                bool isChecked = set != null && set.Contains(val);
                (Border chip, Action<bool> updateVisual) built = default;
                built = BuildChip(opt.Label, isChecked, radioStyle: false, () =>
                {
                    var targetSet = spec.GetMultiSet?.Invoke();
                    if (targetSet == null) return;
                    if (!targetSet.Add(val))
                        targetSet.Remove(val);

                    built.updateVisual?.Invoke(targetSet.Contains(val));
                    UpdateGroupSummary(
                        section,
                        targetSet.Count > 0 ? $"{targetSet.Count} selected" : "Any",
                        targetSet.Count > 0);
                    UpdateDraftSummary();
                });
                chipEntries.Add((opt, built.chip, built.updateVisual));
                flex.Children.Add(built.chip);
            }

            section.BodyHost.Children.Add(flex);
        };

        section.SyncUi = () =>
        {
            var set = spec.GetMultiSet?.Invoke();
            int count = set?.Count ?? 0;
            if (section.IsBuilt && set != null)
            {
                foreach (var (opt, _, updateVisual) in chipEntries)
                    updateVisual(set.Contains(opt.Value));
            }
            UpdateGroupSummary(section, count > 0 ? $"{count} selected" : "Any", count > 0);
        };

        _sections[spec.Key] = section;
        return WrapSectionCard(section);
    }

    private static void AttachSearchBox(
        VerticalStackLayout host,
        string title,
        List<(BrowseFilterOption Option, Border Chip, Action<bool> UpdateVisual)> chipEntries)
    {
        var searchEntry = new Entry
        {
            Placeholder = $"Search {title.ToLowerInvariant()}...",
            FontSize = 12,
            HeightRequest = 36,
            ClearButtonVisibility = ClearButtonVisibility.WhileEditing,
        };
        searchEntry.SetDynamicResource(Entry.TextColorProperty, "TextPrimary");
        searchEntry.SetDynamicResource(Entry.PlaceholderColorProperty, "TextMuted");

        var searchBox = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 0),
            Margin = new Thickness(0, 8, 0, 4),
            Content = searchEntry,
        };
        searchBox.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        searchBox.SetDynamicResource(Border.StrokeProperty, "Stroke");

        searchEntry.TextChanged += (_, e) =>
        {
            string q = e.NewTextValue?.Trim() ?? "";
            foreach (var (opt, chip, _) in chipEntries)
            {
                chip.IsVisible = string.IsNullOrEmpty(q) ||
                    opt.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    opt.Value.Contains(q, StringComparison.OrdinalIgnoreCase);
            }
        };

        host.Children.Add(searchBox);
    }

    private static GroupSection CreateSectionShell(FilterGroupSpec spec)
    {
        var summaryLbl = new Label
        {
            Text = "All",
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
        };
        summaryLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var chevron = new Label
        {
            Text = "\uE5CF",
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center,
        };
        chevron.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        return new GroupSection
        {
            Spec = spec,
            SummaryLabel = summaryLbl,
            ChevronLabel = chevron,
            BodyHost = new VerticalStackLayout { IsVisible = false },
        };
    }

    private View WrapSectionCard(GroupSection section)
    {
        var titleLbl = new Label
        {
            Text = section.Spec.Title,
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
                if (!_expandedGroups.Add(section.Spec.Key))
                    _expandedGroups.Remove(section.Spec.Key);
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

    private static (Border Chip, Action<bool> UpdateVisual) BuildChip(
        string text,
        bool isSelected,
        bool radioStyle,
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

            icon.Text = radioStyle
                ? (selected ? "\uE837" : "\uE836")
                : (selected ? "\uE834" : "\uE835");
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
        int total = _countActive(_draftState);
        _page.UiJjwxcFilterSubtitleLabel.Text = _formatDraftSubtitle(_draftState);
        _page.UiJjwxcFilterApplyLabel.Text = total > 0
            ? $"Apply Filters ({total})"
            : "Apply Filters";
    }

    public static string LookupLabel(
        IReadOnlyList<BrowseFilterOption> options,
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
