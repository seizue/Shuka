using Spectre.Console;
using Shuka.Screens;

namespace Shuka;

/// <summary>
/// Interactive TUI entry point and main menu router for Shuka.Windows.
/// Wraps the same Downloader pipeline used by the CLI with a Spectre.Console interface.
/// </summary>
internal static class Tui
{
    public static async Task RunAsync(
        Downloader downloader,
        bool defaultTranslate = true,
        TranslatorSettings? translatorSettings = null)
    {
        var settings = translatorSettings ?? TranslatorSettings.Load();
        SettingsScreens.UnloadLocalModelAsync = downloader.Translator.ReloadEnginesAsync;

        try
        {
            while (true)
            {
                AnsiConsole.Clear();
                TuiUi.RenderHeader();

                var choice = AnsiConsole.Prompt(
                    TuiUi.CreateSelectionPrompt<string>("[grey]What would you like to do?[/]")
                        .AddChoices(
                            "Download single novel",
                            "Batch download (multiple novels)",
                            "EPUB from checkpoint",
                            "Rebuild EPUB cover",
                            "Fix Cloudflare (--solve-cf)",
                            "Browser (Cloudflare engine)",
                            "View supported sites",
                            "Translation Engine",
                            "View logs",
                            "About Shuka",
                            "Exit"));

                switch (choice)
                {
                    case "Download single novel":
                        await SingleDownloadScreen.RunAsync(downloader, settings, defaultTranslate);
                        break;
                    case "Batch download (multiple novels)":
                        await BatchDownloadScreen.RunAsync(downloader, defaultTranslate);
                        break;
                    case "EPUB from checkpoint":
                        await CheckpointsScreen.RunAsync(downloader, defaultTranslate);
                        break;
                    case "Rebuild EPUB cover":
                        await RebuildCoverScreen.RunAsync();
                        break;
                    case "Fix Cloudflare (--solve-cf)":
                        await SettingsScreens.RunSolveCfAsync(downloader);
                        break;
                    case "Browser (Cloudflare engine)":
                        await SettingsScreens.RunBrowserStatusAsync();
                        break;
                    case "View supported sites":
                        SettingsScreens.RunViewSites();
                        break;
                    case "Translation Engine":
                        await SettingsScreens.RunTranslationEngineAsync(settings);
                        await downloader.Translator.ReloadEnginesAsync();
                        break;
                    case "View logs":
                        await SettingsScreens.RunViewLogsAsync();
                        break;
                    case "About Shuka":
                        SettingsScreens.RunAbout();
                        break;
                    case "Exit":
                        AnsiConsole.MarkupLine("\n[grey]Goodbye![/]");
                        return;
                }
            }
        }
        catch (AppExitException)
        {
            return;
        }
        finally
        {
            SettingsScreens.UnloadLocalModelAsync = null;
        }
    }
}
