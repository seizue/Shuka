using Microsoft.Maui.Platform;
using Shuka.Android.Pages;
using Shuka.Android.Behaviors;

namespace Shuka.Android;

public partial class AppShell : Shell
{
    public static readonly string[] TabRoutes =
        ["MainPage", "DownloadsPage", "HistoryPage", "SettingsPage"];

    public static int LastTabIndex   { get; private set; } = 0;
    public static int ActiveTabIndex { get; private set; } = 0;

    private readonly TaskCompletionSource _mainPageFirstFrameTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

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

        // Pre-warm background tabs (C# page, native Android views, layout, and data) right
        // after MainPage renders its first frame so immediate tab switches are smooth.
        _ = PrewarmTabsAsync();
    }

    public static void NotifyMainPageFirstFrame()
    {
        if (Shell.Current is AppShell shell)
            shell._mainPageFirstFrameTcs.TrySetResult();
    }

    private async Task PrewarmTabsAsync()
    {
        try
        {
            // Wait for MainPage's first frame (with a tight fallback) and one extra frame
            // so initial paint completes cleanly before pre-inflating background tabs.
            await Task.WhenAny(_mainPageFirstFrameTcs.Task, Task.Delay(250));
            await Task.Delay(16);

            // Phase 1: Realize all three lightweight tab pages & their native Android views
            // first so an immediate swipe/tap to any tab hits an already-inflated view.
            var downloadsPage = await PrewarmTabAsync(DownloadsContent, () => new DownloadsPage());
            await Task.Delay(16);
            await TabTransition.WaitForIdleAsync();

            var historyPage = await PrewarmTabAsync(HistoryContent, () => new HistoryPage());
            await Task.Delay(16);
            await TabTransition.WaitForIdleAsync();

            var settingsPage = await PrewarmTabAsync(SettingsContent, () => new SettingsPage());
            await Task.Delay(16);
            await TabTransition.WaitForIdleAsync();

            if (Handler == null)
                return;

            // Phase 2: Populate lightweight tab data and Discover panel without blocking
            // Settings/Downloads behind HistoryService disk loading.
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (Handler == null) return;
                MainPage.Instance?.PrewarmDiscover();
                if (downloadsPage is DownloadsPage dp)
                    dp.PrewarmData();
                if (settingsPage is SettingsPage sp)
                    sp.PrewarmData();
            });

            if (historyPage is HistoryPage hp)
                _ = hp.PrewarmDataAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AppShell] Tab prewarm error: {ex.Message}");
        }
    }

    private async Task<Page?> PrewarmTabAsync(ShellContent slot, Func<Page> factory)
    {
        await TabTransition.WaitForIdleAsync();

        return await MainThread.InvokeOnMainThreadAsync<Page?>(() =>
        {
            // Bail out if this Shell was torn down (e.g. Activity recreation).
            if (Handler == null)
                return null;

            // Skip if already materialized (either pre-warmed or visited early by the user).
            if (slot.Content != null || (slot as IShellContentController)?.Page != null)
                return slot.Content as Page ?? (slot as IShellContentController)?.Page;

            var page = factory();
            slot.ContentTemplate = null;
            slot.Content = page;

#if ANDROID
            PrewarmPlatformView(page);
#endif
            return page;
        });
    }

#if ANDROID
    private void PrewarmPlatformView(Page page)
    {
        if (Handler?.MauiContext is not { } mauiContext)
            return;

        try
        {
            // Realize all native Android views & handlers ahead of time so the first tab
            // switch doesn't inflate hundreds of Views mid-transition.
            var pv = page.ToPlatform(mauiContext);
            if (Handler?.PlatformView is global::Android.Views.View shellPv &&
                shellPv.Width > 0 && shellPv.Height > 0)
            {
                int wSpec = global::Android.Views.View.MeasureSpec.MakeMeasureSpec(
                    shellPv.Width, global::Android.Views.MeasureSpecMode.Exactly);
                int hSpec = global::Android.Views.View.MeasureSpec.MakeMeasureSpec(
                    shellPv.Height, global::Android.Views.MeasureSpecMode.Exactly);
                pv.Measure(wSpec, hSpec);
                pv.Layout(0, 0, shellPv.Width, shellPv.Height);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[AppShell] Platform prewarm error for {page.GetType().Name}: {ex.Message}");
        }
    }
#endif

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

