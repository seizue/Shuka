using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Regression tests and source guards for the <c>Shuka.Windows</c> bug fixes and performance
/// enhancements.
/// </summary>
public class WindowsBugFixRegressionTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot, relativePath));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Shuka.slnx")))
            dir = dir.Parent;

        if (dir is null)
            throw new InvalidOperationException("Could not locate the repository root (Shuka.slnx).");

        return dir.FullName;
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("Just a moment...", true)]
    [InlineData("Checking your browser before accessing...", true)]
    [InlineData("Please Wait... | Cloudflare", true)]
    [InlineData("Attention Required! | Cloudflare", true)]
    [InlineData("请稍候...", true)]
    [InlineData("安全验证", true)]
    [InlineData("Chapter 1: Beginning", false)]
    [InlineData("第一章 开始 - 69书吧", false)]
    public void CloudflareHelper_IsChallengeTitle_DetectsInterstitialTitles(string? title, bool expected)
    {
        Assert.Equal(expected, CloudflareHelper.IsChallengeTitle(title));
    }

    [Fact]
    public void Tui_ReloadsTranslatorEnginesAfterSettingsMenu()
    {
        string src = Read("Shuka.Windows/Tui.cs").Replace("\r\n", "\n");

        Assert.Contains(
            "await SettingsScreens.RunTranslationEngineAsync(settings);\n                        await downloader.Translator.ReloadEnginesAsync();",
            src);
    }

    [Fact]
    public void DownloadProgressRunner_PauseListenerPassesCancellationTokenToDelay()
    {
        string src = Read("Shuka.Windows/Screens/DownloadProgressRunner.cs");

        Assert.Contains("await Task.Delay(80, pauseCts.Token);", src);
    }

    [Fact]
    public void WindowsTranslator_DoesNotEscalateBackoffOnCancelledProbe()
    {
        string src = Read("Shuka.Windows/WindowsTranslator.cs");

        Assert.Contains("if (!cancelled && _googleRateLimited)", src);
    }

    [Fact]
    public void LocalLlamaTranslator_UsesAtomicDispose_SharedChunker_AndAtomicModelMove()
    {
        string src = Read("Shuka.Windows/LocalLlamaTranslator.cs");

        Assert.Contains("Interlocked.Exchange(ref _disposeState, 1)", src);
        Assert.Contains("Environment.TickCount64", src);
        Assert.Contains("Translator.BuildChunks(text, ChunkSize)", src);
        Assert.Contains("File.Move(tmp, ModelPath);", src);
    }

    [Fact]
    public void PlaywrightFetcher_ReusesSharedPage_UsesChallengeHelpers_AndFailsFastOn404()
    {
        string src = Read("Shuka.Windows/PlaywrightFetcher.cs");

        Assert.Contains("GetOrCreateSharedPageAsync", src);
        Assert.Contains("CloudflareHelper.IsChallengeTitle", src);
        Assert.Contains("CloudflareHelper.IsChallenge(latin1Pre)", src);
        Assert.Contains("HttpStatusCode.NotFound or HttpStatusCode.Gone", src);
        Assert.Contains("catch (CloudflareExpiredException)", src);
    }

    [Fact]
    public void PlaywrightTranslator_ClearsPreviousOutput_ChecksBrowserState_AndUsesSharedChunker()
    {
        string src = Read("Shuka.Windows/PlaywrightTranslator.cs");

        Assert.Contains("Translator.BuildChunks(text, ChunkSize)", src);
        Assert.Contains("_browser is { IsConnected: false }", src);
        Assert.Contains("hadPreviousOutput", src);
    }

    [Fact]
    public void WindowsScreensAndUpdater_UseCanonicalPathsAndSafeSelections()
    {
        string batch    = Read("Shuka.Windows/Screens/BatchDownloadScreen.cs");
        string settings = Read("Shuka.Windows/Screens/SettingsScreens.cs");
        string single   = Read("Shuka.Windows/Screens/SingleDownloadScreen.cs");
        string updater  = Read("Shuka.Windows/ReleaseUpdateService.cs");

        Assert.Contains("ShukaPaths.DownloadsDir", batch);
        Assert.Contains("LastTranslationFailCount", batch);
        Assert.Contains("ShukaPaths.AppDataDir", settings);
        Assert.DoesNotContain("picked.StartsWith(f.Name)", settings);
        Assert.Contains("Markup.Escape(siteOrigin)", single);
        Assert.Contains("AtomicFile.WriteAllText(StateFile, json);", updater);
    }
}
