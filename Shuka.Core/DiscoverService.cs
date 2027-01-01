using Shuka.Core.Adapters;

namespace Shuka.Core;

/// <summary>
/// Provides browsable novel sources for the Discover tab.
/// </summary>
public class DiscoverService : IDisposable
{
    private readonly HttpFetcher _fetcher;

    public static readonly IReadOnlyList<IBrowsableAdapter> Sources =
    [
        new ZhenhunBrowse(),
        new QuanbenBrowse(),
        new CzBooksBrowse(),   // opens in WebView — CF blocks HTTP but browser works fine
        new ShubaBrowse(),
        new DmxsBrowse(),
        new ShukuBrowse(),
        // new SituuBrowse(),  // Hidden: situu.cc is temporarily down
        new YamiboBrowse(),
        new NoveldexBrowse(),  // English web novels — JS-rendered, uses WebView
        new ShubaowBrowse(),
        new Sto9Browse(),
        new IshukuBrowse(),
        new FushuwBrowse(),
        new JpxsBrowse(),
        new UukanshuBrowse(),
        new DanmeiBrowse(),
        new XbanxiaBrowse(),
        new ArcisBrowse(),
        new WtrLabBrowse(),
        new MtlverseBrowse(),
        new BiqugeTwBrowse(),
        new JjwxcBrowse(),
        new MtlNovelBrowse(),
    ];

    public DiscoverService(ICloudflareBypass? cfBypass = null)
    {
        _fetcher = new HttpFetcher(cfBypass);
    }

    public static bool IsPreTranslatedSource(IBrowsableAdapter source)
        => source != null && BookService.IsEnglishOnlySource(source.SiteName);

    /// <summary>
    /// Groups browsable sources into UI sections for the Discover tab:
    /// <c>BROWSE</c> (JJWXC), <c>PINNED</c> (in pin order),
    /// <c>PRE-TRANSLATED (ENGLISH)</c>, and <c>CHINESE SOURCES (RAW)</c>.
    /// </summary>
    public static IReadOnlyList<(string Header, IReadOnlyList<IBrowsableAdapter> Sources)> GroupSourcesForBrowse(
        IEnumerable<IBrowsableAdapter> sources,
        IReadOnlyList<string>? pinnedSiteNames = null)
    {
        var all = sources.ToList();
        var pinOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (pinnedSiteNames != null)
        {
            for (int i = 0; i < pinnedSiteNames.Count; i++)
                pinOrder.TryAdd(pinnedSiteNames[i], i);
        }

        var browse = new List<IBrowsableAdapter>();
        var pinned = new List<IBrowsableAdapter>();
        var preTranslated = new List<IBrowsableAdapter>();
        var rawChinese = new List<IBrowsableAdapter>();

        foreach (var source in all)
        {
            if (source is JjwxcBrowse)
                browse.Add(source);
            else if (pinOrder.ContainsKey(source.SiteName))
                pinned.Add(source);
            else if (IsPreTranslatedSource(source))
                preTranslated.Add(source);
            else
                rawChinese.Add(source);
        }

        pinned.Sort((a, b) =>
        {
            int cmp = pinOrder[a.SiteName].CompareTo(pinOrder[b.SiteName]);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.SiteName, b.SiteName);
        });
        preTranslated.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.SiteName, b.SiteName));
        rawChinese.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.SiteName, b.SiteName));

        var groups = new List<(string Header, IReadOnlyList<IBrowsableAdapter> Sources)>(4);
        if (browse.Count > 0) groups.Add(("BROWSE", browse));
        if (pinned.Count > 0) groups.Add(("PINNED", pinned));
        if (preTranslated.Count > 0) groups.Add(("PRE-TRANSLATED (ENGLISH)", preTranslated));
        if (rawChinese.Count > 0) groups.Add(("CHINESE SOURCES (RAW)", rawChinese));
        return groups;
    }

    /// <summary>
    /// Groups browsable sources by language/role for source-selection sheets:
    /// <c>BROWSE</c>, <c>PRE-TRANSLATED (ENGLISH)</c>, and <c>CHINESE SOURCES (RAW)</c>.
    /// </summary>
    public static IReadOnlyList<(string Header, IReadOnlyList<IBrowsableAdapter> Sources)> GroupSourcesByLanguage(
        IEnumerable<IBrowsableAdapter> sources)
        => GroupSourcesForBrowse(sources, pinnedSiteNames: null);

    public void Dispose() => _fetcher.Dispose();

    public async Task<ListingPage> GetRecentAsync(
        IBrowsableAdapter source, int page = 1,
        Action<string>? log = null, CancellationToken ct = default)
    {
        string url = source.GetRecentUrl(page);
        string html = await _fetcher.Fetch(url, log: log, ct: ct, forceBypass: source.RequiresCfBypass);
        return source.ParseListing(html, url);
    }

    public async Task<ListingPage> GetPopularAsync(
        IBrowsableAdapter source, int page = 1,
        Action<string>? log = null, CancellationToken ct = default)
    {
        string url = source.GetPopularUrl(page);
        string html = await _fetcher.Fetch(url, log: log, ct: ct, forceBypass: source.RequiresCfBypass);
        return source.ParseListing(html, url);
    }

    public async Task<ListingPage> FetchPageAsync(
        IBrowsableAdapter source, string url,
        Action<string>? log = null, CancellationToken ct = default)
    {
        string html = await _fetcher.Fetch(url, log: log, ct: ct, forceBypass: source.RequiresCfBypass);
        return source.ParseListing(html, url);
    }

    public async Task<ListingPage> SearchAsync(
        IBrowsableAdapter source, string query, int page = 1,
        Action<string>? log = null, CancellationToken ct = default)
    {
        string url = source.GetSearchUrl(query, page);
        var postInfo = source.GetSearchPostBody(query, page);

        string html;
        if (postInfo.HasValue)
        {
            try
            {
                html = string.Equals(postInfo.Value.charset, "application/json", StringComparison.OrdinalIgnoreCase)
                    ? await _fetcher.FetchPostAsync(url, postInfo.Value.postBody, "application/json", log: log, ct: ct)
                    : await _fetcher.FetchPost(url, postInfo.Value.postBody, postInfo.Value.charset, log: log, ct: ct);
            }
            catch (CloudflareExpiredException)
            {
                // Fall back to GET search URL via CF bypass (WebView) when POST hits Cloudflare
                html = await _fetcher.Fetch(url, log: log, ct: ct, forceBypass: true);
            }
        }
        else
        {
            html = await _fetcher.Fetch(url, log: log, ct: ct, forceBypass: source.RequiresCfBypass);
        }

        return source.ParseListing(html, url);
    }

    /// <summary>
    /// Searches all sources in parallel and returns results grouped by source.
    /// Sources that fail are silently skipped.
    /// </summary>
    public async Task<List<(IBrowsableAdapter Source, ListingPage Results)>> SearchAllAsync(
        string query, Action<string>? log = null, CancellationToken ct = default)
    {
        var results = await SearchAllWithStatusAsync(query, log, ct);
        return results
            .Where(r => r.IsSuccess && r.Results.Novels.Count > 0)
            .Select(r => (r.Source, r.Results))
            .ToList();
    }

    /// <summary>
    /// Searches all sources and includes per-source failure status.
    /// Non-CF sources are searched in parallel; CF-protected sources are searched
    /// sequentially to avoid WebView contention and improve success rate.
    /// </summary>
    public Task<List<SourceSearchResult>> SearchAllWithStatusAsync(
        string query, Action<string>? log = null, CancellationToken ct = default)
        => SearchSourcesStreamingAsync(Sources, query, page: 1, log: log, ct: ct);

    /// <summary>
    /// Searches <paramref name="sourcesToSearch"/>, invoking <paramref name="onSourceCompleted"/>
    /// as each individual source finishes rather than waiting for all sources to complete.
    /// Non-CF sources run in parallel; CF-protected sources run sequentially (concurrently
    /// with the non-CF batch) to avoid WebView contention.
    /// </summary>
    public Task<List<SourceSearchResult>> SearchSourcesStreamingAsync(
        IReadOnlyList<IBrowsableAdapter> sourcesToSearch,
        string query,
        int page = 1,
        Action<IBrowsableAdapter, string, bool, bool>? onProgress = null,
        Action<SourceSearchResult>? onSourceCompleted = null,
        Action<string>? log = null,
        CancellationToken ct = default)
        => SearchSourcesStreamingAsync(
            sourcesToSearch,
            query,
            page,
            (source, q, p, token) => SearchAsync(source, q, p, log, token),
            onProgress,
            onSourceCompleted,
            log,
            ct);

    /// <summary>
    /// Testable streaming multi-source search orchestrator.
    /// </summary>
    public static async Task<List<SourceSearchResult>> SearchSourcesStreamingAsync(
        IReadOnlyList<IBrowsableAdapter> sourcesToSearch,
        string query,
        int page,
        Func<IBrowsableAdapter, string, int, CancellationToken, Task<ListingPage>> searchFunc,
        Action<IBrowsableAdapter, string, bool, bool>? onProgress = null,
        Action<SourceSearchResult>? onSourceCompleted = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        var cfSources = sourcesToSearch.Where(s => s.RequiresCfBypass).ToList();
        var normalSources = sourcesToSearch.Where(s => !s.RequiresCfBypass).ToList();

        var results = new List<SourceSearchResult>(sourcesToSearch.Count);
        var resultsLock = new object();

        void PublishResult(SourceSearchResult result)
        {
            lock (resultsLock)
                results.Add(result);
            onSourceCompleted?.Invoke(result);
        }

        Task normalBatchTask = Task.CompletedTask;
        if (normalSources.Count > 0)
        {
            var normalTasks = normalSources.Select(async source =>
            {
                onProgress?.Invoke(source, "Searching...", true, false);
                try
                {
                    var listing = await searchFunc(source, query, page, ct);
                    listing = ApplySearchPostFilter(source, listing, query);
                    onProgress?.Invoke(source, FormatResultCount(listing.Novels.Count), false, true);
                    PublishResult(new SourceSearchResult(source, listing, true, null));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    onProgress?.Invoke(source, "Failed", false, false);
                    PublishResult(new SourceSearchResult(
                        source,
                        new ListingPage(new List<NovelEntry>(), false, page),
                        false,
                        ex.Message));
                }
            }).ToList();

            normalBatchTask = Task.WhenAll(normalTasks);
        }

        Task cfBatchTask = Task.CompletedTask;
        if (cfSources.Count > 0)
        {
            cfBatchTask = Task.Run(async () =>
            {
                for (int i = 0; i < cfSources.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var source = cfSources[i];
                    onProgress?.Invoke(source, "Searching...", true, false);
                    SourceSearchResult? sourceResult = null;

                    // Try up to 2 times for CF sources (they can be flaky)
                    for (int attempt = 1; attempt <= 2; attempt++)
                    {
                        try
                        {
                            if (attempt > 1)
                            {
                                log?.Invoke($"[Discover] Retrying CF source: {source.SiteName} (attempt {attempt})");
                                await Task.Delay(1000, ct);
                            }
                            else
                            {
                                log?.Invoke($"[Discover] Searching CF source: {source.SiteName}");
                            }

                            var listing = await searchFunc(source, query, page, ct);
                            listing = ApplySearchPostFilter(source, listing, query);
                            onProgress?.Invoke(source, FormatResultCount(listing.Novels.Count), false, true);
                            sourceResult = new SourceSearchResult(source, listing, true, null);
                            log?.Invoke($"[Discover] CF source succeeded: {source.SiteName} ({listing.Novels.Count} results)");
                            break;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            if (attempt == 2)
                            {
                                log?.Invoke($"[Discover] CF source failed after retries: {source.SiteName} - {ex.Message}");
                                onProgress?.Invoke(source, "Failed", false, false);
                                sourceResult = new SourceSearchResult(
                                    source,
                                    new ListingPage(new List<NovelEntry>(), false, page),
                                    false,
                                    ex.Message);
                            }
                            else
                            {
                                log?.Invoke($"[Discover] CF source attempt {attempt} failed: {source.SiteName} - {ex.Message}");
                            }
                        }
                    }

                    if (sourceResult != null)
                        PublishResult(sourceResult);

                    // Small delay between CF sources to let WebView cleanup and avoid rate limiting
                    if (i < cfSources.Count - 1)
                        await Task.Delay(500, ct);
                }
            }, ct);
        }

        await Task.WhenAll(normalBatchTask, cfBatchTask);
        return results;
    }

    /// <summary>
    /// Post-filters sources (such as Shuku) whose server-side search ignores the query or returns noisy matches.
    /// </summary>
    public static ListingPage ApplySearchPostFilter(IBrowsableAdapter source, ListingPage page, string query)
    {
        if (source is not ShukuBrowse)
            return page;

        var filtered = page.Novels.Where(n =>
            (n.Title != null && n.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
            (n.Author != null && n.Author.Contains(query, StringComparison.OrdinalIgnoreCase))
        ).ToList();

        return new ListingPage(filtered, page.HasNextPage, page.CurrentPage);
    }

    /// <summary>
    /// Merges novels across completed sources, ranking by relevance to <paramref name="query"/>
    /// and interleaving sources round-robin within each relevance tier.
    /// </summary>
    public static List<(NovelEntry Novel, IBrowsableAdapter Source)> MergeAndRankResults(
        IEnumerable<SourceSearchResult> sourceResults, string query)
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

    public static string FormatResultCount(int count)
        => $"{count} result{(count == 1 ? "" : "s")}";

    /// <summary>
    /// Searches a single source and returns success/failure status.
    /// </summary>
    public async Task<SourceSearchResult> SearchSourceWithStatusAsync(
        IBrowsableAdapter source, string query, Action<string>? log = null, CancellationToken ct = default)
    {
        try
        {
            var page = await SearchAsync(source, query, 1, log, ct);
            return new SourceSearchResult(source, page, true, null);
        }
        catch (Exception ex)
        {
            return new SourceSearchResult(
                source,
                new ListingPage(new List<NovelEntry>(), false, 1),
                false,
                ex.Message);
        }
    }

    /// <summary>
    /// Fetches the book index page for <paramref name="indexUrl"/> and returns
    /// the total number of chapters parsed from it.
    /// Returns 0 on any error or when no adapter matches the URL.
    /// </summary>
    public async Task<int> GetChapterCountAsync(string indexUrl, CancellationToken ct = default)
    {
        try
        {
            var adapter = BookService.Adapters.FirstOrDefault(a => a.Matches(indexUrl));
            if (adapter == null) return 0;
            string normalized = adapter.NormalizeUrl(indexUrl);
            string html = await _fetcher.Fetch(normalized, ct: ct, forceBypass: adapter.RequiresCfBypass);
            var info = adapter.ParseIndex(html, normalized);
            if (!string.IsNullOrEmpty(info.ChapterListUrl))
            {
                try
                {
                    string listHtml = await _fetcher.Fetch(info.ChapterListUrl, ct: ct, forceBypass: adapter.RequiresCfBypass);
                    var full = adapter.ParseChapterList(listHtml, info.ChapterListUrl);
                    if (full.Count > 0) return full.Count;
                }
                catch (Exception ex) { ShukaDiagnostics.Swallowed("Discover.ChapterList", ex); }
            }
            return info.ChapterUrls.Count;
        }
        catch (Exception ex) { ShukaDiagnostics.Swallowed("Discover.GetChapterCount", ex); return 0; }
    }
}
