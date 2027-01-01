using System.Collections.Concurrent;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

public class DiscoverStreamingSearchTests
{
    private sealed class FakeBrowsableAdapter : IBrowsableAdapter
    {
        public string SiteName { get; }
        public string Description => SiteName;
        public string IconGlyph => "\uE80B";
        public bool RequiresCfBypass { get; }

        public FakeBrowsableAdapter(string siteName, bool requiresCfBypass = false)
        {
            SiteName = siteName;
            RequiresCfBypass = requiresCfBypass;
        }

        public string GetRecentUrl(int page = 1) => $"https://example.com/{SiteName}/recent/{page}";
        public string GetPopularUrl(int page = 1) => $"https://example.com/{SiteName}/popular/{page}";
        public string GetSearchUrl(string query, int page = 1) => $"https://example.com/{SiteName}/search?q={query}&p={page}";
        public ListingPage ParseListing(string html, string pageUrl) => new([], false, 1);
    }

    [Fact]
    public async Task SearchSourcesStreamingAsync_EmitsFastSourceBeforeSlowAndCfSourcesFinish()
    {
        var fastSource = new FakeBrowsableAdapter("FastSite");
        var slowSource = new FakeBrowsableAdapter("SlowSite");
        var cfSource = new FakeBrowsableAdapter("CfSite", requiresCfBypass: true);

        var fastArrived = new TaskCompletionSource<SourceSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlow = new TaskCompletionSource<ListingPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCf = new TaskCompletionSource<ListingPage>(TaskCreationOptions.RunContinuationsAsynchronously);

        var completedOrder = new ConcurrentQueue<string>();

        var searchTask = DiscoverService.SearchSourcesStreamingAsync(
            [fastSource, slowSource, cfSource],
            "test-novel",
            page: 1,
            searchFunc: async (source, query, p, ct) =>
            {
                if (ReferenceEquals(source, fastSource))
                {
                    return new ListingPage(
                        [new NovelEntry("Test Novel", "Author A", "https://fast/1", null, null, null)],
                        false,
                        p);
                }

                if (ReferenceEquals(source, slowSource))
                    return await releaseSlow.Task.WaitAsync(ct);

                return await releaseCf.Task.WaitAsync(ct);
            },
            onSourceCompleted: sr =>
            {
                completedOrder.Enqueue(sr.Source.SiteName);
                if (ReferenceEquals(sr.Source, fastSource))
                    fastArrived.TrySetResult(sr);
            });

        // Fast source must complete while slow and CF sources are still pending.
        var fastResult = await fastArrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fastResult.IsSuccess);
        Assert.Single(fastResult.Results.Novels);
        Assert.False(searchTask.IsCompleted);

        releaseCf.SetResult(new ListingPage(
            [new NovelEntry("CF Novel", "Author B", "https://cf/1", null, null, null)],
            false,
            1));
        releaseSlow.SetResult(new ListingPage([], false, 1));

        var allResults = await searchTask;
        Assert.Equal(3, allResults.Count);
        Assert.Equal(3, completedOrder.Count);
        Assert.True(completedOrder.TryDequeue(out var first));
        Assert.Equal("FastSite", first);
    }

    [Fact]
    public async Task SearchSourcesStreamingAsync_RunsCfSourcesSequentially_WhileEmittingEachCompletion()
    {
        var cf1 = new FakeBrowsableAdapter("CfOne", requiresCfBypass: true);
        var cf2 = new FakeBrowsableAdapter("CfTwo", requiresCfBypass: true);

        int activeCf = 0;
        int maxConcurrentCf = 0;
        var cf1Completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCf2 = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var task = DiscoverService.SearchSourcesStreamingAsync(
            [cf1, cf2],
            "query",
            page: 1,
            searchFunc: async (source, _, p, ct) =>
            {
                int current = Interlocked.Increment(ref activeCf);
                maxConcurrentCf = Math.Max(maxConcurrentCf, current);
                try
                {
                    if (ReferenceEquals(source, cf2))
                        await releaseCf2.Task.WaitAsync(ct);

                    return new ListingPage(
                        [new NovelEntry($"{source.SiteName} Book", null, $"https://{source.SiteName}/1", null, null, null)],
                        false,
                        p);
                }
                finally
                {
                    Interlocked.Decrement(ref activeCf);
                }
            },
            onSourceCompleted: sr =>
            {
                if (ReferenceEquals(sr.Source, cf1))
                    cf1Completed.TrySetResult(true);
            });

        // CfOne must emit completion even while CfTwo hasn't finished yet.
        await cf1Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(task.IsCompleted);

        releaseCf2.SetResult(true);
        var results = await task;

        Assert.Equal(1, maxConcurrentCf);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.True(r.IsSuccess));
    }

    [Fact]
    public async Task SearchSourcesStreamingAsync_RecordsPerSourceFailure_WithoutAbortingOthers()
    {
        var okSource = new FakeBrowsableAdapter("OkSite");
        var badSource = new FakeBrowsableAdapter("BadSite");

        var completed = new ConcurrentBag<SourceSearchResult>();
        var results = await DiscoverService.SearchSourcesStreamingAsync(
            [okSource, badSource],
            "novel",
            page: 1,
            searchFunc: (source, _, p, _) =>
            {
                if (ReferenceEquals(source, badSource))
                    throw new HttpRequestException("503 Service Unavailable");

                return Task.FromResult(new ListingPage(
                    [new NovelEntry("Novel", null, "https://ok/1", null, null, null)],
                    false,
                    p));
            },
            onSourceCompleted: sr => completed.Add(sr));

        Assert.Equal(2, results.Count);
        Assert.Equal(2, completed.Count);

        var ok = Assert.Single(results, r => r.Source == okSource);
        Assert.True(ok.IsSuccess);
        Assert.Single(ok.Results.Novels);

        var bad = Assert.Single(results, r => r.Source == badSource);
        Assert.False(bad.IsSuccess);
        Assert.Contains("503", bad.ErrorMessage);
    }

    [Fact]
    public void MergeAndRankResults_RanksRelevanceTiersAndInterleavesSources()
    {
        var s1 = new FakeBrowsableAdapter("Site1");
        var s2 = new FakeBrowsableAdapter("Site2");

        var r1 = new SourceSearchResult(
            s1,
            new ListingPage(
                [
                    new NovelEntry("Dragon", null, "https://s1/exact", null, null, null),
                    new NovelEntry("Other Story", "DragonAuthor", "https://s1/author", null, null, null),
                    new NovelEntry("Dragon Rising", null, "https://s1/starts", null, null, null),
                ],
                false,
                1),
            true,
            null);

        var r2 = new SourceSearchResult(
            s2,
            new ListingPage(
                [
                    new NovelEntry("Dragon Quest", null, "https://s2/starts", null, null, null),
                    new NovelEntry("Big Dragon Tale", null, "https://s2/contains", null, null, null),
                ],
                false,
                1),
            true,
            null);

        var merged = DiscoverService.MergeAndRankResults([r1, r2], "Dragon");

        Assert.Equal(
            [
                "Dragon",          // 100 exact
                "Dragon Rising",   // 80 starts-with (Site1)
                "Dragon Quest",    // 80 starts-with (Site2)
                "Big Dragon Tale", // 60 contains
                "Other Story",     // 40 author
            ],
            merged.Select(m => m.Novel.Title).ToArray());
    }

    [Fact]
    public void GroupSourcesForBrowse_SeparatesBrowsePinnedPreTranslatedAndRawChinese()
    {
        var groups = DiscoverService.GroupSourcesForBrowse(
            DiscoverService.Sources,
            pinnedSiteNames: ["wtr-lab.com", "69shuba.com"]);

        Assert.Equal(
            ["BROWSE", "PINNED", "PRE-TRANSLATED (ENGLISH)", "CHINESE SOURCES (RAW)"],
            groups.Select(g => g.Header).ToArray());

        Assert.Single(groups[0].Sources);
        Assert.IsType<JjwxcBrowse>(groups[0].Sources[0]);

        Assert.Equal(["wtr-lab.com", "69shuba.com"], groups[1].Sources.Select(s => s.SiteName).ToArray());

        Assert.Equal(
            ["arcis.fun", "mtl-novel.com", "mtlverse.com", "noveldex.io"],
            groups[2].Sources.Select(s => s.SiteName).ToArray());

        Assert.DoesNotContain(groups[3].Sources, s => DiscoverService.IsPreTranslatedSource(s));
        Assert.DoesNotContain(groups[3].Sources, s => s is JjwxcBrowse);
        Assert.DoesNotContain(groups[3].Sources, s => s.SiteName == "69shuba.com");
    }

    [Fact]
    public void GroupSourcesByLanguage_PlacesAllFivePreTranslatedSourcesUnderPreTranslatedHeader()
    {
        var groups = DiscoverService.GroupSourcesByLanguage(DiscoverService.Sources);

        Assert.Equal(
            ["BROWSE", "PRE-TRANSLATED (ENGLISH)", "CHINESE SOURCES (RAW)"],
            groups.Select(g => g.Header).ToArray());

        Assert.Equal(
            ["arcis.fun", "mtl-novel.com", "mtlverse.com", "noveldex.io", "wtr-lab.com"],
            groups[1].Sources.Select(s => s.SiteName).ToArray());
    }
}
