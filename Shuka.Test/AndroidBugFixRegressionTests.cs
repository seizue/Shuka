namespace Shuka.Test;

/// <summary>
/// Regression guards for the Android high-impact fixes across download queueing,
/// history persistence, Cloudflare bypass overlay synchronization, and SAF output naming.
/// </summary>
public class AndroidBugFixRegressionTests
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
    [InlineData("Shuka.Android/Pages/BookmarksPage.xaml.cs")]
    [InlineData("Shuka.Android/Pages/SourceBrowsePage.xaml.cs")]
    [InlineData("Shuka.Android/Controls/WebBrowserView.xaml.cs")]
    [InlineData("Shuka.Android/Pages/MainPage.xaml.cs")]
    public void Redownload_callers_cancel_and_dismiss_and_force_rebuild(string relativePath)
    {
        string src = Read(relativePath);

        Assert.Contains("CancelAndDismiss", src);
        Assert.Contains("forceRebuild", src);
    }

    [Fact]
    public void HistoryService_AddAsync_awaits_main_thread_insert_before_save()
    {
        string src = Read("Shuka.Android/Services/HistoryService.cs");

        Assert.DoesNotContain("MainThread.BeginInvokeOnMainThread(() => Entries.Insert(0, entry));", src);
        Assert.Contains("await MainThread.InvokeOnMainThreadAsync(() => Entries.Insert(0, entry));", src);
    }

    [Fact]
    public void WebViewCloudflareBypass_separates_silent_overlay_hiding_from_interactive_sessions()
    {
        string src = Read("Shuka.Android/Platform/WebViewCloudflareBypass.cs");

        Assert.Contains("_interactiveLoadingPending", src);
        Assert.Contains("HidePersistentOverlayIfNotPending", src);
        Assert.Contains("if (_interactiveOnChallenge)\n            {\n                _interactiveLoadingPending = false;\n                _interactiveDismissCts = interactiveCts;",
            src.Replace("\r\n", "\n"));
    }

    [Fact]
    public void OutputDirectoryService_uses_ResolveUniqueBaseName_when_not_overwriting()
    {
        string src = Read("Shuka.Android/Services/OutputDirectoryService.cs");

        Assert.Contains("EpubPathHelpers.ResolveUniqueBaseName", src);
        Assert.Contains("if (overwrite)", src);
    }
}
