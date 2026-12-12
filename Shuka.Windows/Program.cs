using System.Text;
using Shuka;
using Shuka.Core;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
Console.OutputEncoding = Encoding.UTF8;

// One-time upgrade: relocate checkpoints out of the OS temp dir into %LocalAppData%\Shuka
// (temp can be wiped by Storage Sense / Disk Cleanup mid-download) and convert any legacy
// single-file checkpoints to the current per-chapter layout so in-progress downloads resume.
CheckpointService.MigrateLegacyDirectory(
    ShukaPaths.CheckpointDir,
    Path.Combine(Path.GetTempPath(), "ShukaCache"));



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

// ── --help / -h / /?: print CLI usage and exit ───────────────────────────────
if (args.Length >= 1 && (args[0].Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                         args[0].Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                         args[0].Equals("/?", StringComparison.OrdinalIgnoreCase)))
{
    PrintUsage();
    return;
}

// Load translator engine preference (persisted in %LocalAppData%\Shuka\translator-settings.json)
var translatorSettings = TranslatorSettings.Load();

// Apply any user-configured translation API keys (BYOK) to the shared core translator.
translatorSettings.Apply();

// Background release check (non-blocking; notice is stored and rendered safely by TUI/CLI).
ReleaseUpdateService.StartBackgroundCheck();

// ── Usage ─────────────────────────────────────────────────────────────────────
if (args.Length == 0 && !sampleOnly)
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
    await using var translatorTui = new WindowsTranslator(translatorSettings, googleTui);
    var             downloaderTui = new Downloader(fetcherTui, translatorTui, httpClientTui);

    await Tui.RunAsync(downloaderTui, translate, translatorSettings);
    return;
}

// ── --clear-cache / --clear-checkpoints: clear checkpoint cache ────────────────
if (args.Length >= 1 && (args[0].Equals("--clear-cache", StringComparison.OrdinalIgnoreCase) ||
                         args[0].Equals("--clear-checkpoints", StringComparison.OrdinalIgnoreCase)))
{
    int count = CheckpointService.ClearAll(ShukaPaths.CheckpointDir);
    // Also sweep the legacy temp location so stale checkpoints there are removed too.
    count += CheckpointService.ClearAll(Path.Combine(Path.GetTempPath(), "ShukaCache"));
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
    await using var dbgFetcher = new PlaywrightFetcher(sc, Console.WriteLine);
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

await using var fetcher    = new PlaywrightFetcher(siteClient, Console.WriteLine);
var             googleCli  = new Translator(httpClient);
await using var translator = new WindowsTranslator(translatorSettings, googleCli);
var             downloader = new Downloader(fetcher, translator, httpClient);

// ── --sample mode ─────────────────────────────────────────────────────────────
if (sampleOnly)
{
    if (args.Length == 0) { Console.WriteLine("Error: --sample requires a novel URL."); return; }
    string sampleUrl = args[0];
    string? outFile = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1]) ? args[1] : null;
    Console.WriteLine("=== Generating Sample EPUB from checkpoint ===");
    await downloader.GenerateSampleEpubAsync(sampleUrl, outFile, translate);
    PrintPendingUpdateNotice();
    return;
}

// ── --batch mode ──────────────────────────────────────────────────────────────
if (args[0].Equals("--batch", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length < 2) { Console.WriteLine("Error: --batch requires a file path."); return; }

    var importResult = BatchStateService.ImportFromFile(args[1]);
    if (importResult.Error != null) { Console.WriteLine($"Error: {importResult.Error}"); return; }

    foreach (var warning in importResult.Warnings)
        Console.WriteLine($"  [skip] {warning}");

    if (importResult.Novels.Count == 0) { Console.WriteLine("No URLs found in batch file."); return; }
    Console.WriteLine($"Batch mode: {importResult.Novels.Count} book(s) found.\n");

    Console.WriteLine("=== Phase 1: Gathering book info ===");
    var books = new List<BookInfo>();
    foreach (var item in importResult.Novels)
    {
        try
        {
            var book = await downloader.GatherBookInfoAsync(item.Url, item.ChapterLimit, item.Cover, item.ChapterFrom);
            if (book.Total == 0)
            {
                Console.WriteLine($"  [skip] {item.Url} — no chapters found (requested: {ChapterRange.FormatChapterRange(item.ChapterFrom, item.ChapterLimit)})");
                continue;
            }
            await downloader.EnsureBookTitleTranslatedAsync(book, translate);
            books.Add(book);
        }
        catch (Exception ex) { Console.WriteLine($"  [skip] {item.Url} — {ex.Message}"); }
    }

    Console.WriteLine("\n=== Books to download ===");
    for (int i = 0; i < books.Count; i++)
    {
        var b = books[i];
        string done = Downloader.IsEpubAlreadyDownloaded(b) ? "  [already downloaded]" : "";
        string rangeNote = (b.ChapterFrom > 0 || b.ChapterLimit > 0)
            ? $" (range: {ChapterRange.FormatChapterRange(b.ChapterFrom, b.ChapterLimit)})"
            : "";
        string displayTitle = !string.IsNullOrWhiteSpace(b.TitleEn) && b.TitleEn != b.Title
            ? $"{b.TitleEn} ({b.Title})"
            : b.Title;
        Console.WriteLine($"  [{i + 1}] {displayTitle} by {b.Author} — {b.Total} chapters{rangeNote}" +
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
            string skipTitle = b.TitleEn ?? b.Title;
            Console.WriteLine($"\n[{i + 1}/{books.Count}] [skip] {skipTitle} — EPUB already exists (previously completed)");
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
    PrintPendingUpdateNotice();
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
        if (!ChapterRange.TryParseChapterRange(args[1], out chapterFrom, out chapterLimit))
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

    if (book.Total == 0) { Console.WriteLine("No chapters found."); PrintPendingUpdateNotice(); return; }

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
    PrintPendingUpdateNotice();
}

static void PrintUsage()
{
    Console.WriteLine(
        """
        Shuka — novel downloader (Windows CLI)

        USAGE
          Shuka                                            Launch the interactive TUI
          Shuka <url> [range] [out.epub] [cover-url]       Download one novel to an EPUB
          Shuka --batch <file>                             Download every novel listed in a file
          Shuka --sample <url> [out.epub]                  Build a sample EPUB from saved checkpoints

        OPTIONS
          --no-translate, --original   Keep the source language (skip machine translation)
          --sample                     Sample-EPUB mode (see above)
          --help, -h                   Show this help and exit

        CHAPTER RANGE (2nd positional argument; "0" or omitted = all chapters)
          N          First N chapters (e.g. 200)
          FROM-TO    Chapters FROM through TO (e.g. 100-200)
          FROM-end   Chapter FROM to the end of the novel

        BATCH FILE (--batch)
          One novel per line: <url> [range] [cover-url]
          Blank lines and lines starting with '#' are ignored.
          A .json file (or one starting with { / [) is read as a JSON queue instead,
          with fields: url, chapterFrom, chapterLimit, cover.

        MAINTENANCE / DEBUG
          --clear-cache, --clear-checkpoints   Delete all saved download checkpoints
          --solve-cf <url>                     Open a browser to solve a Cloudflare challenge
          --solve-noveldex <url>               Open a browser to load a noveldex chapter
          --dump-html <url>                    Fetch a URL with Playwright and save its HTML
          playwright install                   Install the Playwright browser (installer use)

        EXAMPLES
          Shuka https://www.69shuba.com/book/90488.htm
          Shuka https://czbooks.net/n/clgajm 100-200 "My Novel.epub"
          Shuka --sample https://czbooks.net/n/clgajm
          Shuka --batch novels.txt
        """);
}

static void PrintPendingUpdateNotice()
{
    if (ReleaseUpdateService.PendingNotice is not { } update)
        return;

    try
    {
        Console.WriteLine();
        Console.WriteLine(update.Message);
        Console.WriteLine("Open releases: https://github.com/seizue/Shuka/releases");
        Console.WriteLine();
    }
    catch
    {
        // Keep CLI flow resilient if console output fails.
    }
}
