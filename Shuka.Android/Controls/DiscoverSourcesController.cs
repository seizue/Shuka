using Shuka.Android.Pages;
using Shuka.Android.Platforms.Android;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages Discover source list rendering, source pinning, Shuka Quest card,
/// and the source-selector modal sheet on <see cref="MainPage"/>.
/// </summary>
internal sealed class DiscoverSourcesController
{
    private const string PrefKeyPins = "discover_pinned_sources";
    private const string PrefKeyLastSelectedSource = "discover_last_selected_source";
    private const string PrefKeyLastSelectedSources = "discover_last_selected_sources";
    public const string PrefKeyJjwxcEnabled = "discover_jjwxc_enabled";

    private readonly MainPage _page;
    private readonly List<IBrowsableAdapter> _selectedSources = new();
    private readonly HashSet<string> _pendingSelection = new(StringComparer.Ordinal);
    private readonly List<Action> _modalRowRefreshers = new();
    private Action? _pendingOnSourceSelected;
    private int _modalEnabledSourceCount;

    public IReadOnlyList<IBrowsableAdapter> SelectedSources => _selectedSources;
    public IBrowsableAdapter? SelectedSource => _selectedSources.FirstOrDefault();

    public static bool IsJjwxcEnabled
    {
        get => Preferences.Default.Get(PrefKeyJjwxcEnabled, false);
        set => Preferences.Default.Set(PrefKeyJjwxcEnabled, value);
    }

    public static bool IsSourceEnabled(IBrowsableAdapter source)
        => source is not JjwxcBrowse || IsJjwxcEnabled;

    public DiscoverSourcesController(MainPage page)
    {
        _page = page;
        EnsureValidSelectedSource();
    }

    public void EnsureValidSelectedSource()
    {
        string rawMulti = Preferences.Default.Get(PrefKeyLastSelectedSources, "");
        var savedNames = string.IsNullOrWhiteSpace(rawMulti)
            ? new HashSet<string>(StringComparer.Ordinal)
            : rawMulti.Split('|', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

        if (savedNames.Count == 0)
        {
            string legacySingle = Preferences.Default.Get(PrefKeyLastSelectedSource, "");
            if (!string.IsNullOrWhiteSpace(legacySingle))
                savedNames.Add(legacySingle);
        }

        var enabled = DiscoverService.Sources.Where(IsSourceEnabled).ToList();
        _selectedSources.Clear();
        _selectedSources.AddRange(enabled.Where(s => savedNames.Contains(s.SiteName)));

        if (_selectedSources.Count == 0)
        {
            var fallback = enabled.FirstOrDefault(s => s is not JjwxcBrowse)
                           ?? enabled.FirstOrDefault();
            if (fallback != null)
                _selectedSources.Add(fallback);
        }
    }

    public string GetSelectedChipSummary() => _selectedSources.Count switch
    {
        0 => "Selected",
        1 => _selectedSources[0].SiteName,
        _ => $"{_selectedSources.Count} sources",
    };

    public List<string> LoadPins()
    {
        string raw = Preferences.Default.Get(PrefKeyPins, "");
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        return raw.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private void SavePins(List<string> pins)
        => Preferences.Default.Set(PrefKeyPins, string.Join("|", pins));

    private void TogglePin(string siteName)
    {
        var pins = LoadPins();
        if (pins.Contains(siteName)) pins.Remove(siteName);
        else pins.Add(siteName);
        SavePins(pins);
    }

    public void RebuildSourceList()
    {
        var pins = LoadPins();
        var sources = DiscoverService.Sources.Where(IsSourceEnabled);

        var sorted = sources
            .OrderBy(s =>
            {
                if (s is JjwxcBrowse) return 0;
                int idx = pins.IndexOf(s.SiteName);
                return idx >= 0 ? idx + 1 : int.MaxValue;
            })
            .ThenBy(s => s.SiteName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var container = _page.UiDiscoverSourceList;
        container.BatchBegin();
        try
        {
            container.Children.Clear();

            if (sorted.Count == 0)
            {
                var empty = new Label
                {
                    Text = "No sources match your filter.",
                    FontSize = 13,
                    HorizontalOptions = LayoutOptions.Center,
                    Margin = new Thickness(0, 24),
                };
                empty.SetDynamicResource(Label.TextColorProperty, "TextMuted");
                container.Children.Add(empty);
                return;
            }

            bool shownBrowseHeader = false;
            bool shownPinnedHeader = false;
            bool shownAllHeader = false;

            foreach (var source in sorted)
            {
                if (source is JjwxcBrowse)
                {
                    if (!shownBrowseHeader)
                    {
                        container.Children.Add(MakeSectionHeader("BROWSE"));
                        shownBrowseHeader = true;
                    }
                    container.Children.Add(BuildSourceCard(source, pinned: false));
                    continue;
                }

                bool pinned = pins.Contains(source.SiteName);

                if (pinned && !shownPinnedHeader)
                {
                    container.Children.Add(MakeSectionHeader("PINNED"));
                    shownPinnedHeader = true;
                }
                else if (!pinned && !shownAllHeader)
                {
                    container.Children.Add(MakeSectionHeader("ALL SOURCES"));
                    shownAllHeader = true;
                }

                container.Children.Add(BuildSourceCard(source, pinned));
            }
        }
        finally
        {
            container.BatchCommit();
        }
    }

    private static Label MakeSectionHeader(string text)
    {
        var lbl = new Label
        {
            Text = text,
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            Margin = new Thickness(4, 8, 0, 2),
            CharacterSpacing = 1.2,
        };
        lbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");
        return lbl;
    }

    private View BuildSourceCard(IBrowsableAdapter source, bool pinned)
    {
        var iconLabel = new Label
        {
            Text = source.IconGlyph,
            FontFamily = "MaterialSymbols",
            FontSize = 22,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        iconLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var iconBadge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            WidthRequest = 48,
            HeightRequest = 48,
            VerticalOptions = LayoutOptions.Center,
            Content = iconLabel,
        };
        iconBadge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        var titleLabel = new Label
        {
            Text = source.SiteName,
            FontSize = 15,
            FontAttributes = FontAttributes.Bold,
        };
        titleLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var descLabel = new Label
        {
            Text = source.Description,
            FontSize = 11,
        };
        descLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        bool isCfProtected = source.RequiresCfBypass ||
                             source.SiteName.Contains("69shuba", StringComparison.OrdinalIgnoreCase) ||
                             source.SiteName.Contains("czbooks", StringComparison.OrdinalIgnoreCase) ||
                             source.SiteName.Contains("yamibo", StringComparison.OrdinalIgnoreCase) ||
                             source.Description.Contains("CF", StringComparison.OrdinalIgnoreCase) ||
                             source.Description.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase);

        var cfLabel = new Label
        {
            Text = "CF bypass",
            FontSize = 9,
            FontAttributes = FontAttributes.Bold,
        };
        cfLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");
        var cfBadge = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
            Padding = new Thickness(6, 2),
            HorizontalOptions = LayoutOptions.Start,
            IsVisible = isCfProtected,
            Content = cfLabel,
        };
        cfBadge.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");

        var textStack = new VerticalStackLayout
        {
            Spacing = 3,
            VerticalOptions = LayoutOptions.Center,
            Children = { titleLabel, descLabel, cfBadge },
        };

        if (SourceStatusService.Instance.IsDown(source.SiteName))
        {
            var downLabel = new Label
            {
                Text = "DOWN",
                FontSize = 9,
                FontAttributes = FontAttributes.Bold,
                TextColor = Colors.White,
            };
            var downBadge = new Border
            {
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 },
                Padding = new Thickness(7, 2),
                HorizontalOptions = LayoutOptions.Start,
                Content = downLabel,
            };
            downBadge.SetDynamicResource(Border.BackgroundColorProperty, "Danger");
            textStack.Children.Add(downBadge);
        }

        var pinIcon = new Label
        {
            Text = pinned ? "\uE9C9" : "\uE9C7",
            FontFamily = "MaterialSymbols",
            FontSize = 20,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        pinIcon.SetDynamicResource(Label.TextColorProperty, pinned ? "AccentLight" : "TextMuted");

        var pinBtn = new Border
        {
            StrokeThickness = 0,
            BackgroundColor = Colors.Transparent,
            WidthRequest = 40,
            HeightRequest = 40,
            VerticalOptions = LayoutOptions.Center,
            Content = pinIcon,
        };
        pinBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(() =>
            {
                TogglePin(source.SiteName);
                RebuildSourceList();
            })
        });

        var chevron = new Label
        {
            Text = "\uE5CC",
            FontFamily = "MaterialSymbols",
            FontSize = 20,
            VerticalOptions = LayoutOptions.Center,
        };
        chevron.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 12,
            Padding = new Thickness(14, 14),
        };
        row.Add(iconBadge, 0, 0);
        row.Add(textStack, 1, 0);
        if (source is JjwxcBrowse)
        {
            var browseLbl = new Label
            {
                Text = "Browse",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
            };
            browseLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

            var browseArrow = new Label
            {
                Text = "\uE5CC",
                FontFamily = "MaterialSymbols",
                FontSize = 15,
                VerticalOptions = LayoutOptions.Center,
            };
            browseArrow.SetDynamicResource(Label.TextColorProperty, "AccentLight");

            var browsePill = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(10, 6),
                VerticalOptions = LayoutOptions.Center,
                Content = new HorizontalStackLayout
                {
                    Spacing = 2,
                    VerticalOptions = LayoutOptions.Center,
                    Children = { browseLbl, browseArrow },
                },
            };
            browsePill.SetDynamicResource(Border.BackgroundColorProperty, "AccentContainer");
            browsePill.SetDynamicResource(Border.StrokeProperty, "AccentLight");

            row.Add(browsePill, 3, 0);
        }
        else
        {
            row.Add(pinBtn, 2, 0);
            row.Add(chevron, 3, 0);
        }

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
            Padding = new Thickness(0),
            Content = row,
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");

        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                try
                {
                    var scaleTask = card.ScaleToAsync(0.95, 50, Easing.CubicOut);

                    string url = source.HomeUrl;
                    if (string.IsNullOrWhiteSpace(url))
                        url = source.GetRecentUrl(1);
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        await scaleTask;
                        await card.ScaleToAsync(1.0, 100, Easing.SpringOut);
                        await _page.DisplayAlertAsync("Error",
                            $"Could not get browse URL for {source.SiteName}", "OK");
                        return;
                    }

                    var topPage = Shell.Current?.Navigation?.NavigationStack?.LastOrDefault();
                    if (topPage is SourceBrowsePage || topPage is WebBrowsePage)
                        return;

                    await scaleTask;
                    await card.ScaleToAsync(1.0, 100, Easing.SpringOut);

                    var browsePage = new SourceBrowsePage(source);
                    var nav = Shell.Current?.Navigation;
                    if (nav != null)
                        await nav.PushAsync(browsePage, true);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[DiscoverSourcesController] Source tap: {ex.Message}");
                    await _page.DisplayAlertAsync("Navigation Error",
                        $"Could not open {source.SiteName}:\n{ex.Message}", "OK");
                }
            })
        });

        return card;
    }

    public async Task OpenSourceSelectModalAsync(Action onSourceSelected)
    {
        _page.UiSourceSelectOptionsContainer.Children.Clear();
        _modalRowRefreshers.Clear();
        _pendingSelection.Clear();
        foreach (var s in _selectedSources)
            _pendingSelection.Add(s.SiteName);
        _pendingOnSourceSelected = onSourceSelected;

        var enabledSources = DiscoverService.Sources
            .Where(IsSourceEnabled)
            .OrderByDescending(s => s is JjwxcBrowse)
            .ToList();
        _modalEnabledSourceCount = enabledSources.Count;

        foreach (var source in enabledSources)
        {
            _page.UiSourceSelectOptionsContainer.Children.Add(
                BuildSourceOptionRow(source));
        }

        UpdateSourceSelectModalFooterUi();

        double bottomInset = 32;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(8));
#endif
        _page.UiSourceSelectBottomSheet.Padding = new Thickness(20, 24, 20, bottomInset);

        _page.UiSourceSelectModal.IsVisible = true;
        _page.UiSourceSelectBottomSheet.TranslationY = 400;
        _page.UiSourceSelectModal.Opacity = 0;

        await Task.WhenAll(
            _page.UiSourceSelectModal.FadeToAsync(1, 200, Easing.CubicOut),
            _page.UiSourceSelectBottomSheet.TranslateToAsync(0, 0, 250, Easing.CubicOut));
    }

    public async Task CloseSourceSelectModalAsync()
    {
        await Task.WhenAll(
            _page.UiSourceSelectModal.FadeToAsync(0, 200, Easing.CubicIn),
            _page.UiSourceSelectBottomSheet.TranslateToAsync(0, 400, 200, Easing.CubicIn));
        _page.UiSourceSelectModal.IsVisible = false;
        _modalRowRefreshers.Clear();
        _pendingOnSourceSelected = null;
    }

    public void SelectAllPendingSources()
    {
        var enabled = DiscoverService.Sources.Where(IsSourceEnabled).ToList();
        if (_pendingSelection.Count >= enabled.Count && enabled.Count > 0)
        {
            _pendingSelection.Clear();
        }
        else
        {
            foreach (var source in enabled)
                _pendingSelection.Add(source.SiteName);
        }

        RefreshAllModalRows();
        UpdateSourceSelectModalFooterUi();
    }

    public void ClearPendingSources()
    {
        _pendingSelection.Clear();
        RefreshAllModalRows();
        UpdateSourceSelectModalFooterUi();
    }

    public async Task ApplyPendingSourceSelectionAsync()
    {
        if (_pendingSelection.Count == 0)
            return;

        var selected = DiscoverService.Sources
            .Where(IsSourceEnabled)
            .Where(s => _pendingSelection.Contains(s.SiteName))
            .ToList();
        if (selected.Count == 0)
            return;

        _selectedSources.Clear();
        _selectedSources.AddRange(selected);

        Preferences.Default.Set(
            PrefKeyLastSelectedSources,
            string.Join("|", _selectedSources.Select(s => s.SiteName)));
        Preferences.Default.Set(
            PrefKeyLastSelectedSource,
            _selectedSources.FirstOrDefault()?.SiteName ?? "");

        var callback = _pendingOnSourceSelected;
        await CloseSourceSelectModalAsync();
        callback?.Invoke();
    }

    private void RefreshAllModalRows()
    {
        foreach (var refresh in _modalRowRefreshers)
            refresh();
    }

    private void UpdateSourceSelectModalFooterUi()
    {
        int count = _pendingSelection.Count;
        bool allSelected = _modalEnabledSourceCount > 0 && count >= _modalEnabledSourceCount;
        _page.UiSourceSelectAllLabel.Text = allSelected ? "Deselect All" : "Select All";
        _page.UiSourceSelectApplyLabel.Text = count switch
        {
            0 => "Select at least 1",
            1 => "Apply (1 source)",
            _ => $"Apply ({count} sources)",
        };
        _page.UiSourceSelectApplyBtn.Opacity = count > 0 ? 1.0 : 0.45;
    }

    private View BuildSourceOptionRow(IBrowsableAdapter source)
    {
        var iconLabel = new Label
        {
            Text = source.IconGlyph,
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center
        };

        var nameLabel = new Label
        {
            Text = source.SiteName,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        };
        nameLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var descLabel = new Label
        {
            Text = source.Description,
            FontSize = 11,
            LineBreakMode = LineBreakMode.TailTruncation,
            VerticalOptions = LayoutOptions.Center
        };
        descLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var checkIcon = new Label
        {
            FontFamily = "MaterialSymbols",
            FontSize = 20,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        };

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = GridLength.Star },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            ColumnSpacing = 12,
            Padding = new Thickness(14, 12)
        };
        rowGrid.Add(iconLabel, 0, 0);
        rowGrid.Add(new VerticalStackLayout
        {
            Spacing = 2,
            VerticalOptions = LayoutOptions.Center,
            Children = { nameLabel, descLabel }
        }, 1, 0);
        rowGrid.Add(checkIcon, 2, 0);

        var border = new Border
        {
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
            Content = rowGrid
        };

        void ApplyVisualState()
        {
            bool isSelected = _pendingSelection.Contains(source.SiteName);
            iconLabel.SetDynamicResource(Label.TextColorProperty, isSelected ? "AccentLight" : "TextMuted");
            checkIcon.Text = isSelected ? "\uE834" : "\uE835";
            checkIcon.SetDynamicResource(Label.TextColorProperty, isSelected ? "AccentLight" : "TextMuted");
            border.StrokeThickness = isSelected ? 1.5 : 1;
            border.SetDynamicResource(Border.BackgroundColorProperty, isSelected ? "AccentContainer" : "BgCard");
            border.SetDynamicResource(Border.StrokeProperty, isSelected ? "AccentLight" : "Stroke");
        }

        ApplyVisualState();
        _modalRowRefreshers.Add(ApplyVisualState);

        border.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await border.ScaleToAsync(0.97, 45, Easing.CubicOut);
                await border.ScaleToAsync(1.0, 45, Easing.CubicIn);

                if (!_pendingSelection.Add(source.SiteName))
                    _pendingSelection.Remove(source.SiteName);

                ApplyVisualState();
                UpdateSourceSelectModalFooterUi();
            })
        });

        return border;
    }
}
