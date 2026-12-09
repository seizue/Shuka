using System.Reflection;
using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

/// <summary>
/// Settings, diagnostics, and informational screens for the Windows TUI:
/// Cloudflare bypass, Playwright browser status, supported sites,
/// translation engine configuration, logs viewer, and About.
/// </summary>
internal static class SettingsScreens
{
    private static readonly (string Site, string ExampleUrl, string Notes)[] SupportedSites =
    [
        ("52shuku.net",         "https://www.52shuku.net/bl/09_b/bkd7d.html",           ""),
        ("czbooks.net",         "https://czbooks.net/n/clgajm",                         "[yellow]CF bypass[/]"),
        ("dmxs.org",            "https://www.dmxs.org/GLBH/1840.html",                  ""),
        ("69shuba.com",         "https://www.69shuba.com/book/90488.htm",               "[yellow]CF bypass[/]"),
        ("quanben.io",          "https://www.quanben.io/n/aoshidanshen/list.html",      ""),
        ("situu.cc",            "https://www.situu.cc/5_5792/",                         "[red]Down[/]"),
        ("yamibo.com",          "https://www.yamibo.com/novel/267137",                  ""),
        ("zhenhunxiaoshuo.com", "https://www.zhenhunxiaoshuo.com/tadeshantadehai/",     ""),
        ("noveldex.io",         "https://noveldex.io/novel/some-novel",                 "[yellow]WebView (JS)[/]"),
        ("shubaow.net",         "https://www.shubaow.net/book/1669.html",               "[yellow]CF bypass[/]"),
        ("sto9.com",            "https://sto9.com/book/17758.html",                     ""),
        ("ishuku.net",          "https://ishuku.net/books/jE2atSUSMoWh",                ""),
        ("fushuw.org",          "https://m.fushuw.org/chuanyuechongsheng/41341.html",   ""),
        ("jpxs123.com",         "https://jpxs123.com/cyjk/11624.html",                  ""),
        ("uukanshu.cc",         "https://uukanshu.cc/book/27853/",                      ""),
    ];

    // ── Fix Cloudflare ────────────────────────────────────────────────────────

    public static async Task RunSolveCfAsync(Downloader? downloader = null)
    {
        TuiUi.RenderScreenHeader("Fix Cloudflare");
        AnsiConsole.MarkupLine("[grey]Opens a visible browser window so you can solve the Cloudflare challenge.[/]");
        AnsiConsole.MarkupLine("[grey]After the page loads, come back here and press Enter.[/]\n");

        if (!TuiUi.PromptContinueOrBack("[grey]Ready to open the browser for Cloudflare bypass.[/]"))
            return;

        string rawUrl = AnsiConsole.Prompt(
            new TextPrompt<string>("[cyan]Site URL[/] [dim](e.g. https://www.69shuba.com, blank = cancel)[/]:")
                .AllowEmpty()).Trim();
        if (string.IsNullOrWhiteSpace(rawUrl)) return;

        if (!TryNormalizeHttpUrl(rawUrl, out string url))
        {
            AnsiConsole.MarkupLine("\n[red]✗ Invalid URL. Enter a valid http:// or https:// site address (e.g. https://www.69shuba.com).[/]");
            TuiUi.WaitForKey();
            return;
        }

        try
        {
            if (downloader != null)
                await downloader.Fetcher.ResetBrowserContextAsync();

            await PlaywrightFetcher.SolveCfInteractiveAsync(url);
            AnsiConsole.MarkupLine("\n[green]✓ Cloudflare cookies saved. Downloads should now work.[/]");
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n[red]✗ Failed to open or load page: {Markup.Escape(ex.Message)}[/]");
        }
        TuiUi.WaitForKey();
    }

    private static bool TryNormalizeHttpUrl(string input, out string normalizedUrl)
    {
        normalizedUrl = "";
        string trimmed = input.Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) return false;

        if (!trimmed.Contains("://", StringComparison.Ordinal))
            trimmed = "https://" + trimmed;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
        if (string.IsNullOrWhiteSpace(uri.Host) || (!uri.Host.Contains('.') && !uri.IsLoopback)) return false;

        normalizedUrl = uri.AbsoluteUri;
        return true;
    }

    // ── Browser status ────────────────────────────────────────────────────────

    public static async Task RunBrowserStatusAsync()
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Browser (Cloudflare Engine)");

            var status = PlaywrightFetcher.GetPlaywrightStatus();

            string browserStatus = status.BrowserFound
                ? "[bold green]✓ Installed[/]"
                : "[bold red]✗ Not found[/]";

            string versionStatus;
            if (!status.BrowserFound)
                versionStatus = "[red]—[/]";
            else if (string.IsNullOrEmpty(status.InstalledVersion))
                versionStatus = "[yellow]Unknown (no marker)[/]";
            else if (status.UpToDate)
                versionStatus = $"[green]{Markup.Escape(status.InstalledVersion)}[/] [dim](up to date)[/]";
            else
                versionStatus = $"[yellow]{Markup.Escape(status.InstalledVersion)}[/] [dim]→ update available: [/][white]{Markup.Escape(status.DllVersion)}[/]";

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Status   [/]  {browserStatus}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Installed[/]  {versionStatus}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Required [/]  [dim]{Markup.Escape(status.DllVersion)}[/]");
            AnsiConsole.WriteLine();

            if (!status.UpToDate)
            {
                string prompt = status.BrowserFound
                    ? $"[yellow]⚠  An update is available[/] [dim]({Markup.Escape(status.InstalledVersion)} → {Markup.Escape(status.DllVersion)})[/]. Update now for best Cloudflare bypass performance."
                    : "[red]✗  No browser found.[/] Install it so Cloudflare-protected sites work.";
                AnsiConsole.MarkupLine($"  {prompt}\n");
            }

            var choices = new List<string>();
            if (!status.UpToDate)
                choices.Add(status.BrowserFound ? "Update browser" : "Install browser");
            choices.Add("Back to menu");

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                    .AddChoices(choices));

            if (action == "Back to menu") return;

            AnsiConsole.WriteLine();
            bool success = false;
            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("indianred1"))
                .StartAsync("[grey]Installing Chromium browser...[/]", async ctx =>
                {
                    await Task.Run(() =>
                    {
                        success = PlaywrightFetcher.InstallOrUpdateChromium(msg =>
                        {
                            ctx.Status($"[grey]{Markup.Escape(msg)}[/]");
                        });
                    });
                    ctx.Status(success ? "[green]Done.[/]" : "[red]Failed.[/]");
                });

            AnsiConsole.WriteLine();
            if (success)
            {
                AnsiConsole.MarkupLine("[bold green]✓ Browser installed/updated successfully.[/]");
                AnsiConsole.MarkupLine("[dim]  Refreshing status...[/]");
                await Task.Delay(1000);
                continue;
            }

            AnsiConsole.MarkupLine("[bold red]✗ Installation failed.[/]");
            AnsiConsole.MarkupLine("[dim]  Check your internet connection and try again, or run:[/]");
            AnsiConsole.MarkupLine("[dim]  Shuka.exe playwright install chromium[/]");
            TuiUi.WaitForKey();
            return;
        }
    }

    // ── View supported sites ──────────────────────────────────────────────────

    public static void RunViewSites()
    {
        TuiUi.RenderScreenHeader("Supported Sites");

        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[grey]Site[/]"))
            .AddColumn(new TableColumn("[grey]Example URL[/]"))
            .AddColumn(new TableColumn("[grey]Notes[/]").Centered());

        foreach (var (site, exampleUrl, notes) in SupportedSites)
            table.AddRow($"[cyan]{site}[/]", $"[dim]{exampleUrl}[/]", notes);

        AnsiConsole.Write(table);
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[grey]Sites marked [/][yellow]CF bypass[/][grey] require running [/][indianred1]Fix Cloudflare[/][grey] once before downloading.[/]");
        TuiUi.WaitForKey();
    }

    // ── Translation Engine ────────────────────────────────────────────────────

    public static async Task RunTranslationEngineAsync(TranslatorSettings settings)
    {
        using var localLlama = new LocalLlamaTranslator();

        while (true)
        {
            TuiUi.RenderScreenHeader("Translation Engine");

            string activeEngine = settings.Engine switch
            {
                TranslatorEngine.Google              => "[green]Google (scraper)[/]",
                TranslatorEngine.LocalLlama          => "[magenta1]Local AI · Qwen2.5 (offline)[/]",
                TranslatorEngine.PlaywrightTranslate => "[yellow]Browser Translate (Playwright)[/]",
                _                                    => settings.Engine.ToString()
            };
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Active engine  [/]  {activeEngine}");

            string llamaStatus = localLlama.IsModelDownloaded()
                ? "[green]✓ Downloaded[/]"
                : "[yellow]✗ Not downloaded (~468MB)[/]";
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Local AI model [/]  {llamaStatus}");
            AnsiConsole.WriteLine();

            var choice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select an action:[/]")
                    .AddChoices(
                        "Use Google (scraper — default)",
                        "Use Browser Translate (Playwright — immune to rate limits)",
                        "Use Local AI · Qwen2.5 (on-device translation, no API key)",
                        "Back"));

            if (choice == "Back") return;

            if (choice.StartsWith("Use Google"))
            {
                settings.Engine = TranslatorEngine.Google;
                settings.Save();
                AnsiConsole.MarkupLine("\n[green]✓ Google set as active engine.[/]");
                await Task.Delay(800);
                continue;
            }

            if (choice.StartsWith("Use Browser Translate"))
            {
                settings.Engine = TranslatorEngine.PlaywrightTranslate;
                settings.Save();
                AnsiConsole.MarkupLine("\n[green]✓ Browser Translate set as active engine.[/]");
                AnsiConsole.MarkupLine("[dim]  Uses bundled Chromium — no 429 rate limits.[/]");
                AnsiConsole.MarkupLine("[dim]  First translation per session takes a few extra seconds to spin up.[/]");
                await Task.Delay(1500);
                continue;
            }

            if (choice.StartsWith("Use Local AI"))
            {
                if (!localLlama.IsModelDownloaded())
                {
                    if (!await EnsureLocalModelDownloadedAsync(localLlama))
                        continue;
                }

                settings.Engine = TranslatorEngine.LocalLlama;
                settings.Save();
                AnsiConsole.MarkupLine("[green]✓ Local AI (Qwen2.5) set as active engine.[/]");
                AnsiConsole.MarkupLine("[dim]  Runs 100% offline on CPU. First load takes a moment.[/]");
                await Task.Delay(1200);
            }
        }
    }

    private static async Task<bool> EnsureLocalModelDownloadedAsync(LocalLlamaTranslator localLlama)
    {
        AnsiConsole.MarkupLine("\n[yellow]⚠  Qwen2.5 model is not downloaded yet.[/]");
        AnsiConsole.MarkupLine("[dim]  Size: ~468MB. Stored in %LocalAppData%\\Shuka\\models\\[/]");
        AnsiConsole.WriteLine();

        var dlChoice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Download the Qwen2.5 model now?[/]")
                .AddChoices("Download now (~468MB)", "Cancel"));

        if (dlChoice == "Cancel") return false;

        bool dlOk = false;
        Exception? dlErr = null;

        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("indianred1"))
            .StartAsync("[grey]Downloading Qwen2.5 model...[/]", async ctx =>
            {
                try
                {
                    await localLlama.DownloadModelAsync(
                        msg => ctx.Status($"[grey]{Markup.Escape(msg)}[/]"),
                        CancellationToken.None);
                    dlOk = true;
                }
                catch (Exception ex) { dlErr = ex; }
            });

        if (!dlOk)
        {
            AnsiConsole.MarkupLine($"\n[red]✗ Download failed: {Markup.Escape(dlErr?.Message ?? "unknown")}[/]");
            TuiUi.WaitForKey("Press any key to continue...");
            return false;
        }

        AnsiConsole.MarkupLine("\n[green]✓ Qwen2.5 model downloaded.[/]");
        return true;
    }

    // ── Logs ──────────────────────────────────────────────────────────────────

    public static async Task RunViewLogsAsync()
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Logs");

            string logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shuka");

            if (!Directory.Exists(logDir))
                Directory.CreateDirectory(logDir);

            var logFiles = Directory.GetFiles(logDir, "*.log", SearchOption.TopDirectoryOnly)
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTime)
                .ToList();

            if (logFiles.Count == 0)
            {
                AnsiConsole.MarkupLine("  [green]✓ No log files found.[/]");
                AnsiConsole.MarkupLine($"  [dim]Log directory: {Markup.Escape(logDir)}[/]\n");

                var emptyChoice = AnsiConsole.Prompt(
                    TuiUi.CreateSelectionPrompt<string>("[grey]Options:[/]")
                        .AddChoices(
                            "Open logs folder in Explorer",
                            "Back to menu"));

                if (emptyChoice == "Open logs folder in Explorer")
                {
                    TuiUi.TryOpenPath(logDir);
                    continue;
                }
                return;
            }

            var prompt = TuiUi.CreateSelectionPrompt<string>("[grey]Select a log file to view:[/]");

            foreach (var file in logFiles)
                prompt.AddChoice($"{file.Name} ({FormatFileSize(file.Length)}, {file.LastWriteTime:yyyy-MM-dd HH:mm})");

            prompt.AddChoice("Open logs folder in Explorer");
            prompt.AddChoice("Back to menu");

            var picked = AnsiConsole.Prompt(prompt);
            if (picked == "Back to menu") return;

            if (picked == "Open logs folder in Explorer")
            {
                TuiUi.TryOpenPath(logDir);
                continue;
            }

            var selectedFile = logFiles.FirstOrDefault(f => picked.StartsWith(f.Name));
            if (selectedFile == null) continue;

            await DisplayLogFileAsync(selectedFile);
        }
    }

    private static string FormatFileSize(long bytes) => bytes switch
    {
        < 1024        => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        _             => $"{bytes / (1024.0 * 1024):F1} MB"
    };

    private static async Task DisplayLogFileAsync(FileInfo file)
    {
        while (true)
        {
            AnsiConsole.Clear();
            TuiUi.RenderHeader();
            AnsiConsole.MarkupLine($"[bold yellow]  Log:[/] [cyan]{Markup.Escape(file.Name)}[/]");
            AnsiConsole.MarkupLine($"  [dim]Path: {Markup.Escape(file.FullName)}[/]\n");

            file.Refresh();
            if (!file.Exists)
            {
                AnsiConsole.MarkupLine("  [yellow]Log file no longer exists.[/]");
                TuiUi.WaitForKey("  Press any key to return...");
                return;
            }

            string[] allLines;
            try
            {
                allLines = await File.ReadAllLinesAsync(file.FullName);
            }
            catch (Exception ex)
            {
                AnsiConsole.MarkupLine($"  [red]Error reading file: {Markup.Escape(ex.Message)}[/]");
                TuiUi.WaitForKey("  Press any key to return...");
                return;
            }

            if (allLines.Length == 0)
            {
                AnsiConsole.MarkupLine("  [grey](Log file is empty)[/]\n");
            }
            else
            {
                int take = Math.Min(30, allLines.Length);
                var displayLines = allLines.TakeLast(take).ToArray();
                string preview = string.Join("\n", displayLines.Select(Markup.Escape));

                var panel = new Panel(preview)
                    .Header(allLines.Length > take
                        ? $"[grey]Showing last {take} of {allLines.Length} lines[/]"
                        : $"[grey]{allLines.Length} line(s)[/]")
                    .BorderColor(Color.Grey)
                    .RoundedBorder();

                AnsiConsole.Write(panel);
                AnsiConsole.WriteLine();
            }

            var action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Actions:[/]")
                    .AddChoices(
                        "Open file in default editor",
                        "Clear / delete this log",
                        "Back to logs list"));

            if (action == "Back to logs list") return;

            if (action == "Open file in default editor")
            {
                TuiUi.TryOpenPath(file.FullName);
                continue;
            }

            if (action == "Clear / delete this log")
            {
                bool confirm = AnsiConsole.Confirm("  [yellow]Are you sure you want to delete this log file?[/]", false);
                if (confirm)
                {
                    try
                    {
                        File.Delete(file.FullName);
                        AnsiConsole.MarkupLine("\n  [green]✓ Log file deleted.[/]");
                        await Task.Delay(800);
                        return;
                    }
                    catch (Exception ex)
                    {
                        AnsiConsole.MarkupLine($"\n  [red]Failed to delete log: {Markup.Escape(ex.Message)}[/]");
                        await Task.Delay(1500);
                    }
                }
            }
        }
    }

    // ── About ─────────────────────────────────────────────────────────────────

    public static void RunAbout()
    {
        AnsiConsole.Clear();
        TuiUi.RenderHeader();

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        string versionStr = version is not null
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "unknown";

        AnsiConsole.MarkupLine($"[bold yellow]  About Shuka[/]  [dim]v{versionStr}[/]\n");

        AnsiConsole.MarkupLine(
            "  A cross-platform web novel downloader and machine translation (MTL) tool\n" +
            "  that converts Chinese web novels into English [bold].epub[/] for any e-reader.\n");

        AnsiConsole.MarkupLine(
            "  Available as a [indianred1]PowerShell CLI[/] for Windows and an [indianred1]Android app[/]\n" +
            "  built with [bold].NET MAUI[/].\n");

        AnsiConsole.MarkupLine(
            "  [grey]This is an open-source hobby project — built for fun and personal use.[/]\n");

        var infoTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .HideHeaders()
            .AddColumn(new TableColumn("").PadLeft(1))
            .AddColumn(new TableColumn(""));

        infoTable.AddRow(
            "[grey]Open Source[/]",
            "[link=https://github.com/seizue/Shuka][indianred1]github.com/seizue/Shuka[/][/]");
        infoTable.AddRow(
            "[grey]Releases (Windows CLI and Android)[/]",
            "[link=https://github.com/seizue/Shuka/releases][indianred1]github.com/seizue/Shuka/releases[/][/]");
        if (ReleaseUpdateService.PendingNotice is { } update)
        {
            infoTable.AddRow(
                "[yellow]Update Available[/]",
                $"[bold yellow]{Markup.Escape(update.Tag)}[/] — [link={update.ReleasePageUrl}][cyan]{Markup.Escape(update.ReleasePageUrl)}[/][/]");
        }

        AnsiConsole.Write(infoTable);
        AnsiConsole.WriteLine();
        TuiUi.WaitForKey();
    }
}
