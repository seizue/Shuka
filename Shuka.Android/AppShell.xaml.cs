using Shuka.Android.Pages;
using Shuka.Android.Behaviors;

namespace Shuka.Android;

public partial class AppShell : Shell
{
    public static readonly string[] TabRoutes =
        ["MainPage", "DownloadsPage", "HistoryPage", "SettingsPage"];

    public static int LastTabIndex   { get; private set; } = 0;
    public static int ActiveTabIndex { get; private set; } = 0;

    public AppShell()
    {
        InitializeComponent();

        // Reset static navigation state whenever a new AppShell is created
        // (e.g. Android Activity recreation while the .NET process stayed alive).
        LastTabIndex = 0;
        ActiveTabIndex = 0;
        TabTransition.Reset();
        Controls.CustomTabBar.SetActive(0);

        Routing.RegisterRoute(nameof(AboutPage), typeof(AboutPage));
        Routing.RegisterRoute(nameof(SourceBrowsePage), typeof(SourceBrowsePage));

        Navigating += OnShellNavigating;
        Navigated  += (_, _) => SyncTabBarToCurrentPage();

        // Pre-warm background tabs after the initial launch frame settles so inflating
        // Downloads/History/Settings does not compete with MainPage's first render.
        _ = PrewarmTabsAsync();
    }

    private async Task PrewarmTabsAsync()
    {
        try
        {
            await Task.Delay(450);

            await PrewarmTabAsync(DownloadsContent, () => new DownloadsPage());
            await Task.Delay(60);
            await PrewarmTabAsync(HistoryContent, () => new HistoryPage());
            await Task.Delay(60);
            await PrewarmTabAsync(SettingsContent, () => new SettingsPage());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AppShell] Tab prewarm error: {ex.Message}");
        }
    }

    private async Task PrewarmTabAsync(ShellContent slot, Func<Page> factory)
    {
        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            // Bail out if this Shell was torn down (e.g. Activity recreation).
            if (Handler == null)
                return;

            // Skip if already materialized (either pre-warmed or visited early by the user).
            if (slot.Content != null || (slot as IShellContentController)?.Page != null)
                return;

            slot.ContentTemplate = null;
            slot.Content = factory();
        });
    }

    /// <summary>
    /// Keeps the persistent tab bar highlight aligned with the Shell's current tab page.
    /// </summary>
    public static void SyncTabBarToCurrentPage()
    {
        var page = Shell.Current?.CurrentPage;
        if (page == null) return;

        int index = Array.IndexOf(TabRoutes, page.GetType().Name);
        if (index >= 0)
            Controls.CustomTabBar.SetActive(index);
    }

    private void OnShellNavigating(object? sender, ShellNavigatingEventArgs e)
    {
        string segment = e.Target?.Location?.OriginalString?.Split('/').LastOrDefault() ?? "";
        int newIndex = Array.IndexOf(TabRoutes, segment);
        if (newIndex < 0) return;

        if (ActiveTabIndex != newIndex)
        {
            LastTabIndex   = ActiveTabIndex;
            ActiveTabIndex = newIndex;
            TabTransition.SetTargetIndex(newIndex);
        }
    }
}

