using Shuka.Android.Pages;
using Shuka.Android.Services;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages bottom sheets and toast overlays for <see cref="SourceBrowsePage"/>:
/// Image/Card Context Menu, Novel Detail Sheet (with on-demand translation), and action toast.
/// </summary>
internal sealed class SourceBrowseSheetsController
{
    private readonly SourceBrowsePage _page;
    private readonly IBrowsableAdapter _source;
    private readonly Action<NovelEntry> _onDownloadRequested;

    private bool _isImageContextMenuOpen;
    private string? _currentImageContextMenuUrl;
    private string? _currentContextMenuNovelTitle;
    private string? _currentContextMenuNovelUrl;

    private bool _isDetailSheetOpen;
    private NovelEntry? _activeDetailNovel;
    private DiscoverSearchScope _findScope = DiscoverSearchScope.Global;
    private CancellationTokenSource? _translateCts;
    private CancellationTokenSource? _toastCts;

    public bool IsDetailSheetOpen => _isDetailSheetOpen;
    public bool IsImageContextMenuOpen => _isImageContextMenuOpen;

    public SourceBrowseSheetsController(
        SourceBrowsePage page,
        IBrowsableAdapter source,
        Action<NovelEntry> onDownloadRequested)
    {
        _page = page;
        _source = source;
        _onDownloadRequested = onDownloadRequested;
    }

    // ── Image / Card Context Menu ────────────────────────────────────────────

    public async Task ShowImageContextMenuAsync(
        string? imageUrl, string? novelTitle = null, string? novelUrl = null)
    {
        if (_isImageContextMenuOpen) return;

        _currentImageContextMenuUrl = imageUrl;
        _currentContextMenuNovelTitle = novelTitle;
        _currentContextMenuNovelUrl = novelUrl;
        _isImageContextMenuOpen = true;

        _page.UiImageContextMenuTitleLabel.Text = novelTitle ?? "";
        _page.UiImageContextMenuTitleLabel.IsVisible = !string.IsNullOrWhiteSpace(novelTitle);

        string subtitle = !string.IsNullOrWhiteSpace(novelUrl) ? novelUrl : (imageUrl ?? "");
        _page.UiImageContextMenuUrlLabel.Text = subtitle;
        _page.UiImageContextMenuUrlLabel.IsVisible = !string.IsNullOrWhiteSpace(subtitle);

        bool hasImage = !string.IsNullOrWhiteSpace(imageUrl);
        _page.UiImageContextMenuOpenNewTabBtn.IsVisible = hasImage;
        _page.UiImageContextMenuCopyImageBtn.IsVisible = hasImage;
        _page.UiImageContextMenuCopyUrlBtn.IsVisible = hasImage;
        _page.UiImageContextMenuCopyTitleBtn.IsVisible = !string.IsNullOrWhiteSpace(novelTitle);
        _page.UiImageContextMenuFetchBtn.IsVisible = _source is not JjwxcBrowse && !string.IsNullOrWhiteSpace(novelUrl);
        _page.UiImageContextMenuCopyNovelUrlBtn.IsVisible = !string.IsNullOrWhiteSpace(novelUrl);

        _page.UiImageContextMenuOverlay.IsVisible = true;
        _page.UiImageContextMenuOverlay.Opacity = 0;
        _page.UiImageContextMenuSheet.Opacity = 0;
        _page.UiImageContextMenuSheet.TranslationY = 30;

        await Task.WhenAll(
            _page.UiImageContextMenuOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            _page.UiImageContextMenuSheet.FadeToAsync(1, 180, Easing.CubicOut),
            _page.UiImageContextMenuSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    public async Task HideImageContextMenuSheetAsync()
    {
        if (!_isImageContextMenuOpen) return;
        _isImageContextMenuOpen = false;

        await Task.WhenAll(
            _page.UiImageContextMenuSheet.FadeToAsync(0, 140, Easing.CubicIn),
            _page.UiImageContextMenuSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            _page.UiImageContextMenuOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        _page.UiImageContextMenuOverlay.IsVisible = false;
    }

    public async Task OpenContextImageInNewTabAsync()
    {
        var url = _currentImageContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            return;
        if (Shell.Current == null) return;

        await ShowActionToastAsync("Opening…", displayMs: 600);
        await Shell.Current.Navigation.PushAsync(new ShukaQuestPage(url));
    }

    public async Task CopyContextImageAsync()
    {
        var url = _currentImageContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url))
            await CoverImageCacheService.CopyImageToClipboardAsync(
                url, "shuka_srcbrowse_img_copy", msg => ShowActionToastAsync(msg));
    }

    public async Task CopyContextTitleAsync()
    {
        var title = _currentContextMenuNovelTitle;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(title))
        {
            await Clipboard.Default.SetTextAsync(title);
            await ShowActionToastAsync($"Copied: {title}");
        }
    }

    public async Task FetchContextNovelUrlAsync()
    {
        var url = _currentContextMenuNovelUrl;
        await HideImageContextMenuSheetAsync();
        if (_source is JjwxcBrowse || string.IsNullOrWhiteSpace(url)) return;

        MainPage.Instance?.FillUrlFromWebView(url);
        await Shell.Current.GoToAsync("//MainPage", animate: false);
    }

    public async Task CopyContextNovelUrlAsync()
    {
        var url = _currentContextMenuNovelUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url))
        {
            await Clipboard.Default.SetTextAsync(url);
            await ShowActionToastAsync("Copied link address");
        }
    }

    public async Task CopyContextImageUrlAsync()
    {
        var url = _currentImageContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url))
        {
            await Clipboard.Default.SetTextAsync(url);
            await ShowActionToastAsync("Image URL copied!");
        }
    }

    public void Cleanup()
    {
        var translateCts = Interlocked.Exchange(ref _translateCts, null);
        if (translateCts != null)
        {
            try { translateCts.Cancel(); } catch { }
            try { translateCts.Dispose(); } catch { }
        }

        var toastCts = Interlocked.Exchange(ref _toastCts, null);
        if (toastCts != null)
        {
            try { toastCts.Cancel(); } catch { }
            try { toastCts.Dispose(); } catch { }
        }

        _activeDetailNovel = null;
    }

    // ── Toast ────────────────────────────────────────────────────────────────

    public async Task ShowActionToastAsync(string message, int displayMs = 2500)
    {
        var prevToast = Interlocked.Exchange(ref _toastCts, null);
        if (prevToast != null)
        {
            try { prevToast.Cancel(); } catch { }
            try { prevToast.Dispose(); } catch { }
        }
        var cts = new CancellationTokenSource();
        _toastCts = cts;

        try
        {
            _page.UiImageActionToastLabel.Text = message;
            _page.UiImageActionToast.Opacity = 0;
            _page.UiImageActionToast.TranslationY = 20;
            _page.UiImageActionToast.IsVisible = true;

            await Task.WhenAll(
                _page.UiImageActionToast.FadeToAsync(1.0, 200, Easing.CubicOut),
                _page.UiImageActionToast.TranslateToAsync(0, 0, 200, Easing.CubicOut));

            await Task.Delay(displayMs, cts.Token);

            await Task.WhenAll(
                _page.UiImageActionToast.FadeToAsync(0, 200, Easing.CubicIn),
                _page.UiImageActionToast.TranslateToAsync(0, 20, 200, Easing.CubicIn));

            _page.UiImageActionToast.IsVisible = false;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (Interlocked.CompareExchange(ref _toastCts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch { }
            }
        }
    }

    // ── Novel Detail Sheet ───────────────────────────────────────────────────

    public async Task ShowNovelDetailAsync(NovelEntry novel, CancellationToken coverLoadToken)
    {
        if (_isDetailSheetOpen) return;

        _activeDetailNovel = novel;

        bool isEnglishSource = BookService.IsEnglishOnlySource(_source.SiteName);
        _page.UiTranslateBtn.IsVisible = !isEnglishSource;

        _page.UiDetailTitleEnLabel.IsVisible = false;
        _page.UiDetailAuthorEnLabel.IsVisible = false;
        _page.UiDetailSummaryEnLabel.IsVisible = false;
        _page.UiTranslateBtnLabel.Text = "Translate";
        _page.UiTranslateBtnIcon.Text = "\uE8E2";
        _page.UiTranslateSpinner.IsRunning = false;
        _page.UiTranslateSpinner.IsVisible = false;

        if (!string.IsNullOrWhiteSpace(novel.CoverUrl) &&
            Uri.TryCreate(novel.CoverUrl, UriKind.Absolute, out _))
        {
            _page.UiDetailCoverBorder.IsVisible = true;
            _page.UiDetailCoverFallback.IsVisible = false;
            CoverImageCacheService.LoadCoverAsync(
                _page.UiDetailCoverImage, novel.CoverUrl, _source.HomeUrl, coverLoadToken);
        }
        else
        {
            _page.UiDetailCoverBorder.IsVisible = false;
            _page.UiDetailCoverFallback.IsVisible = true;
        }

        _page.UiDetailTitleLabel.Text = novel.Title;

        if (!string.IsNullOrWhiteSpace(novel.Author))
        {
            _page.UiDetailAuthorLabel.Text = novel.Author;
            _page.UiDetailAuthorLabel.IsVisible = true;
        }
        else
        {
            _page.UiDetailAuthorLabel.IsVisible = false;
        }

        string chapterText = novel.ChapterText
            ?? (novel.ChapterCount.HasValue ? $"{novel.ChapterCount} chapters" : "");
        _page.UiDetailChapterLabel.Text = chapterText;
        _page.UiDetailChapterLabel.IsVisible = !string.IsNullOrWhiteSpace(chapterText);

        bool hasTags = !string.IsNullOrWhiteSpace(novel.Tags);
        _page.UiDetailTagsLabel.Text = novel.Tags ?? "";
        _page.UiDetailTagsLabel.IsVisible = hasTags;

        bool isJjwxc = _source is JjwxcBrowse;
        _page.UiDetailFindScopeRow.IsVisible = isJjwxc;
        _page.UiDetailDownloadBtn.IsVisible = !isJjwxc;
        _page.UiDetailFindInSourcesBtn.IsVisible = isJjwxc;
        if (isJjwxc)
        {
            bool selectedIsSelf = MainPage.Instance?.IsOnlySelectedDiscoverSource(_source.SiteName) ?? false;
            _page.UiDetailScopeSelectedChip.IsVisible = !selectedIsSelf;

            var initialScope = MainPage.Instance?.CurrentSearchScope ?? DiscoverSearchScope.Global;
            if (selectedIsSelf && initialScope == DiscoverSearchScope.SelectedSource)
                initialScope = DiscoverSearchScope.Global;
            _findScope = initialScope;
            UpdateFindScopeChipsUi();
        }

        bool hasSummary = !string.IsNullOrWhiteSpace(novel.Description);
        _page.UiDetailSummaryLabel.Text = novel.Description ?? "";
        _page.UiDetailSummaryLabel.IsVisible = hasSummary;
        _page.UiDetailNoSummaryLabel.IsVisible = !hasSummary;

        UpdateDetailBookmarkIcon(BookmarkService.Instance.IsBookmarked(novel.Url));

        _isDetailSheetOpen = true;
        _page.UiNovelDetailOverlay.IsVisible = true;
        _page.UiNovelDetailOverlay.Opacity = 0;
        _page.UiNovelDetailSheet.TranslationY = 600;
        _page.UiNovelDetailSheet.Opacity = 1;

        await Task.WhenAll(
            _page.UiNovelDetailOverlay.FadeToAsync(1, 200, Easing.CubicOut),
            _page.UiNovelDetailSheet.TranslateToAsync(0, 0, 260, Easing.CubicOut));
    }

    public async Task HideNovelDetailAsync()
    {
        if (!_isDetailSheetOpen) return;

        _translateCts?.Cancel();
        _translateCts?.Dispose();
        _translateCts = null;

        _isDetailSheetOpen = false;

        await Task.WhenAll(
            _page.UiNovelDetailSheet.TranslateToAsync(0, 600, 220, Easing.CubicIn),
            _page.UiNovelDetailOverlay.FadeToAsync(0, 200, Easing.CubicIn));

        _page.UiNovelDetailOverlay.IsVisible = false;
        _activeDetailNovel = null;
    }

    public async Task ToggleDetailTranslationAsync()
    {
        var novel = _activeDetailNovel;
        if (novel == null) return;

        if (_page.UiDetailTitleEnLabel.IsVisible || _page.UiDetailSummaryEnLabel.IsVisible)
        {
            _page.UiDetailTitleEnLabel.IsVisible = false;
            _page.UiDetailAuthorEnLabel.IsVisible = false;
            _page.UiDetailSummaryEnLabel.IsVisible = false;
            _page.UiTranslateBtnLabel.Text = "Translate";
            _page.UiTranslateBtnIcon.Text = "\uE8E2";
            return;
        }

        var prevTranslate = Interlocked.Exchange(ref _translateCts, null);
        if (prevTranslate != null)
        {
            try { prevTranslate.Cancel(); } catch { }
            try { prevTranslate.Dispose(); } catch { }
        }
        var cts = new CancellationTokenSource();
        _translateCts = cts;
        var ct = cts.Token;

        _page.UiTranslateSpinner.IsRunning = true;
        _page.UiTranslateSpinner.IsVisible = true;
        _page.UiTranslateBtnLabel.Text = "Translating…";
        _page.UiTranslateBtnIcon.Text = "\uE8E2";

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var translator = new Translator(http);

            var titleTask = string.IsNullOrWhiteSpace(novel.Title)
                ? Task.FromResult<string?>(null)
                : TranslateSafeAsync(translator, novel.Title, ct);
            var authorTask = string.IsNullOrWhiteSpace(novel.Author)
                ? Task.FromResult<string?>(null)
                : TranslateSafeAsync(translator, novel.Author, ct);
            var summaryTask = string.IsNullOrWhiteSpace(novel.Description)
                ? Task.FromResult<string?>(null)
                : TranslateSafeAsync(translator, novel.Description, ct);

            await Task.WhenAll(titleTask, authorTask, summaryTask);
            ct.ThrowIfCancellationRequested();

            string? titleEn = await titleTask;
            string? authorEn = await authorTask;
            string? summaryEn = await summaryTask;

            if (!string.IsNullOrWhiteSpace(titleEn) &&
                !titleEn.Equals(novel.Title, StringComparison.OrdinalIgnoreCase))
            {
                _page.UiDetailTitleEnLabel.Text = titleEn;
                _page.UiDetailTitleEnLabel.IsVisible = true;
            }

            if (!string.IsNullOrWhiteSpace(authorEn) &&
                !authorEn.Equals(novel.Author, StringComparison.OrdinalIgnoreCase))
            {
                _page.UiDetailAuthorEnLabel.Text = authorEn;
                _page.UiDetailAuthorEnLabel.IsVisible = true;
            }

            if (!string.IsNullOrWhiteSpace(summaryEn))
            {
                _page.UiDetailSummaryEnLabel.Text = summaryEn;
                _page.UiDetailSummaryEnLabel.IsVisible = true;
                _page.UiDetailNoSummaryLabel.IsVisible = false;
            }

            _page.UiTranslateBtnLabel.Text = "Hide translation";
            _page.UiTranslateBtnIcon.Text = "\uE8E2";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SourceBrowseSheetsController] Translate: {ex.Message}");
            _page.UiTranslateBtnLabel.Text = "Translation failed";
        }
        finally
        {
            _page.UiTranslateSpinner.IsRunning = false;
            _page.UiTranslateSpinner.IsVisible = false;
            if (Interlocked.CompareExchange(ref _translateCts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch { }
            }
        }
    }

    private static async Task<string?> TranslateSafeAsync(Translator translator, string text, CancellationToken ct)
    {
        try { return await translator.Translate(text, ct: ct); }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    public void OpenDetailInWeb()
    {
        var novel = _activeDetailNovel;
        _ = HideNovelDetailAsync();
        if (novel == null || string.IsNullOrWhiteSpace(novel.Url)) return;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                var nav = Shell.Current?.Navigation;
                if (nav == null || nav.NavigationStack?.LastOrDefault() is WebBrowsePage) return;
                var page = new WebBrowsePage(novel.Url)
                {
                    OnUrlFetched = url => MainPage.Instance?.FillUrlFromWebView(url)
                };
                await nav.PushAsync(page, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SourceBrowseSheetsController] DetailOpenWeb: {ex.Message}");
            }
        });
    }

    public async Task OpenDetailMenuAsync()
    {
        var novel = _activeDetailNovel;
        if (novel == null) return;
        await HideNovelDetailAsync();
        string? coverUrl = string.IsNullOrWhiteSpace(novel.CoverUrl) ? null : novel.CoverUrl.Trim();
        await ShowImageContextMenuAsync(coverUrl, novel.Title, novel.Url);
    }

    public void ToggleDetailBookmark()
    {
        var novel = _activeDetailNovel;
        if (novel == null) return;

        if (BookmarkService.Instance.IsBookmarked(novel.Url))
        {
            BookmarkService.Instance.RemoveBookmark(novel.Url);
            UpdateDetailBookmarkIcon(false);
            _ = ShowActionToastAsync("Bookmark removed!");
        }
        else
        {
            BookmarkService.Instance.AddBookmark(
                novel.Url,
                novel.Title,
                novel.Author ?? "Unknown",
                _source.SiteName ?? "",
                novel.ChapterCount ?? 0,
                string.IsNullOrWhiteSpace(novel.CoverUrl) ? null : novel.CoverUrl);
            UpdateDetailBookmarkIcon(true);
            _ = ShowActionToastAsync($"Bookmarked: {novel.Title}");
        }
    }

    public async Task DownloadFromDetailAsync()
    {
        var novel = _activeDetailNovel;
        await HideNovelDetailAsync();
        if (novel != null)
            _onDownloadRequested(novel);
    }

    public void SetFindScope(DiscoverSearchScope scope)
    {
        _findScope = scope;
        UpdateFindScopeChipsUi();
    }

    public async Task FindInSourcesFromDetailAsync()
    {
        var novel = _activeDetailNovel;
        if (novel == null) return;

        string mirrorQuery = _source is JjwxcBrowse
            ? JjwxcBrowse.ExtractMirrorSearchTitle(novel.Title)
            : novel.Title;
        var scope = _findScope;

        await HideNovelDetailAsync();
        if (string.IsNullOrWhiteSpace(mirrorQuery)) return;

        if (Shell.Current?.Navigation is { } nav && nav.NavigationStack.Contains(_page))
            await nav.PopAsync(true);

        if (MainPage.Instance is { } mainPage)
            await mainPage.SearchDiscoverFromDetailAsync(mirrorQuery, scope);
    }

    private void UpdateFindScopeChipsUi()
    {
        StyleFindScopeChip(_page.UiDetailScopeGlobalChip, _page.UiDetailScopeGlobalLabel,
            _findScope == DiscoverSearchScope.Global);
        StyleFindScopeChip(_page.UiDetailScopeSelectedChip, _page.UiDetailScopeSelectedLabel,
            _findScope == DiscoverSearchScope.SelectedSource);
        StyleFindScopeChip(_page.UiDetailScopePinnedChip, _page.UiDetailScopePinnedLabel,
            _findScope == DiscoverSearchScope.PinnedSources);

        string? selectedSummary = MainPage.Instance?.SelectedDiscoverSourcesSummary;
        _page.UiDetailScopeSelectedLabel.Text = string.IsNullOrWhiteSpace(selectedSummary)
            ? "Selected"
            : $"Selected: {selectedSummary}";

        string targetLabel = _findScope switch
        {
            DiscoverSearchScope.SelectedSource => selectedSummary ?? "Selected",
            DiscoverSearchScope.PinnedSources => "Pinned",
            _ => "Global",
        };
        _page.UiDetailFindInSourcesLabel.Text = $"Find in Sources ({targetLabel})";
    }

    private static void StyleFindScopeChip(Border chip, Label label, bool active)
    {
        chip.SetDynamicResource(Border.BackgroundColorProperty, active ? "AccentContainer" : "BgInput");
        chip.SetDynamicResource(Border.StrokeProperty, active ? "AccentLight" : "Stroke");
        label.SetDynamicResource(Label.TextColorProperty, active ? "AccentLight" : "TextMuted");
    }

    private void UpdateDetailBookmarkIcon(bool isBookmarked)
    {
        _page.UiDetailBookmarkIcon.Text = isBookmarked ? "\uE866" : "\uE867";
        _page.UiDetailBookmarkIcon.SetDynamicResource(
            Label.TextColorProperty, isBookmarked ? "AccentLight" : "TextMuted");
    }
}
