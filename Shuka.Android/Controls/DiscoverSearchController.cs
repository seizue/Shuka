using Shuka.Android.Pages;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages Discover global search UI state, scope chips, progress tracking,
/// retry rows, load-more pagination, and result grid rendering on <see cref="MainPage"/>.
/// </summary>
internal sealed class DiscoverSearchController
{
    private sealed class SourceSearchProgressTracker
    {
        public Label StatusLabel { get; init; } = null!;
        public ActivityIndicator Spinner { get; init; } = null!;
    }

    private readonly MainPage _page;
    private readonly GlobalSearchService _searchService;
    private readonly DiscoverSourcesController _sourcesController;
    private readonly Dictionary<IBrowsableAdapter, SourceSearchProgressTracker> _progressTrackers = new();

    private DiscoverSearchScope _currentScope = DiscoverSearchScope.Global;
    private int _currentPage = 1;
    private bool _hasMore;
    private string _currentQuery = "";
    private CancellationTokenSource? _searchCts;
    private double _pageWidth;

    public DiscoverSearchScope CurrentScope => _currentScope;

    public DiscoverSearchController(
        MainPage page,
        DiscoverService discoverService,
        DiscoverSourcesController sourcesController)
    {
        _page = page;
        _searchService = new GlobalSearchService(discoverService);
        _sourcesController = sourcesController;
    }

    public void UpdatePageWidth(double width) => _pageWidth = width;

    public void CancelPendingSearch() => _searchCts?.Cancel();

    public void ShowSourceList()
    {
        _page.UiSearchProgressScrollView.IsVisible = false;
        _page.UiSearchResultsView.IsVisible = false;
        _page.UiDiscoverSourceScrollView.IsVisible = true;
    }

    public async Task SetScopeAsync(DiscoverSearchScope scope)
    {
        if (_currentScope == scope)
        {
            if (scope == DiscoverSearchScope.SelectedSource)
                await OpenSourceSelectorAsync();
            return;
        }

        _currentScope = scope;
        UpdateScopeUi();
        string query = _page.UiGlobalSearchEntry.Text?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(query))
            await RunGlobalSearchAsync(query);
    }

    public Task OpenSourceSelectorAsync()
    {
        return _sourcesController.OpenSourceSelectModalAsync(async () =>
        {
            UpdateScopeUi();
            string query = _page.UiGlobalSearchEntry.Text?.Trim() ?? "";
            if (!string.IsNullOrWhiteSpace(query))
                await RunGlobalSearchAsync(query);
        });
    }

    public void UpdateScopeUi()
    {
        SetChipActive(_page.UiChipGlobal, _currentScope == DiscoverSearchScope.Global);
        SetChipActive(_page.UiChipSelected, _currentScope == DiscoverSearchScope.SelectedSource);
        SetChipActive(_page.UiChipPinned, _currentScope == DiscoverSearchScope.PinnedSources);

        var selectedSource = _sourcesController.SelectedSource;
        _page.UiChipSelectedLabel.Text = selectedSource != null
            ? $"Selected: {selectedSource.SiteName}"
            : "Selected Source";

        _page.UiGlobalSearchEntry.Placeholder = _currentScope switch
        {
            DiscoverSearchScope.Global => "Search all sources...",
            DiscoverSearchScope.SelectedSource => $"Search {selectedSource?.SiteName ?? "selected source"}...",
            DiscoverSearchScope.PinnedSources => "Search pinned sources...",
            _ => "Search..."
        };
    }

    private static void SetChipActive(Border chip, bool active)
    {
        chip.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgInput");
        chip.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        if (chip.Content is HorizontalStackLayout layout)
        {
            foreach (var child in layout.Children)
            {
                if (child is Label lbl)
                    lbl.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
            }
        }
    }

    public async Task RunGlobalSearchAsync(string query, bool isLoadMore = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;

            if (!isLoadMore)
            {
                _currentPage = 1;
                _currentQuery = query;
                _hasMore = false;
                _page.UiSearchResultsList.Children.Clear();
                _progressTrackers.Clear();
                _page.UiSearchProgressList.Children.Clear();

                _page.UiDiscoverSourceScrollView.IsVisible = false;
                _page.UiSearchResultsView.IsVisible = false;
                _page.UiSearchProgressScrollView.IsVisible = true;
                _page.UiSearchProgressSpinner.IsRunning = true;
                _page.UiSearchProgressHeader.Text = "Searching sources...";
            }

            var sourcesToSearch = ResolveSourcesToSearch();
            if (sourcesToSearch.Count == 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    _page.UiSearchProgressSpinner.IsRunning = false;
                    _page.UiSearchProgressHeader.Text = "No sources to search";
                    var emptyLabel = new Label
                    {
                        Text = _currentScope == DiscoverSearchScope.PinnedSources
                            ? "No pinned sources. Pin favorite sources below."
                            : "No source selected.",
                        FontSize = 13,
                        HorizontalOptions = LayoutOptions.Center,
                        Margin = new Thickness(0, 24),
                    };
                    emptyLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
                    _page.UiSearchProgressList.Children.Add(emptyLabel);
                });
                return;
            }

            if (!isLoadMore)
            {
                foreach (var source in sourcesToSearch)
                    _page.UiSearchProgressList.Children.Add(BuildProgressRow(source));
            }

            var selectedSource = _sourcesController.SelectedSource;
            var cacheKey = new GlobalSearchService.SearchCacheKey(
                query.Trim().ToLowerInvariant(),
                _currentScope,
                _currentScope == DiscoverSearchScope.SelectedSource ? selectedSource?.SiteName : null,
                _currentPage);

            List<SourceSearchResult> results;
            List<(NovelEntry Novel, IBrowsableAdapter Source)> merged;
            bool cacheHit = false;

            if (_searchService.TryGetCached(cacheKey, out var cached) && cached != null)
            {
                results = cached.SourceResults;
                merged = cached.MergedResults;
                cacheHit = true;

                foreach (var r in results)
                {
                    UpdateProgress(
                        r.Source,
                        r.IsSuccess ? $"{GlobalSearchService.FormatCount(r.Results.Novels.Count)} (Cached)" : "Failed (Cached)",
                        false,
                        r.IsSuccess);
                }
            }
            else
            {
                results = await _searchService.ExecuteSearchAsync(
                    sourcesToSearch, query, _currentPage, UpdateProgress, ct);
                merged = new List<(NovelEntry, IBrowsableAdapter)>();
            }

            var successful = results.Where(r => r.IsSuccess).ToList();
            var failed = results.Where(r => !r.IsSuccess).ToList();

            if (!cacheHit)
            {
                if (_currentScope == DiscoverSearchScope.SelectedSource)
                {
                    var sr = successful.FirstOrDefault();
                    if (sr != null)
                        merged = sr.Results.Novels.Select(n => (n, sr.Source)).ToList();
                }
                else
                {
                    merged = GlobalSearchService.MergeAndRankResults(results, query);
                }

                _searchService.CacheResults(cacheKey, results, merged);
            }

            if (_currentScope == DiscoverSearchScope.SelectedSource)
            {
                var sr = successful.FirstOrDefault();
                _hasMore = sr != null && sr.Results.HasNextPage;
            }
            else
            {
                _hasMore = successful.Any(r => r.Results.HasNextPage) && merged.Count > 0;
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                var resultsList = _page.UiSearchResultsList;
                var existingLoadMoreBtn = resultsList.Children.FirstOrDefault(c => c.AutomationId == "LoadMoreButton");
                if (existingLoadMoreBtn != null)
                    resultsList.Children.Remove(existingLoadMoreBtn);

                if (!isLoadMore)
                {
                    if (_currentScope == DiscoverSearchScope.SelectedSource)
                    {
                        var sourceName = selectedSource?.SiteName ?? "Selected Source";
                        _page.UiSearchResultsLabel.Text = merged.Count == 0 && failed.Count == 0
                            ? $"No results for \"{query}\" on {sourceName}"
                            : $"Found {GlobalSearchService.FormatCount(merged.Count)} from {sourceName}";
                    }
                    else
                    {
                        int searchedCount = sourcesToSearch.Count;
                        _page.UiSearchResultsLabel.Text =
                            $"Searched {searchedCount} source{(searchedCount == 1 ? "" : "s")} · Found {GlobalSearchService.FormatCount(merged.Count)}";
                    }
                }

                AppendResultPairsToList(merged);

                foreach (var fail in failed)
                    resultsList.Children.Add(BuildSourceUnavailableRow(fail.Source, fail.ErrorMessage, query));

                if (_hasMore)
                    resultsList.Children.Add(BuildLoadMoreButton());

                _page.UiSearchProgressScrollView.IsVisible = false;
                _page.UiSearchProgressSpinner.IsRunning = false;
                _page.UiSearchResultsView.IsVisible = true;
            });
        }
        catch (OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine("[DiscoverSearchController] Search cancelled.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DiscoverSearchController] Search error: {ex}");
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                _page.UiSearchProgressSpinner.IsRunning = false;
                _page.UiSearchProgressHeader.Text = "Search failed";
                await _page.DisplayAlertAsync("Search Error", $"An error occurred during search:\n{ex.Message}", "OK");
            });
        }
    }

    private List<IBrowsableAdapter> ResolveSourcesToSearch()
    {
        if (_currentScope == DiscoverSearchScope.Global)
            return DiscoverService.Sources.ToList();

        if (_currentScope == DiscoverSearchScope.PinnedSources)
        {
            var pins = _sourcesController.LoadPins();
            return DiscoverService.Sources.Where(s => pins.Contains(s.SiteName)).ToList();
        }

        if (_currentScope == DiscoverSearchScope.SelectedSource && _sourcesController.SelectedSource != null)
            return new List<IBrowsableAdapter> { _sourcesController.SelectedSource };

        return new List<IBrowsableAdapter>();
    }

    private View BuildProgressRow(IBrowsableAdapter source)
    {
        var icon = new Label
        {
            Text = source.IconGlyph,
            FontFamily = "MaterialSymbols",
            FontSize = 18,
            VerticalOptions = LayoutOptions.Center
        };
        icon.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        var nameLabel = new Label
        {
            Text = source.SiteName,
            FontSize = 13,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center
        };
        nameLabel.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var statusLabel = new Label
        {
            Text = "Queued",
            FontSize = 11,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        };
        statusLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var spinner = new ActivityIndicator
        {
            IsRunning = false,
            IsVisible = false,
            Color = (Color)(Application.Current?.Resources["AccentLight"] ?? Colors.DeepPink),
            WidthRequest = 14,
            HeightRequest = 14,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Center
        };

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
        rowGrid.Add(icon, 0, 0);
        rowGrid.Add(nameLabel, 1, 0);
        rowGrid.Add(spinner, 2, 0);
        rowGrid.Add(statusLabel, 3, 0);

        var border = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Content = rowGrid
        };
        border.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        border.SetDynamicResource(Border.StrokeProperty, "Stroke");

        _progressTrackers[source] = new SourceSearchProgressTracker
        {
            StatusLabel = statusLabel,
            Spinner = spinner,
        };

        return border;
    }

    private void UpdateProgress(IBrowsableAdapter source, string status, bool isSearching, bool isSuccess)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_progressTrackers.TryGetValue(source, out var tracker))
            {
                tracker.StatusLabel.Text = status;
                tracker.Spinner.IsRunning = isSearching;
                tracker.Spinner.IsVisible = isSearching;
                if (!isSearching)
                {
                    tracker.StatusLabel.SetDynamicResource(Label.TextColorProperty,
                        isSuccess ? "AccentLight" : "Danger");
                }
            }
        });
    }

    private View BuildSourceUnavailableRow(IBrowsableAdapter source, string? errorMessage, string query)
    {
        bool likelyCloudflare =
            source.RequiresCfBypass ||
            (!string.IsNullOrWhiteSpace(errorMessage) &&
             (errorMessage.Contains("403", StringComparison.OrdinalIgnoreCase) ||
              errorMessage.Contains("cloudflare", StringComparison.OrdinalIgnoreCase) ||
              errorMessage.Contains("forbidden", StringComparison.OrdinalIgnoreCase)));

        string primary = likelyCloudflare
            ? $"Source temporarily blocked ({source.SiteName})"
            : $"Source unavailable right now ({source.SiteName})";
        string secondary = likelyCloudflare
            ? "Cloudflare/site protection blocked this request. You can retry."
            : "The source failed to respond. Tap to retry.";

        var msg = new Label { Text = primary, FontSize = 11, FontAttributes = FontAttributes.Bold };
        msg.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var detail = new Label
        {
            Text = string.IsNullOrWhiteSpace(errorMessage) ? secondary : $"{secondary}\n{errorMessage}",
            FontSize = 10,
            MaxLines = 2,
            LineBreakMode = LineBreakMode.TailTruncation
        };
        detail.SetDynamicResource(Label.TextColorProperty, "TextMuted");

        var retryLabel = new Label
        {
            Text = "Retry",
            FontSize = 10,
            FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };
        retryLabel.SetDynamicResource(Label.TextColorProperty, "AccentLight");

        Border box = new Border();
        var retryBtn = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 },
            HeightRequest = 28,
            Padding = new Thickness(12, 0),
            HorizontalOptions = LayoutOptions.Start,
            Content = retryLabel
        };
        retryBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        retryBtn.SetDynamicResource(Border.StrokeProperty, "AccentLight");
        retryBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await retryBtn.ScaleToAsync(0.93, 70, Easing.CubicOut);
                await retryBtn.ScaleToAsync(1.0, 70, Easing.SpringOut);
                await RetrySingleSourceAsync(source, query, box);
            })
        });

        box = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(10, 8),
            Content = new VerticalStackLayout
            {
                Spacing = 6,
                Children = { msg, detail, retryBtn }
            }
        };
        box.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        box.SetDynamicResource(Border.StrokeProperty, "Stroke");
        return box;
    }

    private async Task RetrySingleSourceAsync(IBrowsableAdapter source, string query, View currentRow)
    {
        if (string.IsNullOrWhiteSpace(query)) return;

        var resultsList = _page.UiSearchResultsList;
        int rowIndex = resultsList.Children.IndexOf(currentRow);
        if (rowIndex < 0) return;

        resultsList.Children[rowIndex] = new ActivityIndicator
        {
            IsRunning = true,
            Color = (Color)(Application.Current?.Resources["AccentLight"] ?? Colors.DeepPink),
            HeightRequest = 32,
            HorizontalOptions = LayoutOptions.Center
        };

        var result = await _searchService.RetrySingleSourceAsync(source, query);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (rowIndex >= resultsList.Children.Count) return;

            resultsList.Children.RemoveAt(rowIndex);
            if (result.IsSuccess && result.Results.Novels.Count > 0)
            {
                var retryPairs = result.Results.Novels.Select(n => (n, source)).ToList();
                var retryCards = BuildResultCardRows(retryPairs);
                for (int i = 0; i < retryCards.Count; i++)
                    resultsList.Children.Insert(rowIndex + i, retryCards[i]);
            }
            else
            {
                resultsList.Children.Insert(rowIndex,
                    BuildSourceUnavailableRow(source, result.ErrorMessage, query));
            }
        });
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

        var spinner = new ActivityIndicator
        {
            IsRunning = false,
            IsVisible = false,
            Color = (Color)(Application.Current?.Resources["AccentLight"] ?? Colors.DeepPink),
            WidthRequest = 20,
            HeightRequest = 20,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };

        var btn = new Border
        {
            AutomationId = "LoadMoreButton",
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            HeightRequest = 44,
            HorizontalOptions = LayoutOptions.Fill,
            Content = new Grid { Children = { lbl, spinner } },
        };
        btn.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        btn.SetDynamicResource(Border.StrokeProperty, "Stroke");

        btn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                lbl.IsVisible = false;
                spinner.IsVisible = true;
                spinner.IsRunning = true;

                _currentPage++;
                await RunGlobalSearchAsync(_currentQuery, isLoadMore: true);
            })
        });

        return btn;
    }

    private int ComputeSearchGridColumns()
    {
        double width = _pageWidth > 0
            ? _pageWidth
            : DeviceDisplay.Current.MainDisplayInfo.Width / DeviceDisplay.Current.MainDisplayInfo.Density;
        return width >= 600 ? 4 : 3;
    }

    private void AppendResultPairsToList(List<(NovelEntry Novel, IBrowsableAdapter Source)> items)
    {
        foreach (var row in BuildResultCardRows(items))
            _page.UiSearchResultsList.Children.Add(row);
    }

    private List<View> BuildResultCardRows(List<(NovelEntry Novel, IBrowsableAdapter Source)> items)
    {
        int cols = ComputeSearchGridColumns();
        return NovelCardBuilder.BuildAdaptiveGridRows(
            items,
            cols,
            columnSpacing: 8,
            pair => NovelCardBuilder.BuildSearchResultCard(
                pair.Source,
                pair.Novel,
                () => _page.ShowQueuedBannerPublic(),
                _page.FillUrlFromWebView));
    }
}
