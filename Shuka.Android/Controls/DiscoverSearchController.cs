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
    private readonly ObservableCollectionEx<SearchDisplayItem> _displayedItems = new();
    private readonly List<(NovelEntry Novel, IBrowsableAdapter Source)> _loadedMirrorPairs = new();
    private readonly List<SearchFailedSourceItem> _currentFailedItems = new();
    private readonly List<SearchPendingSourceItem> _pendingSourceItems = new();
    private readonly Dictionary<IBrowsableAdapter, SearchPendingSourceItem> _pendingItemsBySource = new();
    private readonly List<SearchJjwxcCardItem> _jjwxcCardItems = new();
    private SearchPendingHeaderItem? _pendingHeaderItem;
    private SearchJjwxcHintItem? _jjwxcHintItem;
    private SearchLoadMoreItem? _activeLoadMoreItem;
    private long _activeSearchId;
    private int _currentColumns = 3;
    private double _lastRenderedWidth;
    private int _jjwxcPage = 1;
    private bool _jjwxcHasMore;
    private string _jjwxcQuery = "";
    private bool _isShowingJjwxcResults;
    private bool _cameFromJjwxcResults;

    private bool _discoverPanelAttached;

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

    public void AttachDiscoverPanel()
    {
        if (_discoverPanelAttached) return;
        _discoverPanelAttached = true;

        _page.UiSearchResultsCollectionView.ItemTemplate = new SearchResultTemplateSelector(
            onQueuedAsync: (title, subtitle) => _page.ShowQueuedBannerPublic(title, subtitle),
            onUrlFetched: _page.FillUrlFromWebView,
            onJjwxcSearchMirrorAsync: SearchMirrorFromJjwxcAsync,
            onRetryFailedSourceAsync: RetrySingleSourceItemAsync,
            onLoadMoreAsync: HandleLoadMoreAsync);
        _page.UiSearchResultsCollectionView.ItemsSource = _displayedItems;
        _page.UiSearchResultsCollectionView.HandlerChanged += OnSearchResultsHandlerChanged;
        UpdateScopeUi();
    }

#if ANDROID
    private AndroidX.RecyclerView.Widget.RecyclerView? _attachedRecyclerView;
    private EventHandler<AndroidX.RecyclerView.Widget.RecyclerView.ChildViewAttachedToWindowEventArgs>? _recyclerAttachedHandler;
#endif

    private void OnSearchResultsHandlerChanged(object? sender, EventArgs e)
    {
#if ANDROID
        if (_attachedRecyclerView != null && _recyclerAttachedHandler != null)
        {
            _attachedRecyclerView.ChildViewAttachedToWindow -= _recyclerAttachedHandler;
            _attachedRecyclerView = null;
            _recyclerAttachedHandler = null;
        }

        if (_page.UiSearchResultsCollectionView.Handler?.PlatformView is AndroidX.RecyclerView.Widget.RecyclerView rv)
        {
            rv.SetItemAnimator(null);
            rv.SetItemViewCacheSize(6);
            var pool = rv.GetRecycledViewPool();
            var tunedViewTypes = new HashSet<int>();
            _attachedRecyclerView = rv;
            _recyclerAttachedHandler = (_, args) =>
            {
                var vh = rv.GetChildViewHolder(args.View);
                if (vh != null && tunedViewTypes.Add(vh.ItemViewType))
                    pool.SetMaxRecycledViews(vh.ItemViewType, 18);
            };
            rv.ChildViewAttachedToWindow += _recyclerAttachedHandler;
        }
#endif
    }

    public void UpdatePageWidth(double width)
    {
        _pageWidth = width;
        int newColumns = ComputeSearchGridColumns();
        bool widthShifted = width > 0 && Math.Abs(_lastRenderedWidth - width) > 8;
        if (newColumns != _currentColumns || widthShifted)
        {
            _currentColumns = newColumns;
            if (!_isShowingJjwxcResults && (_loadedMirrorPairs.Count > 0 || _pendingSourceItems.Count > 0))
                RebuildSourceSearchDisplayItems();
        }
    }

    public void CancelPendingSearch()
    {
        _activeSearchId++;
        _searchCts?.Cancel();
    }

    public void ShowSourceList()
    {
        _activeSearchId++;
        _searchCts?.Cancel();
        _pendingHeaderItem = null;
        _pendingSourceItems.Clear();
        _pendingItemsBySource.Clear();
        _loadedMirrorPairs.Clear();
        _currentFailedItems.Clear();
        _jjwxcNovels.Clear();
        _jjwxcCardItems.Clear();
        _jjwxcHintItem = null;
        _activeLoadMoreItem = null;
        _progressTrackers.Clear();
        _page.UiSearchProgressList.Children.Clear();
        _displayedItems.Reset(Array.Empty<SearchDisplayItem>());
        _isShowingJjwxcResults = false;
        _cameFromJjwxcResults = false;
        _page.UiJjwxcBackBanner.IsVisible = false;
        _page.UiSearchProgressScrollView.IsVisible = false;
        _page.UiSearchProgressSpinner.IsRunning = false;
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
        _activeSearchId++;
        _searchCts?.Cancel();
        _pendingHeaderItem = null;
        _pendingSourceItems.Clear();
        _pendingItemsBySource.Clear();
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

        var selectedSources = _sourcesController.SelectedSources;
        var selectedSource = _sourcesController.SelectedSource;
        _page.UiChipSelectedLabel.Text = selectedSources.Count switch
        {
            0 => "Selected Source",
            1 => $"Selected: {selectedSource!.SiteName}",
            _ => $"Selected: {selectedSources.Count} sources",
        };

        _page.UiGlobalSearchEntry.Placeholder = _currentScope switch
        {
            DiscoverSearchScope.Global => "Search all sources...",
            DiscoverSearchScope.SelectedSource when selectedSources.Count == 1 && selectedSource is JjwxcBrowse =>
                "Search JJWXC 主攻 (title, author, tags)...",
            DiscoverSearchScope.SelectedSource when selectedSources.Count == 1 =>
                $"Search {selectedSource?.SiteName ?? "selected source"}...",
            DiscoverSearchScope.SelectedSource when selectedSources.Count > 1 =>
                $"Search {selectedSources.Count} selected sources...",
            DiscoverSearchScope.SelectedSource => "Search selected sources...",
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
            _sourcesController.SelectedSources.Count == 1 &&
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
        long searchId = ++_activeSearchId;
        CancellationTokenSource? cts = null;

        try
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            var effectiveScope = scopeOverride ?? _currentScope;
            _searchCts?.Cancel();
            cts = new CancellationTokenSource();
            _searchCts = cts;
            var ct = cts.Token;

            _isShowingJjwxcResults = false;
            _cameFromJjwxcResults = cameFromJjwxc;

            if (!isLoadMore)
            {
                _currentPage = 1;
                _currentQuery = query;
                _hasMore = false;
                _loadedMirrorPairs.Clear();
                _currentFailedItems.Clear();
                _pendingHeaderItem = null;
                _pendingSourceItems.Clear();
                _pendingItemsBySource.Clear();
                _activeLoadMoreItem = null;
                _displayedItems.Reset(Array.Empty<SearchDisplayItem>());
                _progressTrackers.Clear();
                _page.UiSearchProgressList.Children.Clear();
                _page.UiJjwxcBackBanner.IsVisible = false;
            }

            var sourcesToSearch = ResolveSourcesToSearch(effectiveScope, excludeJjwxc: cameFromJjwxc);
            if (sourcesToSearch.Count == 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (ct.IsCancellationRequested || searchId != _activeSearchId) return;
                    _page.UiDiscoverSourceScrollView.IsVisible = false;
                    _page.UiSearchResultsView.IsVisible = false;
                    _page.UiSearchProgressScrollView.IsVisible = true;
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

            string? cacheKeySources = effectiveScope == DiscoverSearchScope.SelectedSource
                ? string.Join("|", sourcesToSearch.Select(s => s.SiteName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                : null;
            var cacheKey = new GlobalSearchService.SearchCacheKey(
                query.Trim().ToLowerInvariant(),
                effectiveScope,
                cacheKeySources,
                _currentPage);

            List<SourceSearchResult> results;
            List<(NovelEntry Novel, IBrowsableAdapter Source)> merged;
            bool cacheHit = false;
            bool isSingleSelectedSource = effectiveScope == DiscoverSearchScope.SelectedSource && sourcesToSearch.Count == 1;
            bool useStreaming = !isLoadMore && sourcesToSearch.Count > 1;

            if (_searchService.TryGetCached(cacheKey, out var cached) && cached != null)
            {
                results = cached.SourceResults;
                merged = cached.MergedResults;
                cacheHit = true;
            }
            else if (useStreaming)
            {
                // Show results view immediately with all sources queued/searching at the bottom;
                // as each source returns novels, merge & render them at the top without waiting for slower sources.
                _pendingHeaderItem = new SearchPendingHeaderItem(sourcesToSearch.Count, sourcesToSearch.Count);
                foreach (var source in sourcesToSearch)
                {
                    var pendingItem = new SearchPendingSourceItem(
                        source,
                        source.RequiresCfBypass ? "Queued" : "Searching...",
                        isSearching: !source.RequiresCfBypass);
                    _pendingSourceItems.Add(pendingItem);
                    _pendingItemsBySource[source] = pendingItem;
                }

                var initialItems = new List<SearchDisplayItem>(_pendingSourceItems.Count + 1) { _pendingHeaderItem };
                initialItems.AddRange(_pendingSourceItems);
                _displayedItems.Reset(initialItems);

                _page.UiDiscoverSourceScrollView.IsVisible = false;
                _page.UiSearchProgressScrollView.IsVisible = false;
                _page.UiSearchProgressSpinner.IsRunning = false;
                _page.UiSearchResultsView.IsVisible = true;
                _page.UiSearchResultsLabel.Text = $"Searching 0/{sourcesToSearch.Count} sources...";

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

                var completedResults = new List<SourceSearchResult>(sourcesToSearch.Count);
                bool hasShownFirstNovels = false;
                bool refreshScheduled = false;
                bool novelsDirty = false;

                void ApplyStreamingNovelRows()
                {
                    var partialMerged = GlobalSearchService.MergeAndRankResults(completedResults, query);
                    _loadedMirrorPairs.Clear();
                    _loadedMirrorPairs.AddRange(partialMerged);
                    SyncNovelRowsInDisplayItems();

                    if (_pendingSourceItems.Count > 0)
                    {
                        _page.UiSearchResultsLabel.Text =
                            $"Searching {completedResults.Count}/{sourcesToSearch.Count} sources · Found {GlobalSearchService.FormatCount(_loadedMirrorPairs.Count)}";
                    }
                }

                void OnStreamingProgress(IBrowsableAdapter source, string status, bool isSearching, bool isSuccess)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (ct.IsCancellationRequested || searchId != _activeSearchId) return;
                        if (_pendingItemsBySource.TryGetValue(source, out var pending))
                        {
                            pending.Status = status;
                            pending.IsSearching = isSearching;
                        }
                    });
                }

                void OnStreamingSourceCompleted(SourceSearchResult sr)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (ct.IsCancellationRequested || searchId != _activeSearchId) return;

                        completedResults.Add(sr);
                        if (_pendingItemsBySource.TryGetValue(sr.Source, out var pending))
                        {
                            _pendingItemsBySource.Remove(sr.Source);
                            _pendingSourceItems.Remove(pending);
                            _displayedItems.Remove(pending);
                        }

                        if (_pendingHeaderItem != null)
                            _pendingHeaderItem.RemainingCount = _pendingSourceItems.Count;

                        if (!sr.IsSuccess)
                        {
                            var failedItem = new SearchFailedSourceItem(sr.Source, sr.ErrorMessage, query);
                            _currentFailedItems.Add(failedItem);
                            _displayedItems.Add(failedItem);
                        }

                        bool gotNovels = sr.IsSuccess && sr.Results.Novels.Count > 0;
                        if (gotNovels)
                            novelsDirty = true;

                        if (_pendingSourceItems.Count > 0)
                        {
                            int foundCount = completedResults
                                .Where(r => r.IsSuccess)
                                .Sum(r => r.Results.Novels.Count);
                            _page.UiSearchResultsLabel.Text =
                                $"Searching {completedResults.Count}/{sourcesToSearch.Count} sources · Found {GlobalSearchService.FormatCount(foundCount)}";
                        }

                        if (gotNovels && !hasShownFirstNovels)
                        {
                            hasShownFirstNovels = true;
                            novelsDirty = false;
                            ApplyStreamingNovelRows();
                        }
                        else if (novelsDirty && !refreshScheduled)
                        {
                            refreshScheduled = true;
                            ScheduleStreamingFlush(
                                searchId,
                                ct,
                                shouldFlush: () =>
                                {
                                    refreshScheduled = false;
                                    return novelsDirty;
                                },
                                flushAction: () =>
                                {
                                    novelsDirty = false;
                                    ApplyStreamingNovelRows();
                                });
                        }
                    });
                }

                results = await _searchService.ExecuteSearchAsync(
                    sourcesToSearch, query, _currentPage, OnStreamingProgress, ct, OnStreamingSourceCompleted);
                merged = new List<(NovelEntry, IBrowsableAdapter)>();
            }
            else
            {
                if (!isLoadMore)
                {
                    foreach (var source in sourcesToSearch)
                        _page.UiSearchProgressList.Children.Add(BuildProgressRow(source));

                    _page.UiDiscoverSourceScrollView.IsVisible = false;
                    _page.UiSearchResultsView.IsVisible = false;
                    _page.UiSearchProgressScrollView.IsVisible = true;
                    _page.UiSearchProgressSpinner.IsRunning = true;
                    _page.UiSearchProgressHeader.Text = cameFromJjwxc
                        ? $"Searching sources for \"{query}\"..."
                        : "Searching sources...";
                }

                results = await _searchService.ExecuteSearchAsync(
                    sourcesToSearch, query, _currentPage, UpdateProgress, ct);
                merged = new List<(NovelEntry, IBrowsableAdapter)>();
            }

            var successful = results.Where(r => r.IsSuccess).ToList();
            var failed = results.Where(r => !r.IsSuccess).ToList();

            if (!cacheHit)
            {
                if (isSingleSelectedSource)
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

            if (isSingleSelectedSource)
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
                if (ct.IsCancellationRequested || searchId != _activeSearchId) return;

                if (!isLoadMore)
                {
                    _loadedMirrorPairs.Clear();
                    if (isSingleSelectedSource)
                    {
                        var sourceName = sourcesToSearch[0].SiteName;
                        _page.UiSearchResultsLabel.Text = merged.Count == 0 && failed.Count == 0
                            ? $"No results for \"{query}\" on {sourceName}"
                            : $"Found {GlobalSearchService.FormatCount(merged.Count)} from {sourceName}";
                    }
                    else if (effectiveScope == DiscoverSearchScope.SelectedSource)
                    {
                        _page.UiSearchResultsLabel.Text =
                            $"Searched {sourcesToSearch.Count} selected sources · Found {GlobalSearchService.FormatCount(merged.Count)}";
                    }
                    else
                    {
                        int searchedCount = sourcesToSearch.Count;
                        _page.UiSearchResultsLabel.Text =
                            $"Searched {searchedCount} source{(searchedCount == 1 ? "" : "s")} · Found {GlobalSearchService.FormatCount(merged.Count)}";
                    }
                }

                _loadedMirrorPairs.AddRange(merged);
                _activeLoadMoreItem = _hasMore ? new SearchLoadMoreItem("Load more", isJjwxc: false) : null;

                if (useStreaming && !cacheHit)
                {
                    // Finish streaming cleanly in-place without resetting the already-rendered novel rows.
                    _pendingSourceItems.Clear();
                    _pendingItemsBySource.Clear();
                    if (_pendingHeaderItem != null)
                    {
                        _displayedItems.Remove(_pendingHeaderItem);
                        _pendingHeaderItem = null;
                    }
                    for (int i = _displayedItems.Count - 1; i >= 0; i--)
                    {
                        if (_displayedItems[i] is SearchPendingSourceItem)
                            _displayedItems.RemoveAt(i);
                    }

                    SyncNovelRowsInDisplayItems();

                    if (_currentFailedItems.Count != failed.Count)
                    {
                        _currentFailedItems.Clear();
                        for (int i = _displayedItems.Count - 1; i >= 0; i--)
                        {
                            if (_displayedItems[i] is SearchFailedSourceItem)
                                _displayedItems.RemoveAt(i);
                        }
                        foreach (var fail in failed)
                        {
                            var failedItem = new SearchFailedSourceItem(fail.Source, fail.ErrorMessage, query);
                            _currentFailedItems.Add(failedItem);
                            _displayedItems.Add(failedItem);
                        }
                    }

                    if (_activeLoadMoreItem != null)
                        _displayedItems.Add(_activeLoadMoreItem);
                }
                else
                {
                    _currentFailedItems.Clear();
                    foreach (var fail in failed)
                        _currentFailedItems.Add(new SearchFailedSourceItem(fail.Source, fail.ErrorMessage, query));

                    if (isLoadMore)
                        AppendSourceSearchDisplayItems(merged);
                    else
                        RebuildSourceSearchDisplayItems();
                }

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
                _progressTrackers.Clear();
                _page.UiSearchProgressList.Children.Clear();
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
                if (searchId != _activeSearchId) return;
                _page.UiSearchProgressSpinner.IsRunning = false;
                _page.UiSearchProgressHeader.Text = "Search failed";
                await _page.DisplayAlertAsync("Search Error", $"An error occurred during search:\n{ex.Message}", "OK");
            });
        }
        finally
        {
            if (cts != null)
            {
                if (ReferenceEquals(_searchCts, cts))
                    _searchCts = null;
                cts.Dispose();
            }
        }
    }

    private async void ScheduleStreamingFlush(
        long searchId,
        CancellationToken ct,
        Func<bool> shouldFlush,
        Action flushAction)
    {
        try
        {
            await Task.Delay(120, ct);
            if (ct.IsCancellationRequested || searchId != _activeSearchId) return;
            if (shouldFlush())
                flushAction();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunJjwxcZhugongSearchAsync(string query, bool isLoadMore = false)
    {
        long searchId = ++_activeSearchId;
        CancellationTokenSource? cts = null;

        try
        {
            if (string.IsNullOrWhiteSpace(query)) return;

            _searchCts?.Cancel();
            cts = new CancellationTokenSource();
            _searchCts = cts;
            var ct = cts.Token;

            _pendingHeaderItem = null;
            _pendingSourceItems.Clear();
            _pendingItemsBySource.Clear();
            _cameFromJjwxcResults = false;
            _page.UiJjwxcBackBanner.IsVisible = false;

            if (!isLoadMore)
            {
                _jjwxcPage = 1;
                _jjwxcQuery = query;
                _jjwxcHasMore = false;
                _jjwxcNovels.Clear();
                _jjwxcCardItems.Clear();
                _jjwxcHintItem = null;
                _activeLoadMoreItem = null;
                _displayedItems.Reset(Array.Empty<SearchDisplayItem>());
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
                if (ct.IsCancellationRequested || searchId != _activeSearchId) return;

                if (!isLoadMore)
                    _jjwxcNovels.Clear();

                _jjwxcNovels.AddRange(listing.Novels);
                RenderJjwxcResults(isLoadMore, listing.Novels);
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
                if (searchId != _activeSearchId) return;
                _page.UiSearchProgressSpinner.IsRunning = false;
                _page.UiSearchProgressHeader.Text = "JJWXC search failed";
                await _page.DisplayAlertAsync("JJWXC Search Error", $"Could not search JJWXC 主攻:\n{ex.Message}", "OK");
            });
        }
        finally
        {
            if (cts != null)
            {
                if (ReferenceEquals(_searchCts, cts))
                    _searchCts = null;
                cts.Dispose();
            }
        }
    }

    private void RenderJjwxcResults(bool isLoadMore = false, IReadOnlyList<NovelEntry>? newlyAdded = null)
    {
        _isShowingJjwxcResults = true;
        _page.UiJjwxcBackBanner.IsVisible = false;

        string scopeLabel = GetScopeTargetLabel();
        _page.UiSearchResultsLabel.Text = _jjwxcNovels.Count == 0
            ? $"No JJWXC 主攻 novels found for \"{_jjwxcQuery}\""
            : $"JJWXC 主攻 · {_jjwxcNovels.Count} novel{(_jjwxcNovels.Count == 1 ? "" : "s")} for \"{_jjwxcQuery}\"";

        if (!isLoadMore || _jjwxcHintItem == null)
        {
            _jjwxcCardItems.Clear();
            _jjwxcHintItem = null;
            _activeLoadMoreItem = null;

            var items = new List<SearchDisplayItem>(_jjwxcNovels.Count + 2);
            if (_jjwxcNovels.Count > 0)
            {
                _jjwxcHintItem = new SearchJjwxcHintItem(
                    $"Tap a novel below to search in {scopeLabel} (change scope chips above anytime).");
                items.Add(_jjwxcHintItem);

                foreach (var novel in _jjwxcNovels)
                {
                    var cardItem = new SearchJjwxcCardItem(
                        novel,
                        JjwxcBrowse.ExtractMirrorSearchTitle(novel.Title),
                        scopeLabel);
                    _jjwxcCardItems.Add(cardItem);
                    items.Add(cardItem);
                }

                if (_jjwxcHasMore)
                {
                    _activeLoadMoreItem = new SearchLoadMoreItem("Load more from JJWXC 主攻", isJjwxc: true);
                    items.Add(_activeLoadMoreItem);
                }
            }

            _displayedItems.Reset(items);
        }
        else
        {
            while (_displayedItems.Count > 0 && _displayedItems[^1] is SearchLoadMoreItem)
                _displayedItems.RemoveAt(_displayedItems.Count - 1);

            var tail = new List<SearchDisplayItem>((newlyAdded?.Count ?? 0) + 1);
            if (newlyAdded != null)
            {
                foreach (var novel in newlyAdded)
                {
                    var cardItem = new SearchJjwxcCardItem(
                        novel,
                        JjwxcBrowse.ExtractMirrorSearchTitle(novel.Title),
                        scopeLabel);
                    _jjwxcCardItems.Add(cardItem);
                    tail.Add(cardItem);
                }
            }

            _activeLoadMoreItem = _jjwxcHasMore
                ? new SearchLoadMoreItem("Load more from JJWXC 主攻", isJjwxc: true)
                : null;
            if (_activeLoadMoreItem != null)
                tail.Add(_activeLoadMoreItem);

            if (tail.Count > 0)
                _displayedItems.AddRange(tail);
        }

        _page.UiSearchProgressScrollView.IsVisible = false;
        _page.UiSearchProgressSpinner.IsRunning = false;
        _progressTrackers.Clear();
        _page.UiSearchProgressList.Children.Clear();
        _page.UiSearchResultsView.IsVisible = true;
    }

    private DiscoverSearchScope GetMirrorTargetScope() =>
        _currentScope == DiscoverSearchScope.SelectedSource &&
        _sourcesController.SelectedSources.All(s => s is JjwxcBrowse)
            ? DiscoverSearchScope.Global
            : _currentScope;

    private string GetScopeTargetLabel() => GetMirrorTargetScope() switch
    {
        DiscoverSearchScope.SelectedSource when _sourcesController.SelectedSources.Count > 1 =>
            $"{_sourcesController.SelectedSources.Count} Selected",
        DiscoverSearchScope.SelectedSource => _sourcesController.SelectedSource?.SiteName ?? "Selected Source",
        DiscoverSearchScope.PinnedSources => "Pinned Only",
        _ => "Global",
    };

    private void RefreshJjwxcScopeLabels()
    {
        string scopeLabel = GetScopeTargetLabel();
        if (_jjwxcHintItem != null)
            _jjwxcHintItem.Text = $"Tap a novel below to search in {scopeLabel} (change scope chips above anytime).";

        foreach (var card in _jjwxcCardItems)
            card.ScopeLabel = scopeLabel;
    }

    private Task SearchMirrorFromJjwxcAsync(string query)
        => ExecuteSourceSearchAsync(query, isLoadMore: false, cameFromJjwxc: true, scopeOverride: GetMirrorTargetScope());

    private List<IBrowsableAdapter> ResolveSourcesToSearch(DiscoverSearchScope scope, bool excludeJjwxc = false)
    {
        if (scope == DiscoverSearchScope.Global)
            return DiscoverService.Sources.Where(s => s is not JjwxcBrowse).ToList();

        if (scope == DiscoverSearchScope.PinnedSources)
        {
            var pins = _sourcesController.LoadPins();
            return DiscoverService.Sources.Where(s => s is not JjwxcBrowse && pins.Contains(s.SiteName)).ToList();
        }

        if (scope == DiscoverSearchScope.SelectedSource)
        {
            return _sourcesController.SelectedSources
                .Where(DiscoverSourcesController.IsSourceEnabled)
                .Where(s => !excludeJjwxc || s is not JjwxcBrowse)
                .ToList();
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

    private async Task RetrySingleSourceItemAsync(SearchFailedSourceItem failedItem)
    {
        if (string.IsNullOrWhiteSpace(failedItem.Query) || failedItem.IsRetrying) return;

        failedItem.IsRetrying = true;
        var result = await _searchService.RetrySingleSourceAsync(failedItem.Source, failedItem.Query);

        MainThread.BeginInvokeOnMainThread(() =>
        {
            int idx = _displayedItems.IndexOf(failedItem);
            if (idx < 0) return;

            if (result.IsSuccess && result.Results.Novels.Count > 0)
            {
                failedItem.IsRetrying = false;
                _currentFailedItems.Remove(failedItem);
                _displayedItems.RemoveAt(idx);

                var retryPairs = result.Results.Novels.Select(n => (n, failedItem.Source)).ToList();
                _loadedMirrorPairs.AddRange(retryPairs);
                SyncNovelRowsInDisplayItems();
            }
            else
            {
                var replacement = new SearchFailedSourceItem(failedItem.Source, result.ErrorMessage, failedItem.Query);
                int failedIdx = _currentFailedItems.IndexOf(failedItem);
                if (failedIdx >= 0)
                    _currentFailedItems[failedIdx] = replacement;
                _displayedItems[idx] = replacement;
            }
        });
    }

    private async Task HandleLoadMoreAsync(SearchLoadMoreItem item)
    {
        if (item.IsLoading) return;
        item.IsLoading = true;

        try
        {
            if (item.IsJjwxc)
            {
                _jjwxcPage++;
                await RunJjwxcZhugongSearchAsync(_jjwxcQuery, isLoadMore: true);
            }
            else
            {
                _currentPage++;
                await ExecuteSourceSearchAsync(
                    _currentQuery,
                    isLoadMore: true,
                    cameFromJjwxc: _cameFromJjwxcResults,
                    scopeOverride: _cameFromJjwxcResults ? GetMirrorTargetScope() : null);
            }
        }
        finally
        {
            item.IsLoading = false;
        }
    }

    private int ComputeSearchGridColumns()
    {
        double width = _pageWidth > 0
            ? _pageWidth
            : DeviceDisplay.Current.MainDisplayInfo.Width / DeviceDisplay.Current.MainDisplayInfo.Density;
        return width >= 600 ? 4 : 3;
    }

    private double ComputeSearchCardWidth(int columns)
    {
        double width = _pageWidth > 0
            ? _pageWidth
            : DeviceDisplay.Current.MainDisplayInfo.Width / DeviceDisplay.Current.MainDisplayInfo.Density;
        _lastRenderedWidth = width;
        const double collectionHorizontalPadding = 32;
        const double columnSpacing = 8;
        return Math.Max(80, (width - collectionHorizontalPadding - Math.Max(0, columns - 1) * columnSpacing) / Math.Max(1, columns));
    }

    private void RebuildSourceSearchDisplayItems()
    {
        int cols = ComputeSearchGridColumns();
        _currentColumns = cols;
        double cardWidth = ComputeSearchCardWidth(cols);

        var rows = BuildSearchResultRows(_loadedMirrorPairs, cols, cardWidth);
        int pendingCount = _pendingSourceItems.Count > 0
            ? _pendingSourceItems.Count + (_pendingHeaderItem != null ? 1 : 0)
            : 0;
        var allItems = new List<SearchDisplayItem>(
            rows.Count + pendingCount + _currentFailedItems.Count + (_activeLoadMoreItem != null ? 1 : 0));
        allItems.AddRange(rows);
        if (_pendingSourceItems.Count > 0)
        {
            if (_pendingHeaderItem != null)
                allItems.Add(_pendingHeaderItem);
            allItems.AddRange(_pendingSourceItems);
        }
        allItems.AddRange(_currentFailedItems);
        if (_activeLoadMoreItem != null)
            allItems.Add(_activeLoadMoreItem);

        _displayedItems.Reset(allItems);
    }

    private void SyncNovelRowsInDisplayItems()
    {
        int cols = ComputeSearchGridColumns();
        _currentColumns = cols;
        double cardWidth = ComputeSearchCardWidth(cols);

        var newRows = BuildSearchResultRows(_loadedMirrorPairs, cols, cardWidth);

        int currentRowCount = 0;
        while (currentRowCount < _displayedItems.Count && _displayedItems[currentRowCount] is SearchResultRowItem)
            currentRowCount++;

        int common = Math.Min(currentRowCount, newRows.Count);
        for (int i = 0; i < common; i++)
        {
            if (_displayedItems[i] is SearchResultRowItem existing && existing.HasSameCards(newRows[i]))
                continue;
            _displayedItems[i] = newRows[i];
        }

        for (int i = common; i < newRows.Count; i++)
            _displayedItems.Insert(i, newRows[i]);

        for (int i = currentRowCount - 1; i >= newRows.Count; i--)
            _displayedItems.RemoveAt(i);
    }

    private void AppendSourceSearchDisplayItems(List<(NovelEntry Novel, IBrowsableAdapter Source)> newlyAdded)
    {
        int cols = ComputeSearchGridColumns();
        _currentColumns = cols;
        double cardWidth = ComputeSearchCardWidth(cols);

        while (_displayedItems.Count > 0 && _displayedItems[^1] is not SearchResultRowItem)
            _displayedItems.RemoveAt(_displayedItems.Count - 1);

        List<(NovelEntry Novel, IBrowsableAdapter Source)> pairsToBuild;
        if (_displayedItems.Count > 0 &&
            _displayedItems[^1] is SearchResultRowItem lastRow &&
            lastRow.Cards.Count < cols)
        {
            _displayedItems.RemoveAt(_displayedItems.Count - 1);
            pairsToBuild = new List<(NovelEntry, IBrowsableAdapter)>(lastRow.Cards.Count + newlyAdded.Count);
            pairsToBuild.AddRange(lastRow.Cards);
            pairsToBuild.AddRange(newlyAdded);
        }
        else
        {
            pairsToBuild = newlyAdded;
        }

        var tail = new List<SearchDisplayItem>();
        if (pairsToBuild.Count > 0)
            tail.AddRange(BuildSearchResultRows(pairsToBuild, cols, cardWidth));

        tail.AddRange(_currentFailedItems);
        if (_activeLoadMoreItem != null)
            tail.Add(_activeLoadMoreItem);

        if (tail.Count > 0)
            _displayedItems.AddRange(tail);
    }

    private static List<SearchResultRowItem> BuildSearchResultRows(
        IReadOnlyList<(NovelEntry Novel, IBrowsableAdapter Source)> pairs,
        int cols,
        double cardWidth)
    {
        int rowCount = (pairs.Count + cols - 1) / cols;
        var rows = new List<SearchResultRowItem>(Math.Max(0, rowCount));
        for (int i = 0; i < pairs.Count; i += cols)
        {
            int count = Math.Min(cols, pairs.Count - i);
            var slice = new (NovelEntry Novel, IBrowsableAdapter Source)[count];
            for (int c = 0; c < count; c++)
                slice[c] = pairs[i + c];
            rows.Add(new SearchResultRowItem(slice, cols, cardWidth));
        }

        return rows;
    }
}
