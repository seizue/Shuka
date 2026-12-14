using System.Collections.Concurrent;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Services;

public enum DiscoverSearchScope
{
    Global,
    SelectedSource,
    PinnedSources
}

/// <summary>
/// Executes multi-source Discover searches, caches results with a 5-minute TTL,
/// and interleaves/ranks merged results across sources.
/// </summary>
public sealed class GlobalSearchService
{
    public record SearchCacheKey(
        string Query,
        DiscoverSearchScope Scope,
        string? SelectedSourceSiteName,
        int Page);

    public record SearchCacheValue(
        List<SourceSearchResult> SourceResults,
        List<(NovelEntry Novel, IBrowsableAdapter Source)> MergedResults,
        DateTime Timestamp);

    private static readonly ConcurrentDictionary<SearchCacheKey, SearchCacheValue> _searchCache = new();
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    private readonly DiscoverService _discoverService;

    public GlobalSearchService(DiscoverService discoverService)
        => _discoverService = discoverService;

    public bool TryGetCached(SearchCacheKey key, out SearchCacheValue? value)
    {
        if (_searchCache.TryGetValue(key, out var cached) &&
            cached != null &&
            DateTime.UtcNow - cached.Timestamp < CacheDuration)
        {
            value = cached;
            return true;
        }
        value = null;
        return false;
    }

    public void CacheResults(
        SearchCacheKey key,
        List<SourceSearchResult> sourceResults,
        List<(NovelEntry Novel, IBrowsableAdapter Source)> mergedResults)
    {
        var now = DateTime.UtcNow;

        // Enumerating a ConcurrentDictionary is safe; evict expired entries, then publish.
        foreach (var kvp in _searchCache)
            if (now - kvp.Value.Timestamp > CacheDuration)
                _searchCache.TryRemove(kvp.Key, out _);

        _searchCache[key] = new SearchCacheValue(sourceResults, mergedResults, now);
    }

    public async Task<List<SourceSearchResult>> ExecuteSearchAsync(
        IReadOnlyList<IBrowsableAdapter> sourcesToSearch,
        string query,
        int page,
        Action<IBrowsableAdapter, string, bool, bool> onProgress,
        CancellationToken ct)
    {
        var results = new List<SourceSearchResult>();
        var cfSources = sourcesToSearch.Where(s => s.RequiresCfBypass).ToList();
        var normalSources = sourcesToSearch.Where(s => !s.RequiresCfBypass).ToList();

        var fetchTasks = normalSources.Select(async source =>
        {
            onProgress(source, "Searching...", true, false);
            try
            {
                var resultsPage = await _discoverService.SearchAsync(source, query, page, ct: ct);
                resultsPage = ApplyShukuPostFilter(source, resultsPage, query);
                onProgress(source, FormatCount(resultsPage.Novels.Count), false, true);
                return new SourceSearchResult(source, resultsPage, true, null);
            }
            catch (Exception ex)
            {
                onProgress(source, "Failed", false, false);
                return new SourceSearchResult(source, new ListingPage(new List<NovelEntry>(), false, page), false, ex.Message);
            }
        }).ToList();

        results.AddRange(await Task.WhenAll(fetchTasks));

        for (int i = 0; i < cfSources.Count; i++)
        {
            var source = cfSources[i];
            onProgress(source, "Searching...", true, false);
            SourceSearchResult? sourceResult = null;

            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    if (attempt > 1) await Task.Delay(1000, ct);
                    var resultsPage = await _discoverService.SearchAsync(source, query, page, ct: ct);
                    onProgress(source, FormatCount(resultsPage.Novels.Count), false, true);
                    sourceResult = new SourceSearchResult(source, resultsPage, true, null);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (attempt == 2)
                    {
                        onProgress(source, "Failed", false, false);
                        sourceResult = new SourceSearchResult(source, new ListingPage(new List<NovelEntry>(), false, page), false, ex.Message);
                    }
                }
            }

            if (sourceResult != null)
                results.Add(sourceResult);

            if (i < cfSources.Count - 1)
                await Task.Delay(500, ct);
        }

        return results;
    }

    public async Task<SourceSearchResult> RetrySingleSourceAsync(IBrowsableAdapter source, string query)
    {
        var result = await _discoverService.SearchSourceWithStatusAsync(source, query);
        if (result.IsSuccess && source is ShukuBrowse)
        {
            var filtered = ApplyShukuPostFilter(source, result.Results, query);
            return new SourceSearchResult(source, filtered, true, null);
        }
        return result;
    }

    public static ListingPage ApplyShukuPostFilter(IBrowsableAdapter source, ListingPage page, string query)
    {
        if (source is not ShukuBrowse)
            return page;

        var filtered = page.Novels.Where(n =>
            (n.Title != null && n.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
            (n.Author != null && n.Author.Contains(query, StringComparison.OrdinalIgnoreCase))
        ).ToList();

        return new ListingPage(filtered, page.HasNextPage, page.CurrentPage);
    }

    public static List<(NovelEntry Novel, IBrowsableAdapter Source)> MergeAndRankResults(
        List<SourceSearchResult> sourceResults, string query)
    {
        var allItems = new List<(NovelEntry Novel, IBrowsableAdapter Source)>();
        foreach (var sr in sourceResults)
        {
            if (sr != null && sr.IsSuccess && sr.Results?.Novels != null)
            {
                foreach (var novel in sr.Results.Novels)
                    allItems.Add((novel, sr.Source));
            }
        }

        var groups = allItems
            .GroupBy(item => GetRelevanceScore(item.Novel, query))
            .OrderByDescending(g => g.Key);

        var mergedList = new List<(NovelEntry Novel, IBrowsableAdapter Source)>();
        foreach (var group in groups)
        {
            var sourceGroups = group
                .GroupBy(item => item.Source.SiteName)
                .Select(g => g.ToList())
                .ToList();

            bool itemsRemaining = true;
            int index = 0;
            while (itemsRemaining)
            {
                itemsRemaining = false;
                foreach (var sg in sourceGroups)
                {
                    if (index < sg.Count)
                    {
                        mergedList.Add(sg[index]);
                        itemsRemaining = true;
                    }
                }
                index++;
            }
        }

        return mergedList;
    }

    private static int GetRelevanceScore(NovelEntry novel, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;

        string title = novel.Title ?? "";
        string author = novel.Author ?? "";
        string desc = novel.Description ?? "";

        if (title.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (title.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 80;
        if (title.Contains(query, StringComparison.OrdinalIgnoreCase)) return 60;
        if (author.Contains(query, StringComparison.OrdinalIgnoreCase)) return 40;
        if (desc.Contains(query, StringComparison.OrdinalIgnoreCase)) return 20;
        return 10;
    }

    public static string FormatCount(int count)
        => $"{count} result{(count == 1 ? "" : "s")}";
}
