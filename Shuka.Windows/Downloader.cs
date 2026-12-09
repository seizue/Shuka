using System.Text.RegularExpressions;
using Shuka.Core;

namespace Shuka;

/// <summary>
/// Windows CLI/TUI facade over <see cref="BookService"/>.
/// Wires <see cref="PlaywrightFetcher"/> and <see cref="WindowsTranslator"/> into the
/// shared core pipeline and handles Windows-specific console output, paths, and error logs.
/// </summary>
internal sealed class Downloader
{
    private readonly PlaywrightFetcher _fetcher;
    private readonly WindowsTranslator _translator;
    private readonly BookService       _bookService;

    public PlaywrightFetcher Fetcher    => _fetcher;
    public WindowsTranslator Translator => _translator;

    public Downloader(PlaywrightFetcher fetcher, WindowsTranslator translator, HttpClient http)
    {
        _fetcher     = fetcher;
        _translator  = translator;
        _bookService = new BookService(fetcher, translator);
    }

    /// <summary>Set after TUI-mode ProcessBookAsync if any chapters failed to translate.</summary>
    public string?   LastTranslationLogPath   { get; private set; }
    public List<int> LastTranslationFailures  => _bookService.LastTranslationFailures;
    public int       LastTranslationFailCount => _bookService.LastTranslationFailures.Count;

    // ── Book info ─────────────────────────────────────────────────────────────

    public Task<BookInfo> GatherBookInfoAsync(
        string indexUrl, int chapterLimit = 0, string? forceCoverUrl = null,
        int chapterFrom = 0, Action<string>? log = null, CancellationToken ct = default) =>
        _bookService.GatherBookInfo(
            indexUrl,
            chapterLimit,
            forceCoverUrl,
            log: log ?? (msg => Console.WriteLine($"  {msg}")),
            ct: ct,
            chapterFrom: chapterFrom);

    /// <summary>
    /// Ensures <see cref="BookInfo.TitleEn"/> is populated when translation is enabled so
    /// <see cref="IsEpubAlreadyDownloaded"/> resolves the same output filename as
    /// <see cref="BookService.ProcessBook"/>.
    /// </summary>
    public async Task EnsureBookTitleTranslatedAsync(BookInfo book, bool translate = true)
    {
        if (!BookService.ShouldTranslate(book.IndexUrl, translate))
            return;

        if (!string.IsNullOrWhiteSpace(book.TitleEn) && book.TitleEn != book.Title)
            return;

        try
        {
            string translated = await _translator.Translate(
                book.Title, msg => Console.WriteLine($"  {msg}"));
            if (!string.IsNullOrWhiteSpace(translated))
                book.TitleEn = translated.Trim();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  [Warning] Title translation failed for '{book.Title}': {ex.Message}");
        }
    }

    // ── Full pipeline ─────────────────────────────────────────────────────────

    /// <summary>CLI mode — prints progress to Console.</summary>
    public async Task ProcessBookAsync(BookInfo book, string? outFile = null, bool translate = true)
    {
        bool effectiveTranslate = BookService.ShouldTranslate(book.IndexUrl, translate);
        Console.WriteLine($"\n--- {book.Title} ({book.Total} chapters) [{book.Adapter.SiteName}] ---");

        string checkpointPath = GetCheckpointPath(book, effectiveTranslate);
        var t0 = DateTime.Now;

        var progress = new SyncProgress(p =>
        {
            if (p.Total <= 0) return;
            double elapsed = (DateTime.Now - t0).TotalSeconds;
            string eta = p.Current > 0
                ? $"~{TimeSpan.FromSeconds(elapsed / p.Current * (p.Total - p.Current)):mm\\:ss} left"
                : "";
            string phaseText = effectiveTranslate ? "Translating" : "Downloading";
            Console.Write($"\r  [{p.Current}/{p.Total}] {phaseText}... {eta}      ");
        });

        try
        {
            string path = await _bookService.ProcessBook(
                book,
                b => BuildOutputPath(b, outFile),
                progress: progress,
                log: msg => Console.WriteLine($"\n  {msg}"),
                ct: default,
                checkpointPath: checkpointPath,
                translate: effectiveTranslate);

            Console.WriteLine($"\n  Saved: {Path.GetFullPath(path)}");
        }
        catch (CloudflareBlockedException cfEx)
        {
            throw WrapCloudflareBlocked(cfEx);
        }
    }

    /// <summary>TUI mode — reports progress via callback instead of Console.Write.</summary>
    public async Task ProcessBookAsync(BookInfo book, string? outFile,
        Action<int, int, string> onProgress, bool translate = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        LastTranslationLogPath = null;

        bool effectiveTranslate = BookService.ShouldTranslate(book.IndexUrl, translate);
        string checkpointPath = GetCheckpointPath(book, effectiveTranslate);
        var progress = new SyncProgress(p => onProgress(p.Current, p.Total, p.Message));

        try
        {
            await _bookService.ProcessBook(
                book,
                b => BuildOutputPath(b, outFile),
                progress: progress,
                log: null,
                ct: ct,
                checkpointPath: checkpointPath,
                translate: translate);
        }
        catch (CloudflareBlockedException cfEx)
        {
            throw WrapCloudflareBlocked(cfEx);
        }

        // Write a translation error log only when failures occurred
        if (LastTranslationFailures.Count > 0)
        {
            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shuka");
            Directory.CreateDirectory(logDir);
            string logPath = Path.Combine(logDir, "translation-errors.log");

            var lines = new List<string>
            {
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Translation failures for: {book.IndexUrl}",
                $"  Title : {book.TitleEn ?? book.Title}",
                $"  Failed chapters ({LastTranslationFailures.Count}): {string.Join(", ", LastTranslationFailures)}",
                ""
            };
            await File.AppendAllLinesAsync(logPath, lines);

            // Surface the log path so the TUI can display it after download
            LastTranslationLogPath = logPath;
        }
    }

    /// <summary>
    /// Retranslates chapters that failed in the previous download run, updates the checkpoint,
    /// and rebuilds the final EPUB.
    /// </summary>
    public Task<(int resolvedCount, int remainingFailures)> RetranslateFailedChaptersAsync(
        Action<int, int, string>? onProgress = null,
        CancellationToken ct = default)
    {
        var book = _bookService.LastBook;
        if (book == null || _bookService.LastChapters == null || LastTranslationFailures.Count == 0)
            return Task.FromResult((0, 0));

        string checkpointPath = GetCheckpointPath(book, translate: true);
        IProgress<ProgressEventArgs>? progress = onProgress != null
            ? new SyncProgress(p => onProgress(p.Current, p.Total, p.Message))
            : null;

        return _bookService.RetranslateFailedChaptersAsync(
            checkpointPath: checkpointPath,
            progress: progress,
            ct: ct);
    }

    /// <summary>Generates a sample EPUB from already downloaded/checkpointed chapters.</summary>
    public async Task<string?> GenerateSampleEpubAsync(
        string indexUrl,
        string? outFile = null,
        bool translate = true,
        int chapterFrom = 0,
        int chapterLimit = 0,
        string? checkpointPath = null)
    {
        checkpointPath ??= GetCheckpointPath(indexUrl, translate, chapterFrom, chapterLimit);
        string? path = await _bookService.GenerateSampleEpubAsync(
            indexUrl,
            checkpointPath,
            (title, titleEn, count) => BuildSampleOutputPath(title, titleEn, outFile, count),
            translate,
            log: msg => Console.WriteLine($"  {msg}"));

        if (path != null)
            Console.WriteLine($"  Sample EPUB saved: {Path.GetFullPath(path)}");

        return path;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string GetCheckpointPath(BookInfo book, bool translate = true) =>
        GetCheckpointPath(book.IndexUrl, translate, book.ChapterFrom, book.ChapterLimit);

    private static string GetCheckpointPath(
        string indexUrl,
        bool translate = true,
        int chapterFrom = 0,
        int chapterLimit = 0)
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), "ShukaCache");
        Directory.CreateDirectory(cacheDir);
        return CheckpointService.GetCheckpointPath(cacheDir, indexUrl, translate, chapterFrom, chapterLimit);
    }

    private static Exception WrapCloudflareBlocked(CloudflareBlockedException cfEx) =>
        new(
            $"Download stopped: {cfEx.Message}\n" +
            "  → Return to the main menu, choose 'Fix Cloudflare (--solve-cf)', solve the challenge, then retry.",
            cfEx);

    private sealed class SyncProgress(Action<ProgressEventArgs> handler) : IProgress<ProgressEventArgs>
    {
        public void Report(ProgressEventArgs value) => handler(value);
    }

    /// <summary>
    /// Parses a chapter specification ("0"/empty = all, "50" = first 50, "243-244" = range, "243-end" = from 243 to end).
    /// </summary>
    public static bool TryParseChapterRange(string? input, out int chapterFrom, out int chapterLimit)
    {
        chapterFrom = 0;
        chapterLimit = 0;

        if (string.IsNullOrWhiteSpace(input))
            return true;

        string chapArg = input.Trim();
        if (chapArg.Contains('-'))
        {
            var parts = chapArg.Split('-');
            if (parts.Length == 2 &&
                int.TryParse(parts[0].Trim(), out int from) &&
                from >= 1)
            {
                if (parts[1].Trim().Equals("end", StringComparison.OrdinalIgnoreCase))
                {
                    chapterFrom = from;
                    chapterLimit = 0;
                    return true;
                }

                if (int.TryParse(parts[1].Trim(), out int to) && to >= from)
                {
                    chapterFrom = from;
                    chapterLimit = to - from + 1;
                    return true;
                }
            }
            return false;
        }

        if (int.TryParse(chapArg, out int limit) && limit >= 0)
        {
            chapterLimit = limit;
            return true;
        }

        return false;
    }

    /// <summary>Formats a chapter range for display (e.g. "all", "1-50", "243-244").</summary>
    public static string FormatChapterRange(int chapterFrom, int chapterLimit)
    {
        if (chapterFrom > 0 && chapterLimit > 0)
            return $"{chapterFrom}-{chapterFrom + chapterLimit - 1}";
        if (chapterFrom > 0)
            return $"{chapterFrom}-end";
        if (chapterLimit > 0)
            return $"1-{chapterLimit}";
        return "all";
    }

    /// <summary>Computes the EPUB output path for a book (used to detect already-completed downloads).</summary>
    public static string BuildOutputPath(BookInfo book, string? outFile)
    {
        if (outFile != null) return outFile;
        string safeName = Regex.Replace(book.TitleEn ?? book.Title,
            @"[\\/:*?""<>|]", "_").Trim('_');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = Regex.Match(book.IndexUrl, @"/([^/]+?)/?$").Groups[1].Value;
        int startCh = book.ChapterFrom > 0 ? book.ChapterFrom : 1;
        int endCh   = startCh + book.Total - 1;
        string rangeSuffix = (book.ChapterFrom > 0 || book.ChapterLimit > 0) && book.Total > 0
            ? $"_ch{startCh}-{endCh}"
            : "";
        string fileName = safeName[..Math.Min(safeName.Length, 60)] + rangeSuffix + ".epub";
        string downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Path.Combine(downloads, fileName);
    }

    /// <summary>
    /// True when the final EPUB for this book already exists in the Downloads folder —
    /// i.e. the novel was already downloaded successfully. Used by batch mode to
    /// skip completed novels on resume.
    /// </summary>
    public static bool IsEpubAlreadyDownloaded(BookInfo book, string? outFile = null)
    {
        try { return File.Exists(BuildOutputPath(book, outFile)); }
        catch { return false; }
    }

    private static string BuildSampleOutputPath(string title, string titleEn, string? outFile, int chapterCount)
    {
        if (outFile != null) return outFile;
        string safeName = Regex.Replace(titleEn ?? title,
            @"[\\/:*?""<>|]", "_").Trim('_');
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "unknown";
        string fileName = safeName[..Math.Min(safeName.Length, 50)] + $"_sample_ch1-{chapterCount}.epub";
        string downloads = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Path.Combine(downloads, fileName);
    }
}
