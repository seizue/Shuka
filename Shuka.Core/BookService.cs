using System.Text.RegularExpressions;
using Shuka.Core.Adapters;

namespace Shuka.Core;

/// <summary>
/// Orchestrates gathering book info, downloading chapters, translating, and building the EPUB.
/// Platform-agnostic — used by both the Windows CLI and the Android app.
/// </summary>
public class BookService : IDisposable
{
    private readonly IBrowserFetcher _fetcher;
    private readonly ITextTranslator _translator;
    private readonly HttpClient _coverClient; // dedicated, isolated from the translator's client

    // Which of the above this instance created itself, and must therefore dispose. Dependencies
    // injected through the (fetcher, translator, coverClient) constructor belong to the caller.
    private readonly bool _ownsFetcher;
    private readonly bool _ownsTranslator;
    private readonly bool _ownsCoverClient;
    private bool _disposed;

    /// <summary>Chapter numbers (1-based) that could not be translated due to rate limits or network errors.</summary>
    public List<int> LastTranslationFailures { get; } = new();

    public List<(int Idx, string Title, string Text)>? LastChapters { get; private set; }
    public BookInfo? LastBook { get; private set; }
    public byte[]? LastCoverBytes { get; private set; }
    public string? LastCoverMime { get; private set; }
    public int? LastLockedFromChapter { get; private set; }
    public string? LastOutputPath { get; private set; }

    public static readonly ISiteAdapter[] Adapters =
        [new ShukuAdapter(), new CzBooksAdapter(), new DmxsAdapter(), new ShubaAdapter(), new QuanbenAdapter(), new SituuAdapter(), new YamiboAdapter(), new ZhenhunAdapter(), new NoveldexAdapter(), new ShubaowAdapter(), new Sto9Adapter(), new IshukuAdapter(), new FushuwAdapter(), new JpxsAdapter(), new UukanshuAdapter(), new DanmeiAdapter(), new XbanxiaAdapter(), new ArcisAdapter(), new WtrLabAdapter(), new MtlverseAdapter(), new BiqugeTwAdapter(), new MtlNovelAdapter()];

    /// <summary>Visible notice prepended to a chapter body whose translation failed, keeping the original text below.</summary>
    public const string TranslationUnavailableNotice = "[Translation unavailable — original text below]";

    /// <summary>Placeholder stored for a chapter whose HTML could not be fetched after repeated network errors.</summary>
    public const string ChapterDownloadFailedPlaceholder =
        "[This chapter could not be downloaded due to repeated network errors. Re-download to try again.]";

    /// <summary>True when a chapter body is the download-failure placeholder.</summary>
    public static bool IsDownloadFailurePlaceholder(string? text) =>
        !string.IsNullOrWhiteSpace(text) &&
        text.StartsWith(ChapterDownloadFailedPlaceholder, StringComparison.Ordinal);

    /// <summary>
    /// Single source of truth for "this chapter still needs work". A chapter needs attention when
    /// its body carries the translation-failure notice, is the download-failure placeholder, or —
    /// when translation was requested — still contains untranslated Chinese. The initial download,
    /// the retranslate pipeline, and the UI all use this so they can never disagree about what is
    /// left, which previously let a retranslate report "all retranslated" while chapters were
    /// still Chinese or still missing.
    /// </summary>
    public static bool NeedsRetranslation(string? text, bool translate)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (text.StartsWith(TranslationUnavailableNotice, StringComparison.Ordinal)) return true;
        if (text.StartsWith(ChapterDownloadFailedPlaceholder, StringComparison.Ordinal)) return true;
        return translate && Translator.ContainsUntranslatedChinese(text);
    }

    /// <summary>
    /// Recovers the source text to (re)translate from a checkpointed chapter body: strips the
    /// translation-unavailable notice prefix, and returns empty for the download-failure
    /// placeholder so the chapter's HTML is fetched again.
    /// </summary>
    public static string ExtractSourceTextForRetranslation(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        if (text.StartsWith(ChapterDownloadFailedPlaceholder, StringComparison.Ordinal)) return string.Empty;
        if (text.StartsWith(TranslationUnavailableNotice, StringComparison.Ordinal))
            return text[TranslationUnavailableNotice.Length..].TrimStart('\n');
        return text;
    }

    /// <summary>
    /// True when a checkpoint entry is finished work that a resume can skip. The download-failure
    /// placeholder is deliberately excluded so a resumed download re-fetches that chapter.
    /// </summary>
    private static bool IsSavedChapter((string title, string text)? entry) =>
        entry != null && !IsDownloadFailurePlaceholder(entry.Value.text);

    /// <summary>
    /// Computes the full set of 1-based chapter numbers that still need work for a retranslate
    /// run: every checkpointed chapter whose text fails <see cref="NeedsRetranslation"/> (an
    /// untranslated body, a download-failure placeholder, or leftover Chinese), unioned with the
    /// item's recorded failures that the checkpoint still shows as unresolved. The retry set is
    /// therefore never narrower than what the download flagged, so a retranslate can no longer
    /// report success while chapters remain untranslated or missing.
    /// </summary>
    public static List<int> CollectRetranslationFailures(
        (string title, string text)?[] savedChapters,
        IEnumerable<int> itemFailures)
    {
        var failures = new List<int>();
        for (int i = 0; i < savedChapters.Length; i++)
        {
            if (savedChapters[i] != null && NeedsRetranslation(savedChapters[i]!.Value.text, translate: true))
                failures.Add(i + 1);
        }

        foreach (int ch in itemFailures)
        {
            if (ch < 1 || ch > savedChapters.Length || failures.Contains(ch)) continue;
            var entry = savedChapters[ch - 1];
            // Only retry when the checkpoint still shows it untranslated. A stale entry whose
            // chapter was already fixed (e.g. a retranslate was killed before the item was
            // updated) is skipped so we never re-translate a finished chapter.
            if (entry != null && NeedsRetranslation(entry.Value.text, translate: true))
                failures.Add(ch);
        }

        failures.Sort();
        return failures;
    }

    /// <summary>English-only sources (noveldex.io, arcis.fun, wtr-lab.com, mtlverse.com, mtl-novel.com) should never be translated during download.</summary>
    public static bool ShouldTranslate(string url, bool translate) =>
        translate && !IsEnglishOnlySource(url);

    /// <summary>True for sources whose content is already in English and must never be translated.</summary>
    public static bool IsEnglishOnlySource(string url) =>
        NoveldexAdapter.IsNoveldexUrl(url) || ArcisAdapter.IsArcisUrl(url) || WtrLabAdapter.IsWtrLabUrl(url) ||
        MtlverseAdapter.IsMtlverseUrl(url) || MtlNovelAdapter.IsMtlNovelUrl(url);

    /// <summary>
    /// Upgrades <c>http://</c> to <c>https://</c> when the URL matches a known reader site.
    /// Does not change paths: <see cref="ISiteAdapter.NormalizeUrl"/> is for the download pipeline and often
    /// redirects chapter URLs to the book index, which would be wrong while browsing.
    /// </summary>
    public static string EnsureHttpsIfKnownReaderSite(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return url;

        string t = url.Trim();
        if (!t.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return url;

        foreach (var a in Adapters)
        {
            if (a.Matches(t))
                return "https://" + t[7..];
        }

        return url;
    }

    public BookService(ICloudflareBypass? cfBypass = null)
        : this(new HttpFetcher(cfBypass), CreateDefaultTranslator(), CreateCoverClient(),
               ownsFetcher: true, ownsTranslator: true, ownsCoverClient: true)
    {
    }

    public BookService(IBrowserFetcher fetcher, ITextTranslator translator, HttpClient? coverClient = null)
        : this(fetcher ?? throw new ArgumentNullException(nameof(fetcher)),
               translator ?? throw new ArgumentNullException(nameof(translator)),
               coverClient ?? CreateCoverClient(),
               ownsFetcher: false, ownsTranslator: false, ownsCoverClient: coverClient is null)
    {
    }

    private BookService(IBrowserFetcher fetcher, ITextTranslator translator, HttpClient coverClient,
        bool ownsFetcher, bool ownsTranslator, bool ownsCoverClient)
    {
        _fetcher = fetcher;
        _translator = translator;
        _coverClient = coverClient;
        _ownsFetcher = ownsFetcher;
        _ownsTranslator = ownsTranslator;
        _ownsCoverClient = ownsCoverClient;
    }

    /// <summary>Disposes the HTTP clients and fetcher this instance created itself. Injected
    /// dependencies (the <c>fetcher</c>/<c>translator</c>/<c>coverClient</c> constructor overload)
    /// are owned by the caller and are left untouched.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_ownsFetcher && _fetcher is IDisposable fetcher) fetcher.Dispose();
        if (_ownsTranslator && _translator is IDisposable translator) translator.Dispose();
        if (_ownsCoverClient) _coverClient.Dispose();
    }

    private static Translator CreateDefaultTranslator()
    {
        var gh = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3
        };
        var gtClient = new HttpClient(gh) { Timeout = TimeSpan.FromSeconds(60) };
        gtClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Linux; Android 10; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Mobile Safari/537.36");
        gtClient.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9,zh-CN;q=0.8,zh;q=0.7");
        return new Translator(gtClient);
    }

    // Separate HttpClient for cover downloads so translator traffic on _gtClient
    // (concurrent Google/Bing requests with their own per-request CTSes) can never
    // interfere with the cover fetch or cause its linked token to misbehave.
    private static HttpClient CreateCoverClient()
    {
        var ch = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        };
        var coverClient = new HttpClient(ch) { Timeout = TimeSpan.FromSeconds(60) };
        coverClient.DefaultRequestHeaders.Add("User-Agent",
            "Mozilla/5.0 (Linux; Android 10; Mobile) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Mobile Safari/537.36");
        coverClient.DefaultRequestHeaders.Add("Accept", "image/*,*/*;q=0.8");
        return coverClient;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task<BookInfo> GatherBookInfo(string indexUrl, int chapterLimit = 0,
        string? forceCoverUrl = null, Action<string>? log = null,
        CancellationToken ct = default, int chapterFrom = 0)
    {
        var adapter = DetectAdapter(indexUrl);
        indexUrl = adapter.NormalizeUrl(indexUrl);
        log?.Invoke($"Gathering [{adapter.SiteName}]: {indexUrl}");

        string html = await _fetcher.FetchAsync(indexUrl, log: log, ct: ct, forceBypass: adapter.RequiresCfBypass);
        var info = adapter.ParseIndex(html, indexUrl);

        // If the adapter specifies a separate full chapter list URL (e.g. Sto9Adapter loads
        // chapters dynamically via an ajax endpoint), fetch it to get all chapters
        if (!string.IsNullOrEmpty(info.ChapterListUrl))
        {
            try
            {
                log?.Invoke($"Fetching complete chapter list: {info.ChapterListUrl}");
                string listHtml = await _fetcher.FetchAsync(info.ChapterListUrl, log: log, ct: ct,
                    forceBypass: adapter.RequiresCfBypass);
                if (CloudflareHelper.IsChallenge(listHtml))
                {
                    string host = Uri.TryCreate(info.ChapterListUrl, UriKind.Absolute, out var listUri)
                        ? listUri.Host
                        : new Uri(indexUrl).Host;
                    throw new CloudflareExpiredException(host, info.ChapterListUrl, false);
                }
                var fullChapters = adapter.ParseChapterList(listHtml, info.ChapterListUrl);
                if (fullChapters.Count > 0)
                {
                    info = info with { ChapterUrls = fullChapters };
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (CloudflareExpiredException) { throw; }
            catch (Exception ex)
            {
                log?.Invoke($"[Warning] Failed to fetch complete chapter list ({ex.Message}), using initial chapters.");
            }
        }

        // Apply from/to range
        // chapterFrom is 1-based (1 = first chapter); 0 means start from beginning
        int from = chapterFrom > 0 ? chapterFrom - 1 : 0; // convert to 0-based index
        var rangedUrls = chapterLimit > 0
            ? info.ChapterUrls.Skip(from).Take(chapterLimit).ToList()
            : info.ChapterUrls.Skip(from).ToList();

        int total = rangedUrls.Count;
        if (total == 0)
        {
            if (CloudflareHelper.IsChallenge(html))
                throw new CloudflareExpiredException(new Uri(indexUrl).Host);
            throw new InvalidOperationException($"No chapters found for {indexUrl}. Please verify the URL or solve any Cloudflare challenge first.");
        }
        string? coverUrl = forceCoverUrl ?? info.CoverUrl ?? TryExtractCover(html, indexUrl);

        // If the adapter couldn't find a cover in the index page, try the hint URL
        // (e.g. QuanbenAdapter points to the non-AMP book info page that has the cover img)
        if (coverUrl == null && info.CoverHintUrl != null)
        {
            try
            {
                log?.Invoke($"Fetching cover hint page: {info.CoverHintUrl}");
                string hintHtml = await _fetcher.FetchAsync(info.CoverHintUrl, log: log, ct: ct,
                    forceBypass: adapter.RequiresCfBypass);
                coverUrl = TryExtractCoverFromHint(hintHtml)
                        ?? TryExtractCover(hintHtml, info.CoverHintUrl);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* cover is optional — silently ignore */ }
        }

        var book = new BookInfo(indexUrl, info.Title, info.Author,
            rangedUrls, total, chapterLimit, coverUrl, adapter)
        {
            ChapterFrom = chapterFrom
        };
        return book;
    }

    public Task<string> ProcessBook(BookInfo book, string outputPath,
        IProgress<ProgressEventArgs>? progress = null, Action<string>? log = null,
        CancellationToken ct = default, string? checkpointPath = null, bool translate = true,
        bool keepCheckpointOnSuccess = false) =>
        ProcessBook(book, _ => outputPath, progress, log, ct, checkpointPath, translate, keepCheckpointOnSuccess);

    public async Task<string> ProcessBook(BookInfo book, Func<BookInfo, string> resolveOutputPath,
        IProgress<ProgressEventArgs>? progress = null, Action<string>? log = null,
        CancellationToken ct = default, string? checkpointPath = null, bool translate = true,
        bool keepCheckpointOnSuccess = false)
    {
        translate = ShouldTranslate(book.IndexUrl, translate);
        ct.ThrowIfCancellationRequested();

        byte[]? coverBytes;
        string coverMime;

        if (translate)
        {
            log?.Invoke("Translating title/author...");

            // Run title/author translation (only if not already translated) and cover download in parallel
            bool needTitle = string.IsNullOrWhiteSpace(book.TitleEn) || book.TitleEn == book.Title;
            bool needAuthor = string.IsNullOrWhiteSpace(book.AuthorEn) || book.AuthorEn == book.Author;
            using var coverCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var titleTask = needTitle ? _translator.Translate(book.Title, log, ct) : Task.FromResult(book.TitleEn!);
            var authorTask = needAuthor ? _translator.Translate(book.Author, log, ct) : Task.FromResult(book.AuthorEn!);
            var coverTask = DownloadCover(book.CoverUrl, log, coverCts.Token);

            try
            {
                await Task.WhenAll(titleTask, authorTask);
            }
            catch (Exception ex) when (ex is OperationCanceledException or TranslationFatalException)
            {
                coverCts.Cancel();
                try { await coverTask; } catch { }
                throw;
            }
            catch (Exception ex)
            {
                log?.Invoke($"[Title/Author translation failed: {ex.Message} — using original]");
            }

            // Assign each result independently so a failure of one does not discard a
            // successful translation of the other.
            book.TitleEn  = titleTask.Status  == TaskStatus.RanToCompletion ? titleTask.Result  : book.Title;
            book.AuthorEn = authorTask.Status == TaskStatus.RanToCompletion ? authorTask.Result : book.Author;

            (coverBytes, coverMime) = await coverTask;

            log?.Invoke($"Title (EN): {book.TitleEn}  Author (EN): {book.AuthorEn}");
        }
        else
        {
            log?.Invoke("Processing title/author...");

            var coverTask = DownloadCover(book.CoverUrl, log, ct);
            await coverTask;

            book.TitleEn = book.Title;
            book.AuthorEn = book.Author;
            (coverBytes, coverMime) = coverTask.Result;
        }

        // Cache book metadata so export-from-checkpoint skips re-fetching and re-translating
        if (checkpointPath != null)
        {
            EnsureCheckpointDirectory(checkpointPath);
            await CheckpointService.SaveBookMetaAsync(checkpointPath, book.IndexUrl,
                new CheckpointService.BookMeta(
                    book.Title, book.TitleEn!,
                    book.Author, book.AuthorEn!,
                    book.CoverUrl),
                translate,
                book.ChapterFrom,
                book.ChapterLimit);
        }

        ct.ThrowIfCancellationRequested();
        string outputPath = resolveOutputPath(book);
        var (chapters, lockedFromChapter) = await DownloadChapters(book, progress, log, ct, checkpointPath, translate);

        LastBook = book;
        LastChapters = chapters;
        LastCoverBytes = coverBytes;
        LastCoverMime = coverMime;
        LastLockedFromChapter = lockedFromChapter;
        LastOutputPath = outputPath;

        ct.ThrowIfCancellationRequested();
        log?.Invoke("Building EPUB...");
        BuildAndValidateEpub(outputPath, book.Title, book.TitleEn!, book.Author, book.AuthorEn!,
            chapters, coverBytes, coverMime, translate, lockedFromChapter, log);

        // Delete checkpoint on full success — keep it if chapters failed so user can retranslate.
        // Callers that copy the built EPUB to a separate (possibly permission-restricted) location
        // pass keepCheckpointOnSuccess:true and delete it themselves once the copy has succeeded,
        // so a failed save can still be regenerated without re-downloading.
        if (!keepCheckpointOnSuccess && checkpointPath != null && LastTranslationFailures.Count == 0)
            CheckpointService.Delete(checkpointPath);

        return outputPath;
    }

    /// <summary>Generates a sample EPUB from already downloaded/checkpointed chapters.</summary>
    public async Task<string?> GenerateSampleEpubAsync(
        string indexUrl,
        string checkpointPath,
        Func<string, string, int, string> resolveOutputPath,
        bool translate = true,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
        translate = ShouldTranslate(indexUrl, translate);

        int savedCount = CheckpointService.CountSaved(checkpointPath);
        if (savedCount == 0)
        {
            log?.Invoke($"No saved checkpoint chapters found for: {indexUrl}");
            return null;
        }

        log?.Invoke($"Found {savedCount} checkpoint chapter(s) for sample EPUB generation...");
        // Locked/paywalled chapters are checkpointed as empty records so a resume skips them;
        // they carry no content and must not become blank pages in the sample EPUB.
        var savedChapters = (await CheckpointService.LoadAllSavedChaptersAsync(checkpointPath))
            .Where(c => !string.IsNullOrWhiteSpace(c.Text))
            .ToList();
        if (savedChapters.Count == 0)
        {
            log?.Invoke("Checkpoint contains no valid chapter data.");
            return null;
        }

        // Try to use cached metadata — avoids re-fetching the index page and re-translating
        var cachedMeta = await CheckpointService.LoadBookMetaAsync(checkpointPath);

        string title, titleEn, author, authorEn;
        string? coverUrl;

        if (cachedMeta != null)
        {
            title    = cachedMeta.Title;
            titleEn  = cachedMeta.TitleEn;
            author   = cachedMeta.Author;
            authorEn = cachedMeta.AuthorEn;
            coverUrl = cachedMeta.CoverUrl;
        }
        else
        {
            log?.Invoke("Gathering book info...");
            var book = await GatherBookInfo(indexUrl, log: log, ct: ct);

            if (translate)
            {
                log?.Invoke("Translating title/author...");
                try
                {
                    var titleTask = _translator.Translate(book.Title, log, ct);
                    var authorTask = _translator.Translate(book.Author, log, ct);
                    await Task.WhenAll(titleTask, authorTask);
                    book.TitleEn = titleTask.Result;
                    book.AuthorEn = authorTask.Result;
                }
                catch (OperationCanceledException) { throw; }
                catch (TranslationFatalException) { throw; }
                catch
                {
                    book.TitleEn = book.Title;
                    book.AuthorEn = book.Author;
                }
            }
            else
            {
                book.TitleEn = book.Title;
                book.AuthorEn = book.Author;
            }

            title    = book.Title;
            titleEn  = book.TitleEn!;
            author   = book.Author;
            authorEn = book.AuthorEn!;
            coverUrl = book.CoverUrl;
        }

        var (coverBytes, coverMime) = await DownloadCover(coverUrl, log, ct);

        log?.Invoke($"Building Sample EPUB ({savedChapters.Count} chapters)...");
        string path = resolveOutputPath(title, titleEn, savedChapters.Count);
        BuildAndValidateEpub(path, title, titleEn, author, authorEn,
            savedChapters, coverBytes, coverMime, translate, lockedFromChapter: null, log);

        return path;
    }

    /// <summary>
    /// Retranslates chapters that failed in the previous download run, updates the checkpoint,
    /// and rebuilds the final EPUB.
    /// </summary>
    public async Task<(int resolvedCount, int remainingFailures)> RetranslateFailedChaptersAsync(
        BookInfo? book = null,
        List<(int Idx, string Title, string Text)>? chapters = null,
        string? outputPath = null,
        string? checkpointPath = null,
        IProgress<ProgressEventArgs>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default,
        bool keepCheckpointOnSuccess = false)
    {
        book ??= LastBook;
        chapters ??= LastChapters;
        outputPath ??= LastOutputPath;

        if (book == null || chapters == null || LastTranslationFailures.Count == 0)
            return (0, 0);

        // English-only sources are never translated; their "retry" is a plain re-fetch, so a
        // failed chapter is recovered without sending English text through the translator.
        bool doTranslate = ShouldTranslate(book.IndexUrl, true);

        var stillFailed = new List<int>();
        int resolved = 0;
        var writeLock = new SemaphoreSlim(1, 1);
        int totalToRetry = LastTranslationFailures.Count;

        for (int f = 0; f < LastTranslationFailures.Count; f++)
        {
            ct.ThrowIfCancellationRequested();
            int chNum = LastTranslationFailures[f]; // 1-based position in book.ChapterUrls
            int urlIdx = chNum - 1; // 0-based index into book.ChapterUrls and checkpoint
            int chapterListIdx = chapters.FindIndex(c => c.Idx == chNum);

            if (urlIdx < 0 || urlIdx >= book.ChapterUrls.Count || chapterListIdx < 0)
            {
                // The chapter is no longer reachable from the saved state — keep it flagged
                // instead of silently dropping it from the failure set.
                stillFailed.Add(chNum);
                continue;
            }

            var chRef = book.ChapterUrls[urlIdx];
            string statusMsg = $"Retranslating ch {chNum} ({f + 1}/{totalToRetry})...";
            log?.Invoke(statusMsg);
            progress?.Report(new ProgressEventArgs { Current = f + 1, Total = totalToRetry, Message = statusMsg });

            string existingText = chapters[chapterListIdx].Text;
            string rawChinese = ExtractSourceTextForRetranslation(existingText);

            if (string.IsNullOrWhiteSpace(rawChinese))
            {
                try
                {
                    // Same 5× retry/backoff policy the download path uses, so a flaky
                    // connection does not lose the chapter on a single transient failure.
                    string html = await FetchChapterHtmlAsync(book.Adapter, chRef, urlIdx, log, ct);
                    var paras = book.Adapter.ExtractChapterText(html);
                    rawChinese = string.Join("\n", paras);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    log?.Invoke($"[retranslate ch {chNum} fetch failed: {ex.Message}]");
                    stillFailed.Add(chNum);
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(rawChinese))
            {
                stillFailed.Add(chNum);
                continue;
            }

            string chapterTitle = chRef.Title;
            string text = "";
            bool success = false;

            if (!doTranslate)
            {
                // English-only source: keep the freshly fetched body verbatim — no translation.
                text = rawChinese;
                success = true;
            }
            else
            {
                // Mirror the download path's retry policy (5× with exponential backoff; fewer when
                // already rate-limited) so retranslation survives a weak/intermittent connection
                // instead of giving up after a single failed attempt.
                int maxAttempts = _translator.IsRateLimited ? 2 : 5;
                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    try
                    {
                        (chapterTitle, text) = await TranslateChapterOnceAsync(chRef.Title, rawChinese, log, ct);
                        success = true;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (TranslationFatalException) { throw; }
                    catch (Exception ex)
                    {
                        if (attempt == maxAttempts)
                            log?.Invoke($"[retranslate ch {chNum} failed after {maxAttempts} attempts] {ex.Message}");
                        else
                        {
                            int delaySec = Math.Min((int)Math.Pow(2, attempt), 15);
                            log?.Invoke($"[retranslate retry {attempt}/{maxAttempts} ch {chNum}] waiting {delaySec}s...");
                            await Task.Delay(delaySec * 1000, ct);
                        }
                    }
                }
            }

            if (success)
            {
                chapters[chapterListIdx] = (chNum, chapterTitle, text);
                resolved++;
                if (checkpointPath != null)
                {
                    EnsureCheckpointDirectory(checkpointPath);
                    await CheckpointService.SaveChapterAsync(
                        checkpointPath, book.IndexUrl, urlIdx, chapterTitle, text, writeLock,
                        translate: doTranslate, book.ChapterFrom, book.ChapterLimit);
                }
            }
            else
            {
                stillFailed.Add(chNum);
            }
        }

        LastTranslationFailures.Clear();
        LastTranslationFailures.AddRange(stillFailed);

        if (resolved > 0 && !string.IsNullOrWhiteSpace(outputPath))
        {
            log?.Invoke("Rebuilding EPUB with retranslated chapters...");
            BuildAndValidateEpub(outputPath, book.Title, book.TitleEn!, book.Author, book.AuthorEn!,
                chapters, LastCoverBytes, LastCoverMime ?? "image/jpeg", doTranslate, LastLockedFromChapter, log);

            if (LastTranslationFailures.Count == 0 && checkpointPath != null && !keepCheckpointOnSuccess)
            {
                CheckpointService.Delete(checkpointPath);
            }
        }

        return (resolved, stillFailed.Count);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Sequential fetch + translate pipeline.
    /// Fetches and translates one chapter at a time — simple, reliable, no deadlocks.
    /// Progress is reported after each chapter completes.
    /// </summary>
    private async Task<(List<(int Idx, string Title, string Text)> chapters, int? lockedFromChapter)> DownloadChapters(
        BookInfo book, IProgress<ProgressEventArgs>? progress, Action<string>? log,
        CancellationToken ct = default, string? checkpointPath = null, bool translate = true)
    {
        var chapterList = book.ChapterUrls.Take(book.Total).ToList();
        int total = chapterList.Count;
        var results = new List<(int Idx, string Title, string Text)>(total);
        int? lockedFromChapter = null;
        LastTranslationFailures.Clear();

        // Load checkpoint — skip already-completed chapters
        var saved = checkpointPath != null
            ? await CheckpointService.LoadAsync(checkpointPath, total)
            : new (string title, string text)?[total];

        int alreadyDone = saved.Count(IsSavedChapter);
        if (alreadyDone > 0)
            log?.Invoke($"Resuming from chapter {alreadyDone + 1} of {total} ({alreadyDone} already done)...");

        // Pre-seed progress so the UI shows the correct starting % immediately on resume
        if (alreadyDone > 0)
            progress?.Report(new ProgressEventArgs
            {
                Current = alreadyDone,
                Total   = total,
                Message = translate
                    ? $"Resuming: {alreadyDone} of {total} chapters already translated..."
                    : $"Resuming: {alreadyDone} of {total} chapters already downloaded..."
            });

        // Semaphore to serialize checkpoint writes
        var writeLock = new SemaphoreSlim(1, 1);

        int consecutiveLockedCount = 0;
        int firstLockedChapterNumber = 0;

        // Prefetch pipeline: the next chapter's HTML is fetched while the current chapter is
        // being translated, so the network round-trip overlaps the (slower) translation.
        // Fetches stay single-flight and translation remains strictly serialized, so the
        // request rate to the site and to the translator is unchanged.
        Task<string>? prefetch = null;

        for (int i = 0; i < total; i++)
        {
            ct.ThrowIfCancellationRequested();

            // Skip chapters already in the checkpoint. A download-failure placeholder is not
            // treated as done — it falls through so the chapter is fetched again.
            if (IsSavedChapter(saved[i]))
            {
                string savedTitle = saved[i]!.Value.title;
                string savedText  = saved[i]!.Value.text;

                if (NeedsRetranslation(savedText, translate))
                {
                    LastTranslationFailures.Add(i + 1);
                }

                bool isSavedEmpty = string.IsNullOrWhiteSpace(savedText);
                if (isSavedEmpty)
                {
                    consecutiveLockedCount++;
                    if (consecutiveLockedCount == 1) firstLockedChapterNumber = i + 1;
                }
                else
                {
                    consecutiveLockedCount = 0;
                }

                if (consecutiveLockedCount >= (book.Adapter.StopOnFirstLockedChapter ? 1 : 3))
                {
                    if (book.Adapter.StopOnFirstLockedChapter)
                    {
                        int lastUnlocked = firstLockedChapterNumber - 1;
                        lockedFromChapter = firstLockedChapterNumber;
                        string statusMsg = $"Chapter {firstLockedChapterNumber} is locked in {book.Adapter.SiteName}. Finished download at chapter {lastUnlocked}.";
                        log?.Invoke(statusMsg);
                        progress?.Report(new ProgressEventArgs { Current = lastUnlocked, Total = total, Message = statusMsg });
                        break;
                    }
                    else
                    {
                        consecutiveLockedCount = 0;
                    }
                }

                if (isSavedEmpty) continue;

                results.Add((i + 1, savedTitle, savedText));
                progress?.Report(new ProgressEventArgs
                {
                    Current = i + 1,
                    Total = total,
                    Message = translate ? $"Translated chapter {i + 1} of {total}..." : $"Downloaded chapter {i + 1} of {total}..."
                });
                continue;
            }

            var ch = chapterList[i];

            // Consume the HTML prefetched during the previous chapter's translation, or
            // fetch now when nothing was prefetched (e.g. the first chapter).
            string html = prefetch != null
                ? await prefetch
                : await FetchChapterHtmlAsync(book.Adapter, ch, i, log, ct);
            prefetch = null;

            // Start fetching the next not-yet-saved chapter now so its network round-trip
            // overlaps this chapter's translation below.
            int nextToFetch = i + 1;
            while (nextToFetch < total && IsSavedChapter(saved[nextToFetch])) nextToFetch++;
            if (nextToFetch < total)
            {
                prefetch = FetchChapterHtmlAsync(book.Adapter, chapterList[nextToFetch], nextToFetch, log, ct);
                Observe(prefetch);
            }

            var paras = book.Adapter.ExtractChapterText(html);

            // An empty document means every fetch attempt failed (network/power issue).
            // That is NOT a locked/paywalled chapter, so it must not feed the paywall
            // detector — otherwise a run of network failures aborts the download as
            // "locked" (Noveldex) or is silently dropped (other adapters).
            bool fetchFailed = string.IsNullOrWhiteSpace(html);

            // A chapter is locked/paywalled when the page fetched successfully but yielded
            // no readable text. Track consecutive locks — only stop after 3 in a row to
            // guard against a transient extraction glitch aborting the whole download.
            bool isLocked = paras.Count == 0 && !fetchFailed;
            if (isLocked)
            {
                consecutiveLockedCount++;
                if (consecutiveLockedCount == 1) firstLockedChapterNumber = i + 1;

                if (!book.Adapter.StopOnFirstLockedChapter)
                    log?.Invoke($"[Notice] Chapter {i + 1} had no readable content ({html.Length}b HTML) — skipping...");
            }
            else
            {
                consecutiveLockedCount = 0;
            }

            if (consecutiveLockedCount >= (book.Adapter.StopOnFirstLockedChapter ? 1 : 3))
            {
                if (book.Adapter.StopOnFirstLockedChapter)
                {
                    int lastUnlocked = firstLockedChapterNumber - 1;
                    lockedFromChapter = firstLockedChapterNumber;
                    string statusMsg = $"Chapter {firstLockedChapterNumber} is locked in {book.Adapter.SiteName}. Finished download at chapter {lastUnlocked}.";
                    log?.Invoke(statusMsg);
                    progress?.Report(new ProgressEventArgs { Current = lastUnlocked, Total = total, Message = statusMsg });
                    break;
                }
                else
                {
                    consecutiveLockedCount = 0;
                }
            }

            if (isLocked)
            {
                // Checkpoint the locked/paywalled chapter even though it has no content, so a
                // resumed download does not re-fetch it. The saved-empty branch above rebuilds
                // the consecutive-lock run and lock detection from these empty records.
                if (checkpointPath != null)
                {
                    EnsureCheckpointDirectory(checkpointPath);
                    await CheckpointService.SaveChapterAsync(
                        checkpointPath, book.IndexUrl, i, ch.Title, string.Empty, writeLock,
                        translate, book.ChapterFrom, book.ChapterLimit);
                }
                continue;
            }

            if (fetchFailed)
            {
                // Never silently drop a chapter: keep it as a visible placeholder so the EPUB is
                // not missing pages. The miss is recorded and the placeholder checkpointed
                // regardless of translation mode — in translation mode so the retranslate flow can
                // re-fetch and translate it, and for English-only sources (wtr-lab, noveldex, …)
                // so the checkpoint survives and the retry flow can re-fetch just this chapter
                // instead of forcing a full re-download from chapter 1. A resumed download also
                // re-fetches it, since a placeholder never counts as "done".
                log?.Invoke($"[Warning] Chapter {i + 1} could not be downloaded after 5 attempts — inserting placeholder.");
                results.Add((i + 1, ch.Title, ChapterDownloadFailedPlaceholder));

                LastTranslationFailures.Add(i + 1);
                if (checkpointPath != null)
                {
                    EnsureCheckpointDirectory(checkpointPath);
                    await CheckpointService.SaveChapterAsync(
                        checkpointPath, book.IndexUrl, i, ch.Title, ChapterDownloadFailedPlaceholder,
                        writeLock, translate, book.ChapterFrom, book.ChapterLimit);
                }

                progress?.Report(new ProgressEventArgs
                {
                    Current = i + 1,
                    Total   = total,
                    Message = $"Chapter {i + 1} unavailable (network error) — continuing..."
                });
                continue;
            }

            string chapterTitle = ch.Title;
            string text = "";
            bool translationFailed = false;

            if (paras.Count > 0)
            {
                if (translate)
                {
                    string rawBody = string.Join("\n", paras);

                    int maxAttempts = _translator.IsRateLimited ? 2 : 5;
                    for (int transAttempt = 1; transAttempt <= maxAttempts; transAttempt++)
                    {
                        try
                        {
                            (chapterTitle, text) = await TranslateChapterOnceAsync(ch.Title, rawBody, log, ct);
                            translationFailed = false;
                            break;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (TranslationFatalException) { throw; }
                        catch (Exception ex)
                        {
                            if (transAttempt == maxAttempts)
                            {
                                if (Translator.IsConnectionAbortedByOs(ex))
                                    log?.Invoke($"[translate failed ch{i + 1}: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted'] — keeping original");
                                else
                                    log?.Invoke($"[translate failed ch{i + 1} after {maxAttempts} attempts] {ex.Message} — keeping original");
                                chapterTitle      = ch.Title;
                                text              = string.Join("\n", paras);
                                translationFailed = true;
                                LastTranslationFailures.Add(i + 1);
                            }
                            else
                            {
                                int delaySec = Math.Min((int)Math.Pow(2, transAttempt), 15);
                                log?.Invoke($"[translate retry {transAttempt}/{maxAttempts} ch{i + 1}] waiting {delaySec}s...");
                                await Task.Delay(delaySec * 1000, ct);
                            }
                        }
                    }

                    // Prepend a visible notice when translation failed so readers know
                    // the chapter body is in the original language
                    if (translationFailed)
                        text = "[Translation unavailable — original text below]\n" + text;
                }
                else
                {
                    text = string.Join("\n", paras);
                }
            }

            results.Add((i + 1, chapterTitle, text));

            // Save to checkpoint so this chapter isn't re-downloaded on retry
            if (checkpointPath != null)
            {
                EnsureCheckpointDirectory(checkpointPath);
                await CheckpointService.SaveChapterAsync(
                    checkpointPath, book.IndexUrl, i, chapterTitle, text, writeLock,
                    translate, book.ChapterFrom, book.ChapterLimit);
            }

            progress?.Report(new ProgressEventArgs
            {
                Current = i + 1,
                Total = total,
                Message = translate ? $"Translated chapter {i + 1} of {total}..." : $"Downloaded chapter {i + 1} of {total}..."
            });

            // ── Long download pacing (500+ chapters rate-limit prevention) ────────
            if ((i + 1) < total)
            {
                int sourcePaceMs = book.Adapter.ChapterFetchDelayMs;
                if (translate && (i + 1) % 25 == 0)
                {
                    int pauseSec = _translator.IsRateLimited ? 4 : 2;
                    log?.Invoke($"[Pacing pause: resting {pauseSec}s after chapter {i + 1} to prevent rate limits]");
                    await Task.Delay(pauseSec * 1000, ct);
                }
                else
                {
                    int chDelayMs = translate ? (_translator.IsRateLimited ? 800 : 250) : 0;
                    int delayMs = Math.Max(chDelayMs, sourcePaceMs);
                    if (delayMs > 0)
                        await Task.Delay(delayMs, ct);
                }
            }
        }

        // Lock detection requires the same consecutive run the in-loop guard enforces:
        // 1 locked chapter for adapters that set StopOnFirstLockedChapter, otherwise 3.
        // For the default (3) adapters a short 1–2 chapter tail is not reliable evidence of a
        // paywall — the old check here fired on any trailing run (>0) and fabricated a bogus
        // "locked" notice page for downloads that merely ended with a couple of empty/failed chapters.

        return (results, lockedFromChapter);
    }

    /// <summary>
    /// Fetches one chapter's HTML with the existing per-chapter retry policy. Extracted so the
    /// same fetch can be run ahead of translation by the prefetch pipeline in
    /// <see cref="DownloadChapters"/>.
    /// </summary>
    private async Task<string> FetchChapterHtmlAsync(
        ISiteAdapter adapter, ChapterRef ch, int index, Action<string>? log, CancellationToken ct)
    {
        bool forceBypass = adapter.RequiresCfBypass;
        string html = "";
        for (int fetchAttempt = 1; fetchAttempt <= 5; fetchAttempt++)
        {
            try
            {
                // Adapters whose chapter text is only reachable through a JSON API (e.g.
                // danmei.com) supply the raw body here; everything else falls back to the
                // default GET of the chapter URL.
                string? body = await adapter.FetchChapterBodyAsync(_fetcher, ch, log, ct);
                html = body ?? await _fetcher.FetchAsync(ch.Url, log: log, ct: ct, forceBypass: forceBypass);
                break;
            }
            catch (OperationCanceledException) { throw; }
            catch (CloudflareExpiredException)
            {
                // A CF challenge is a retryable per-chapter condition, not a reason to abort
                // the whole book: the hidden WebView usually clears it on a fresh attempt, and
                // one hiccup must not discard the chapters already downloaded. Only after the
                // retries are exhausted does it propagate, so the caller can prompt the user.
                if (fetchAttempt >= 2)
                    throw;
                int cfDelaySec = fetchAttempt * 3;
                log?.Invoke($"[fetch cf-retry {fetchAttempt}/2 ch{index + 1}] Cloudflare challenge — retrying in {cfDelaySec}s");
                await Task.Delay(cfDelaySec * 1000, ct);
            }
            catch (Exception ex)
            {
                if (fetchAttempt == 5)
                {
                    if (Translator.IsConnectionAbortedByOs(ex))
                        log?.Invoke($"[fetch failed ch{index + 1} after 5 attempts: Connection aborted by OS power saving when switching apps. Tip: set Shuka battery to 'Unrestricted']");
                    else
                        log?.Invoke($"[fetch failed ch{index + 1} after 5 attempts] {ex.Message}");
                    html = "";
                }
                else
                {
                    int delaySec = Math.Min(fetchAttempt * 2, 10);
                    if (Translator.IsConnectionAbortedByOs(ex))
                        log?.Invoke($"[fetch retry {fetchAttempt}/5 ch{index + 1}] Connection severed by OS background power saving — waiting {delaySec}s");
                    else
                        log?.Invoke($"[fetch retry {fetchAttempt}/5 ch{index + 1}] {ex.Message} — waiting {delaySec}s");
                    await Task.Delay(delaySec * 1000, ct);
                }
            }
        }
        return html;
    }

    /// <summary>
    /// Marks a fire-and-forget prefetch task as observed so an early loop exit (a detected lock,
    /// or cancellation) never surfaces an unobserved task exception.
    /// </summary>
    private static void Observe(Task task) =>
        _ = task.ContinueWith(static t => { _ = t.Exception; },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static readonly Regex TitleDelimiterRegex =
        new(@"===\s*TITLE\s*===", RegexOptions.IgnoreCase | RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    /// <summary>
    /// Translates a chapter's title and body in a single call, falling back to a separate
    /// <see cref="ITextTranslator.TranslateTitle"/> call if the delimiter was dropped or altered.
    /// </summary>
    private async Task<(string chapterTitle, string text)> TranslateChapterOnceAsync(
        string originalTitle, string rawBody, Action<string>? log, CancellationToken ct)
    {
        const string TitleSep = "\n===TITLE===\n";
        string combined = originalTitle + TitleSep + rawBody;
        string translated = await _translator.Translate(combined, log, ct);

        string chapterTitle;
        string text;
        bool needTitleFallback = false;

        var sepMatch = TitleDelimiterRegex.Match(translated);
        if (sepMatch.Success)
        {
            chapterTitle = translated[..sepMatch.Index].Trim();
            text = translated[(sepMatch.Index + sepMatch.Length)..].Trim();
            if (string.IsNullOrWhiteSpace(chapterTitle) ||
                Translator.IsUntranslatedChinese(originalTitle, chapterTitle))
            {
                needTitleFallback = true;
            }
        }
        else
        {
            // Delimiter was dropped or altered in translation — keep full translated output as body,
            // and translate the chapter title separately once body translation is verified.
            chapterTitle = originalTitle;
            text = translated.Trim();
            needTitleFallback = true;
        }

        if (Translator.IsUntranslatedChinese(combined, text))
            throw new TranslationFailedException("Translation result still contained untranslated Chinese.");

        if (needTitleFallback && !string.IsNullOrWhiteSpace(originalTitle))
        {
            try
            {
                string fallbackTitle = await _translator.TranslateTitle(originalTitle, ct);
                if (!string.IsNullOrWhiteSpace(fallbackTitle) &&
                    !Translator.IsUntranslatedChinese(originalTitle, fallbackTitle))
                {
                    chapterTitle = fallbackTitle.Trim();
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log?.Invoke($"[title fallback failed: {ex.Message} — keeping original title]");
            }
        }

        return (chapterTitle, text);
    }

    private async Task<(byte[]? bytes, string mime)> DownloadCover(
        string? coverUrl, Action<string>? log, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(coverUrl)) return (null, "image/jpeg");
        log?.Invoke("Downloading cover...");

        // Strip Next.js image optimization parameters to get original quality
        string cleanUrl = NoveldexAdapter.NormalizeCoverUrl(coverUrl) ?? coverUrl;

        // Build Referer once — derived from the cover host so CDN hotlink checks pass.
        // jjwxc.net static servers block when Referer is an unrelated site (403),
        // but accept their own host or no Referer. media.noveldex.io requires noveldex.io/.
        string? referer = null;
        try
        {
            referer = NoveldexAdapter.GetCoverReferer(cleanUrl)
                ?? $"{new Uri(cleanUrl).Scheme}://{new Uri(cleanUrl).Host}/";
        }
        catch { /* malformed URL — skip Referer */ }

        // Fast path: plain HTTP on the isolated _coverClient. Serves ordinary CDNs.
        byte[]? fromHttp = await FetchCoverOverHttpAsync(cleanUrl, referer, log, ct);
        if (fromHttp is not null)
            return (fromHttp, DetectImageMime(fromHttp));

        // Cloudflare-fronted cover CDNs (e.g. image.xbanxia.cc) answer a plain HttpClient with 403
        // even with the correct Referer, but serve the image when the request shares the browser
        // session's Cloudflare clearance cookies. Fall back to the bypass browser when available.
        if (_fetcher is IBinaryFetcher binaryFetcher)
        {
            try
            {
                byte[]? fromBrowser = await binaryFetcher.FetchBinaryAsync(cleanUrl, referer, log, ct);
                if (fromBrowser is not null)
                {
                    log?.Invoke($"Cover OK via browser bypass ({fromBrowser.Length / 1024}KB)");
                    return (fromBrowser, DetectImageMime(fromBrowser));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // user cancelled — propagate
            }
            catch (Exception ex)
            {
                log?.Invoke($"[Cover browser bypass failed: {ex.Message}]");
            }
        }

        log?.Invoke("Cover failed (using generated cover)");
        return (null, "image/jpeg");
    }

    /// <summary>
    /// Downloads the cover over plain HTTP using the isolated <c>_coverClient</c>, retrying up to
    /// three times to ride out transient CDN hiccups on long (140+ chapter) runs. Returns
    /// <c>null</c> when every attempt fails, so the caller can try the browser bypass for a
    /// Cloudflare-protected cover host.
    /// </summary>
    private async Task<byte[]?> FetchCoverOverHttpAsync(
        string url, string? referer, Action<string>? log, CancellationToken ct)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(30));

                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (referer != null)
                {
                    try { req.Headers.Add("Referer", referer); } catch { }
                }

                using var resp = await _coverClient.SendAsync(req, cts.Token);
                resp.EnsureSuccessStatusCode();
                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                if (bytes.Length == 0) return null;

                if (attempt > 1) log?.Invoke($"Cover OK on attempt {attempt} ({bytes.Length / 1024}KB)");
                else log?.Invoke($"Cover OK ({bytes.Length / 1024}KB)");
                return bytes;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // user cancelled — propagate
            }
            catch (Exception ex) when (attempt < 3)
            {
                log?.Invoke($"[Cover attempt {attempt}/3 failed: {ex.Message} — retrying...]");
                await Task.Delay(1500 * attempt, ct);
            }
            catch (Exception ex)
            {
                log?.Invoke($"Cover HTTP failed after 3 attempts: {ex.Message}");
                return null;
            }
        }

        return null; // unreachable but satisfies compiler
    }

    /// <summary>
    /// Detects an image MIME type from its magic bytes (defaults to JPEG). The URL extension is
    /// not trusted because some CDNs serve images from extension-less/PHP script URLs.
    /// </summary>
    private static string DetectImageMime(byte[] bytes)
    {
        string mime = "image/jpeg";
        if (bytes.Length >= 4)
        {
            if      (bytes[0] == 0x89 && bytes[1] == 0x50) mime = "image/png";
            else if (bytes[0] == 0xFF && bytes[1] == 0xD8) mime = "image/jpeg";
            else if (bytes[0] == 0x47 && bytes[1] == 0x49) mime = "image/gif";
            else if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46) mime = "image/webp"; // RIFF
            else if (bytes.Length >= 12 && bytes[4] == 0x66 && bytes[5] == 0x74 && bytes[6] == 0x79 && bytes[7] == 0x70) mime = "image/avif";
        }
        return mime;
    }

    public async Task DownloadCoverAsync(string? coverUrl, Action<string>? log = null, CancellationToken ct = default)
    {
        var (bytes, mime) = await DownloadCover(coverUrl, log, ct);
        LastCoverBytes = bytes;
        LastCoverMime = mime;
    }

    private static void EnsureCheckpointDirectory(string checkpointPath)
    {
        string? dir = Path.GetDirectoryName(checkpointPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    /// <summary>
    /// Builds an EPUB and verifies it is a well-formed, readable ZIP archive.
    /// Retries the build once on validation failure, then throws <see cref="InvalidOperationException"/>
    /// so callers keep the checkpoint intact for retry.
    ///
    /// The archive is built to a sibling ".tmp" file and only moved onto
    /// <paramref name="outputPath"/> once validation passes, so an interruption (crash,
    /// disk full, Ctrl+C) can never leave a truncated EPUB at the final path that
    /// <c>IsEpubAlreadyDownloaded</c> would later mistake for a completed download.
    /// </summary>
    private static void BuildAndValidateEpub(
        string outputPath,
        string title,
        string titleEn,
        string author,
        string authorEn,
        List<(int Idx, string Title, string Text)> chapters,
        byte[]? coverBytes,
        string coverMime,
        bool translate,
        int? lockedFromChapter,
        Action<string>? log)
    {
        string tempPath = outputPath + ".tmp";
        try
        {
            // The destination folder may not exist yet (e.g. a relocated/missing Downloads
            // folder); create it so the writes below fail on real errors, not a missing path.
            EpubPathHelpers.EnsureParentDirectory(outputPath);
            if (File.Exists(tempPath)) File.Delete(tempPath);
            EpubBuilder.Build(tempPath, title, titleEn, author, authorEn,
                chapters, coverBytes, coverMime, translate, lockedFromChapter);

            log?.Invoke("Validating EPUB...");
            var validation = EpubValidator.Validate(tempPath);
            if (!validation.IsValid)
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
                EpubBuilder.Build(tempPath, title, titleEn, author, authorEn,
                    chapters, coverBytes, coverMime, translate, lockedFromChapter);
                validation = EpubValidator.Validate(tempPath);
            }

            if (!validation.IsValid)
                throw new InvalidOperationException(
                    "The generated EPUB failed validation: " +
                    string.Join(" | ", validation.Errors));

            // Publish only a complete archive: the destination never holds a partial file.
            File.Move(tempPath, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
    }

    public static ISiteAdapter DetectAdapter(string url) =>
        Adapters.FirstOrDefault(a => a.Matches(url))
        ?? throw new Exception($"No supported adapter for URL: {url}\nSupported: {string.Join(", ", Adapters.Select(a => a.SiteName))}");

    private static string? TryExtractCover(string html, string baseUrl)
    {
        var og = Regex.Match(html, @"<meta[^>]+property=[""']og:image[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!og.Success)
            og = Regex.Match(html, @"<meta[^>]+content=[""']([^""']+)[""'][^>]+property=[""']og:image[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (og.Success) return og.Groups[1].Value.Trim();

        var img = Regex.Match(html, @"<img[^>]+src=[""']([^""']+cover[^""']*)[""']", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (img.Success)
        {
            string src = img.Groups[1].Value.Trim();
            return AdapterHelpers.ResolveUrl(baseUrl, src);
        }
        return null;
    }

    /// <summary>
    /// Cover extractor for hint pages (e.g. quanben.io non-AMP book info page).
    /// Looks for the CDN thumbnail img tag first, then falls back to any image URL.
    /// </summary>
    private static string? TryExtractCoverFromHint(string html)
    {
        // quanben.io CDN: img.c0m.io/quanben.io/upload/thumbnail/...
        var cdnM = Regex.Match(html,
            @"src=[""'](https?://img\.c0m\.io/[^""']+)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (cdnM.Success) return cdnM.Groups[1].Value.Trim();

        // Any absolute img src that looks like an image file
        var imgM = Regex.Match(html,
            @"<img[^>]+src=[""'](https?://[^""']+\.(?:jpg|jpeg|png|webp|gif))[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (imgM.Success) return imgM.Groups[1].Value.Trim();

        return null;
    }
}
