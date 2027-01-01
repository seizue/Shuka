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

    public Task<List<SourceSearchResult>> ExecuteSearchAsync(
        IReadOnlyList<IBrowsableAdapter> sourcesToSearch,
        string query,
        int page,
        Action<IBrowsableAdapter, string, bool, bool> onProgress,
        CancellationToken ct,
        Action<SourceSearchResult>? onSourceCompleted = null)
        => _discoverService.SearchSourcesStreamingAsync(
            sourcesToSearch,
            query,
            page,
            onProgress,
            onSourceCompleted,
            ct: ct);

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
        => DiscoverService.ApplySearchPostFilter(source, page, query);

    public static List<(NovelEntry Novel, IBrowsableAdapter Source)> MergeAndRankResults(
        List<SourceSearchResult> sourceResults, string query)
        => DiscoverService.MergeAndRankResults(sourceResults, query);

    public static string FormatCount(int count)
        => DiscoverService.FormatResultCount(count);
}
