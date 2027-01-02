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

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("https://www.xbanxia.cc/books/108684.html", false)]
    [InlineData("https://www.xbanxia.cc/books/108684.html?__cf_chl_rt_tk=CimB4pRfbPcLqTYDJRfFa1Jh", true)]
    [InlineData("https://example.com/?__cf_chl_f_tk=abc", true)]
    public void CloudflareHelper_IsChallengeInFlightUrl_DetectsChallengeRedirect(string? url, bool expected)
    {
        Assert.Equal(expected, CloudflareHelper.IsChallengeInFlightUrl(url));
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
    public void PlaywrightFetcher_HeadedEscalation_DoesNotReuseTheLockedHeadlessProfile()
    {
        string src = Read("Shuka.Windows/PlaywrightFetcher.cs");

        // Escalating from headless closes the context and relaunches immediately; reusing the same
        // persistent profile makes the headed launch fail with "Opening in existing browser
        // session", so the visible browser never becomes controllable and the challenge never
        // clears (xbanxia.cc stayed stuck). The headed session must use its own profile directory,
        // and a locked profile must be retried instead of failing the fetch.
        Assert.Contains("_headedMode ? \"browser-profile-headed\" : \"browser-profile\"", src);
        Assert.Contains("IsProfileLockedException", src);
        Assert.Contains("CloudflareHelper.IsChallengeInFlightUrl", src);
        Assert.Contains("IgnoreDefaultArgs", src);
        Assert.Contains("VerifyWtrLabInVisibleBrowserAsync", src);
        Assert.Contains("HeadlessChallengeTimeout", src);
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
    public void LocalAi_IsSelectable_FromTheModelCatalog()
    {
        string translator = Read("Shuka.Windows/LocalLlamaTranslator.cs");
        string windows    = Read("Shuka.Windows/WindowsTranslator.cs");
        string settings   = Read("Shuka.Windows/Screens/SettingsScreens.cs");
        string engine     = Read("Shuka.Windows/TranslatorEngine.cs");

        // The local translator builds its prompt from the selected model preset.
        Assert.Contains("LocalModelCatalog.BuildPrompt(Preset, text)", translator);

        // The Windows translator resolves the persisted model id into a preset.
        Assert.Contains("new LocalLlamaTranslator(LocalModelCatalog.Resolve(_settings.LocalModelId))", windows);

        // The settings screen persists the chosen model id and engine.
        Assert.Contains("settings.LocalModelId = preset.Id;", settings);
        Assert.Contains("settings.Engine = TranslatorEngine.LocalLlama;", settings);

        // The chosen model id is persisted with the rest of the translation settings.
        Assert.Contains("public string LocalModelId { get; set; }", engine);
    }

    [Fact]
    public void LocalModelDownload_UsesStallTimeout_NotAFixedTotalDeadline()
    {
        string src = Read("Shuka.Windows/LocalLlamaTranslator.cs");

        // A ~2 GB model can take far longer than a fixed total deadline on slow links, so the
        // whole-request timeout must be unlimited...
        Assert.DoesNotContain("Timeout = TimeSpan.FromHours(2)", src);
        Assert.Contains("Timeout = Timeout.InfiniteTimeSpan", src);

        // ...with a stall watchdog re-armed before each read instead.
        Assert.Contains("timeoutCts.CancelAfter(stallTimeout)", src);
        Assert.Contains("OperationCanceledException) when (!ct.IsCancellationRequested)", src);
        Assert.Contains("TimeoutException", src);
    }

    [Fact]
    public void LocalAiMenu_OffersDiskManagement_ToDeleteDownloadedModels()
    {
        string settings = Read("Shuka.Windows/Screens/SettingsScreens.cs");

        // The Local AI submenu links to a storage sub-menu...
        Assert.Contains("RunLocalModelDiskMenu", settings);
        Assert.Contains("Manage downloaded models", settings);

        // ...which deletes the selected GGUF to reclaim disk space.
        Assert.Contains("File.Delete(path)", settings);
        Assert.Contains("FormatSize(", settings);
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

    [Fact]
    public void ShukaWindows_disposes_resources_and_guards_lifecycle_bugs()
    {
        string fetcher    = Read("Shuka.Windows/PlaywrightFetcher.cs");
        string winTrans   = Read("Shuka.Windows/WindowsTranslator.cs");
        string pwTrans    = Read("Shuka.Windows/PlaywrightTranslator.cs");
        string runner     = Read("Shuka.Windows/Screens/DownloadProgressRunner.cs");
        string settings   = Read("Shuka.Windows/Screens/SettingsScreens.cs");
        string tui        = Read("Shuka.Windows/Tui.cs");

        Assert.Contains("await using var resp = await ctx.APIRequest.GetAsync", fetcher);
        Assert.Contains("var ctx = _noveldexContext ?? _context;", fetcher);
        Assert.Contains("Interlocked.Exchange(ref _disposed, 1) != 0", fetcher);

        Assert.Contains("try { await oldPw.DisposeAsync(); } catch { }", winTrans);
        Assert.Contains("if (_page is { IsClosed: true })", pwTrans);

        Assert.Contains("Volatile.Write(ref pauseRequested, true)", runner);
        Assert.Contains("Volatile.Read(ref pauseRequested)", runner);

        Assert.Contains("UnloadLocalModelAsync", settings);
        Assert.Contains("UnloadLocalModelAsync = downloader.Translator.ReloadEnginesAsync", tui);
    }

    [Fact]
    public void PlaywrightFetcher_establishes_the_reader_session_on_401_like_the_Android_fetcher()
    {
        // ishuku.net answers 401 (chapter_session_required) for chapters past the first until the
        // client POSTs /api/reader/session (204 + books_reader cookie scoped Path=/api/). The
        // Windows fetcher must mirror Shuka.Core's HttpFetcher or ishuku downloads still 401 here.
        string fetcher = Read("Shuka.Windows/PlaywrightFetcher.cs").Replace("\r\n", "\n");

        Assert.Contains("(int)resp.StatusCode == 401 && !sessionRefreshed &&", fetcher);
        Assert.Contains("ReaderSessionUrlFor(url) is { } sessionUrl", fetcher);
        Assert.Contains("await EstablishReaderSessionAsync(sessionUrl, log, ct);", fetcher);
        Assert.Contains("ctx.APIRequest.PostAsync(sessionUrl", fetcher);
        // Cookies are read against the session URL so the path-scoped /api/ cookie is not filtered out.
        Assert.Contains("ctx.CookiesAsync(new[] { sessionUrl })", fetcher);
        Assert.Contains("_readerCookies[uri.Host] = string.Join(\"; \", cookies.Select(", fetcher);
    }
}
