using Shuka.Android.Platform;
using Shuka.Android.Services;
using Shuka.Core;

namespace Shuka.Android.Pages;

/// <summary>
/// Full-screen WebView browser for Discover sources.
/// Adds a live Book Info Panel on detected novel pages and Cloudflare clearance cookie
/// transition detection, backed by <see cref="Controls.WebBrowserView"/>.
/// </summary>
public partial class WebBrowsePage : ContentPage
{
    /// <summary>
    /// Invoked with the URL when the user taps "fetch" in this page's browser. Instance-scoped
    /// so a delegate left over from an unrelated WebView open can't fire here.
    /// </summary>
    public Action<string>? OnUrlFetched { get; set; }

    private bool _lastPageWasCfChallenge;
    private bool _isBookInfoPanelOpen;
    private string? _bookInfoPanelUrl;
    private CancellationTokenSource? _bookInfoCts;

    private record BookInfoCache(
        string Title, string TranslatedTitle,
        string Author, string TranslatedAuthor);

    private readonly Dictionary<string, BookInfoCache> _bookInfoCache =
        new(StringComparer.OrdinalIgnoreCase);

    public WebBrowsePage(string startUrl)
    {
        InitializeWithNameScopeRecovery();

        BrowserView.FetchRequested = url =>
        {
            OnUrlFetched?.Invoke(url);
            return Task.CompletedTask;
        };
        BrowserView.PageNavigatedAsync = OnBrowserNavigatedAsync;
        BrowserView.NavigationStateUpdated = OnBrowserNavigationStateUpdated;

        BrowserView.Initialize(this, startUrl, nameof(WebBrowsePage));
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
        CancelBookInfoIfPopped();
        BrowserView.HandleDisappearing();
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        CancelBookInfoIfPopped();
        BrowserView.HandleNavigatedFrom();
    }

    private void CancelBookInfoIfPopped()
    {
        try
        {
            bool isPopped = Navigation == null || !Navigation.NavigationStack.Contains(this);
            if (!isPopped) return;

            _bookInfoCts?.Cancel();
            _bookInfoCts?.Dispose();
            _bookInfoCts = null;
        }
        catch { }
    }

    private Task OnBrowserNavigatedAsync(string currentUrl, string? title)
    {
        bool titleIsCfChallenge = WebBrowserSiteHelper.IsCloudflareChallengeTitle(title);

        if (titleIsCfChallenge)
        {
            _lastPageWasCfChallenge = true;
        }
        else if (_lastPageWasCfChallenge)
        {
            _lastPageWasCfChallenge = false;
#if ANDROID
            try { global::Android.Webkit.CookieManager.Instance?.Flush(); } catch { }
#endif
            try { WebViewCloudflareBypass.RaiseCookiesRefreshed(); } catch { }
        }
        else
        {
            _lastPageWasCfChallenge = false;
        }

        return Task.CompletedTask;
    }

    private void OnBrowserNavigationStateUpdated(string url, bool onNovelPage, bool isTranslateActive)
    {
        if (!isTranslateActive && onNovelPage)
            _ = ShowBookInfoPanelAsync(url);
        else
            _ = HideBookInfoPanelAsync();
    }

    // ── Book Info Panel ──────────────────────────────────────────────────────

    private async Task ShowBookInfoPanelAsync(string url)
    {
        if (_isBookInfoPanelOpen && _bookInfoPanelUrl == url)
            return;

        var prevCts = Interlocked.Exchange(ref _bookInfoCts, null);
        if (prevCts != null)
        {
            try { prevCts.Cancel(); } catch { }
            try { prevCts.Dispose(); } catch { }
        }
        var cts = new CancellationTokenSource();
        _bookInfoCts = cts;
        var ct = cts.Token;

        _bookInfoPanelUrl = url;

        if (_bookInfoCache.TryGetValue(url, out var cached))
        {
            ApplyBookInfoToPanel(
                cached.Title, cached.TranslatedTitle, cached.Author, cached.TranslatedAuthor, isLoading: false);
        }
        else
        {
            ApplyBookInfoToPanel("", "", "", "", isLoading: true);
        }

        _isBookInfoPanelOpen = true;
        BookInfoPanel.CancelAnimations();
        BookInfoPanel.IsVisible = true;
        BookInfoPanel.TranslationY = 120;
        BookInfoPanel.Opacity = 0;
        await Task.WhenAll(
            BookInfoPanel.TranslateToAsync(0, 0, 220, Easing.CubicOut),
            BookInfoPanel.FadeToAsync(1, 200, Easing.CubicOut));

        if (_bookInfoCache.ContainsKey(url))
        {
            if (Interlocked.CompareExchange(ref _bookInfoCts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch { }
            }
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (ct.IsCancellationRequested) return;

                using var bookService = new BookService(new WebViewCloudflareBypass());
                var bookInfo = await bookService.GatherBookInfo(url, 0, null, ct: ct);
                if (ct.IsCancellationRequested || bookInfo == null) return;

                string origTitle = bookInfo.Title ?? "";
                string origAuthor = bookInfo.Author ?? "";
                string translatedTitle = "";
                string translatedAuthor = "";

                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                        "Mozilla/5.0 (Linux; Android 10; Mobile) AppleWebKit/537.36 Chrome/124.0 Mobile Safari/537.36");
                    var translator = new Translator(http);

                    if (!string.IsNullOrWhiteSpace(origTitle))
                        translatedTitle = await translator.Translate(origTitle, null, ct);
                    if (!string.IsNullOrWhiteSpace(origAuthor))
                        translatedAuthor = await translator.Translate(origAuthor, null, ct);

                    if (string.Equals(translatedTitle, origTitle, StringComparison.OrdinalIgnoreCase))
                        translatedTitle = "";
                    if (string.Equals(translatedAuthor, origAuthor, StringComparison.OrdinalIgnoreCase))
                        translatedAuthor = "";
                }
                catch { /* translation optional */ }

                if (ct.IsCancellationRequested) return;

                _bookInfoCache[url] = new BookInfoCache(
                    origTitle, translatedTitle, origAuthor, translatedAuthor);

                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (!ct.IsCancellationRequested)
                        ApplyBookInfoToPanel(origTitle, translatedTitle, origAuthor, translatedAuthor, isLoading: false);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[WebBrowsePage] BookInfoPanel fetch: {ex.Message}");
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (!ct.IsCancellationRequested)
                        BookInfoLoading.IsVisible = false;
                });
            }
            finally
            {
                if (Interlocked.CompareExchange(ref _bookInfoCts, null, cts) == cts)
                {
                    try { cts.Dispose(); } catch { }
                }
            }
        }, ct);
    }

    private void ApplyBookInfoToPanel(
        string origTitle, string translatedTitle, string origAuthor, string translatedAuthor, bool isLoading)
    {
        BookInfoLoading.IsVisible = isLoading;
        BookInfoOriginalTitle.Text = origTitle;
        BookInfoTranslatedTitle.Text = translatedTitle;
        BookInfoTranslatedTitle.IsVisible = !string.IsNullOrWhiteSpace(translatedTitle);
        BookInfoAuthor.Text = origAuthor;
        BookInfoAuthorTranslated.Text = string.IsNullOrWhiteSpace(translatedAuthor)
            ? "" : $"({translatedAuthor})";
        BookInfoAuthorTranslated.IsVisible = !string.IsNullOrWhiteSpace(translatedAuthor);
    }

    private async Task HideBookInfoPanelAsync()
    {
        if (!_isBookInfoPanelOpen) return;
        _isBookInfoPanelOpen = false;

        BookInfoPanel.CancelAnimations();
        await Task.WhenAll(
            BookInfoPanel.TranslateToAsync(0, 120, 180, Easing.CubicIn),
            BookInfoPanel.FadeToAsync(0, 160, Easing.CubicIn));
        if (!_isBookInfoPanelOpen)
            BookInfoPanel.IsVisible = false;
    }

    private async void OnBookInfoPanelCloseTapped(object sender, TappedEventArgs e)
        => await HideBookInfoPanelAsync();
}
