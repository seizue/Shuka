using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

/// <summary>
/// Interactive TUI screen for replacing an existing EPUB's cover image (from a URL, local image
/// file, or Shuka's default generated SVG cover) via the shared <see cref="CoverRebuildService"/>.
/// Supports selecting from the Downloads folder or importing any EPUB by path / drag-and-drop.
/// </summary>
internal static class RebuildCoverScreen
{
    private const string ImportChoice  = "Import EPUB (enter or drag-and-drop path)";
    private const string BackChoice    = "Back to menu";
    private const string UrlChoice     = "Cover image URL";
    private const string FileChoice    = "Local image file (enter or drag-and-drop path)";
    private const string DefaultChoice = "Default generated cover";
    private const string CancelChoice  = "Cancel";

    public static async Task RunAsync()
    {
        while (true)
        {
            TuiUi.RenderScreenHeader("Rebuild EPUB Cover");

            string? epubPath = PromptForEpubPath();
            if (string.IsNullOrWhiteSpace(epubPath))
                return;

            if (!File.Exists(epubPath))
            {
                AnsiConsole.MarkupLine($"\n[red]File not found:[/] {Markup.Escape(epubPath)}");
                TuiUi.WaitForKey();
                continue;
            }

            if (!string.Equals(Path.GetExtension(epubPath), ".epub", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine($"\n[yellow]Selected file does not have an .epub extension:[/] {Markup.Escape(Path.GetFileName(epubPath))}");
                if (!AnsiConsole.Confirm("Continue anyway?", false))
                    continue;
            }

            var meta = CoverRebuildService.ReadMetadataFromFile(epubPath);

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]File   [/]  [bold white]{Markup.Escape(Path.GetFileName(epubPath))}[/]");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Path   [/]  [dim]{Markup.Escape(epubPath)}[/]");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Title  [/]  [white]{Markup.Escape(meta.Title)}[/]");
            AnsiConsole.MarkupLine($"  [indianred1]│[/] [grey]Author [/]  [white]{Markup.Escape(meta.Author)}[/]");
            AnsiConsole.WriteLine();

            var sourceChoice = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Choose the new cover source:[/]")
                    .AddChoices(UrlChoice, FileChoice, DefaultChoice, CancelChoice));

            if (sourceChoice == CancelChoice)
                continue;

            byte[]? coverBytes = null;
            string? coverMime = null;

            if (sourceChoice == UrlChoice)
            {
                string rawUrl = AnsiConsole.Prompt(
                    new TextPrompt<string>("[cyan]Cover image URL[/] [dim](blank = use default cover)[/]:")
                        .AllowEmpty()).Trim();

                if (!string.IsNullOrWhiteSpace(rawUrl))
                {
                    var fetchResult = await AnsiConsole.Status()
                        .Spinner(Spinner.Known.Dots)
                        .StartAsync("Downloading cover image...", _ =>
                            CoverRebuildService.FetchCoverFromUrlAsync(rawUrl));

                    if (!fetchResult.Succeeded || fetchResult.Payload is not { } payload)
                    {
                        AnsiConsole.MarkupLine($"\n[red]Download failed:[/] {Markup.Escape(fetchResult.ErrorMessage ?? "Invalid image.")}");
                        TuiUi.WaitForKey();
                        continue;
                    }

                    coverBytes = payload.Bytes;
                    coverMime = payload.Mime;
                }
            }
            else if (sourceChoice == FileChoice)
            {
                string rawImgPath = AnsiConsole.Prompt(
                    new TextPrompt<string>("[cyan]Image file path[/] [dim](blank = use default cover)[/]:")
                        .AllowEmpty());
                string imgPath = CleanPathInput(rawImgPath);

                if (!string.IsNullOrWhiteSpace(imgPath))
                {
                    if (!File.Exists(imgPath))
                    {
                        AnsiConsole.MarkupLine($"\n[red]Image file not found:[/] {Markup.Escape(imgPath)}");
                        TuiUi.WaitForKey();
                        continue;
                    }

                    byte[] fileBytes = await File.ReadAllBytesAsync(imgPath);
                    if (fileBytes.Length == 0)
                    {
                        AnsiConsole.MarkupLine("\n[red]The selected image file is empty.[/]");
                        TuiUi.WaitForKey();
                        continue;
                    }

                    (coverMime, _) = EpubBuilder.DetectImageFormat(fileBytes, GuessMimeFromExtension(imgPath));
                    coverBytes = fileBytes;
                }
            }

            string coverSummary = coverBytes == null
                ? "Default generated cover (SVG)"
                : $"{coverMime ?? "image/jpeg"} ({coverBytes.Length:N0} bytes)";

            AnsiConsole.WriteLine();
            AnsiConsole.MarkupLine($"  [grey]New cover:[/] [bold white]{Markup.Escape(coverSummary)}[/]");
            AnsiConsole.MarkupLine("  [dim]Chapters, metadata, and all other EPUB entries are copied untouched.[/]\n");

            if (!AnsiConsole.Confirm("Rebuild EPUB cover now?", true))
                continue;

            var result = await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Rebuilding EPUB cover...", _ =>
                    CoverRebuildService.RebuildFileInPlaceAsync(
                        epubPath, coverBytes, coverMime, meta.Title, meta.Author, meta.Translate));

            if (!result.Succeeded)
            {
                AnsiConsole.MarkupLine($"\n[red]{Markup.Escape(result.ErrorMessage ?? "Failed to rebuild EPUB cover.")}[/]");
                if (result.ValidationErrors is { Count: > 0 })
                {
                    foreach (string err in result.ValidationErrors.Take(5))
                        AnsiConsole.MarkupLine($"  [dim]• {Markup.Escape(err)}[/]");
                }
                TuiUi.WaitForKey();
                continue;
            }

            AnsiConsole.MarkupLine("\n[green]✓ Cover rebuilt successfully![/]");
            AnsiConsole.MarkupLine($"  [dim]{Markup.Escape(epubPath)}[/]\n");

            var next = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]What next?[/]")
                    .AddChoices("Open EPUB", "Open containing folder", "Rebuild another EPUB", BackChoice));

            switch (next)
            {
                case "Open EPUB":
                    TuiUi.TryOpenPath(epubPath);
                    return;
                case "Open containing folder":
                    if (Path.GetDirectoryName(epubPath) is { } dir)
                        TuiUi.TryOpenPath(dir);
                    return;
                case "Rebuild another EPUB":
                    continue;
                default:
                    return;
            }
        }
    }

    private static string? PromptForEpubPath()
    {
        var epubs = FindLocalEpubs();

        if (epubs.Count > 0)
        {
            var labels = new List<string>(epubs.Count + 2)
            {
                $"[cyan]{ImportChoice}[/]"
            };

            foreach (string path in epubs)
            {
                string name = Path.GetFileName(path);
                string parent = Path.GetFileName(Path.GetDirectoryName(path) ?? "");
                string folderTag = string.IsNullOrEmpty(parent) ? "" : $" [dim]({Markup.Escape(parent)})[/]";
                labels.Add($"{Markup.Escape(name)}{folderTag}");
            }

            labels.Add($"[grey]{BackChoice}[/]");

            string picked = AnsiConsole.Prompt(
                TuiUi.CreateSelectionPrompt<string>("[grey]Select an EPUB from Downloads or import one:[/]")
                    .PageSize(14)
                    .AddChoices(labels));

            if (picked == $"[grey]{BackChoice}[/]")
                return null;

            if (picked == $"[cyan]{ImportChoice}[/]")
                return PromptImportEpubPath();

            int idx = labels.IndexOf(picked) - 1;
            return idx >= 0 && idx < epubs.Count ? epubs[idx] : null;
        }

        AnsiConsole.MarkupLine("[dim]No .epub files found in your Downloads folder yet.[/]\n");
        var choice = AnsiConsole.Prompt(
            TuiUi.CreateSelectionPrompt<string>("[grey]Select an option:[/]")
                .AddChoices(ImportChoice, BackChoice));

        return choice == ImportChoice ? PromptImportEpubPath() : null;
    }

    private static string? PromptImportEpubPath()
    {
        string input = AnsiConsole.Prompt(
            new TextPrompt<string>("[cyan]EPUB file path[/] [dim](paste or drag-and-drop; blank = cancel)[/]:")
                .AllowEmpty());
        string cleaned = CleanPathInput(input);
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string CleanPathInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim();
        // Strip quotes added by Windows drag-and-drop / "Copy as path"
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
            s = s[1..^1].Trim();
        else if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'')
            s = s[1..^1].Trim();
        return s;
    }

    private static List<string> FindLocalEpubs()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Path, DateTime LastWriteUtc)>();

        string downloads = ShukaPaths.DownloadsDir;
        string[] dirs = [downloads, Path.Combine(downloads, "Shuka")];

        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.epub", SearchOption.TopDirectoryOnly))
                {
                    if (!seen.Add(file)) continue;
                    try
                    {
                        files.Add((file, File.GetLastWriteTimeUtc(file)));
                    }
                    catch { }
                }
            }
            catch { }
        }

        return files
            .OrderByDescending(f => f.LastWriteUtc)
            .Take(30)
            .Select(f => f.Path)
            .ToList();
    }

    private static string? GuessMimeFromExtension(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png"  => "image/png",
            ".gif"  => "image/gif",
            ".webp" => "image/webp",
            ".avif" => "image/avif",
            ".svg"  => "image/svg+xml",
            _       => "image/jpeg"
        };
}
