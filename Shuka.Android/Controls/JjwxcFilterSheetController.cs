using Microsoft.Maui.Layouts;
using Shuka.Android.Pages;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages the grouped, checkable filter bar and bottom sheet for <see cref="JjwxcBrowse"/> on
/// <see cref="SourceBrowsePage"/>. Groups are built lazily on expand and updated in-place on tap
/// so opening the sheet and checking filters stays fast.
/// </summary>
internal sealed class JjwxcFilterSheetController : ISourceFilterSheetController
{
    public enum FilterGroup
    {
        All,
        Pov,
        Orientation,
        Era,
        Origin,
        Genre,
        Tags,
        Status,
        Sort,
    }

    private sealed class GroupSection
    {
        public FilterGroup Group { get; init; }
        public Label SummaryLabel { get; init; } = null!;
        public Label ChevronLabel { get; init; } = null!;
        public VerticalStackLayout BodyHost { get; init; } = null!;
        public Action? BuildBody { get; set; }
        public Action SyncUi { get; set; } = static () => { };
        public bool IsBuilt { get; set; }
    }

    private readonly SourceBrowsePage _page;
    private readonly JjwxcFilterState _appliedState;
    private readonly Func<Task> _onApplyAsync;

    private JjwxcFilterState _draftState;
    private IReadOnlyList<JjwxcTagItem> _tagsCatalog = JjwxcTagCatalog.BuiltInTags;
    private bool _liveTagsLoaded;
    private bool _liveTagsLoading;
    private string _tagSearchQuery = "";
    private bool _showAllTags;
    private readonly HashSet<FilterGroup> _expandedGroups = new()
    {
        FilterGroup.Pov,
        FilterGroup.Orientation,
        FilterGroup.Era,
    };

    private bool _sheetBuilt;
    private readonly Dictionary<FilterGroup, GroupSection> _sections = new();
    private FlexLayout? _tagsFlexHost;
    private Label? _tagsStatusLabel;
    private Entry? _tagSearchEntry;
    private Label? _tagMatchModeLabel;

    private bool _isOpen;

    public bool IsOpen => _isOpen;
    public bool SupportsSearchWithFilters => true;
    public JjwxcFilterState State => _appliedState;

    public string BuildBrowseUrl(string? query, int page)
        => JjwxcBrowse.BuildFilterUrl(_appliedState, query, page);

    public void BuildTopBarPills(HorizontalStackLayout host, bool isSearchMode)
        => BuildTopBarPills(host);

    public void ResetDraft() => ResetDraftToZhugong();

    public JjwxcFilterSheetController(
        SourceBrowsePage page,
        JjwxcFilterState initialState,
        Func<Task> onApplyAsync)
    {
        _page = page;
        _appliedState = initialState;
        _draftState = initialState.Clone();
        _onApplyAsync = onApplyAsync;
    }

    public void PreloadLiveTags()
    {
        if (!_liveTagsLoaded && !_liveTagsLoading)
            _ = LoadLiveTagsAsync();
    }

    public void BuildTopBarPills(HorizontalStackLayout host)
    {
        host.Children.Clear();

        int totalActive = CountActiveFilters(_appliedState);
        host.Children.Add(MakeTopGroupPill(
            totalActive > 0 ? $"Filters ({totalActive})" : "Filters",
            active: totalActive > 0,
            iconGlyph: "\uE152",
            () => _ = OpenAsync(FilterGroup.All)));

        host.Children.Add(MakeTopGroupPill(
            FormatGroupSummary("POV", _appliedState.PovKeys, JjwxcTagCatalog.PovOptions),
            active: _appliedState.PovKeys.Count > 0,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Pov)));

        host.Children.Add(MakeTopGroupPill(
            FormatGroupSummary("Orientation", _appliedState.OrientationKeys, JjwxcTagCatalog.OrientationOptions),
            active: _appliedState.OrientationKeys.Count > 0,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Orientation)));

        host.Children.Add(MakeTopGroupPill(
            FormatGroupSummary("Era", _appliedState.EraKeys, JjwxcTagCatalog.EraOptions),
            active: _appliedState.EraKeys.Count > 0,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Era)));

        host.Children.Add(MakeTopGroupPill(
            _appliedState.TagIds.Count > 0 ? $"Tags ({_appliedState.TagIds.Count})" : "Tags",
            active: _appliedState.TagIds.Count > 0,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Tags)));

        host.Children.Add(MakeTopGroupPill(
            FormatGroupSummary("Genre", _appliedState.GenreKeys, JjwxcTagCatalog.GenreOptions),
            active: _appliedState.GenreKeys.Count > 0,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Genre)));

        string sortLabel = JjwxcTagCatalog.SortOptions
            .FirstOrDefault(s => s.Value == _appliedState.SortType).Label ?? "Top Score";
        host.Children.Add(MakeTopGroupPill(
            $"Sort: {sortLabel}",
            active: _appliedState.SortType != 2,
            iconGlyph: null,
            () => _ = OpenAsync(FilterGroup.Sort)));
    }

    public async Task OpenAsync(FilterGroup focusGroup)
    {
        if (_isOpen) return;
        _isOpen = true;

        _draftState = _appliedState.Clone();

        if (focusGroup != FilterGroup.All)
        {
            _expandedGroups.Clear();
            _expandedGroups.Add(focusGroup);
        }

        if (!_sheetBuilt)
        {
            BuildSheetStructureOnce();
            _sheetBuilt = true;
        }

        _page.UiJjwxcFilterTitleLabel.Text = "JJWXC Filters";
        _page.UiJjwxcFilterResetLabel.Text = "Reset 主攻";

        SyncAllSectionsFromDraft();
        UpdateDraftSummary();

        _page.UiJjwxcFilterSheetOverlay.IsVisible = true;
        _page.UiJjwxcFilterSheetOverlay.Opacity = 0;
        _page.UiJjwxcFilterSheet.TranslationY = 620;
        _page.UiJjwxcFilterSheet.Opacity = 1;

        await Task.WhenAll(
            _page.UiJjwxcFilterSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            _page.UiJjwxcFilterSheet.TranslateToAsync(0, 0, 210, Easing.CubicOut));

        if (!_liveTagsLoaded && !_liveTagsLoading)
            _ = LoadLiveTagsAsync();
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

    public void ResetDraftToZhugong()
    {
        _draftState.ResetToZhugongDefault();
        _page.UiJjwxcFilterTitleLabel.Text = "JJWXC Filters";
        _page.UiJjwxcFilterResetLabel.Text = "Reset 主攻";

        SyncAllSectionsFromDraft();
        UpdateDraftSummary();
    }

    public void ClearDraft()
    {
        _draftState.ClearAll();
        _page.UiJjwxcFilterTitleLabel.Text = "JJWXC Filters";
        _page.UiJjwxcFilterResetLabel.Text = "Reset 主攻";

        SyncAllSectionsFromDraft();
        UpdateDraftSummary();
    }

    public async Task ApplyDraftAsync()
    {
        CopyState(_draftState, _appliedState);
        await HideAsync();
        await _onApplyAsync();
    }

    private async Task LoadLiveTagsAsync()
    {
        _liveTagsLoading = true;
        MainThread.BeginInvokeOnMainThread(() => UpdateTagsStatusLabel("Loading JJWXC tag catalog..."));

        try
        {
            var fetched = await JjwxcBrowse.FetchLiveTagsAsync();
            if (fetched.Count > 0)
            {
                _tagsCatalog = fetched;
                _liveTagsLoaded = true;
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (_isOpen && _sections.TryGetValue(FilterGroup.Tags, out var tagSection) && tagSection.IsBuilt)
                    {
                        RebuildTagChips();
                        UpdateTagsStatusLabel($"{_tagsCatalog.Count} tags loaded (English)");
                    }
                });
            }
        }
        catch
        {
            MainThread.BeginInvokeOnMainThread(() =>
                UpdateTagsStatusLabel($"{_tagsCatalog.Count} built-in tags"));
        }
        finally
        {
            _liveTagsLoading = false;
        }
    }

    private void BuildSheetStructureOnce()
    {
        var host = _page.UiJjwxcFilterGroupsHost;
        host.Children.Clear();
        _sections.Clear();

        host.Children.Add(CreateMultiCheckSection(
            FilterGroup.Pov,
            "POV (Perspective)",
            JjwxcTagCatalog.PovOptions,
            () => _draftState.PovKeys));

        host.Children.Add(CreateMultiCheckSection(
            FilterGroup.Orientation,
            "Orientation",
            JjwxcTagCatalog.OrientationOptions,
            () => _draftState.OrientationKeys));

        host.Children.Add(CreateMultiCheckSection(
            FilterGroup.Era,
            "Era",
            JjwxcTagCatalog.EraOptions,
            () => _draftState.EraKeys));

        host.Children.Add(CreateMultiCheckSection(
            FilterGroup.Genre,
            "Genre",
            JjwxcTagCatalog.GenreOptions,
            () => _draftState.GenreKeys));

        host.Children.Add(CreateMultiCheckSection(
            FilterGroup.Origin,
            "Origin",
            JjwxcTagCatalog.OriginOptions,
            () => _draftState.OriginKeys));

        host.Children.Add(CreateTagsSection());

        host.Children.Add(CreateSingleChoiceSection(
            FilterGroup.Status,
            "Completion Status",
            JjwxcTagCatalog.StatusOptions,
            () => _draftState.FinishStatus,
            val => _draftState.FinishStatus = val));

        host.Children.Add(CreateSingleChoiceSection(
            FilterGroup.Sort,
            "Sort By",
            JjwxcTagCatalog.SortOptions,
            () => _draftState.SortType,
            val => _draftState.SortType = val));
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

    private View CreateMultiCheckSection(
        FilterGroup group,
        string title,
        IReadOnlyList<JjwxcFilterOption> options,
        Func<HashSet<string>> getSet)
    {
        var section = CreateSectionShell(group, title);
        var chipRefs = new List<(string Key, Action<bool> UpdateVisual)>();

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
                bool isChecked = getSet().Contains(opt.Key);
                (Border chip, Action<bool> updateVisual) entry = default;
                entry = BuildCheckChip(opt.Label, isChecked, () =>
                {
                    var set = getSet();
                    bool nowChecked = set.Add(opt.Key);
                    if (!nowChecked)
                        set.Remove(opt.Key);

                    entry.updateVisual?.Invoke(nowChecked);
                    UpdateGroupSummary(section, set.Count > 0 ? $"{set.Count} selected" : "Any", set.Count > 0);
                    UpdateDraftSummary();
                });
                chipRefs.Add((opt.Key, entry.updateVisual));
                flex.Children.Add(entry.chip);
            }

            section.BodyHost.Children.Add(flex);
        };

        section.SyncUi = () =>
        {
            var set = getSet();
            if (section.IsBuilt)
            {
                foreach (var (key, updateVisual) in chipRefs)
                    updateVisual(set.Contains(key));
            }
            UpdateGroupSummary(section, set.Count > 0 ? $"{set.Count} selected" : "Any", set.Count > 0);
        };

        _sections[group] = section;
        return WrapSectionCard(section);
    }

    private View CreateSingleChoiceSection(
        FilterGroup group,
        string title,
        IReadOnlyList<(int Value, string Label)> options,
        Func<int> getValue,
        Action<int> setValue)
    {
        var section = CreateSectionShell(group, title);
        var chipRefs = new List<(int Value, Action<bool> UpdateVisual)>();

        section.BuildBody = () =>
        {
            var flex = new FlexLayout
            {
                Wrap = FlexWrap.Wrap,
                Direction = FlexDirection.Row,
                Margin = new Thickness(0, 6, 0, 0),
            };

            foreach (var (value, label) in options)
            {
                bool isSelected = getValue() == value;
                var (chip, updateVisual) = BuildCheckChip(label, isSelected, () =>
                {
                    setValue(value);
                    foreach (var (v, upd) in chipRefs)
                        upd(v == value);
                    UpdateGroupSummary(section, label, isHighlight: value != 0 && !(group == FilterGroup.Sort && value == 2));
                    UpdateDraftSummary();
                }, radioStyle: true);
                chipRefs.Add((value, updateVisual));
                flex.Children.Add(chip);
            }

            section.BodyHost.Children.Add(flex);
        };

        section.SyncUi = () =>
        {
            int current = getValue();
            if (section.IsBuilt)
            {
                foreach (var (v, upd) in chipRefs)
                    upd(v == current);
            }
            string summary = options.FirstOrDefault(o => o.Value == current).Label ?? "";
            UpdateGroupSummary(section, summary, isHighlight: current != 0 && !(group == FilterGroup.Sort && current == 2));
        };

        _sections[group] = section;
        return WrapSectionCard(section);
    }

    private View CreateTagsSection()
    {
        var section = CreateSectionShell(FilterGroup.Tags, "Tags (English)");

        section.BuildBody = () =>
        {
            _tagSearchEntry = new Entry
            {
                Placeholder = "Search tags (e.g. System, Quick, Zerg)...",
                Text = _tagSearchQuery,
                HeightRequest = 38,
                FontSize = 12,
            };
            _tagSearchEntry.TextChanged += (_, e) =>
            {
                _tagSearchQuery = e.NewTextValue?.Trim() ?? "";
                RebuildTagChips();
            };

            var searchBorder = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(10, 0),
                Content = _tagSearchEntry,
            };
            searchBorder.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
            searchBorder.SetDynamicResource(Border.StrokeProperty, "Stroke");

            _tagMatchModeLabel = new Label
            {
                Text = _draftState.MatchAllTags ? "Match: All (AND)" : "Match: Any (OR)",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
            };
            _tagMatchModeLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");

            var modeBtn = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(10, 6),
                VerticalOptions = LayoutOptions.Center,
                Content = _tagMatchModeLabel,
            };
            modeBtn.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            modeBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            modeBtn.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    _draftState.MatchAllTags = !_draftState.MatchAllTags;
                    if (_tagMatchModeLabel != null)
                        _tagMatchModeLabel.Text = _draftState.MatchAllTags ? "Match: All (AND)" : "Match: Any (OR)";
                })
            });

            var controlsRow = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition { Width = GridLength.Star },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                ColumnSpacing = 8,
            };
            controlsRow.Add(searchBorder, 0, 0);
            controlsRow.Add(modeBtn, 1, 0);

            _tagsStatusLabel = new Label
            {
                Text = _liveTagsLoaded
                    ? $"{_tagsCatalog.Count} tags loaded (English)"
                    : (_liveTagsLoading ? "Loading JJWXC tag catalog..." : $"{_tagsCatalog.Count} built-in tags"),
                FontSize = 10.5,
            };
            _tagsStatusLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

            _tagsFlexHost = new FlexLayout
            {
                Wrap = FlexWrap.Wrap,
                Direction = FlexDirection.Row,
            };

            section.BodyHost.Spacing = 8;
            section.BodyHost.Margin = new Thickness(0, 8, 0, 0);
            section.BodyHost.Children.Add(controlsRow);
            section.BodyHost.Children.Add(_tagsStatusLabel);
            section.BodyHost.Children.Add(_tagsFlexHost);

            RebuildTagChips();
        };

        section.SyncUi = () =>
        {
            if (section.IsBuilt)
            {
                if (_tagMatchModeLabel != null)
                    _tagMatchModeLabel.Text = _draftState.MatchAllTags ? "Match: All (AND)" : "Match: Any (OR)";
                RebuildTagChips();
            }

            UpdateGroupSummary(
                section,
                _draftState.TagIds.Count > 0 ? $"{_draftState.TagIds.Count} checked" : "Any",
                _draftState.TagIds.Count > 0);
        };

        _sections[FilterGroup.Tags] = section;
        return WrapSectionCard(section);
    }

    private void RebuildTagChips()
    {
        if (_tagsFlexHost == null) return;
        _tagsFlexHost.Children.Clear();

        IEnumerable<JjwxcTagItem> source = _tagsCatalog;
        if (!string.IsNullOrWhiteSpace(_tagSearchQuery))
        {
            string q = _tagSearchQuery;
            source = source.Where(t =>
                t.EnglishName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.ChineseName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        // Keep initial render compact (~30 chips) so FlexLayout stays snappy; search or tap Show More for all.
        var allMatches = source
            .OrderByDescending(t => _draftState.TagIds.Contains(t.Id))
            .ToList();

        int limit = string.IsNullOrWhiteSpace(_tagSearchQuery)
            ? (_showAllTags ? allMatches.Count : Math.Max(30, _draftState.TagIds.Count + 24))
            : Math.Min(100, allMatches.Count);

        foreach (var tag in allMatches.Take(limit))
        {
            bool isChecked = _draftState.TagIds.Contains(tag.Id);
            (Border chip, Action<bool> updateVisual) created = default;
            created = BuildCheckChip(tag.EnglishName, isChecked, () =>
            {
                bool nowChecked = _draftState.TagIds.Add(tag.Id);
                if (!nowChecked)
                    _draftState.TagIds.Remove(tag.Id);

                created.updateVisual?.Invoke(nowChecked);
                if (_sections.TryGetValue(FilterGroup.Tags, out var tagSec))
                {
                    UpdateGroupSummary(
                        tagSec,
                        _draftState.TagIds.Count > 0 ? $"{_draftState.TagIds.Count} checked" : "Any",
                        _draftState.TagIds.Count > 0);
                }
                UpdateDraftSummary();
            });
            _tagsFlexHost.Children.Add(created.chip);
        }

        if (string.IsNullOrWhiteSpace(_tagSearchQuery) && !_showAllTags && allMatches.Count > limit)
        {
            var moreLbl = new Label
            {
                Text = $"Show all ({allMatches.Count})",
                FontSize = 11.5,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
            };
            moreLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

            var moreChip = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
                Padding = new Thickness(12, 6),
                Margin = new Thickness(0, 0, 6, 6),
                Content = moreLbl,
            };
            moreChip.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            moreChip.SetDynamicResource(Border.StrokeProperty, "AccentLight");
            moreChip.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(() =>
                {
                    _showAllTags = true;
                    RebuildTagChips();
                })
            });
            _tagsFlexHost.Children.Add(moreChip);
        }
    }

    private GroupSection CreateSectionShell(FilterGroup group, string title)
    {
        var summaryLbl = new Label
        {
            Text = "Any",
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

        var bodyHost = new VerticalStackLayout
        {
            IsVisible = false,
        };

        var section = new GroupSection
        {
            Group = group,
            SummaryLabel = summaryLbl,
            ChevronLabel = chevron,
            BodyHost = bodyHost,
        };

        return section;
    }

    private View WrapSectionCard(GroupSection section)
    {
        string title = section.Group switch
        {
            FilterGroup.Pov => "POV (Perspective)",
            FilterGroup.Orientation => "Orientation",
            FilterGroup.Era => "Era",
            FilterGroup.Genre => "Genre",
            FilterGroup.Origin => "Origin",
            FilterGroup.Tags => "Tags (English)",
            FilterGroup.Status => "Completion Status",
            FilterGroup.Sort => "Sort By",
            _ => "Filter",
        };

        var titleLbl = new Label
        {
            Text = title,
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

    private static (Border Chip, Action<bool> UpdateVisual) BuildCheckChip(
        string text,
        bool isChecked,
        Action onTap,
        bool radioStyle = false)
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

        ApplyVisual(isChecked);
        chip.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(onTap) });
        return (chip, ApplyVisual);
    }

    private static Border MakeTopGroupPill(string text, bool active, string? iconGlyph, Action onTap)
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
        int total = CountActiveFilters(_draftState);
        _page.UiJjwxcFilterSubtitleLabel.Text = total == 0
            ? "No filters selected (all novels)"
            : $"{total} filter{(total == 1 ? "" : "s")} selected";
        _page.UiJjwxcFilterApplyLabel.Text = total > 0
            ? $"Apply Filters ({total})"
            : "Apply Filters";
    }

    private void UpdateTagsStatusLabel(string text)
    {
        if (_tagsStatusLabel != null)
            _tagsStatusLabel.Text = text;
    }

    private static string FormatGroupSummary(
        string groupName,
        HashSet<string> selectedKeys,
        IReadOnlyList<JjwxcFilterOption> options)
    {
        if (selectedKeys.Count == 0)
            return groupName;

        if (selectedKeys.Count == 1)
        {
            string key = selectedKeys.First();
            var match = options.FirstOrDefault(o => o.Key == key);
            if (match != null)
                return $"{groupName}: {match.Label}";
        }

        return $"{groupName} ({selectedKeys.Count})";
    }

    private static int CountActiveFilters(JjwxcFilterState state)
    {
        int count = state.PovKeys.Count
            + state.OrientationKeys.Count
            + state.EraKeys.Count
            + state.OriginKeys.Count
            + state.GenreKeys.Count
            + state.TagIds.Count;
        if (state.FinishStatus != 0) count++;
        return count;
    }

    private static void CopyState(JjwxcFilterState src, JjwxcFilterState dst)
    {
        dst.PovKeys.Clear();
        foreach (var k in src.PovKeys) dst.PovKeys.Add(k);
        dst.OrientationKeys.Clear();
        foreach (var k in src.OrientationKeys) dst.OrientationKeys.Add(k);
        dst.EraKeys.Clear();
        foreach (var k in src.EraKeys) dst.EraKeys.Add(k);
        dst.OriginKeys.Clear();
        foreach (var k in src.OriginKeys) dst.OriginKeys.Add(k);
        dst.GenreKeys.Clear();
        foreach (var k in src.GenreKeys) dst.GenreKeys.Add(k);
        dst.TagIds.Clear();
        foreach (var k in src.TagIds) dst.TagIds.Add(k);
        dst.MatchAllTags = src.MatchAllTags;
        dst.FinishStatus = src.FinishStatus;
        dst.SortType = src.SortType;
    }
}
