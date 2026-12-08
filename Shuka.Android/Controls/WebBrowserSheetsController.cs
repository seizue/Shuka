using Shuka.Android.Services;

namespace Shuka.Android.Controls;

/// <summary>
/// Manages bottom sheets and overlays for <see cref="WebBrowserView"/>:
/// Tab Overview, Browser Menu, Recent Links, Image/Link Context Menu, and Cloudflare Prompt.
/// </summary>
internal sealed class WebBrowserSheetsController
{
    public const string CloudflareChoiceTranslateBrowser = "translate_browser";
    public const string CloudflareChoiceCopyUrl = "copy_url";
    public const string CloudflareChoiceOpenBrowser = "open_browser";

    private readonly WebBrowserView _owner;
    private readonly WebBrowserTabManager _tabManager;

    private string? _currentImageContextMenuUrl;
    private string? _currentLinkContextMenuUrl;
    private TaskCompletionSource<string?>? _cloudflareChoiceTcs;

    public bool IsTabOverviewOpen { get; private set; }
    public bool IsBrowserMenuOpen { get; private set; }
    public bool IsRecentLinksOpen { get; private set; }
    public bool IsImageContextMenuOpen { get; private set; }
    public bool IsCloudflareSheetOpen { get; private set; }

    public bool HasAnySheetOpen =>
        IsBrowserMenuOpen || IsTabOverviewOpen || IsRecentLinksOpen ||
        IsImageContextMenuOpen || IsCloudflareSheetOpen;

    public WebBrowserSheetsController(WebBrowserView owner, WebBrowserTabManager tabManager)
    {
        _owner = owner;
        _tabManager = tabManager;
    }

    // ── Shared bottom sheet animation helpers ────────────────────────────────

    private static async Task AnimateSheetInAsync(Grid overlay, Border sheet)
    {
        overlay.IsVisible = true;
        overlay.Opacity = 0;
        sheet.Opacity = 0;
        sheet.TranslationY = 30;

        await Task.WhenAll(
            overlay.FadeToAsync(1, 160, Easing.CubicOut),
            sheet.FadeToAsync(1, 180, Easing.CubicOut),
            sheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private static async Task AnimateSheetOutAsync(Grid overlay, Border sheet)
    {
        await Task.WhenAll(
            sheet.FadeToAsync(0, 140, Easing.CubicIn),
            sheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            overlay.FadeToAsync(0, 140, Easing.CubicIn));
        overlay.IsVisible = false;
    }

    // ── Tab Overview ─────────────────────────────────────────────────────────

    public async Task ShowTabOverviewAsync()
    {
        IsTabOverviewOpen = true;
        RebuildTabOverviewList();
        _owner.SheetTabOverviewOverlay.Opacity = 0;
        _owner.SheetTabOverviewOverlay.IsVisible = true;
        await _owner.SheetTabOverviewOverlay.FadeToAsync(1, 180, Easing.CubicOut);
    }

    public async Task HideTabOverviewAsync()
    {
        if (!IsTabOverviewOpen) return;
        IsTabOverviewOpen = false;
        await _owner.SheetTabOverviewOverlay.FadeToAsync(0, 150, Easing.CubicIn);
        _owner.SheetTabOverviewOverlay.IsVisible = false;
    }

    public void RebuildTabOverviewList()
    {
        var list = _owner.SheetTabOverviewList;
        if (list == null) return;

        var orderedTabs = _tabManager.GetOrderedTabs();
        list.Children.Clear();
        _owner.SheetTabOverviewCountLabel.Text =
            _tabManager.Count == 1 ? "1 tab" : $"{_tabManager.Count} tabs";

        foreach (var tab in orderedTabs)
        {
            bool isActive = tab.Id == _tabManager.ActiveTabId;
            var row = new Border
            {
                StrokeThickness = 1,
                Padding = new Thickness(12, 10),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 }
            };
            row.SetDynamicResource(Border.BackgroundColorProperty, isActive ? "AccentContainer" : "BgInput");
            row.SetDynamicResource(Border.StrokeProperty, isActive ? "AccentLight" : "Stroke");
            row.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    _owner.SwitchToTab(tab.Id);
                    await HideTabOverviewAsync();
                })
            });

            var layout = new Grid
            {
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto),
                    new ColumnDefinition(GridLength.Auto)
                },
                ColumnSpacing = 8
            };

            var textWrap = new VerticalStackLayout { Spacing = 2 };
            var titleLabel = new Label
            {
                Text = WebBrowserTabManager.BuildTabLabel(tab),
                FontSize = 13,
                FontAttributes = FontAttributes.Bold
            };
            titleLabel.SetDynamicResource(Label.TextColorProperty, isActive ? "AccentLight" : "TextPrimary");

            var urlLabel = new Label
            {
                Text = tab.Url,
                FontSize = 10,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            urlLabel.SetDynamicResource(Label.TextColorProperty, isActive ? "AccentLight" : "TextMuted");

            textWrap.Children.Add(titleLabel);
            textWrap.Children.Add(urlLabel);
            layout.Add(textWrap, 0, 0);

            var openButton = new Button
            {
                Text = "OPEN",
                FontSize = 10,
                Padding = new Thickness(10, 6),
                CornerRadius = 12,
                ClassId = $"open:{tab.Id:D}",
                BackgroundColor = Colors.Transparent
            };
            openButton.SetDynamicResource(Button.TextColorProperty, isActive ? "AccentLight" : "TextSecondary");
            openButton.Clicked += OnTabCardActionClicked;
            layout.Add(openButton, 1, 0);

            var closeButton = new Button
            {
                Text = "\u2715",
                FontSize = 10,
                Padding = new Thickness(10, 6),
                CornerRadius = 12,
                ClassId = $"close:{tab.Id:D}",
                BackgroundColor = Colors.Transparent,
                IsVisible = _tabManager.Count > 1
            };
            closeButton.SetDynamicResource(Button.TextColorProperty, isActive ? "AccentLight" : "TextMuted");
            closeButton.Clicked += OnTabCardActionClicked;
            layout.Add(closeButton, 2, 0);

            row.Content = layout;
            list.Children.Add(row);
        }
    }

    private async void OnTabCardActionClicked(object? sender, EventArgs e)
    {
        if (sender is not Button btn || string.IsNullOrWhiteSpace(btn.ClassId))
            return;

        var parts = btn.ClassId.Split(':', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var tabId))
            return;

        if (parts[0] == "open")
        {
            _owner.SwitchToTab(tabId);
            await HideTabOverviewAsync();
            return;
        }

        if (parts[0] == "close" && _tabManager.CloseTab(tabId, out var newActiveTab))
        {
            if (newActiveTab != null)
                _owner.Navigate(newActiveTab.Url);
            _owner.UpdateTabCountBadge();
        }
    }

    // ── Browser Menu ─────────────────────────────────────────────────────────

    public void RefreshBrowserMenuState()
    {
        bool enabled = AdBlockerService.Instance.IsEnabled;
        _owner.SheetBrowserMenuAdBlockSubtitle.Text = enabled
            ? "Currently filtering ads on pages."
            : "Disabled for all pages.";
        _owner.SheetBrowserMenuAdBlockState.Text = enabled ? "ON" : "OFF";
        _owner.SheetBrowserMenuAdBlockRow.SetDynamicResource(
            Border.BackgroundColorProperty, enabled ? "AccentContainer" : "BgInput");
        _owner.SheetBrowserMenuAdBlockRow.SetDynamicResource(
            Border.StrokeProperty, enabled ? "AccentLight" : "Stroke");
        _owner.SheetBrowserMenuAdBlockIcon.SetDynamicResource(
            Label.TextColorProperty, enabled ? "AccentLight" : "TextMuted");
        _owner.SheetBrowserMenuAdBlockState.SetDynamicResource(
            Label.TextColorProperty, enabled ? "AccentLight" : "TextMuted");
    }

    public async Task ShowBrowserMenuAsync(Func<Task>? onOpeningAsync = null)
    {
        if (IsBrowserMenuOpen) return;

        IsBrowserMenuOpen = true;
        RefreshBrowserMenuState();
        if (onOpeningAsync != null)
            await onOpeningAsync();

        await AnimateSheetInAsync(_owner.SheetBrowserMenuOverlay, _owner.SheetBrowserMenuSheet);
    }

    public async Task HideBrowserMenuAsync()
    {
        if (!IsBrowserMenuOpen) return;
        IsBrowserMenuOpen = false;
        await AnimateSheetOutAsync(_owner.SheetBrowserMenuOverlay, _owner.SheetBrowserMenuSheet);
    }

    // ── Recent Links ─────────────────────────────────────────────────────────

    public void RebuildRecentLinksList()
    {
        var list = _owner.SheetRecentLinksList;
        list.Children.Clear();
        var top = WebRecentHistoryService.Instance.GetRecentVisits(30);
        _owner.SheetRecentLinksCountLabel.Text = top.Count == 1 ? "1 link" : $"{top.Count} links";

        if (top.Count == 0)
        {
            var empty = new Label
            {
                Text = "No recent links yet.",
                FontSize = 12,
                HorizontalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 12)
            };
            empty.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            list.Children.Add(empty);
            return;
        }

        foreach (var visit in top)
        {
            var row = new Border
            {
                StrokeThickness = 1,
                Padding = new Thickness(12, 10),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 }
            };
            row.SetDynamicResource(Border.BackgroundColorProperty, "BgInput");
            row.SetDynamicResource(Border.StrokeProperty, "Stroke");
            row.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    _owner.OpenInNewTab(visit.Url);
                    await HideRecentLinksSheetAsync();
                })
            });

            var grid = new Grid
            {
                RowDefinitions = new RowDefinitionCollection
                {
                    new RowDefinition(GridLength.Auto),
                    new RowDefinition(GridLength.Auto)
                },
                ColumnDefinitions = new ColumnDefinitionCollection
                {
                    new ColumnDefinition(GridLength.Star),
                    new ColumnDefinition(GridLength.Auto)
                }
            };

            var title = new Label
            {
                Text = string.IsNullOrWhiteSpace(visit.Title)
                    ? WebBrowserSiteHelper.GetReadableTabTitle(visit.Url)
                    : visit.Title!,
                FontSize = 12,
                FontAttributes = FontAttributes.Bold,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            title.SetDynamicResource(Label.TextColorProperty, "TextPrimary");
            grid.Add(title, 0, 0);

            var source = new Label { Text = visit.Source, FontSize = 10 };
            source.SetDynamicResource(Label.TextColorProperty, "AccentLight");
            grid.Add(source, 1, 0);

            var url = new Label
            {
                Text = visit.Url,
                FontSize = 10,
                MaxLines = 1,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            url.SetDynamicResource(Label.TextColorProperty, "TextMuted");
            grid.Add(url, 0, 1);
            Grid.SetColumnSpan(url, 2);

            row.Content = grid;
            list.Children.Add(row);
        }
    }

    public async Task ShowRecentLinksSheetAsync()
    {
        if (IsRecentLinksOpen) return;
        IsRecentLinksOpen = true;
        RebuildRecentLinksList();
        await AnimateSheetInAsync(_owner.SheetRecentLinksOverlay, _owner.SheetRecentLinksSheet);
    }

    public async Task HideRecentLinksSheetAsync()
    {
        if (!IsRecentLinksOpen) return;
        IsRecentLinksOpen = false;
        await AnimateSheetOutAsync(_owner.SheetRecentLinksOverlay, _owner.SheetRecentLinksSheet);
    }

    // ── Image & Link Context Menu ────────────────────────────────────────────

    public async Task ShowImageContextMenuAsync(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl) || IsImageContextMenuOpen)
            return;

        _currentImageContextMenuUrl = imageUrl;
        _currentLinkContextMenuUrl = null;
        IsImageContextMenuOpen = true;

        _owner.SheetImageContextMenuTitleLabel.Text = "Image Options";
        _owner.SheetImageContextMenuUrlLabel.Text = imageUrl;
        _owner.SheetImageOptionsSection.IsVisible = true;
        _owner.SheetLinkOptionsSection.IsVisible = false;

        await AnimateSheetInAsync(_owner.SheetImageContextMenuOverlay, _owner.SheetImageContextMenuSheet);
    }

    public async Task ShowLinkContextMenuAsync(string? linkUrl)
    {
        if (string.IsNullOrWhiteSpace(linkUrl) || IsImageContextMenuOpen)
            return;

        _currentLinkContextMenuUrl = linkUrl;
        _currentImageContextMenuUrl = null;
        IsImageContextMenuOpen = true;

        _owner.SheetImageContextMenuTitleLabel.Text = "Link Options";
        _owner.SheetImageContextMenuUrlLabel.Text = linkUrl;
        _owner.SheetImageOptionsSection.IsVisible = false;
        _owner.SheetLinkOptionsSection.IsVisible = true;
        _owner.SheetLinkSectionHeaderLabel.IsVisible = false;

        await AnimateSheetInAsync(_owner.SheetImageContextMenuOverlay, _owner.SheetImageContextMenuSheet);
    }

    public async Task ShowImageAndLinkContextMenuAsync(string imageUrl, WebView webView)
    {
        if (string.IsNullOrWhiteSpace(imageUrl) || IsImageContextMenuOpen)
            return;

        _currentImageContextMenuUrl = imageUrl;
        string? linkUrl = await WebViewScriptController.TryGetAnchorHrefAtLongTapAsync(webView);
        _currentLinkContextMenuUrl = linkUrl;
        IsImageContextMenuOpen = true;

        bool hasLink = !string.IsNullOrWhiteSpace(linkUrl);
        _owner.SheetImageContextMenuTitleLabel.Text = hasLink ? "Image & Link Options" : "Image Options";
        _owner.SheetImageContextMenuUrlLabel.Text = imageUrl;
        _owner.SheetImageOptionsSection.IsVisible = true;
        _owner.SheetLinkOptionsSection.IsVisible = hasLink;
        _owner.SheetLinkSectionHeaderLabel.IsVisible = hasLink;

        await AnimateSheetInAsync(_owner.SheetImageContextMenuOverlay, _owner.SheetImageContextMenuSheet);
    }

    public async Task HideImageContextMenuSheetAsync()
    {
        if (!IsImageContextMenuOpen) return;
        IsImageContextMenuOpen = false;
        await AnimateSheetOutAsync(_owner.SheetImageContextMenuOverlay, _owner.SheetImageContextMenuSheet);
    }

    public async Task OpenContextImageInNewTabAsync()
    {
        var url = _currentImageContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            _owner.OpenInNewTab(url);
            await _owner.ShowQueuedToastAsync("Opened in new tab");
        }
    }

    public async Task CopyContextImageAsync()
    {
        var url = _currentImageContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url))
            await CoverImageCacheService.CopyImageToClipboardAsync(
                url, "shuka_img_copy", msg => _owner.ShowQueuedToastAsync(msg));
    }

    public async Task CopyContextImageUrlAsync()
    {
        var url = _currentImageContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url))
        {
            await Clipboard.Default.SetTextAsync(url);
            await _owner.ShowQueuedToastAsync("Image URL copied!");
        }
    }

    public async Task OpenContextLinkInNewTabAsync()
    {
        var url = _currentLinkContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            _owner.OpenInNewTab(url);
            await _owner.ShowQueuedToastAsync("Opened in new tab");
        }
    }

    public async Task CopyContextLinkUrlAsync()
    {
        var url = _currentLinkContextMenuUrl;
        await HideImageContextMenuSheetAsync();
        if (!string.IsNullOrWhiteSpace(url))
        {
            await Clipboard.Default.SetTextAsync(url);
            await _owner.ShowQueuedToastAsync("Link copied!");
        }
    }

    // ── Cloudflare Sheet ─────────────────────────────────────────────────────

    public async Task<string?> ShowCloudflareTranslateSheetAsync(string site)
    {
        if (IsCloudflareSheetOpen)
            return null;

        IsCloudflareSheetOpen = true;
        _owner.SheetCloudflareSubtitle.Text = $"{site} is Cloudflare protected. Use browser actions below.";
        _cloudflareChoiceTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        await AnimateSheetInAsync(_owner.SheetCloudflareOverlay, _owner.SheetCloudflareSheet);
        return await _cloudflareChoiceTcs.Task;
    }

    public async Task HideCloudflareTranslateSheetAsync(string? result = null)
    {
        if (!IsCloudflareSheetOpen) return;

        IsCloudflareSheetOpen = false;
        await AnimateSheetOutAsync(_owner.SheetCloudflareOverlay, _owner.SheetCloudflareSheet);
        _cloudflareChoiceTcs?.TrySetResult(result);
        _cloudflareChoiceTcs = null;
    }

    // ── Safe-area margins ────────────────────────────────────────────────────

    public void UpdateBottomSheetMargins()
    {
        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        _owner.SheetBrowserMenuSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        _owner.SheetRecentLinksSheet.Margin = new Thickness(12, 0, 12, bottomInset);
        _owner.SheetCloudflareSheet.Margin = new Thickness(12, 0, 12, bottomInset);
    }
}
