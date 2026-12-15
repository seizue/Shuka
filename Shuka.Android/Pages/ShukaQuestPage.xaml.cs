using Shuka.Android.Services;

namespace Shuka.Android.Pages;

/// <summary>
/// Shuka Quest — Full-screen WebView browser with in-page search, URL paste menu,
/// and Chinese novel-site compatibility scripts, powered by <see cref="Controls.WebBrowserView"/>.
/// </summary>
public partial class ShukaQuestPage : ContentPage
{
    /// <summary>
    /// Invoked with the URL when the user taps "fetch" in this page's browser. Instance-scoped
    /// so a delegate left over from an unrelated WebView open can't fire here.
    /// </summary>
    public Action<string>? OnUrlFetched { get; set; }

    public ShukaQuestPage(string startUrl)
    {
        InitializeWithNameScopeRecovery();

        SearchEntry.TextChanged += (_, e) =>
            SearchClearBtn.IsVisible = !string.IsNullOrEmpty(e.NewTextValue);

        BrowserView.FetchRequested = url =>
        {
            OnUrlFetched?.Invoke(url);
            return Task.CompletedTask;
        };
        BrowserView.BrowserMenuOpeningAsync = TryAutoFillMenuPasteUrlFromClipboardAsync;
        BrowserView.PageNavigatedAsync = (url, _) =>
        {
            var _fireAndForget = WebViewScriptController.InjectChineseSiteCompatibilityAsync(BrowserView.WebView, url);
            return Task.CompletedTask;
        };

        BrowserView.Initialize(this, startUrl, nameof(ShukaQuestPage));
    }

    private void InitializeWithNameScopeRecovery()
    {
        try
        {
            var existingScope = Microsoft.Maui.Controls.Internals.NameScope.GetNameScope(this);
            if (existingScope != null)
                Microsoft.Maui.Controls.Internals.NameScope.SetNameScope(this, null);
        }
        catch { }

        Microsoft.Maui.Controls.Internals.NameScope.SetNameScope(
            this, new Microsoft.Maui.Controls.Internals.NameScope());

        try
        {
            InitializeComponent();
        }
        catch (ArgumentException ex) when (ex.Message.Contains("already exists in this NameScope"))
        {
            Microsoft.Maui.Controls.Internals.NameScope.SetNameScope(this, null);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Microsoft.Maui.Controls.Internals.NameScope.SetNameScope(
                this, new Microsoft.Maui.Controls.Internals.NameScope());
            InitializeComponent();
        }
    }

    protected override bool OnBackButtonPressed()
        => BrowserView.HandleBackButtonPressed() || base.OnBackButtonPressed();

    protected override void OnAppearing()
    {
        base.OnAppearing();
        BrowserView.HandleAppearing();
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        BrowserView.HandleSizeAllocated();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        BrowserView.HandleDisappearing();
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        BrowserView.HandleNavigatedFrom();
    }

    // ── In-page search ───────────────────────────────────────────────────────

    private async void OnSearchCompleted(object sender, EventArgs e)
    {
        string query = SearchEntry.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(query))
            return;

        int? count = await WebViewScriptController.SearchInPageAsync(BrowserView.WebView, query);
        if (count.HasValue)
        {
            string msg = count.Value > 0
                ? $"{count.Value} match{(count.Value == 1 ? "" : "es")} found"
                : "No matches found";
            await BrowserView.ShowQueuedToastAsync(msg);
        }
    }

    private void OnSearchClearTapped(object sender, TappedEventArgs e)
    {
        SearchEntry.Text = string.Empty;
        SearchClearBtn.IsVisible = false;
        _ = WebViewScriptController.ClearSearchHighlightsAsync(BrowserView.WebView);
    }

    private async void OnCopyUrlTapped(object sender, TappedEventArgs e)
    {
        try
        {
            await CopyUrlBtn.ScaleToAsync(0.92, 60, Easing.CubicOut);
            await CopyUrlBtn.ScaleToAsync(1.0, 60, Easing.SpringOut);

            string url = BrowserView.CurrentUrl;
            if (!string.IsNullOrWhiteSpace(url))
            {
                await Clipboard.Default.SetTextAsync(url);
                await BrowserView.ShowQueuedToastAsync("URL copied to clipboard!");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ShukaQuestPage] Copy URL error: {ex.Message}");
        }
    }

    // ── Paste URL menu section ───────────────────────────────────────────────

    private async Task TryAutoFillMenuPasteUrlFromClipboardAsync()
    {
        try
        {
            if (MenuPasteUrlEntry != null &&
                string.IsNullOrWhiteSpace(MenuPasteUrlEntry.Text) &&
                Clipboard.Default.HasText)
            {
                string? text = (await Clipboard.Default.GetTextAsync())?.Trim();
                if (!string.IsNullOrWhiteSpace(text) &&
                    (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                     text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                {
                    MenuPasteUrlEntry.Text = text;
                }
            }
        }
        catch { }

        RefreshMenuPasteClearButtonVisibility();
    }

    private void OnMenuPasteUrlTextChanged(object? sender, TextChangedEventArgs e)
        => RefreshMenuPasteClearButtonVisibility();

    private void RefreshMenuPasteClearButtonVisibility()
    {
        if (MenuPasteClearBtn != null && MenuPasteUrlEntry != null)
            MenuPasteClearBtn.IsVisible = !string.IsNullOrWhiteSpace(MenuPasteUrlEntry.Text);
    }

    private void OnMenuPasteUrlClearTapped(object sender, TappedEventArgs e)
    {
        if (MenuPasteUrlEntry == null) return;
        MenuPasteUrlEntry.Text = string.Empty;
        try { MenuPasteUrlEntry.Focus(); } catch { }
    }

    private void OnMenuPasteUrlCompleted(object sender, EventArgs e)
        => _ = NavigateFromMenuPasteUrlAsync();

    private void OnMenuPasteUrlGoTapped(object sender, TappedEventArgs e)
        => _ = NavigateFromMenuPasteUrlAsync();

    private async Task NavigateFromMenuPasteUrlAsync()
    {
        string? text = MenuPasteUrlEntry?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            await BrowserView.ShowQueuedToastAsync("Enter a URL first");
            return;
        }

        string normalized = text;
        if (!normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "https://" + normalized;
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out _))
        {
            await BrowserView.ShowQueuedToastAsync("Invalid URL");
            return;
        }

        await BrowserView.HideBrowserMenuAsync();
        BrowserView.Navigate(normalized);
        if (MenuPasteUrlEntry != null)
            MenuPasteUrlEntry.Text = string.Empty;
    }
}
