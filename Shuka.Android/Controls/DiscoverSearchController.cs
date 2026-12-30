using Shuka.Android.Pages;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages Discover global search UI state, scope chips, JJWXC 主攻 two-step search,
/// progress tracking, retry rows, load-more pagination, and result grid rendering on <see cref="MainPage"/>.
/// </summary>
internal sealed class DiscoverSearchController
{
    private sealed class SourceSearchProgressTracker
    {
        public Label StatusLabel { get; init; } = null!;
        public ActivityIndicator Spinner { get; init; } = null!;
    }

    private readonly MainPage _page;
    private readonly DiscoverService _discoverService;
    private readonly GlobalSearchService _searchService;
    private readonly DiscoverSourcesController _sourcesController;
    private readonly Dictionary<IBrowsableAdapter, SourceSearchProgressTracker> _progressTrackers = new();
    private readonly JjwxcBrowse _jjwxcBrowse = new();

    private DiscoverSearchScope _currentScope = DiscoverSearchScope.Global;
    private int _currentPage = 1;
    private bool _hasMore;
    private string _currentQuery = "";
    private CancellationTokenSource? _searchCts;
    private double _pageWidth;

    // Step-1 JJWXC 主攻 cached state so the user can drill into sources and return cleanly.
    private readonly List<NovelEntry> _jjwxcNovels = new();
    private readonly List<Label> _jjwxcScopeButtonLabels = new();
    private Label? _jjwxcHeaderHintLabel;
    private int _jjwxcPage = 1;
    private bool _jjwxcHasMore;
    private string _jjwxcQuery = "";
    private bool _isShowingJjwxcResults;
    private bool _cameFromJjwxcResults;

    public DiscoverSearchScope CurrentScope => _currentScope;

    public DiscoverSearchController(
        MainPage page,
        DiscoverService discoverService,
        DiscoverSourcesController sourcesController)
    {
        _page = page;
        _discoverService = discoverService;
        _searchService = new GlobalSearchService(discoverService);
        _sourcesController = sourcesController;
    }

    public void UpdatePageWidth(double width) => _pageWidth = width;

    public void CancelPendingSearch() => _searchCts?.Cancel();

    public void ShowSourceList()
    {
        _isShowingJjwxcResults = false;
        _cameFromJjwxcResults = false;
        _page.UiJjwxcBackBanner.IsVisible = false;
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

        if (_isShowingJjwxcResults)
        {
            RefreshJjwxcScopeLabels();
            return;
        }

        if (_cameFromJjwxcResults && !string.IsNullOrWhiteSpace(_currentQuery))
        {
            await SearchMirrorFromJjwxcAsync(_currentQuery);
            return;
        }

        string query = _page.UiGlobalSearchEntry.Text?.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(query))
            await RunGlobalSearchAsync(query);
    }

    public Task SearchFromExternalAsync(string query, DiscoverSearchScope scope)
    {
        _isShowingJjwxcResults = false;
        _cameFromJjwxcResults = false;
        _currentScope = scope;
        _page.UiJjwxcBackBanner.IsVisible = false;
        _page.UiGlobalSearchEntry.Text = query;
        UpdateScopeUi();
        return ExecuteSourceSearchAsync(query, isLoadMore: false, cameFromJjwxc: false);
    }

    public void ReturnToJjwxcResults()
    {
        _searchCts?.Cancel();
        _cameFromJjwxcResults = false;
        _page.UiJjwxcBackBanner.IsVisible = false;

        if (_jjwxcNovels.Count > 0)
        {
            RenderJjwxcResults();
            return;
        }

        ShowSourceList();
    }

    public Task OpenSourceSelectorAsync()
    {
        return _sourcesController.OpenSourceSelectModalAsync(async () =>
        {
            UpdateScopeUi();

            if (_isShowingJjwxcResults)
            {
                RefreshJjwxcScopeLabels();
                return;
            }

            if (_cameFromJjwxcResults && !string.IsNullOrWhiteSpace(_currentQuery))
            {
                await SearchMirrorFromJjwxcAsync(_currentQuery);
                return;
            }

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
            DiscoverSearchScope.SelectedSource when selectedSource is JjwxcBrowse =>
                "Search JJWXC 主攻 (title, author, tags)...",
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

    public Task RunGlobalSearchAsync(string query, bool isLoadMore = false)
    {
        if (!isLoadMore &&
            _currentScope == DiscoverSearchScope.SelectedSource &&
            _sourcesController.SelectedSource is JjwxcBrowse &&
            DiscoverSourcesController.IsJjwxcEnabled)
        {
            return RunJjwxcZhugongSearchAsync(query, isLoadMore: false);
        }

        return ExecuteSourceSearchAsync(query, isLoadMore, cameFromJjwxc: isLoadMore && _cameFromJjwxcResults);
    }

    private async Task ExecuteSourceSearchAsync(
        string query,
        bool isLoadMore,
        bool cameFromJjwxc,
        DiscoverSearchScope? scopeOverride = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            var effectiveScope = scopeOverride ?? _currentScope;
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;

            _isShowingJjwxcResults = false;
            _cameFromJjwxcResults = cameFromJjwxc;

            if (!isLoadMore)
            {
                _currentPage = 1;
                _currentQuery = query;
                _hasMore = false;
                _page.UiSearchResultsList.Children.Clear();
                _progressTrackers.Clear();
                _page.UiSearchProgressList.Children.Clear();
                _page.UiJjwxcBackBanner.IsVisible = false;

                _page.UiDiscoverSourceScrollView.IsVisible = false;
                _page.UiSearchResultsView.IsVisible = false;
                _page.UiSearchProgressScrollView.IsVisible = true;
                _page.UiSearchProgressSpinner.IsRunning = true;
                _page.UiSearchProgressHeader.Text = cameFromJjwxc
                    ? $"Searching sources for \"{query}\"..."
                    : "Searching sources...";
            }

            var sourcesToSearch = ResolveSourcesToSearch(effectiveScope);
            if (sourcesToSearch.Count == 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    _page.UiSearchProgressSpinner.IsRunning = false;
                    _page.UiSearchProgressHeader.Text = "No sources to search";
                    var emptyLabel = new Label
                    {
                        Text = effectiveScope == DiscoverSearchScope.PinnedSources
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
                effectiveScope,
                effectiveScope == DiscoverSearchScope.SelectedSource ? selectedSource?.SiteName : null,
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
                if (effectiveScope == DiscoverSearchScope.SelectedSource)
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

            if (effectiveScope == DiscoverSearchScope.SelectedSource)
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
                    if (effectiveScope == DiscoverSearchScope.SelectedSource)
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

                if (cameFromJjwxc && _jjwxcNovels.Count > 0)
                {
                    _page.UiJjwxcBackBannerLabel.Text =
                        $"Back to JJWXC 主攻 results ({_jjwxcNovels.Count})";
                    _page.UiJjwxcBackBanner.IsVisible = true;
                }
                else
                {
                    _page.UiJjwxcBackBanner.IsVisible = false;
                }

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

    private async Task RunJjwxcZhugongSearchAsync(string query, bool isLoadMore = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;

            _cameFromJjwxcResults = false;
            _page.UiJjwxcBackBanner.IsVisible = false;

            if (!isLoadMore)
            {
                _jjwxcPage = 1;
                _jjwxcQuery = query;
                _jjwxcHasMore = false;
                _jjwxcNovels.Clear();
                _progressTrackers.Clear();
                _page.UiSearchProgressList.Children.Clear();
                _page.UiSearchProgressList.Children.Add(BuildProgressRow(_jjwxcBrowse));

                _page.UiDiscoverSourceScrollView.IsVisible = false;
                _page.UiSearchResultsView.IsVisible = false;
                _page.UiSearchProgressScrollView.IsVisible = true;
                _page.UiSearchProgressSpinner.IsRunning = true;
                _page.UiSearchProgressHeader.Text = "Searching JJWXC 主攻...";
            }

            UpdateProgress(_jjwxcBrowse, "Searching...", true, false);
            var listing = await _discoverService.SearchAsync(_jjwxcBrowse, _jjwxcQuery, _jjwxcPage, ct: ct);
            UpdateProgress(_jjwxcBrowse, GlobalSearchService.FormatCount(listing.Novels.Count), false, true);

            _jjwxcHasMore = listing.HasNextPage;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (ct.IsCancellationRequested) return;

                if (!isLoadMore)
                    _jjwxcNovels.Clear();

                _jjwxcNovels.AddRange(listing.Novels);
                RenderJjwxcResults();
            });
        }
        catch (OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine("[DiscoverSearchController] JJWXC search cancelled.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DiscoverSearchController] JJWXC search error: {ex}");
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                _page.UiSearchProgressSpinner.IsRunning = false;
                _page.UiSearchProgressHeader.Text = "JJWXC search failed";
                await _page.DisplayAlertAsync("JJWXC Search Error", $"Could not search JJWXC 主攻:\n{ex.Message}", "OK");
            });
        }
    }

    private void RenderJjwxcResults()
    {
        _isShowingJjwxcResults = true;
        _page.UiJjwxcBackBanner.IsVisible = false;

        var resultsList = _page.UiSearchResultsList;
        resultsList.Children.Clear();
        _jjwxcScopeButtonLabels.Clear();
        _jjwxcHeaderHintLabel = null;

        string scopeLabel = GetScopeTargetLabel();
        _page.UiSearchResultsLabel.Text = _jjwxcNovels.Count == 0
            ? $"No JJWXC 主攻 novels found for \"{_jjwxcQuery}\""
            : $"JJWXC 主攻 · {_jjwxcNovels.Count} novel{(_jjwxcNovels.Count == 1 ? "" : "s")} for \"{_jjwxcQuery}\"";

        if (_jjwxcNovels.Count > 0)
        {
            _jjwxcHeaderHintLabel = new Label
            {
                Text = $"Tap a novel below to search in {scopeLabel} (change scope chips above anytime).",
                FontSize = 11,
                Margin = new Thickness(4, 0, 4, 4),
            };
            _jjwxcHeaderHintLabel.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            resultsList.Children.Add(_jjwxcHeaderHintLabel);

            foreach (var novel in _jjwxcNovels)
                resultsList.Children.Add(BuildJjwxcResultCard(novel));

            if (_jjwxcHasMore)
                resultsList.Children.Add(BuildJjwxcLoadMoreButton());
        }

        _page.UiSearchProgressScrollView.IsVisible = false;
        _page.UiSearchProgressSpinner.IsRunning = false;
        _page.UiSearchResultsView.IsVisible = true;
    }

    private DiscoverSearchScope GetMirrorTargetScope() =>
        _currentScope == DiscoverSearchScope.SelectedSource && _sourcesController.SelectedSource is JjwxcBrowse
            ? DiscoverSearchScope.Global
            : _currentScope;

    private string GetScopeTargetLabel() => GetMirrorTargetScope() switch
    {
        DiscoverSearchScope.SelectedSource => _sourcesController.SelectedSource?.SiteName ?? "Selected Source",
        DiscoverSearchScope.PinnedSources => "Pinned Only",
        _ => "Global",
    };

    private void RefreshJjwxcScopeLabels()
    {
        string scopeLabel = GetScopeTargetLabel();
        if (_jjwxcHeaderHintLabel != null)
            _jjwxcHeaderHintLabel.Text = $"Tap a novel below to search in {scopeLabel} (change scope chips above anytime).";

        foreach (var lbl in _jjwxcScopeButtonLabels)
            lbl.Text = $"Search in {scopeLabel}";
    }

    private Task SearchMirrorFromJjwxcAsync(string query)
        => ExecuteSourceSearchAsync(query, isLoadMore: false, cameFromJjwxc: true, scopeOverride: GetMirrorTargetScope());

    private View BuildJjwxcResultCard(NovelEntry novel)
    {
        string mirrorQuery = JjwxcBrowse.ExtractMirrorSearchTitle(novel.Title);
        string scopeLabel = GetScopeTargetLabel();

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

        var headerRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { badge },
        };

        if (!string.IsNullOrWhiteSpace(novel.ChapterText))
        {
            var metaLbl = new Label
            {
                Text = novel.ChapterText,
                FontSize = 10,
                VerticalOptions = LayoutOptions.Center,
            };
            metaLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            headerRow.Children.Add(metaLbl);
        }

        var titleLbl = new Label
        {
            Text = novel.Title,
            FontSize = 14,
            FontAttributes = FontAttributes.Bold,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 2,
        };
        titleLbl.SetDynamicResource(Label.TextColorProperty, "TextPrimary");

        var stack = new VerticalStackLayout
        {
            Spacing = 4,
            Children = { headerRow, titleLbl },
        };

        if (!string.IsNullOrWhiteSpace(novel.Author))
        {
            var authorLbl = new Label
            {
                Text = $"by {novel.Author}",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 1,
            };
            authorLbl.SetDynamicResource(Label.TextColorProperty, "TextSecondary");
            stack.Children.Add(authorLbl);
        }

        if (!string.IsNullOrWhiteSpace(novel.Tags))
        {
            var tagsLbl = new Label
            {
                Text = novel.Tags,
                FontSize = 10,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 2,
            };
            tagsLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            stack.Children.Add(tagsLbl);
        }

        if (!string.IsNullOrWhiteSpace(novel.Description))
        {
            var descLbl = new Label
            {
                Text = novel.Description,
                FontSize = 11,
                LineBreakMode = LineBreakMode.TailTruncation,
                MaxLines = 3,
            };
            descLbl.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            stack.Children.Add(descLbl);
        }

        var searchIcon = new Label
        {
            Text = "\uE8B6",
            FontFamily = "MaterialSymbols",
            FontSize = 14,
            VerticalOptions = LayoutOptions.Center,
        };
        searchIcon.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");

        var searchScopeLbl = new Label
        {
            Text = $"Search in {scopeLabel}",
            FontSize = 11,
            FontAttributes = FontAttributes.Bold,
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
        };
        searchScopeLbl.SetDynamicResource(Label.TextColorProperty, "TextOnAccent");
        _jjwxcScopeButtonLabels.Add(searchScopeLbl);

        var primaryBtn = new Border
        {
            StrokeThickness = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
            Padding = new Thickness(12, 8),
            Content = new HorizontalStackLayout
            {
                Spacing = 5,
                HorizontalOptions = LayoutOptions.Center,
                Children = { searchIcon, searchScopeLbl },
            },
        };
        primaryBtn.SetDynamicResource(Border.BackgroundColorProperty, "Accent");
        primaryBtn.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await primaryBtn.ScaleToAsync(0.95, 60, Easing.CubicOut);
                await primaryBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                await SearchMirrorFromJjwxcAsync(mirrorQuery);
            })
        });

        var actionsRow = new HorizontalStackLayout
        {
            Spacing = 6,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { primaryBtn },
        };

        if (!string.IsNullOrWhiteSpace(novel.Author))
        {
            var authorBtnLbl = new Label
            {
                Text = "By Author",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                VerticalOptions = LayoutOptions.Center,
            };
            authorBtnLbl.SetDynamicResource(Label.TextColorProperty, "AccentLight");

            var authorBtn = new Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 },
                Padding = new Thickness(10, 8),
                Content = authorBtnLbl,
            };
            authorBtn.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            authorBtn.SetDynamicResource(Border.StrokeProperty, "Stroke");
            authorBtn.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    await authorBtn.ScaleToAsync(0.95, 60, Easing.CubicOut);
                    await authorBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);
                    await SearchMirrorFromJjwxcAsync(novel.Author!);
                })
            });
            actionsRow.Children.Add(authorBtn);
        }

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
                var nav = Shell.Current?.Navigation;
                if (nav != null && !(nav.NavigationStack?.LastOrDefault() is WebBrowsePage))
                    await nav.PushAsync(new WebBrowsePage(novel.Url) { OnUrlFetched = _page.FillUrlFromWebView });
            })
        });
        actionsRow.Children.Add(openWebBtn);

        stack.Children.Add(actionsRow);

        var card = new Border
        {
            StrokeThickness = 1,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 },
            Padding = new Thickness(14, 12),
            Content = stack,
        };
        card.SetDynamicResource(Border.BackgroundColorProperty, "BgCard");
        card.SetDynamicResource(Border.StrokeProperty, "Stroke");
        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                await card.ScaleToAsync(0.97, 50, Easing.CubicOut);
                await card.ScaleToAsync(1.0, 80, Easing.SpringOut);
                await SearchMirrorFromJjwxcAsync(mirrorQuery);
            })
        });

        return card;
    }

    private View BuildJjwxcLoadMoreButton()
    {
        var lbl = new Label
        {
            Text = "Load more from JJWXC 主攻",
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
            AutomationId = "JjwxcLoadMoreButton",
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

                _jjwxcPage++;
                await RunJjwxcZhugongSearchAsync(_jjwxcQuery, isLoadMore: true);
            })
        });

        return btn;
    }

    private List<IBrowsableAdapter> ResolveSourcesToSearch(DiscoverSearchScope scope)
    {
        if (scope == DiscoverSearchScope.Global)
            return DiscoverService.Sources.Where(s => s is not JjwxcBrowse).ToList();

        if (scope == DiscoverSearchScope.PinnedSources)
        {
            var pins = _sourcesController.LoadPins();
            return DiscoverService.Sources.Where(s => s is not JjwxcBrowse && pins.Contains(s.SiteName)).ToList();
        }

        if (scope == DiscoverSearchScope.SelectedSource &&
            _sourcesController.SelectedSource != null &&
            _sourcesController.SelectedSource is not JjwxcBrowse)
        {
            return new List<IBrowsableAdapter> { _sourcesController.SelectedSource };
        }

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
                await ExecuteSourceSearchAsync(
                    _currentQuery,
                    isLoadMore: true,
                    cameFromJjwxc: _cameFromJjwxcResults,
                    scopeOverride: _cameFromJjwxcResults ? GetMirrorTargetScope() : null);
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
