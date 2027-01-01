using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

internal enum PausedAction
{
    Resume,
    SkipNovel,
    ReturnToMenu,
    Quit,
}

internal readonly record struct ProgressAttemptResult(
    bool Completed,
    Exception? Error,
    int LastProgress,
    bool ExportRequested);

/// <summary>
/// Shared download execution helpers: metadata gathering spinner, live progress bar with
/// pause/export key listener, checkpoint EPUB export, and paused-state menu handling.
/// </summary>
internal static class DownloadProgressRunner
{
    public static async Task<BookInfo?> GatherBookWithSpinnerAsync(
        Downloader downloader,
        string url,
        int chapterLimit,
        string? cover,
        int chapterFrom,
        string errorPrefix = "Error",
        bool rethrowCloudflare = false)
    {
        BookInfo? book = null;
        Exception? cfException = null;
        Exception? gatherError = null;

        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .SpinnerStyle(Style.Parse("indianred1"))
            .StartAsync($"[grey]Fetching[/] [dim]{Markup.Escape(url)}[/]", async ctx =>
            {
                try
                {
                    book = await downloader.GatherBookInfoAsync(
                        url,
                        chapterLimit,
                        cover,
                        chapterFrom,
                        log: msg =>
                        {
                            string clean = msg.Replace('\r', ' ').Replace('\n', ' ').Trim();
                            if (!string.IsNullOrEmpty(clean))
                                ctx.Status($"[grey]{Markup.Escape(clean)}[/]");
                        });
                    ctx.Status("[green]✓ Book info gathered.[/]");
                }
                catch (Exception ex) when (rethrowCloudflare && (ex is CloudflareExpiredException || ex.InnerException is CloudflareExpiredException))
                {
                    cfException = ex;
                }
                catch (Exception ex)
                {
                    gatherError = ex;
                }
            });

        if (cfException != null)
            throw cfException;

        if (gatherError != null)
        {
            AnsiConsole.MarkupLine($"[red]  ✗ {errorPrefix}: {Markup.Escape(gatherError.Message)}[/]");
            TuiUi.PrintCloudflareHelp(url);
        }

        return book;
    }

    public static async Task<ProgressAttemptResult> RunProgressAttemptAsync(
        Downloader downloader,
        BookInfo book,
        bool translate)
    {
        int lastProgress = 0;
        using var pauseCts = new CancellationTokenSource();
        bool pauseRequested = false;
        bool exportRequested = false;

        AnsiConsole.MarkupLine("  [dim]P = Pause   E = Export EPUB from checkpoint[/]");
        AnsiConsole.WriteLine();

        var keyTask = StartPauseKeyListener(pauseCts, isExport =>
        {
            Volatile.Write(ref exportRequested, isExport);
            Volatile.Write(ref pauseRequested, true);
        });

        bool downloadComplete = false;
        Exception? downloadError = null;
        string escapedTitle = Markup.Escape(book.TitleEn ?? book.Title);

        try
        {
            await AnsiConsole.Progress()
                .AutoClear(false)
                .HideCompleted(false)
                .Columns(
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn().FinishedStyle(Style.Parse("green")),
                    new PercentageColumn(),
                    new SpinnerColumn(Spinner.Known.Dots) { Style = Style.Parse("indianred1") })
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask($"[cyan]{escapedTitle}[/]", maxValue: book.Total);

                    await downloader.ProcessBookAsync(book, null,
                        onProgress: (current, total, msg) =>
                        {
                            lastProgress = current;
                            task.Value = current;
                            task.Description = $"[cyan]{escapedTitle}[/] [dim]{Markup.Escape(msg)}[/]";
                        },
                        translate,
                        pauseCts.Token);

                    task.Value = book.Total;
                    task.Description = $"[green]✓ {escapedTitle}[/]";
                    downloadComplete = true;
                });
        }
        catch (OperationCanceledException) when (Volatile.Read(ref pauseRequested))
        {
            // Paused by the user — not an error
        }
        catch (Exception ex)
        {
            downloadError = ex;
        }

        if (!pauseCts.IsCancellationRequested)
            pauseCts.Cancel();
        await keyTask.ConfigureAwait(false);

        return new ProgressAttemptResult(
            downloadComplete,
            downloadError,
            lastProgress,
            Volatile.Read(ref exportRequested));
    }

    public static async Task<PausedAction> PromptPausedSummaryAndActionAsync(
        Downloader downloader,
        BookInfo book,
        int lastProgress,
        bool translate,
        bool exportRequested,
        bool isBatch)
    {
        int savedCount = TuiUi.GetCheckpointSavedCount(book, translate);
        string checkpointPath = TuiUi.GetCheckpointPath(book, translate);
        int pct = book.Total > 0 ? (int)Math.Round(lastProgress * 100.0 / book.Total) : 0;

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"  [yellow]⏸  Paused[/] at chapter [bold]{lastProgress}[/] of [bold]{book.Total}[/] ([dim]{pct}%[/])");
        AnsiConsole.MarkupLine($"  [dim]{savedCount} chapter(s) saved to checkpoint.[/]");
        AnsiConsole.WriteLine();

        return await HandlePausedDownloadAsync(
            downloader, book.IndexUrl, savedCount, translate, exportRequested, isBatch, checkpointPath);
    }

    public static async Task<PausedAction> HandlePausedDownloadAsync(
        Downloader downloader,
        string indexUrl,
        int savedCount,
        bool translate,
        bool exportRequested,
        bool isBatch,
        string? checkpointPath = null)
    {
        bool doExport = exportRequested && savedCount > 0;
        if (!doExport)
        {
            var pausedChoices = new List<string>
            {
                "Resume download",
                $"Create EPUB from {savedCount} downloaded chapter(s)",
            };
            if (isBatch) pausedChoices.Add("Skip to next novel");
            pausedChoices.Add("Return to main menu");
            pausedChoices.Add("Quit");

            var choice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                    .AddChoices(pausedChoices));

            if (choice == "Resume download")       return PausedAction.Resume;
            if (choice == "Skip to next novel")    return PausedAction.SkipNovel;
            if (choice == "Return to main menu")   return PausedAction.ReturnToMenu;
            if (!choice.StartsWith("Create EPUB")) return PausedAction.Quit;
            doExport = true;
        }

        if (doExport)
        {
            await ExportCheckpointEpubAsync(downloader, indexUrl, translate, savedCount, checkpointPath);
            AnsiConsole.WriteLine();

            var afterChoices = new List<string> { "Resume download" };
            if (isBatch) afterChoices.Add("Skip to next novel");
            afterChoices.Add("Return to main menu");
            afterChoices.Add("Quit");

            var afterExport = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Continue?[/]")
                    .AddChoices(afterChoices));

            if (afterExport == "Resume download")     return PausedAction.Resume;
            if (afterExport == "Skip to next novel")  return PausedAction.SkipNovel;
            if (afterExport == "Return to main menu") return PausedAction.ReturnToMenu;
        }

        return PausedAction.Quit;
    }

    public static async Task ExportCheckpointEpubAsync(
        Downloader downloader,
        string indexUrl,
        bool translate,
        int? savedCount = null,
        string? checkpointPath = null)
    {
        AnsiConsole.WriteLine();
        string statusMessage = savedCount.HasValue
            ? $"  [grey]Generating EPUB from {savedCount.Value} chapter(s)...[/]"
            : "[grey]Generating EPUB...[/]";
        AnsiConsole.MarkupLine(statusMessage);

        string indent = savedCount.HasValue ? "  " : "";
        string emptyMsg = savedCount.HasValue
            ? "\n  [red]No checkpoint data found — cannot export.[/]"
            : "\n[red]No chapter data found in checkpoint.[/]";
        string failPrefix = savedCount.HasValue ? "\n  [bold red]✗ Export failed:[/]" : "\n[bold red]Error:[/]";

        try
        {
            string? epubPath = await downloader.GenerateSampleEpubAsync(
                indexUrl, null, translate, checkpointPath: checkpointPath);

            if (epubPath != null)
                AnsiConsole.MarkupLine($"\n{indent}[bold green]✓ EPUB created![/] [cyan]{Markup.Escape(epubPath)}[/]");
            else
                AnsiConsole.MarkupLine(emptyMsg);
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"{failPrefix} {Markup.Escape(ex.Message)}");
        }
    }

    private static Task StartPauseKeyListener(
        CancellationTokenSource pauseCts,
        Action<bool> onPauseKey) => Task.Run(async () =>
    {
        while (!pauseCts.Token.IsCancellationRequested)
        {
            try
            {
                if (TryIsKeyAvailable())
                {
                    var k = AnsiConsole.Console.Input.ReadKey(intercept: true);
                    if (k is { Key: ConsoleKey.P or ConsoleKey.E })
                    {
                        onPauseKey(k.Value.Key == ConsoleKey.E);
                        pauseCts.Cancel();
                        break;
                    }
                }
            }
            catch (InvalidOperationException)
            {
                // Console input is unavailable (e.g. redirected stdin) — stop polling so the
                // listener task completes instead of faulting and crashing the download runner.
                break;
            }

            try
            {
                await Task.Delay(80, pauseCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    });

    private static bool TryIsKeyAvailable()
    {
        try
        {
            return AnsiConsole.Console.Input.IsKeyAvailable();
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
