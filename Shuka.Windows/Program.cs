using System.Text;
using Shuka;
using Shuka.Core;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Console.OutputEncoding = Encoding.UTF8;



// Parse translation flags & sample flag
bool translate = true;
bool sampleOnly = false;
var argsList = args.ToList();
if (argsList.RemoveAll(arg => arg.Equals("--no-translate", StringComparison.OrdinalIgnoreCase) ||
                             arg.Equals("--original", StringComparison.OrdinalIgnoreCase)) > 0)
{
    translate = false;
}
if (argsList.RemoveAll(arg => arg.Equals("--sample", StringComparison.OrdinalIgnoreCase)) > 0)
{
    sampleOnly = true;
}
args = argsList.ToArray();

// Load translator engine preference (persisted in %LocalAppData%\Shuka\translator-settings.json)
var translatorSettings = TranslatorSettings.Load();

// Background release check (non-blocking).
ReleaseUpdateService.StartBackgroundCheck(message =>
{
    try
    {
        Console.WriteLine();
        Console.WriteLine(message);
        Console.WriteLine("Open releases: https://github.com/seizue/Shuka/releases");
        Console.WriteLine();
    }
    catch
    {
        // Keep CLI flow resilient if console output fails.
    }
});

// ── Usage ─────────────────────────────────────────────────────────────────────
if (args.Length == 0)
{
    // No arguments — launch the interactive TUI
    var siteHandlerTui = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
    using var siteClientTui = new HttpClient(siteHandlerTui) { Timeout = TimeSpan.FromSeconds(30) };
    siteClientTui.DefaultRequestHeaders.Add("User-Agent",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
    siteClientTui.DefaultRequestHeaders.Add("Accept-Language", "zh-TW,zh;q=0.9,zh-CN;q=0.8");
    siteClientTui.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");

    var httpHandlerTui = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
    using var httpClientTui = new HttpClient(httpHandlerTui) { Timeout = TimeSpan.FromSeconds(45) };
    httpClientTui.DefaultRequestHeaders.Add("User-Agent",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");

    await using var fetcherTui    = new PlaywrightFetcher(siteClientTui);
    var             googleTui     = new Translator(httpClientTui);
    var             translatorTui = new WindowsTranslator(translatorSettings, googleTui);
    var             downloaderTui = new Downloader(fetcherTui, translatorTui, httpClientTui);

    await Tui.RunAsync(downloaderTui, translate, translatorSettings);
    return;
}

// ── --clear-cache / --clear-checkpoints: clear checkpoint cache ────────────────
if (args.Length >= 1 && (args[0].Equals("--clear-cache", StringComparison.OrdinalIgnoreCase) ||
                         args[0].Equals("--clear-checkpoints", StringComparison.OrdinalIgnoreCase)))
{
    string cacheDir = Path.Combine(Path.GetTempPath(), "ShukaCache");
    int count = CheckpointService.ClearAll(cacheDir);
    Console.WriteLine($"[Shuka] Cleared {count} checkpoint cache file(s).");
    return;
}

// ── Playwright browser install passthrough (used by installer) ────────────────
if (args.Length >= 2 && args[0] == "playwright" && args[1] == "install")
{
    Environment.Exit(Microsoft.Playwright.Program.Main(args.Skip(1).ToArray()));
    return;
}

// ── --solve-cf: manual CF challenge solver ────────────────────────────────────
if (args.Length >= 2 && args[0] == "--solve-cf")
{
    await PlaywrightFetcher.SolveCfInteractiveAsync(args[1]);
    return;
}

// ── --solve-noveldex: open browser so user can load a noveldex chapter ────────
if (args.Length >= 2 && args[0] == "--solve-noveldex")
{
    Console.WriteLine("Open the chapter page in the browser, let it fully load, then press Enter.");
    await PlaywrightFetcher.SolveNoveldexInteractiveAsync(args[1]);
    return;
}

// ── --dump-html: debug — fetch a URL with Playwright and dump HTML to file ────
if (args.Length >= 2 && args[0] == "--dump-html")
{
    var sh = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
    using var sc = new HttpClient(sh);
    sc.DefaultRequestHeaders.Add("User-Agent",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
    await using var dbgFetcher = new PlaywrightFetcher(sc);
    Console.WriteLine($"Fetching: {args[1]}");
    string dumpHtml = await dbgFetcher.FetchAsync(args[1]);
    string dumpPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "shuka-dump.html");
    File.WriteAllText(dumpPath, dumpHtml, Encoding.UTF8);
    Console.WriteLine($"Dumped {dumpHtml.Length} bytes → {dumpPath}");
    return;
}

// ── HTTP clients ──────────────────────────────────────────────────────────────
var siteHandler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
using var siteClient = new HttpClient(siteHandler) { Timeout = TimeSpan.FromSeconds(30) };
siteClient.DefaultRequestHeaders.Add("User-Agent",
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
siteClient.DefaultRequestHeaders.Add("Accept-Language", "zh-TW,zh;q=0.9,zh-CN;q=0.8");
siteClient.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");

var httpHandler = new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All };
using var httpClient = new HttpClient(httpHandler) { Timeout = TimeSpan.FromSeconds(45) };
httpClient.DefaultRequestHeaders.Add("User-Agent",
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");

await using var fetcher    = new PlaywrightFetcher(siteClient);
var             googleCli  = new Translator(httpClient);
var             translator = new WindowsTranslator(translatorSettings, googleCli);
var             downloader = new Downloader(fetcher, translator, httpClient);

// ── --sample mode ─────────────────────────────────────────────────────────────
if (sampleOnly)
{
    if (args.Length == 0) { Console.WriteLine("Error: --sample requires a novel URL."); return; }
    string sampleUrl = args[0];
    string? outFile = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : null;
    Console.WriteLine("=== Generating Sample EPUB from checkpoint ===");
    await downloader.GenerateSampleEpubAsync(sampleUrl, outFile, translate);
    return;
}

// ── --batch mode ──────────────────────────────────────────────────────────────
if (args[0].Equals("--batch", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length < 2) { Console.WriteLine("Error: --batch requires a file path."); return; }
    if (!File.Exists(args[1])) { Console.WriteLine($"Error: file not found: {args[1]}"); return; }

    var lines = File.ReadAllLines(args[1])
        .Select(l => l.Trim())
        .Where(l => l.Length > 0 && !l.StartsWith('#'))
        .ToList();

    if (lines.Count == 0) { Console.WriteLine("No URLs found in batch file."); return; }
    Console.WriteLine($"Batch mode: {lines.Count} book(s) found.\n");

    Console.WriteLine("=== Phase 1: Gathering book info ===");
    var books = new List<BookInfo>();
    foreach (var line in lines)
    {
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        string url = parts[0];
        int chapterFrom = 0, chapterLimit = 0;
        string? coverUrl = null;

        if (parts.Length >= 2)
        {
            if (Downloader.TryParseChapterRange(parts[1], out int from, out int limit))
            {
                chapterFrom = from;
                chapterLimit = limit;
                if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]))
                    coverUrl = parts[2];
            }
            else if (parts[1].StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                coverUrl = parts[1];
            }
            else
            {
                Console.WriteLine($"  [skip] {line} — invalid chapter range '{parts[1]}' (use e.g. 50 or 100-200)");
                continue;
            }
        }

        try
        {
            var book = await downloader.GatherBookInfoAsync(url, chapterLimit, coverUrl, chapterFrom);
            if (book.Total == 0)
            {
                Console.WriteLine($"  [skip] {url} — no chapters found (requested: {Downloader.FormatChapterRange(chapterFrom, chapterLimit)})");
                continue;
            }
            books.Add(book);
        }
        catch (Exception ex) { Console.WriteLine($"  [skip] {url} — {ex.Message}"); }
    }

    Console.WriteLine("\n=== Books to download ===");
    for (int i = 0; i < books.Count; i++)
    {
        var b = books[i];
        string done = Downloader.IsEpubAlreadyDownloaded(b) ? "  [already downloaded]" : "";
        string rangeNote = (b.ChapterFrom > 0 || b.ChapterLimit > 0)
            ? $" (range: {Downloader.FormatChapterRange(b.ChapterFrom, b.ChapterLimit)})"
            : "";
        Console.WriteLine($"  [{i + 1}] {b.Title} by {b.Author} — {b.Total} chapters{rangeNote}" +
                          $" — cover: {(b.CoverUrl != null ? "found" : "none")} {done}");
    }
    Console.WriteLine();

    Console.WriteLine("=== Phase 2: Downloading & building EPUBs ===");
    int completed = 0, skippedDone = 0, failedCount = 0;
    var failedBooks = new List<BookInfo>();
    for (int i = 0; i < books.Count; i++)
    {
        var b = books[i];

        // Skip novels whose EPUB already exists — completed in a previous run.
        // Partially-downloaded novels are NOT skipped here: their chapter
        // checkpoints resume automatically inside ProcessBookAsync.
        if (Downloader.IsEpubAlreadyDownloaded(b))
        {
            Console.WriteLine($"\n[{i + 1}/{books.Count}] [skip] {b.Title} — EPUB already exists (previously completed)");
            skippedDone++;
            continue;
        }

        Console.WriteLine($"\n[{i + 1}/{books.Count}]");
        try
        {
            await downloader.ProcessBookAsync(b, null, translate);
            completed++;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  [error] {books[i].Title}: {ex.Message}");
            failedCount++;
            failedBooks.Add(b);
        }
    }

    Console.WriteLine("\nBatch complete.");
    Console.WriteLine($"  Downloaded: {completed}   Already done (skipped): {skippedDone}   Failed: {failedCount}");
    if (failedBooks.Count > 0)
    {
        Console.WriteLine("\nFailed novel(s):");
        foreach (var fb in failedBooks)
            Console.WriteLine($"  - {fb.Title}  ({fb.IndexUrl})");
        Console.WriteLine("\nRe-run the same --batch command to retry the failed novel(s).");
        Console.WriteLine("Completed novels are skipped automatically; interrupted ones resume from their checkpoints.");
    }
    return;
}

// ── Single book mode ──────────────────────────────────────────────────────────
{
    string  indexUrl  = args[0];
    string? outFile   = args.Length > 2 && !string.IsNullOrWhiteSpace(args[2]) ? args[2] : null;
    string? coverUrl  = args.Length > 3 && !string.IsNullOrWhiteSpace(args[3]) ? args[3] : null;

    // Parse chapter arg: "200" = first 200, "100-200" = chapters 100 to 200
    int chapterLimit = 0;
    int chapterFrom  = 0;
    if (args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]))
    {
        if (!Downloader.TryParseChapterRange(args[1], out chapterFrom, out chapterLimit))
        {
            Console.WriteLine("Invalid range format. Use: 100-200");
            return;
        }
    }

    Console.WriteLine("=== Phase 1: Gathering book info ===");
    var book = await downloader.GatherBookInfoAsync(indexUrl, chapterLimit, coverUrl, chapterFrom);

    Console.WriteLine($"  Title:    {book.Title}");
    Console.WriteLine($"  Author:   {book.Author}");
    Console.WriteLine($"  Chapters: {book.Total} (of {book.ChapterUrls.Count} found)" +
                      (chapterFrom > 0 ? $" starting from ch{chapterFrom}" : ""));
    Console.WriteLine($"  Cover:    {book.CoverUrl ?? "none (will generate)"}");
    Console.WriteLine();

    if (book.Total == 0) { Console.WriteLine("No chapters found."); return; }

    Console.WriteLine("=== Phase 2: Downloading & building EPUB ===");
    try
    {
        await downloader.ProcessBookAsync(book, outFile, translate);
    }
    catch (LocalAiNotInstalledException ex)
    {
        Console.WriteLine($"\n[Error] {ex.Message}");
        Console.WriteLine("Google Translate hit rate limits and online fallbacks failed.");
        Console.WriteLine("To download the Local AI offline fallback model (~468MB), run Shuka and select 'Translation Engine' -> 'Use Local AI · Qwen2.5'.");
    }
}
