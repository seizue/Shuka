using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

/// <summary>
/// Interactive single-novel download screen, including checkpoint resume,
/// live progress/pause/export, Cloudflare recovery, and translation failure retries.
/// </summary>
internal static class SingleDownloadScreen
{
    public static async Task RunAsync(
        Downloader downloader,
        TranslatorSettings settings,
        bool defaultTranslate = true)
    {
        bool skipReadyPrompt = false;

        while (true)
        {
            TuiUi.RenderScreenHeader("Single Novel");

            if (!skipReadyPrompt && !TuiUi.PromptContinueOrBack("[grey]Ready to download a single novel.[/]"))
                return;

            var input = TuiUi.PromptNovelInput(allowEmptyUrl: false);
            if (input is null) return;

            bool translate = TuiUi.PromptTranslationBehavior(
                [input.Value.Url],
                defaultTranslate,
                "[grey]Translation behavior?[/]",
                "Translation skipped (content is already in English).");

            AnsiConsole.WriteLine();

            await RunDownloadAsync(
                downloader,
                input.Value.Url,
                input.Value.ChapterLimit,
                input.Value.Cover,
                translate,
                input.Value.ChapterFrom,
                settings);

            var after = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("\n[grey]What would you like to do next?[/]")
                    .AddChoices("Download again", "Back to menu", "Exit"));

            if (after == "Download again")
            {
                skipReadyPrompt = true;
                continue;
            }

            if (after == "Exit")
                TuiUi.ExitApp();

            return;
        }
    }

    private static async Task RunDownloadAsync(
        Downloader downloader,
        string url,
        int chapters,
        string? cover,
        bool translate,
        int chapterFrom,
        TranslatorSettings settings)
    {
        BookInfo? book;
        while (true)
        {
            try
            {
                book = await DownloadProgressRunner.GatherBookWithSpinnerAsync(
                    downloader, url, chapters, cover, chapterFrom, rethrowCloudflare: true);
                break;
            }
            catch (Exception ex) when (IsException<CloudflareExpiredException>(ex))
            {
                if (await PromptSolveCloudflareAsync(downloader, url, "Cloudflare is blocking access to this site."))
                    continue;
                return;
            }
        }
        if (book == null) return;

        ShowBookInfo(book);

        if (book.Total == 0)
        {
            AnsiConsole.MarkupLine("[red]No chapters found.[/]");
            return;
        }

        if (!ConfirmExistingCheckpoint(book, translate))
            return;

        await RunDownloadLoopAsync(downloader, book, translate, settings);
    }

    private static void ShowBookInfo(BookInfo book)
    {
        AnsiConsole.WriteLine();

        // Use a left-accented vertical block to avoid right-border misalignment with CJK wide chars.
        string title    = Markup.Escape(book.TitleEn  ?? book.Title);
        string author   = Markup.Escape(book.AuthorEn ?? book.Author);
        string source   = Markup.Escape(book.Adapter.SiteName);
        string chapters = book.Total.ToString();

        AnsiConsole.MarkupLine("  [indianred1]Book Info[/]");
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Title   [/]  [bold white]{title}[/]");
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Author  [/]  [white]{author}[/]");
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Source  [/]  [dim]{source}[/]");
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Chapters[/]  [dim]{chapters}[/]");
        AnsiConsole.WriteLine();
    }

    private static bool ConfirmExistingCheckpoint(BookInfo book, bool translate)
    {
        string checkpointPath = TuiUi.GetCheckpointPath(book, translate);
        int savedCount = CheckpointService.CountSaved(checkpointPath);
        if (savedCount <= 0) return true;

        var resumeChoice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>(
                    $"[yellow]Found existing checkpoint with {savedCount} saved chapter(s) for this novel.[/]")
                .AddChoices(
                    $"Resume download ({savedCount} ch already saved)",
                    "Clear checkpoint cache & start fresh",
                    "Cancel"));

        if (resumeChoice == "Cancel") return false;
        if (resumeChoice.StartsWith("Clear"))
        {
            CheckpointService.Delete(checkpointPath);
            AnsiConsole.MarkupLine("[green]✓ Existing checkpoint cleared. Starting fresh download.[/]\n");
        }

        return true;
    }

    private static async Task RunDownloadLoopAsync(
        Downloader downloader,
        BookInfo book,
        bool translate,
        TranslatorSettings settings)
    {
        while (true)
        {
            var attempt = await DownloadProgressRunner.RunProgressAttemptAsync(downloader, book, translate);

            if (attempt.Completed)
            {
                AnsiConsole.MarkupLine("\n[green]✓ Done! EPUB saved to your Downloads folder.[/]");
                await HandleTranslationFailuresAsync(downloader, book, settings);
                return;
            }

            if (attempt.Error != null)
            {
                if (IsException<LocalAiNotInstalledException>(attempt.Error))
                {
                    if (await HandleLocalAiMissingAsync(downloader, settings))
                        continue;
                    return;
                }

                if (IsException<CloudflareBlockedException>(attempt.Error))
                {
                    string blockedUrl = FindException<CloudflareBlockedException>(attempt.Error)?.Url ?? book.IndexUrl;
                    if (await HandleCloudflareBlockedAsync(downloader, book, translate, blockedUrl))
                        continue;
                    return;
                }

                AnsiConsole.MarkupLine($"\n[bold red]✗ Error:[/] {Markup.Escape(attempt.Error.Message)}");
                TuiUi.PrintCloudflareHelp(book.IndexUrl);
                return;
            }

            var pausedAction = await DownloadProgressRunner.PromptPausedSummaryAndActionAsync(
                downloader, book, attempt.LastProgress, translate, attempt.ExportRequested, isBatch: false);

            if (pausedAction == PausedAction.Resume)
            {
                AnsiConsole.WriteLine();
                continue;
            }

            if (pausedAction == PausedAction.ReturnToMenu)
                return;

            TuiUi.ExitApp();
        }
    }

    private static async Task HandleTranslationFailuresAsync(
        Downloader downloader,
        BookInfo book,
        TranslatorSettings settings)
    {
        while (downloader.LastTranslationFailCount > 0)
        {
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine(
                $"  [yellow]⚠  {downloader.LastTranslationFailCount} chapter(s) had translation failures.[/]");
            AnsiConsole.MarkupLine(
                $"  [dim]Failed chapter(s): [/][white]{string.Join(", ", downloader.LastTranslationFailures)}[/]");
            if (downloader.LastTranslationLogPath != null)
            {
                AnsiConsole.MarkupLine(
                    $"  [dim]Log details: [/][grey]{Markup.Escape(downloader.LastTranslationLogPath)}[/]");
            }
            AnsiConsole.WriteLine();

            var retryChoices = new List<string>
            {
                $"Retranslate {downloader.LastTranslationFailCount} failed chapter(s)",
            };
            if (downloader.LastTranslationLogPath != null)
                retryChoices.Add("Open translation log");
            retryChoices.Add("Keep current EPUB and finish");

            var retryChoice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Would you like to retranslate the failed chapter(s)?[/]")
                    .AddChoices(retryChoices));

            if (retryChoice == "Open translation log")
            {
                if (downloader.LastTranslationLogPath != null && File.Exists(downloader.LastTranslationLogPath))
                    TuiUi.TryOpenPath(downloader.LastTranslationLogPath);
                else
                    AnsiConsole.MarkupLine("  [yellow]Log file no longer exists.[/]");

                TuiUi.WaitForKey("Press any key to continue...");
                continue;
            }

            if (!retryChoice.StartsWith("Retranslate"))
            {
                CheckpointService.Delete(TuiUi.GetCheckpointPath(book, translate: true));
                break;
            }

            AnsiConsole.WriteLine();
            int resolved = 0;
            int remaining = 0;
            Exception? retryErr = null;

            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .SpinnerStyle(Style.Parse("indianred1"))
                .StartAsync("[grey]Retranslating failed chapters...[/]", async ctx =>
                {
                    try
                    {
                        var res = await downloader.RetranslateFailedChaptersAsync(
                            (cur, tot, msg) => ctx.Status($"[grey]{Markup.Escape(msg)}[/]"));
                        resolved = res.resolvedCount;
                        remaining = res.remainingFailures;
                    }
                    catch (Exception ex)
                    {
                        retryErr = ex;
                    }
                });

            if (IsException<LocalAiNotInstalledException>(retryErr))
            {
                AnsiConsole.WriteLine();
                AnsiConsole.MarkupLine("  [bold red]✗ Retranslation paused:[/] Local AI is required for offline fallback but is not installed.");
                AnsiConsole.WriteLine();

                var engineChoice = AnsiConsole.Prompt(
                    TuiUi.CreateSelectionPrompt<string>("[grey]Select an option:[/]")
                        .AddChoices(
                            "Go to Translation Engine menu to download Local AI configuration",
                            "Stop and keep current EPUB"));

                if (engineChoice.StartsWith("Go to Translation Engine"))
                {
                    await SettingsScreens.RunTranslationEngineAsync(settings);
                    await downloader.Translator.ReloadEnginesAsync();
                    continue;
                }

                break;
            }

            if (retryErr != null)
            {
                AnsiConsole.MarkupLine($"\n  [red]✗ Retranslation error:[/] {Markup.Escape(retryErr.Message)}");
                break;
            }

            if (resolved > 0)
                AnsiConsole.MarkupLine($"\n  [green]✓ Successfully retranslated {resolved} chapter(s)! EPUB updated.[/]");

            if (remaining == 0)
            {
                AnsiConsole.MarkupLine("  [green]✓ All chapters are now translated.[/]");
                break;
            }

            AnsiConsole.MarkupLine($"  [yellow]⚠  {remaining} chapter(s) still could not be translated.[/]");
        }
    }

    private static async Task<bool> HandleLocalAiMissingAsync(
        Downloader downloader,
        TranslatorSettings settings)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("  [bold red]✗ Translation Failure:[/] Cannot proceed since Local AI is not installed.");
        AnsiConsole.MarkupLine("  [grey]Google Translate unofficial API hit rate limits, and fallback engines failed.[/]");
        AnsiConsole.MarkupLine("  [grey]Local AI is required as the offline fallback, but the selected model is not downloaded.[/]");
        AnsiConsole.WriteLine();

        var actionChoice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Select an option:[/]")
                .AddChoices(
                    "Go to Translation Engine menu to download Local AI configuration",
                    "Stop and exit"));

        if (!actionChoice.StartsWith("Go to Translation Engine"))
        {
            AnsiConsole.MarkupLine("  [dim]Download stopped. Progress has been saved in checkpoint.[/]");
            return false;
        }

        await SettingsScreens.RunTranslationEngineAsync(settings);
        await downloader.Translator.ReloadEnginesAsync();

        using var localCheck = new LocalLlamaTranslator(LocalModelCatalog.Resolve(settings.LocalModelId));
        bool canResume = localCheck.IsModelDownloaded() ||
                         settings.Engine == TranslatorEngine.PlaywrightTranslate ||
                         settings.UsesConfiguredKey;

        if (!canResume) return false;

        AnsiConsole.WriteLine();
        var resumeChoice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Configuration updated. Resume downloading now?[/]")
                .AddChoices("Resume download", "Return to main menu"));

        if (resumeChoice == "Resume download")
        {
            AnsiConsole.WriteLine();
            return true;
        }

        return false;
    }

    private static async Task<bool> PromptSolveCloudflareAsync(
        Downloader downloader,
        string targetUrl,
        string headline)
    {
        string siteOrigin = Uri.TryCreate(targetUrl, UriKind.Absolute, out var cfUri)
            ? $"{cfUri.Scheme}://{cfUri.Host}"
            : targetUrl;

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"  [bold yellow]⚠  {Markup.Escape(headline)}[/]");
        AnsiConsole.MarkupLine($"  [grey]Site:[/] [cyan]{Markup.Escape(siteOrigin)}[/]");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("  [grey]You need to solve the CF challenge once so the app can store the bypass cookie.[/]");
        AnsiConsole.WriteLine();

        var cfFix = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Fix Cloudflare now?[/]")
                .AddChoices(
                    $"Open browser for {Markup.Escape(siteOrigin)} — solve it, then press Enter",
                    "Skip — I'll fix it from the main menu later"));

        if (!cfFix.StartsWith("Open browser"))
        {
            AnsiConsole.MarkupLine("  [dim]Return to the main menu → Fix Cloudflare (--solve-cf) when ready.[/]");
            return false;
        }

        bool cfSolved = false;
        try
        {
            AnsiConsole.MarkupLine("\n  [dim]Opening browser... complete the challenge then press Enter here.[/]\n");
            await downloader.Fetcher.ResetBrowserContextAsync();
            await PlaywrightFetcher.SolveCfInteractiveAsync(targetUrl);
            AnsiConsole.MarkupLine("\n  [green]✓ CF cookies saved![/]");
            cfSolved = true;
        }
        catch (Exception solveEx)
        {
            AnsiConsole.MarkupLine($"\n  [red]✗ Browser failed: {Markup.Escape(solveEx.Message)}[/]");
            AnsiConsole.MarkupLine("  [dim]Try using 'Fix Cloudflare (--solve-cf)' from the main menu instead.[/]");
        }

        if (!cfSolved) return false;

        try
        {
            while (AnsiConsole.Console.Input.IsKeyAvailable())
                AnsiConsole.Console.Input.ReadKey(intercept: true);
        }
        catch (InvalidOperationException)
        {
            // Ignore when console input is redirected without a console buffer.
        }

        return true;
    }

    private static async Task<bool> HandleCloudflareBlockedAsync(
        Downloader downloader,
        BookInfo book,
        bool translate,
        string? blockedUrl = null)
    {
        if (!await PromptSolveCloudflareAsync(downloader, blockedUrl ?? book.IndexUrl, "Cloudflare is blocking chapter downloads."))
            return false;

        int cfSavedCount = TuiUi.GetCheckpointSavedCount(book, translate);

        var choices = new List<string> { "Resume download" };
        if (cfSavedCount > 0)
            choices.Add($"Create EPUB from {cfSavedCount} downloaded chapter(s)");
        choices.Add("Return to main menu");

        AnsiConsole.WriteLine();
        var resumeChoice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Cloudflare challenge resolved. What would you like to do?[/]")
                .AddChoices(choices));

        if (resumeChoice == "Resume download")
        {
            AnsiConsole.WriteLine();
            return true;
        }

        if (resumeChoice.StartsWith("Create EPUB"))
        {
            await DownloadProgressRunner.ExportCheckpointEpubAsync(
                downloader, book.IndexUrl, translate, cfSavedCount, TuiUi.GetCheckpointPath(book, translate));

            AnsiConsole.WriteLine();
            var afterExport = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do next?[/]")
                    .AddChoices("Resume download", "Return to main menu", "Quit"));

            if (afterExport == "Resume download")
            {
                AnsiConsole.WriteLine();
                return true;
            }
        }

        return false;
    }

    private static bool IsException<T>(Exception? ex) where T : Exception =>
        FindException<T>(ex) is not null;

    private static T? FindException<T>(Exception? ex) where T : Exception
    {
        for (var cur = ex; cur != null; cur = cur.InnerException)
        {
            if (cur is T match)
                return match;
        }
        return null;
    }
}
