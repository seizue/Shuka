using System.Diagnostics;
using Spectre.Console;
using Shuka.Core;

namespace Shuka.Screens;

internal sealed class AppExitException : Exception;

internal readonly record struct NovelPromptInput(
    string Url,
    string? Cover,
    int ChapterFrom,
    int ChapterLimit);

/// <summary>
/// Shared Spectre.Console styling, prompts, formatting, and OS helpers for the Windows TUI.
/// </summary>
internal static class TuiUi
{
    public static string CheckpointDir => ShukaPaths.CheckpointDir;

    public static string GetCheckpointPath(BookInfo book, bool translate = true) =>
        GetCheckpointPath(book.IndexUrl, translate, book.ChapterFrom, book.ChapterLimit);

    public static string GetCheckpointPath(
        string indexUrl,
        bool translate = true,
        int chapterFrom = 0,
        int chapterLimit = 0) =>
        CheckpointService.GetCheckpointPath(CheckpointDir, indexUrl, translate, chapterFrom, chapterLimit);

    public static int GetCheckpointSavedCount(BookInfo book, bool translate = true) =>
        CheckpointService.CountSaved(GetCheckpointPath(book, translate));

    public static int GetCheckpointSavedCount(string indexUrl, bool translate = true, int chapterFrom = 0, int chapterLimit = 0) =>
        CheckpointService.CountSaved(GetCheckpointPath(indexUrl, translate, chapterFrom, chapterLimit));

    public static void RenderHeader()
    {
        // Inner content: "  Shuka  Chinese To English EPUB  " = 34 chars
        // Box width: ║ + 34 + ║ → top/bottom need 34 ═ chars
        AnsiConsole.WriteLine();
        AnsiConsole.Write(
            new Markup("[bold indianred1]  ╔══════════════════════════════════╗[/]\n" +
                       "[bold indianred1]  ║[/]  [bold white]Shuka[/]  [grey]Chinese To English EPUB[/]  [bold indianred1]║[/]\n" +
                       "[bold indianred1]  ╚══════════════════════════════════╝[/]\n"));
        AnsiConsole.WriteLine();

        if (ReleaseUpdateService.PendingNotice is { } update)
        {
            AnsiConsole.MarkupLine(
                $"  [yellow]↑ Update available:[/] [bold white]{Markup.Escape(update.Tag)}[/] " +
                $"[dim]—[/] {BuildHyperlink(update.ReleasePageUrl)}\n");
        }
    }

    /// <summary>
    /// Renders a URL as a clickable terminal hyperlink. The display text is markup-escaped and
    /// the link target is only emitted for safe absolute http(s) URLs that contain no square
    /// brackets — so an attacker-influenced value (e.g. a release <c>html_url</c>) can neither
    /// inject a dangerous scheme nor break markup parsing.
    /// </summary>
    public static string BuildHyperlink(string url)
    {
        string text = Markup.Escape(url);
        if (LinkSafety.IsSafeLinkTarget(url) && url.IndexOfAny(['[', ']']) < 0)
            return $"[link={url}][cyan]{text}[/][/]";
        return $"[cyan]{text}[/]";
    }

    public static void RenderScreenHeader(string title)
    {
        AnsiConsole.Clear();
        RenderHeader();
        AnsiConsole.MarkupLine($"[bold yellow]  {title}[/]\n");
    }

    public static SelectionPrompt<T> CreateSelectionPrompt<T>(string title) where T : notnull =>
        new SelectionPrompt<T>()
            .Title(title)
            .HighlightStyle(new Style(Color.IndianRed1));

    public static void WaitForKey(string message = "Press any key to return to menu...")
    {
        AnsiConsole.MarkupLine($"\n[grey]{message}[/]");
        try
        {
            AnsiConsole.Console.Input.ReadKey(intercept: true);
        }
        catch (InvalidOperationException)
        {
            Console.ReadLine();
        }
    }

    public static bool PromptContinueOrBack(string title)
    {
        var action = AnsiConsole.Prompt(
            CreateSelectionPrompt<string>(title)
                .AddChoices("Continue", "Back to menu"));
        return action != "Back to menu";
    }

    public static NovelPromptInput? PromptNovelInput(bool allowEmptyUrl, int? novelIndex = null)
    {
        if (novelIndex.HasValue)
            AnsiConsole.MarkupLine($"[dim]--- Novel #{novelIndex.Value} ---[/]");

        string url = allowEmptyUrl
            ? AnsiConsole.Prompt(
                new TextPrompt<string>("[cyan]Novel URL[/] [dim](blank = done adding)[/]:")
                    .AllowEmpty()).Trim()
            : AnsiConsole.Ask<string>("[cyan]Novel URL:[/]").Trim();

        if (string.IsNullOrWhiteSpace(url))
            return null;

        string coverInput = AnsiConsole.Prompt(
            new TextPrompt<string>("[grey]Cover URL[/] [dim](leave blank to auto-detect)[/]:")
                .AllowEmpty());
        string? cover = string.IsNullOrWhiteSpace(coverInput) ? null : coverInput.Trim();

        var (chapterFrom, chapterLimit) = PromptChapterRange();
        return new NovelPromptInput(url, cover, chapterFrom, chapterLimit);
    }

    public static (int ChapterFrom, int ChapterLimit) PromptChapterRange(string defaultValue = "0")
    {
        string chapterInput = AnsiConsole.Prompt(
            new TextPrompt<string>("[grey]Chapters[/] [dim](0 = all, e.g. 50 or 243-244)[/]:")
                .DefaultValue(defaultValue)
                .Validate(input => ChapterRange.TryParseChapterRange(input, out _, out _)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Invalid format. Enter 0 for all, a count (e.g. 50), or a range (e.g. 243-244).[/]")));

        ChapterRange.TryParseChapterRange(chapterInput, out int chapterFrom, out int chapterLimit);
        return (chapterFrom, chapterLimit);
    }

    public static bool PromptTranslationBehavior(
        IEnumerable<string> urls,
        bool defaultTranslate,
        string promptTitle,
        string englishOnlyMessage)
    {
        bool allEnglishSources = urls.All(url => !BookService.ShouldTranslate(url, true));
        if (allEnglishSources)
        {
            AnsiConsole.MarkupLine($"[grey]{englishOnlyMessage}[/]");
            return false;
        }

        var translatePrompt = CreateSelectionPrompt<string>(promptTitle)
            .AddChoices("Translate to English", "Keep original (no translation)");
        translatePrompt.DefaultValue(defaultTranslate ? "Translate to English" : "Keep original (no translation)");

        return AnsiConsole.Prompt(translatePrompt) == "Translate to English";
    }

    public static string TruncateUrl(string url, int maxLength) =>
        url.Length > maxLength ? "..." + url[^(maxLength - 3)..] : url;

    public static void TryOpenPath(string path)
    {
        // Never hand the shell something it would execute. Only documents (EPUBs, logs) and
        // folders are opened automatically; executables/scripts must be launched manually.
        if (!PathOpenSafety.IsSafeToOpen(path))
        {
            AnsiConsole.MarkupLine("\n  [yellow]Refused to open a file that could execute code.[/]");
            AnsiConsole.MarkupLine($"  [grey]Path: {Markup.Escape(path)}[/]");
            AnsiConsole.MarkupLine("  [grey]Open it manually from File Explorer if you trust it.[/]");
            Thread.Sleep(1200);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n  [yellow]Could not open automatically: {Markup.Escape(ex.Message)}[/]");
            AnsiConsole.MarkupLine($"  [grey]Path: {Markup.Escape(path)}[/]");
            Thread.Sleep(1200);
        }
    }

    public static void PrintCloudflareHelp(string url)
    {
        bool isCfSite = BookService.Adapters.Any(a => a.RequiresCfBypass && a.Matches(url)) ||
                        url.Contains("69shuba.com", StringComparison.OrdinalIgnoreCase) ||
                        url.Contains("yamibo.com", StringComparison.OrdinalIgnoreCase) ||
                        url.Contains("shubaow.net", StringComparison.OrdinalIgnoreCase);
        if (!isCfSite) return;

        string siteOrigin = url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            siteOrigin = $"{uri.Scheme}://{uri.Host}";

        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("  [bold yellow]Cloudflare Challenge Detected / Bypass Needed[/]");
        AnsiConsole.MarkupLine("  [grey]To fix this:[/] [yellow]1.[/] Return to the main menu and select [indianred1]Fix Cloudflare (--solve-cf)[/]");
        AnsiConsole.MarkupLine($"          [yellow]2.[/] Enter the site address ([cyan]{Markup.Escape(siteOrigin)}[/])");
        AnsiConsole.MarkupLine("          [yellow]3.[/] In the browser window that opens, verify Cloudflare, then press Enter.");
        AnsiConsole.MarkupLine("          [yellow]4.[/] Rerun your download — clearance cookies will be reused automatically.");
    }

    public static void ExitApp()
    {
        AnsiConsole.MarkupLine("\n[grey]Goodbye![/]");
        throw new AppExitException();
    }
}
