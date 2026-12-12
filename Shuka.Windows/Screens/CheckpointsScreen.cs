using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

/// <summary>
/// Interactive screen for inspecting saved chapter checkpoints, exporting partial EPUBs,
/// and deleting or clearing checkpoint caches.
/// </summary>
internal static class CheckpointsScreen
{
    public static async Task RunAsync(Downloader downloader, bool defaultTranslate = true)
    {
        TuiUi.RenderScreenHeader("EPUB from Checkpoint");

        var checkpoints = CheckpointService.ListAllCheckpointSummaries(TuiUi.CheckpointDir);
        if (checkpoints.Count == 0)
        {
            AnsiConsole.MarkupLine("[grey]No saved checkpoints found.[/]\n");
            AnsiConsole.MarkupLine("[dim]Checkpoints are created automatically while downloading. Start a download and pause or interrupt it — it will appear here.[/]");
            TuiUi.WaitForKey();
            return;
        }

        var labels = checkpoints.Select(cp =>
        {
            string display = TuiUi.TruncateUrl(cp.Url, 64);
            string rangeTag = (cp.ChapterFrom > 0 || cp.ChapterLimit > 0)
                ? $", {ChapterRange.FormatChapterRange(cp.ChapterFrom, cp.ChapterLimit)}"
                : "";
            string modeTag = cp.Translate == false ? ", Original" : "";
            return $"{Markup.Escape(display)}  [dim]({cp.Count} ch{rangeTag}{modeTag})[/]";
        }).ToList();
        labels.Add("[red]Clear all checkpoints[/]");
        labels.Add("[grey]Back to menu[/]");

        string picked = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Select a checkpoint:[/]")
                .PageSize(12)
                .AddChoices(labels));

        if (picked == "[grey]Back to menu[/]") return;

        if (picked == "[red]Clear all checkpoints[/]")
        {
            bool confirm = AnsiConsole.Confirm("[yellow]Are you sure you want to delete all checkpoint cache files?[/]", false);
            if (confirm)
            {
                int clearedCount = CheckpointService.ClearAll(TuiUi.CheckpointDir);
                AnsiConsole.MarkupLine($"\n[green]✓ Cleared {clearedCount} checkpoint cache file(s).[/]");
            }
            else
            {
                AnsiConsole.MarkupLine("\n[grey]Cancelled.[/]");
            }
            TuiUi.WaitForKey();
            return;
        }

        int idx = labels.IndexOf(picked);
        if (idx < 0 || idx >= checkpoints.Count) return;
        var cp = checkpoints[idx];

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]URL    [/]  [dim]{Markup.Escape(cp.Url)}[/]");
        AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Saved  [/]  [bold white]{cp.Count}[/] chapter(s)");
        if (cp.ChapterFrom > 0 || cp.ChapterLimit > 0)
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Range  [/]  [dim]{ChapterRange.FormatChapterRange(cp.ChapterFrom, cp.ChapterLimit)}[/]");
        if (cp.Translate.HasValue)
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Mode   [/]  [dim]{(cp.Translate.Value ? "Translate to English" : "Original (no translation)")}[/]");
        AnsiConsole.WriteLine();

        var action = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                .AddChoices(
                    "Export EPUB from checkpoint",
                    "Delete checkpoint",
                    "Back to menu"));

        if (action == "Back to menu") return;

        if (action == "Delete checkpoint")
        {
            CheckpointService.Delete(cp.FilePath);
            AnsiConsole.MarkupLine("\n[green]✓ Checkpoint deleted.[/]");
            TuiUi.WaitForKey();
            return;
        }

        bool translate = cp.Translate ?? BookService.ShouldTranslate(cp.Url, defaultTranslate);
        await DownloadProgressRunner.ExportCheckpointEpubAsync(
            downloader, cp.Url, translate, checkpointPath: cp.FilePath);
        TuiUi.WaitForKey();
    }
}
