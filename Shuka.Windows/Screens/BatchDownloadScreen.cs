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
        while (true)
        {
            TuiUi.RenderScreenHeader("Batch Download");

            if (existingQueue.Count == 0)
            {
                BatchStateService.Clear();
                return false;
            }

            int total     = existingQueue.Count;
            int completed = existingQueue.Count(n => n.Status == BatchStateService.NovelStatus.Completed);
            int pending   = existingQueue.Count(n => n.Status != BatchStateService.NovelStatus.Completed);

            if (pending > 0)
            {
                AnsiConsole.MarkupLine($"  [yellow]⏸  An unfinished batch was found:[/] [bold]{completed}/{total}[/] completed, [bold]{pending}[/] remaining.\n");
            }
            else
            {
                AnsiConsole.MarkupLine($"  [green]✓ All {total} novel(s) in the saved batch are completed.[/]\n");
            }

            RenderResumableStateTable(existingQueue);
            AnsiConsole.WriteLine();

            var choices = new List<string>();
            if (pending > 0)
                choices.Add($"Resume batch ({pending} remaining)");
            choices.Add("Check/Edit queue");
            choices.Add("Export queue to file");
            choices.Add("Start a new batch (discard saved state)");
            choices.Add("Back to menu");

            var resumeAction = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                    .AddChoices(choices));

            if (resumeAction == "Back to menu")
                return true;

            if (resumeAction == "Check/Edit queue")
            {
                ManageQueue(existingQueue, persistChanges: true);
                continue;
            }

            if (resumeAction == "Export queue to file")
            {
                PromptExportQueue(existingQueue);
                continue;
            }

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
    }

    private static void RenderResumableStateTable(List<BatchStateService.BatchNovel> queue)
    {
        var stateTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderColor(Color.Grey)
            .AddColumn(new TableColumn("[grey]#[/]").Centered())
            .AddColumn("[grey]Novel[/]")
            .AddColumn(new TableColumn("[grey]Chapters[/]").Centered())
            .AddColumn(new TableColumn("[grey]Status[/]").Centered());

        for (int i = 0; i < queue.Count; i++)
        {
            var n = queue[i];
            string displayUrl  = TuiUi.TruncateUrl(n.Url, 55);
            string displayName = !string.IsNullOrWhiteSpace(n.Title)
                ? Markup.Escape(n.Title)
                : $"[dim]{Markup.Escape(displayUrl)}[/]";
            string rangeText   = ChapterRange.FormatChapterRange(n.ChapterFrom, n.ChapterLimit);
            stateTable.AddRow($"[dim]{i + 1}[/]", displayName, $"[dim]{rangeText}[/]", FormatStatusLabel(n.Status));
        }

        AnsiConsole.Write(stateTable);
    }

    private static List<BatchStateService.BatchNovel>? BuildBatchQueue()
    {
        var queue = new List<BatchStateService.BatchNovel>();

        while (true)
        {
            if (queue.Count == 0)
            {
                TuiUi.RenderScreenHeader("Batch Download");
                AnsiConsole.MarkupLine("[grey]Add novels manually or import a batch queue file, then review and start downloading.[/]\n");

                var startChoice = AnsiConsole.Prompt(
                    TuiUi.CreateSelectionPrompt<string>("[grey]How would you like to build your batch queue?[/]")
                        .AddChoices(
                            "Add novels manually",
                            "Import queue from file",
                            "Back to menu"));

                if (startChoice == "Back to menu")
                    return null;

                if (startChoice == "Import queue from file")
                {
                    PromptImportQueue(queue, persistChanges: false);
                    continue;
                }

                if (!PromptAndAppendNovel(queue, persistChanges: false))
                {
                    var empty = AnsiConsole.Prompt(
                        TuiUi.CreateSelectionPrompt<string>("[grey]No novels added. What would you like to do?[/]")
                            .AddChoices(
                                "Add a novel",
                                "Import queue from file",
                                "Back to menu",
                                "Exit"));
                    if (empty == "Exit") TuiUi.ExitApp();
                    if (empty == "Back to menu") return null;
                    if (empty == "Import queue from file")
                        PromptImportQueue(queue, persistChanges: false);
                    else
                        PromptAndAppendNovel(queue, persistChanges: false);
                }

                continue;
            }

            TuiUi.RenderScreenHeader("Batch Download");
            RenderQueueTable(queue);
            AnsiConsole.WriteLine();

            var next = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>($"[grey]{queue.Count} novel(s) queued. What next?[/]")
                    .AddChoices(
                        $"Start downloading ({queue.Count} queued)",
                        "Check/Edit queue",
                        "Add another novel",
                        "Import queue from file",
                        "Export queue to file",
                        "Back to menu"));

            if (next.StartsWith("Start"))
                return queue;

            if (next == "Back to menu")
                return null;

            switch (next)
            {
                case "Add another novel":
                    PromptAndAppendNovel(queue, persistChanges: false);
                    break;
                case "Check/Edit queue":
                    ManageQueue(queue, persistChanges: false);
                    break;
                case "Import queue from file":
                    PromptImportQueue(queue, persistChanges: false);
                    break;
                case "Export queue to file":
                    PromptExportQueue(queue);
                    break;
            }
        }
    }

    private static bool PromptAndAppendNovel(List<BatchStateService.BatchNovel> queue, bool persistChanges)
    {
        AnsiConsole.WriteLine();
        var input = TuiUi.PromptNovelInput(allowEmptyUrl: true, novelIndex: queue.Count + 1);
        if (input is null)
            return false;

        queue.Add(new BatchStateService.BatchNovel
        {
            Url          = input.Value.Url,
            Cover        = input.Value.Cover,
            ChapterFrom  = input.Value.ChapterFrom,
            ChapterLimit = input.Value.ChapterLimit,
        });

        if (persistChanges)
            BatchStateService.Save(queue);

        string rangeNote = ChapterRange.FormatChapterRange(input.Value.ChapterFrom, input.Value.ChapterLimit);
        AnsiConsole.MarkupLine($"[green]✓ Novel #{queue.Count} added[/] [dim](chapters: {rangeNote})[/].");
        Thread.Sleep(450);
        return true;
    }

    private static void ManageQueue(List<BatchStateService.BatchNovel> queue, bool persistChanges)
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Check / Edit Queue");

            if (queue.Count == 0)
            {
                AnsiConsole.MarkupLine("[grey]The batch queue is currently empty.[/]\n");
                var emptyAction = AnsiConsole.Prompt(
                    TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                        .AddChoices(
                            "[green]+ Add a novel[/]",
                            "[cyan]Import queue from file[/]",
                            "[grey]Done (back)[/]"));

                if (emptyAction == "[grey]Done (back)[/]")
                    return;

                if (emptyAction == "[green]+ Add a novel[/]")
                    PromptAndAppendNovel(queue, persistChanges);
                else if (emptyAction == "[cyan]Import queue from file[/]")
                    PromptImportQueue(queue, persistChanges);

                continue;
            }

            RenderQueueTable(queue);
            AnsiConsole.WriteLine();

            var choices = new List<string>(queue.Count + 5);
            for (int i = 0; i < queue.Count; i++)
            {
                var item = queue[i];
                string range = ChapterRange.FormatChapterRange(item.ChapterFrom, item.ChapterLimit);
                choices.Add($"{i + 1}. {Markup.Escape(TuiUi.TruncateUrl(item.Url, 52))}  [dim]({range})[/]");
            }

            const string addChoice    = "[green]+ Add a novel[/]";
            const string importChoice = "[cyan]Import queue from file[/]";
            const string exportChoice = "[cyan]Export queue to file[/]";
            const string clearChoice  = "[red]Clear queue[/]";
            const string doneChoice   = "[grey]Done (back)[/]";

            choices.Add(addChoice);
            choices.Add(importChoice);
            choices.Add(exportChoice);
            choices.Add(clearChoice);
            choices.Add(doneChoice);

            string picked = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select a novel to edit/remove, or choose an action:[/]")
                    .PageSize(14)
                    .AddChoices(choices));

            if (picked == doneChoice)
                return;

            if (picked == addChoice)
            {
                PromptAndAppendNovel(queue, persistChanges);
                continue;
            }

            if (picked == importChoice)
            {
                PromptImportQueue(queue, persistChanges);
                continue;
            }

            if (picked == exportChoice)
            {
                PromptExportQueue(queue);
                continue;
            }

            if (picked == clearChoice)
            {
                if (AnsiConsole.Confirm("[yellow]Remove all novels from the queue?[/]", false))
                {
                    queue.Clear();
                    if (persistChanges)
                        BatchStateService.Clear();
                    AnsiConsole.MarkupLine("\n[green]✓ Queue cleared.[/]");
                    Thread.Sleep(450);
                }
                continue;
            }

            int idx = choices.IndexOf(picked);
            if (idx >= 0 && idx < queue.Count)
                EditQueueItem(queue, idx, persistChanges);
        }
    }

    private static void EditQueueItem(
        List<BatchStateService.BatchNovel> queue,
        int index,
        bool persistChanges)
    {
        while (true)
        {
            if (index < 0 || index >= queue.Count)
                return;

            var item = queue[index];
            TuiUi.RenderScreenHeader($"Edit Novel #{index + 1}");

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]URL     [/]  [cyan]{Markup.Escape(item.Url)}[/]");
            if (!string.IsNullOrWhiteSpace(item.Title))
                AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Title   [/]  [white]{Markup.Escape(item.Title)}[/]");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Chapters[/]  [white]{ChapterRange.FormatChapterRange(item.ChapterFrom, item.ChapterLimit)}[/]");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Cover   [/]  {(item.Cover != null ? $"[white]{Markup.Escape(item.Cover)}[/]" : "[dim]auto-detect[/]")}");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Status  [/]  {FormatStatusLabel(item.Status)}");
            AnsiConsole.WriteLine();

            const string editUrlChoice    = "Edit URL";
            const string editRangeChoice  = "Edit chapter range";
            const string editCoverChoice  = "Edit cover URL";
            const string removeChoice     = "[red]Remove from queue[/]";
            const string backChoice       = "Back to queue";

            string action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>($"[grey]What would you like to do with Novel #{index + 1}?[/]")
                    .AddChoices(
                        editUrlChoice,
                        editRangeChoice,
                        editCoverChoice,
                        removeChoice,
                        backChoice));

            if (action == backChoice)
                return;

            if (action == removeChoice)
            {
                queue.RemoveAt(index);
                if (persistChanges)
                {
                    if (queue.Count > 0) BatchStateService.Save(queue);
                    else BatchStateService.Clear();
                }
                AnsiConsole.MarkupLine("\n[green]✓ Novel removed from queue.[/]");
                Thread.Sleep(450);
                return;
            }

            if (action == editUrlChoice)
            {
                string newUrl = AnsiConsole.Prompt(
                    new TextPrompt<string>("[cyan]New Novel URL[/] [dim](Enter = keep current)[/]:")
                        .DefaultValue(item.Url)
                        .Validate(u => string.IsNullOrWhiteSpace(u)
                            ? ValidationResult.Error("[red]URL cannot be empty.[/]")
                            : ValidationResult.Success())).Trim();

                if (!string.Equals(newUrl, item.Url, StringComparison.Ordinal))
                {
                    item.Url = newUrl;
                    item.Title = null;
                    item.Status = BatchStateService.NovelStatus.Pending;
                    if (persistChanges)
                        BatchStateService.Save(queue);
                    AnsiConsole.MarkupLine("\n[green]✓ URL updated.[/]");
                    Thread.Sleep(450);
                }
            }
            else if (action == editRangeChoice)
            {
                string currentToken = BatchStateService.FormatChapterToken(item.ChapterFrom, item.ChapterLimit);
                var (newFrom, newLimit) = TuiUi.PromptChapterRange(currentToken);

                if (newFrom != item.ChapterFrom || newLimit != item.ChapterLimit)
                {
                    item.ChapterFrom = newFrom;
                    item.ChapterLimit = newLimit;
                    item.Status = BatchStateService.NovelStatus.Pending;
                    if (persistChanges)
                        BatchStateService.Save(queue);
                    AnsiConsole.MarkupLine($"\n[green]✓ Chapter range updated to {ChapterRange.FormatChapterRange(newFrom, newLimit)}.[/]");
                    Thread.Sleep(450);
                }
            }
            else if (action == editCoverChoice)
            {
                AnsiConsole.MarkupLine($"[grey]Current cover:[/] {(item.Cover != null ? Markup.Escape(item.Cover) : "[dim]auto-detect[/]")}");
                string newCoverInput = AnsiConsole.Prompt(
                    new TextPrompt<string>("[grey]New Cover URL[/] [dim](leave blank for auto-detect)[/]:")
                        .AllowEmpty()).Trim();

                string? newCover = string.IsNullOrWhiteSpace(newCoverInput) ? null : newCoverInput;
                if (!string.Equals(newCover, item.Cover, StringComparison.Ordinal))
                {
                    item.Cover = newCover;
                    item.Status = BatchStateService.NovelStatus.Pending;
                    if (persistChanges)
                        BatchStateService.Save(queue);
                    AnsiConsole.MarkupLine("\n[green]✓ Cover updated.[/]");
                    Thread.Sleep(450);
                }
            }
        }
    }

    private static void PromptImportQueue(List<BatchStateService.BatchNovel> queue, bool persistChanges)
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Import Batch Queue");

            string jsonPath = BatchStateService.DefaultJsonQueuePath;
            string jsonInfo = BatchStateService.GetQueueFileSummary(jsonPath);

            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Default .json[/]  [dim]{Markup.Escape(jsonPath)}[/]");
            AnsiConsole.WriteLine();

            string useJsonChoice   = $"Use default .json file [dim]({jsonInfo})[/]";
            string editJsonChoice  = "Open & edit default .json file in editor";
            string freshJsonChoice = "Create fresh default .json template";
            const string customChoice = "Enter custom .json file path...";
            const string backChoice   = "Back";

            string choice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Choose a batch queue source:[/]")
                    .AddChoices(
                        useJsonChoice,
                        editJsonChoice,
                        freshJsonChoice,
                        customChoice,
                        backChoice));

            if (choice == backChoice)
                return;

            if (choice == freshJsonChoice)
            {
                if (TryResetDefaultJsonTemplate(jsonPath, jsonInfo))
                {
                    if (AnsiConsole.Confirm("Open the fresh template in your editor now?", true) &&
                        OpenAndImportDefaultFile(jsonPath, queue, persistChanges))
                    {
                        return;
                    }
                }
                continue;
            }

            if (choice == editJsonChoice)
            {
                string defaultFile = BatchStateService.EnsureDefaultTemplateFile();
                if (OpenAndImportDefaultFile(defaultFile, queue, persistChanges))
                    return;
                continue;
            }

            string? pathToImport;
            if (choice == useJsonChoice)
            {
                pathToImport = BatchStateService.EnsureDefaultTemplateFile();
            }
            else
            {
                AnsiConsole.WriteLine();
                pathToImport = AnsiConsole.Prompt(
                    new TextPrompt<string>("[cyan]JSON batch file path[/] [dim](blank = cancel)[/]:")
                        .AllowEmpty()).Trim();
                if (string.IsNullOrWhiteSpace(pathToImport))
                    continue;
            }

            if (TryImportFileIntoQueue(pathToImport, queue, persistChanges))
                return;
        }
    }

    private static bool OpenAndImportDefaultFile(
        string filePath,
        List<BatchStateService.BatchNovel> queue,
        bool persistChanges)
    {
        TuiUi.TryOpenPath(filePath);

        while (true)
        {
            TuiUi.RenderScreenHeader("Edit Default Batch File");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]File   [/]  [cyan]{Markup.Escape(filePath)}[/]");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Entries[/]  [white]{BatchStateService.GetQueueFileSummary(filePath)}[/]");
            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine("[grey]Add your novel URLs in the editor, save the file, then import it below.[/]\n");

            const string importNowChoice = "Import & use this file now";
            const string reopenChoice    = "Open file in editor again";
            const string resetChoice     = "Reset to fresh default .json template";
            const string backChoice      = "Back";

            string action = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                    .AddChoices(importNowChoice, reopenChoice, resetChoice, backChoice));

            if (action == backChoice)
                return false;

            if (action == reopenChoice)
            {
                TuiUi.TryOpenPath(filePath);
                continue;
            }

            if (action == resetChoice)
            {
                string summary = BatchStateService.GetQueueFileSummary(filePath);
                if (TryResetDefaultJsonTemplate(filePath, summary))
                    TuiUi.TryOpenPath(filePath);
                continue;
            }

            if (TryImportFileIntoQueue(filePath, queue, persistChanges))
                return true;
        }
    }

    private static bool TryResetDefaultJsonTemplate(string jsonPath, string currentSummary)
    {
        if (File.Exists(jsonPath) &&
            !AnsiConsole.Confirm(
                $"[yellow]Overwrite existing default .json file?[/] [dim]({Markup.Escape(currentSummary)})[/]",
                false))
        {
            return false;
        }

        string createdPath = BatchStateService.ResetDefaultTemplateFile();
        AnsiConsole.MarkupLine($"\n[green]✓ Fresh default .json template created:[/] [cyan]{Markup.Escape(createdPath)}[/]\n");
        return true;
    }

    private static bool TryImportFileIntoQueue(
        string rawPath,
        List<BatchStateService.BatchNovel> queue,
        bool persistChanges)
    {
        var result = BatchStateService.ImportFromFile(rawPath);
        if (result.Error != null)
        {
            AnsiConsole.MarkupLine($"\n[red]✗ {Markup.Escape(result.Error)}[/]");
            TuiUi.WaitForKey("Press any key to continue...");
            return false;
        }

        if (result.Warnings.Count > 0)
        {
            AnsiConsole.WriteLine();
            foreach (var warning in result.Warnings.Take(5))
                AnsiConsole.MarkupLine($"  [yellow]⚠ Skipped:[/] [dim]{Markup.Escape(warning)}[/]");
            if (result.Warnings.Count > 5)
                AnsiConsole.MarkupLine($"  [yellow]⚠ ... and {result.Warnings.Count - 5} more skipped line(s).[/]");
        }

        if (result.Novels.Count == 0)
        {
            AnsiConsole.MarkupLine("\n[yellow]No valid novels found in this file yet.[/] [dim]Open it in the editor to add URLs, then save.[/]");
            TuiUi.WaitForKey("Press any key to continue...");
            return false;
        }

        if (queue.Count > 0)
        {
            AnsiConsole.WriteLine();
            var mode = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>(
                        $"[grey]Found {result.Novels.Count} novel(s). Queue currently has {queue.Count} novel(s).[/]")
                    .AddChoices(
                        "Append to current queue",
                        "Replace current queue",
                        "Cancel import"));

            if (mode == "Cancel import")
                return false;

            if (mode == "Replace current queue")
                queue.Clear();
        }

        queue.AddRange(result.Novels);
        if (persistChanges)
            BatchStateService.Save(queue);

        AnsiConsole.MarkupLine($"\n[green]✓ Imported {result.Novels.Count} novel(s).[/]");
        Thread.Sleep(550);
        return true;
    }

    private static void PromptExportQueue(List<BatchStateService.BatchNovel> queue)
    {
        if (queue.Count == 0)
        {
            AnsiConsole.MarkupLine("\n[yellow]Queue is empty — nothing to export.[/]");
            TuiUi.WaitForKey("Press any key to continue...");
            return;
        }

        TuiUi.RenderScreenHeader("Export Batch Queue");

        string downloadsDir = ShukaPaths.DownloadsDir;
        string defaultFileName  = $"shuka-batch-{DateTime.Now:yyyyMMdd-HHmmss}.json";
        string downloadsDefault = Path.Combine(downloadsDir, defaultFileName);

        string saveDefaultJson = $"Save to default .json file [dim]({Markup.Escape(BatchStateService.DefaultJsonQueuePath)})[/]";
        string saveDownloads   = $"Save to Downloads          [dim]({Markup.Escape(defaultFileName)})[/]";
        const string customChoice = "Enter custom .json file path...";
        const string backChoice   = "Back";

        string choice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Where would you like to export the queue?[/]")
                .AddChoices(
                    saveDefaultJson,
                    saveDownloads,
                    customChoice,
                    backChoice));

        if (choice == backChoice)
            return;

        string targetPath;
        if (choice == saveDefaultJson)
        {
            targetPath = BatchStateService.DefaultJsonQueuePath;
        }
        else if (choice == saveDownloads)
        {
            targetPath = downloadsDefault;
        }
        else
        {
            AnsiConsole.WriteLine();
            string rawPath = AnsiConsole.Prompt(
                new TextPrompt<string>("[cyan]Export .json file path[/] [dim](blank = cancel)[/]:")
                    .AllowEmpty()).Trim();

            if (string.IsNullOrWhiteSpace(rawPath))
                return;

            targetPath = BatchStateService.NormalizeFilePath(rawPath);
            if (Directory.Exists(targetPath))
                targetPath = Path.Combine(targetPath, defaultFileName);
            else if (!targetPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                targetPath += ".json";
        }

        if (File.Exists(targetPath) &&
            !AnsiConsole.Confirm($"[yellow]File already exists:[/] [dim]{Markup.Escape(targetPath)}[/]\nOverwrite?", false))
        {
            return;
        }

        try
        {
            string savedPath = BatchStateService.ExportToFile(targetPath, queue);
            AnsiConsole.MarkupLine($"\n[green]✓ Exported {queue.Count} novel(s) to:[/] [cyan]{Markup.Escape(savedPath)}[/]\n");

            var after = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What next?[/]")
                    .AddChoices("Open exported file in editor", "Done"));

            if (after == "Open exported file in editor")
                TuiUi.TryOpenPath(savedPath);
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n[red]✗ Export failed: {Markup.Escape(ex.Message)}[/]");
            TuiUi.WaitForKey("Press any key to continue...");
        }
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
            string rangeText  = ChapterRange.FormatChapterRange(item.ChapterFrom, item.ChapterLimit);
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
                $"(requested: {ChapterRange.FormatChapterRange(novel.ChapterFrom, novel.ChapterLimit)}).[/]");
            return BatchItemOutcome.Failed;
        }

        if (string.IsNullOrWhiteSpace(novel.Title))
        {
            novel.Title = book.TitleEn ?? book.Title;
            BatchStateService.Save(queue);
        }

        int initialSavedCount = TuiUi.GetCheckpointSavedCount(book, translate);

        string display = Markup.Escape(book.TitleEn ?? book.Title);
        string rangeLabel = (novel.ChapterFrom > 0 || novel.ChapterLimit > 0)
            ? $" [dim](range: {ChapterRange.FormatChapterRange(novel.ChapterFrom, novel.ChapterLimit)})[/]"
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
                if (downloader.LastTranslationFailCount > 0)
                {
                    AnsiConsole.MarkupLine(
                        $"  [yellow]⚠  {downloader.LastTranslationFailCount} chapter(s) had translation failures[/]" +
                        (downloader.LastTranslationLogPath != null
                            ? $" [dim](log: {Markup.Escape(downloader.LastTranslationLogPath)})[/]"
                            : ""));
                }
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
