using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

/// <summary>
/// Interactive batch download screen: builds or resumes a persistent novel queue
/// with per-item progress, pause/export support, and retry tracking.
/// </summary>
internal static class BatchDownloadScreen
{
    private enum BatchItemOutcome
    {
        Completed,
        Failed,
        PausedToMenu,
    }

    public static async Task RunAsync(Downloader downloader, bool defaultTranslate = true)
    {
        TuiUi.RenderScreenHeader("Batch Download");

        var existingQueue = BatchStateService.Load();
        if (BatchStateService.HasResumableBatch(existingQueue))
        {
            var resumeHandled = await TryHandleResumableBatchAsync(downloader, existingQueue, defaultTranslate);
            if (resumeHandled) return;
        }

        AnsiConsole.MarkupLine("[grey]Add novels one by one, then start downloading.[/]\n");

        if (!TuiUi.PromptContinueOrBack("[grey]Ready to queue novels for batch download.[/]"))
            return;

        var newQueue = BuildBatchQueue();
        if (newQueue == null || newQueue.Count == 0) return;

        // Persist queue immediately so it can be resumed if the process dies during setup.
        BatchStateService.Save(newQueue);
        await RunBatchQueueAsync(downloader, newQueue, defaultTranslate);
    }

    private static async Task<bool> TryHandleResumableBatchAsync(
        Downloader downloader,
        List<BatchStateService.BatchNovel> existingQueue,
        bool defaultTranslate)
    {
        int total     = existingQueue.Count;
        int completed = existingQueue.Count(n => n.Status == BatchStateService.NovelStatus.Completed);
        int pending   = existingQueue.Count(n => n.Status != BatchStateService.NovelStatus.Completed);

        AnsiConsole.MarkupLine($"  [yellow]⏸  An unfinished batch was found:[/] [bold]{completed}/{total}[/] completed, [bold]{pending}[/] remaining.\n");

        var stateTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[grey]#[/]").Centered())
            .AddColumn("[grey]Novel[/]")
            .AddColumn(new TableColumn("[grey]Chapters[/]").Centered())
            .AddColumn(new TableColumn("[grey]Status[/]").Centered());

        for (int i = 0; i < existingQueue.Count; i++)
        {
            var n = existingQueue[i];
            string displayUrl  = TuiUi.TruncateUrl(n.Url, 55);
            string displayName = !string.IsNullOrWhiteSpace(n.Title)
                ? Markup.Escape(n.Title)
                : $"[dim]{Markup.Escape(displayUrl)}[/]";
            string rangeText   = Downloader.FormatChapterRange(n.ChapterFrom, n.ChapterLimit);
            stateTable.AddRow($"[dim]{i + 1}[/]", displayName, $"[dim]{rangeText}[/]", FormatStatusLabel(n.Status));
        }

        AnsiConsole.Write(stateTable);
        AnsiConsole.WriteLine();

        var resumeAction = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                .AddChoices(
                    $"Resume batch ({pending} remaining)",
                    "Start a new batch (discard saved state)",
                    "Back to menu"));

        if (resumeAction == "Back to menu")
            return true;

        if (resumeAction.StartsWith("Resume"))
        {
            foreach (var n in existingQueue.Where(n => n.Status == BatchStateService.NovelStatus.Failed))
                n.Status = BatchStateService.NovelStatus.Pending;
            BatchStateService.Save(existingQueue);

            await RunBatchQueueAsync(downloader, existingQueue, defaultTranslate);
            return true;
        }

        BatchStateService.Clear();
        existingQueue.Clear();
        return false;
    }

    private static List<BatchStateService.BatchNovel>? BuildBatchQueue()
    {
        var newQueue = new List<BatchStateService.BatchNovel>();

        while (true)
        {
            var input = TuiUi.PromptNovelInput(allowEmptyUrl: true, novelIndex: newQueue.Count + 1);

            if (input is null)
            {
                if (newQueue.Count == 0)
                {
                    var empty = AnsiConsole.Prompt(
                        TuiUi.CreateSelectionPrompt<string>("[grey]No novels added. What would you like to do?[/]")
                            .AddChoices("Back to menu", "Exit"));
                    if (empty == "Exit") TuiUi.ExitApp();
                    return null;
                }
                break;
            }

            newQueue.Add(new BatchStateService.BatchNovel
            {
                Url          = input.Value.Url,
                Cover        = input.Value.Cover,
                ChapterFrom  = input.Value.ChapterFrom,
                ChapterLimit = input.Value.ChapterLimit,
            });

            string rangeNote = Downloader.FormatChapterRange(input.Value.ChapterFrom, input.Value.ChapterLimit);
            AnsiConsole.MarkupLine($"[green]✓ Novel #{newQueue.Count} added[/] [dim](chapters: {rangeNote})[/].\n");

            var next = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>($"[grey]{newQueue.Count} novel(s) queued. What next?[/]")
                    .AddChoices(
                        "Add another novel",
                        $"Start downloading ({newQueue.Count} queued)",
                        "Back to menu",
                        "Cancel"));

            if (next.StartsWith("Start")) break;
            if (next == "Back to menu" || next == "Cancel") return null;
        }

        return newQueue;
    }

    private static async Task RunBatchQueueAsync(
        Downloader downloader,
        List<BatchStateService.BatchNovel> queue,
        bool defaultTranslate)
    {
        AnsiConsole.WriteLine();

        bool translate = TuiUi.PromptTranslationBehavior(
            queue.Select(q => q.Url),
            defaultTranslate,
            "[grey]Translation behavior for batch?[/]",
            "Translation skipped (all novels are from noveldex.io, content is already in English).");

        AnsiConsole.WriteLine();
        RenderQueueTable(queue);
        AnsiConsole.WriteLine();

        int total     = queue.Count;
        int skipped   = 0;
        int succeeded = 0;
        int failed    = 0;

        for (int i = 0; i < queue.Count; i++)
        {
            var novel = queue[i];

            if (novel.Status == BatchStateService.NovelStatus.Completed)
            {
                string skipName = !string.IsNullOrWhiteSpace(novel.Title) ? novel.Title : novel.Url;
                AnsiConsole.MarkupLine($"\n[[{i + 1}/{total}]] [green]✓ Already done — skipping[/] [dim]{Markup.Escape(skipName)}[/]");
                skipped++;
                continue;
            }

            AnsiConsole.MarkupLine($"[bold]\n[[{i + 1}/{total}]] Downloading...[/]");

            var outcome = await RunBatchItemAsync(downloader, novel, queue, translate);

            if (outcome == BatchItemOutcome.Completed)
            {
                BatchStateService.SetStatus(queue, novel, BatchStateService.NovelStatus.Completed, novel.Title);
                succeeded++;
            }
            else if (outcome == BatchItemOutcome.PausedToMenu)
            {
                BatchStateService.Save(queue);
                AnsiConsole.MarkupLine("\n  [dim]Batch paused. Select \"Batch download\" from the menu later to resume.[/]");
                await Task.Delay(1000);
                return;
            }
            else
            {
                BatchStateService.SetStatus(queue, novel, BatchStateService.NovelStatus.Failed);
                failed++;
            }
        }

        AnsiConsole.WriteLine();

        if (failed == 0)
        {
            AnsiConsole.MarkupLine("[green]✓ Batch complete! Check your Downloads folder.[/]");
            BatchStateService.Clear();
        }
        else
        {
            AnsiConsole.MarkupLine(
                $"[yellow]⚠  Batch finished with {failed} failure(s).[/]  " +
                $"[green]{succeeded} succeeded[/], [red]{failed} failed[/]" +
                (skipped > 0 ? $", [dim]{skipped} skipped[/]" : "") + ".\n");
            AnsiConsole.MarkupLine("[dim]The failed novel(s) are saved. Select \"Batch download\" from the menu to retry them.[/]");
        }

        var after = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("\n[grey]What would you like to do next?[/]")
                .AddChoices("Back to menu", "Exit"));

        if (after == "Exit")
            TuiUi.ExitApp();
    }

    private static void RenderQueueTable(List<BatchStateService.BatchNovel> queue)
    {
        var table = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[grey]#[/]").Centered())
            .AddColumn("[grey]URL[/]")
            .AddColumn("[grey]Cover[/]")
            .AddColumn(new TableColumn("[grey]Chapters[/]").Centered())
            .AddColumn(new TableColumn("[grey]Status[/]").Centered());

        for (int i = 0; i < queue.Count; i++)
        {
            var item = queue[i];
            string displayUrl = TuiUi.TruncateUrl(item.Url, 50);
            string rangeText  = Downloader.FormatChapterRange(item.ChapterFrom, item.ChapterLimit);
            table.AddRow(
                $"[dim]{i + 1}[/]",
                $"[cyan]{Markup.Escape(displayUrl)}[/]",
                item.Cover != null ? "[green]custom[/]" : "[dim]auto[/]",
                $"[dim]{rangeText}[/]",
                FormatStatusLabel(item.Status));
        }

        AnsiConsole.Write(table);
    }

    private static string FormatStatusLabel(BatchStateService.NovelStatus status) => status switch
    {
        BatchStateService.NovelStatus.Completed => "[green]✓ Done[/]",
        BatchStateService.NovelStatus.Failed    => "[red]✗ Failed[/]",
        _                                       => "[yellow]● Pending[/]",
    };

    private static async Task<BatchItemOutcome> RunBatchItemAsync(
        Downloader downloader,
        BatchStateService.BatchNovel novel,
        List<BatchStateService.BatchNovel> queue,
        bool translate)
    {
        var book = await DownloadProgressRunner.GatherBookWithSpinnerAsync(
            downloader, novel.Url, novel.ChapterLimit, novel.Cover, novel.ChapterFrom, errorPrefix: "Fetch failed");

        if (book == null) return BatchItemOutcome.Failed;

        if (book.Total == 0)
        {
            AnsiConsole.MarkupLine(
                $"  [red]✗ No chapters found for {Markup.Escape(novel.Url)} " +
                $"(requested: {Downloader.FormatChapterRange(novel.ChapterFrom, novel.ChapterLimit)}).[/]");
            return BatchItemOutcome.Failed;
        }

        if (string.IsNullOrWhiteSpace(novel.Title))
        {
            novel.Title = book.TitleEn ?? book.Title;
            BatchStateService.Save(queue);
        }

        int initialSavedCount = TuiUi.GetCheckpointSavedCount(book.IndexUrl);

        string display = Markup.Escape(book.TitleEn ?? book.Title);
        string rangeLabel = (novel.ChapterFrom > 0 || novel.ChapterLimit > 0)
            ? $" [dim](range: {Downloader.FormatChapterRange(novel.ChapterFrom, novel.ChapterLimit)})[/]"
            : "";
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Title   [/]  [bold white]{display}[/]");
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Chapters[/]  [dim]{book.Total}[/]{rangeLabel}" +
            (initialSavedCount > 0 ? $"  [yellow]({initialSavedCount} already saved — resuming)[/]" : ""));
        AnsiConsole.WriteLine();

        while (true)
        {
            var attempt = await DownloadProgressRunner.RunProgressAttemptAsync(downloader, book, translate);

            if (attempt.Completed)
            {
                AnsiConsole.MarkupLine($"  [green]✓ Done:[/] [dim]{display}[/]");
                return BatchItemOutcome.Completed;
            }

            if (attempt.Error != null)
            {
                AnsiConsole.MarkupLine($"  [red]✗ Error:[/] {Markup.Escape(attempt.Error.Message)}");
                TuiUi.PrintCloudflareHelp(novel.Url);
                return BatchItemOutcome.Failed;
            }

            var pausedAction = await DownloadProgressRunner.PromptPausedSummaryAndActionAsync(
                downloader, book, attempt.LastProgress, translate, attempt.ExportRequested, isBatch: true);

            switch (pausedAction)
            {
                case PausedAction.Resume:
                    AnsiConsole.WriteLine();
                    continue;
                case PausedAction.SkipNovel:
                    return BatchItemOutcome.Failed;
                case PausedAction.ReturnToMenu:
                    return BatchItemOutcome.PausedToMenu;
                default:
                    TuiUi.ExitApp();
                    return BatchItemOutcome.PausedToMenu;
            }
        }
    }
}
