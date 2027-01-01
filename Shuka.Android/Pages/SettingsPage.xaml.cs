using Shuka.Android.Behaviors;
using Shuka.Android.Controls;
using Shuka.Android.Services;
using Shuka.Core;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shuka.Android.Pages;

public partial class SettingsPage : ContentPage
{
    private ReleaseInfo? _pendingRelease;
    private bool         _isUpdating;
    private bool         _isCheckingUpdate;

    // ── Duplicate resolution sheet state ──────────────────────────────────────
    private bool                        _isDuplicateSheetOpen;
    private TaskCompletionSource<string?>? _duplicateSheetTcs;

    // ── Automatic backup UI state ─────────────────────────────────────────────
    private bool _isInitializingAutoBackup;
    private bool _isAutoBackupRunning;
    private bool _isInitializingJjwxcToggle;

    // ── Lazy section & modal inflation state ──────────────────────────────────
    private bool _appearanceLoaded;
    private Label RadioObsidian = null!;
    private Label RadioRosewood = null!;
    private Label RadioSlate = null!;
    private Label RadioParchment = null!;
    private Label RadioAmoled = null!;
    private Label RadioParchment2 = null!;
    private Label RadioBlossom = null!;

    private bool _downloadsLoaded;
    private Label DownloadPathLabel = null!;

    private bool _translationLoaded;
    private Label TranslationStatusLabel = null!;
    private Label SelectedEngineLabel = null!;
    private Label KeysChevron = null!;
    private VerticalStackLayout KeysSection = null!;
    private Entry DeepLKeyEntry = null!;
    private Entry AzureKeyEntry = null!;
    private Entry AzureRegionEntry = null!;
    private Entry OpenAiKeyEntry = null!;
    private Entry OpenAiModelEntry = null!;
    private Entry ClaudeKeyEntry = null!;
    private Entry ClaudeModelEntry = null!;
    private Entry GeminiKeyEntry = null!;
    private Entry GeminiModelEntry = null!;

    private bool _bookmarksLoaded;

    private bool _backupLoaded;
    private Grid AutoBackupHeaderRow = null!;
    private Label AutoBackupHeaderSummaryLabel = null!;
    private Label AutoBackupChevron = null!;
    private VerticalStackLayout AutoBackupContent = null!;
    private Switch AutoBackupSwitch = null!;
    private Label AutoBackupFrequencyLabel = null!;
    private Entry AutoBackupValueEntry = null!;
    private Border AutoBackupUnitHoursBorder = null!;
    private Label AutoBackupUnitHoursLabel = null!;
    private Border AutoBackupUnitDaysBorder = null!;
    private Label AutoBackupUnitDaysLabel = null!;
    private Border AutoBackupUnitMonthsBorder = null!;
    private Label AutoBackupUnitMonthsLabel = null!;
    private Label AutoBackupLocationLabel = null!;
    private Grid AutoBackupResetFolderRow = null!;
    private Label AutoBackupLastLabel = null!;
    private Label AutoBackupNextLabel = null!;
    private Label AutoBackupRunNowLabel = null!;
    private Grid ManualBackupHeaderRow = null!;
    private Label ManualBackupChevron = null!;
    private VerticalStackLayout ManualBackupContent = null!;

    private bool _miscLoaded;
    private Switch AdBlockerSwitch = null!;
    private Switch JjwxcBrowseSwitch = null!;

    private bool _updateLoaded;
    private Label UpdateVersionLabel = null!;
    private Label UpdateStatusLabel = null!;
    private Label UpdateActionIcon = null!;
    private Label UpdateActionLabel = null!;
    private Label UpdateActionSub = null!;
    private VerticalStackLayout UpdateProgressStack = null!;
    private Label UpdateProgressLabel = null!;
    private ProgressBar UpdateProgressBar = null!;
    private Label UpdateChevron = null!;

    private bool _supportLoaded;

    private bool _duplicateSheetLoaded;
    private Grid DuplicateSheetOverlay = null!;
    private Border DuplicateSheet = null!;
    private Label DuplicateSheetTitle = null!;
    private Label DuplicateSheetCurrentChapters = null!;
    private Label DuplicateSheetBackupChapters = null!;

    private bool _engineSheetLoaded;
    private Grid EngineSheetOverlay = null!;
    private Border EngineSheet = null!;
    private ScrollView EngineSheetScroll = null!;
    private Label EngineRadioAuto = null!;
    private Label EngineRadioDeepL = null!;
    private Label EngineRadioAzure = null!;
    private Label EngineRadioOpenAI = null!;
    private Label EngineRadioClaude = null!;
    private Label EngineRadioGemini = null!;
    private Label EngineRadioFree = null!;

    public SettingsPage()
    {
        InitializeComponent();
        FooterVersionLabel.Text = $"Shuka v{UpdateService.InstalledVersion}  ·  Seizue";

        SyncMiscSummary();
        _selectedEngine = TranslationSettings.Engine;
    }

    private void EnsureSectionContent(string key)
    {
        switch (key)
        {
            case "Appearance":
                if (_appearanceLoaded) return;
                _appearanceLoaded = true;
                var appView = (VerticalStackLayout)((DataTemplate)Resources["AppearanceContentTemplate"]).CreateContent();
                RadioObsidian = (Label)appView.FindByName("RadioObsidian");
                RadioRosewood = (Label)appView.FindByName("RadioRosewood");
                RadioSlate = (Label)appView.FindByName("RadioSlate");
                RadioParchment = (Label)appView.FindByName("RadioParchment");
                RadioAmoled = (Label)appView.FindByName("RadioAmoled");
                RadioParchment2 = (Label)appView.FindByName("RadioParchment2");
                RadioBlossom = (Label)appView.FindByName("RadioBlossom");
                AppearanceContent.Children.Add(appView);
                RefreshRadios(App.CurrentTheme);
                break;

            case "Downloads":
                if (_downloadsLoaded) return;
                _downloadsLoaded = true;
                var dlView = (VerticalStackLayout)((DataTemplate)Resources["DownloadsContentTemplate"]).CreateContent();
                DownloadPathLabel = (Label)dlView.FindByName("DownloadPathLabel");
                DownloadsContent.Children.Add(dlView);
                RefreshDownloadPath();
                break;

            case "Translation":
                if (_translationLoaded) return;
                _translationLoaded = true;
                var trView = (VerticalStackLayout)((DataTemplate)Resources["TranslationContentTemplate"]).CreateContent();
                TranslationStatusLabel = (Label)trView.FindByName("TranslationStatusLabel");
                SelectedEngineLabel = (Label)trView.FindByName("SelectedEngineLabel");
                KeysChevron = (Label)trView.FindByName("KeysChevron");
                KeysSection = (VerticalStackLayout)trView.FindByName("KeysSection");
                DeepLKeyEntry = (Entry)trView.FindByName("DeepLKeyEntry");
                AzureKeyEntry = (Entry)trView.FindByName("AzureKeyEntry");
                AzureRegionEntry = (Entry)trView.FindByName("AzureRegionEntry");
                OpenAiKeyEntry = (Entry)trView.FindByName("OpenAiKeyEntry");
                OpenAiModelEntry = (Entry)trView.FindByName("OpenAiModelEntry");
                ClaudeKeyEntry = (Entry)trView.FindByName("ClaudeKeyEntry");
                ClaudeModelEntry = (Entry)trView.FindByName("ClaudeModelEntry");
                GeminiKeyEntry = (Entry)trView.FindByName("GeminiKeyEntry");
                GeminiModelEntry = (Entry)trView.FindByName("GeminiModelEntry");
                TranslationContent.Children.Add(trView);
                RefreshTranslationSection();
                break;

            case "Bookmarks":
                if (_bookmarksLoaded) return;
                _bookmarksLoaded = true;
                var bmView = (VerticalStackLayout)((DataTemplate)Resources["BookmarksContentTemplate"]).CreateContent();
                BookmarksContent.Children.Add(bmView);
                break;

            case "Backup":
                if (_backupLoaded) return;
                _backupLoaded = true;
                var bkView = (VerticalStackLayout)((DataTemplate)Resources["BackupContentTemplate"]).CreateContent();
                AutoBackupHeaderRow = (Grid)bkView.FindByName("AutoBackupHeaderRow");
                AutoBackupHeaderSummaryLabel = (Label)bkView.FindByName("AutoBackupHeaderSummaryLabel");
                AutoBackupChevron = (Label)bkView.FindByName("AutoBackupChevron");
                AutoBackupContent = (VerticalStackLayout)bkView.FindByName("AutoBackupContent");
                AutoBackupSwitch = (Switch)bkView.FindByName("AutoBackupSwitch");
                AutoBackupFrequencyLabel = (Label)bkView.FindByName("AutoBackupFrequencyLabel");
                AutoBackupValueEntry = (Entry)bkView.FindByName("AutoBackupValueEntry");
                AutoBackupUnitHoursBorder = (Border)bkView.FindByName("AutoBackupUnitHoursBorder");
                AutoBackupUnitHoursLabel = (Label)bkView.FindByName("AutoBackupUnitHoursLabel");
                AutoBackupUnitDaysBorder = (Border)bkView.FindByName("AutoBackupUnitDaysBorder");
                AutoBackupUnitDaysLabel = (Label)bkView.FindByName("AutoBackupUnitDaysLabel");
                AutoBackupUnitMonthsBorder = (Border)bkView.FindByName("AutoBackupUnitMonthsBorder");
                AutoBackupUnitMonthsLabel = (Label)bkView.FindByName("AutoBackupUnitMonthsLabel");
                AutoBackupLocationLabel = (Label)bkView.FindByName("AutoBackupLocationLabel");
                AutoBackupResetFolderRow = (Grid)bkView.FindByName("AutoBackupResetFolderRow");
                AutoBackupLastLabel = (Label)bkView.FindByName("AutoBackupLastLabel");
                AutoBackupNextLabel = (Label)bkView.FindByName("AutoBackupNextLabel");
                AutoBackupRunNowLabel = (Label)bkView.FindByName("AutoBackupRunNowLabel");
                ManualBackupHeaderRow = (Grid)bkView.FindByName("ManualBackupHeaderRow");
                ManualBackupChevron = (Label)bkView.FindByName("ManualBackupChevron");
                ManualBackupContent = (VerticalStackLayout)bkView.FindByName("ManualBackupContent");
                BackupContent.Children.Add(bkView);
                RefreshAutoBackupSection();
                break;

            case "Misc":
                if (_miscLoaded) return;
                _miscLoaded = true;
                var miscView = (VerticalStackLayout)((DataTemplate)MiscCard.Resources["MiscContentTemplate"]).CreateContent();
                AdBlockerSwitch = (Switch)miscView.FindByName("AdBlockerSwitch");
                JjwxcBrowseSwitch = (Switch)miscView.FindByName("JjwxcBrowseSwitch");
                AdBlockerSwitch.IsToggled = AdBlockerService.Instance.IsEnabled;
                _isInitializingJjwxcToggle = true;
                JjwxcBrowseSwitch.IsToggled = DiscoverSourcesController.IsJjwxcEnabled;
                _isInitializingJjwxcToggle = false;
                MiscContent.Children.Add(miscView);
                SyncMiscSummary();
                break;

            case "Update":
                if (_updateLoaded) return;
                _updateLoaded = true;
                var upView = (VerticalStackLayout)((DataTemplate)Resources["UpdateContentTemplate"]).CreateContent();
                UpdateVersionLabel = (Label)upView.FindByName("UpdateVersionLabel");
                UpdateStatusLabel = (Label)upView.FindByName("UpdateStatusLabel");
                UpdateActionIcon = (Label)upView.FindByName("UpdateActionIcon");
                UpdateActionLabel = (Label)upView.FindByName("UpdateActionLabel");
                UpdateActionSub = (Label)upView.FindByName("UpdateActionSub");
                UpdateProgressStack = (VerticalStackLayout)upView.FindByName("UpdateProgressStack");
                UpdateProgressLabel = (Label)upView.FindByName("UpdateProgressLabel");
                UpdateProgressBar = (ProgressBar)upView.FindByName("UpdateProgressBar");
                UpdateChevron = (Label)upView.FindByName("UpdateChevron");
                UpdateContent.Children.Add(upView);
                RefreshUpdateSection();
                break;

            case "Support":
                if (_supportLoaded) return;
                _supportLoaded = true;
                var supView = (VerticalStackLayout)((DataTemplate)Resources["SupportContentTemplate"]).CreateContent();
                SupportContent.Children.Add(supView);
                break;
        }
    }

    private void EnsureDuplicateSheet()
    {
        if (_duplicateSheetLoaded) return;
        _duplicateSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["DuplicateSheetTemplate"]).CreateContent();
        DuplicateSheetOverlay = overlay;
        DuplicateSheet = (Border)overlay.FindByName("DuplicateSheet");
        DuplicateSheetTitle = (Label)overlay.FindByName("DuplicateSheetTitle");
        DuplicateSheetCurrentChapters = (Label)overlay.FindByName("DuplicateSheetCurrentChapters");
        DuplicateSheetBackupChapters = (Label)overlay.FindByName("DuplicateSheetBackupChapters");
        RootGrid.Children.Add(overlay);
    }

    private void EnsureEngineSheet()
    {
        if (_engineSheetLoaded) return;
        _engineSheetLoaded = true;

        var overlay = (Grid)((DataTemplate)Resources["EngineSheetTemplate"]).CreateContent();
        EngineSheetOverlay = overlay;
        EngineSheet = (Border)overlay.FindByName("EngineSheet");
        EngineSheetScroll = (ScrollView)overlay.FindByName("EngineSheetScroll");
        EngineRadioAuto = (Label)overlay.FindByName("EngineRadioAuto");
        EngineRadioDeepL = (Label)overlay.FindByName("EngineRadioDeepL");
        EngineRadioAzure = (Label)overlay.FindByName("EngineRadioAzure");
        EngineRadioOpenAI = (Label)overlay.FindByName("EngineRadioOpenAI");
        EngineRadioClaude = (Label)overlay.FindByName("EngineRadioClaude");
        EngineRadioGemini = (Label)overlay.FindByName("EngineRadioGemini");
        EngineRadioFree = (Label)overlay.FindByName("EngineRadioFree");
        RootGrid.Children.Add(overlay);
    }

    internal void PrewarmData()
    {
        if (Handler == null)
            return;

        RefreshRadios(App.CurrentTheme);
        RefreshDownloadPath();
        RefreshAutoBackupSection();
        RefreshUpdateSection();
        RefreshTranslationSection();
    }

    // ── Category accordion ────────────────────────────────────────────────────

    private Dictionary<string, (Border Card, VerticalStackLayout Content, Label Chevron)> GetCategoryMap() => new()
    {
        ["Appearance"]  = (AppearanceCard,  AppearanceContent,  AppearanceCategoryChevron),
        ["Downloads"]   = (DownloadsCard,   DownloadsContent,   DownloadsCategoryChevron),
        ["Translation"] = (TranslationCard, TranslationContent, TranslationCategoryChevron),
        ["Bookmarks"]   = (BookmarksCard,   BookmarksContent,   BookmarksCategoryChevron),
        ["Backup"]      = (BackupCard,      BackupContent,      BackupCategoryChevron),
        ["Misc"]        = (MiscCard,        MiscContent,        MiscCategoryChevron),
        ["Update"]      = (UpdateCard,      UpdateContent,      UpdateCategoryChevron),
        ["Support"]     = (SupportCard,     SupportContent,     SupportCategoryChevron),
    };

    private async void OnCategoryTapped(object sender, TappedEventArgs e)
    {
        if (sender is not VisualElement header || string.IsNullOrEmpty(header.ClassId))
            return;

        var categories = GetCategoryMap();
        if (!categories.TryGetValue(header.ClassId, out var target))
            return;

        bool shouldOpen = !target.Content.IsVisible;

        foreach (var (key, entry) in categories)
        {
            if (key != header.ClassId && entry.Content.IsVisible)
            {
                entry.Content.CancelAnimations();
                entry.Content.IsVisible = false;
                entry.Chevron.Text = "\uE313";
            }
        }

        if (shouldOpen)
        {
            EnsureSectionContent(header.ClassId);
        }

        target.Content.CancelAnimations();
        target.Content.IsVisible = shouldOpen;
        target.Chevron.Text = shouldOpen ? "\uE316" : "\uE313";

        _ = AnimateHeaderTapAsync(header);

        if (shouldOpen)
        {
            target.Content.Opacity = 0;
            await target.Content.FadeToAsync(1, 160, Easing.CubicOut);
            try
            {
                await Task.Yield();
                await BodyScrollView.ScrollToAsync(target.Card, ScrollToPosition.MakeVisible, true);
            }
            catch { /* ignore if page is detaching */ }
        }
    }

    private static async Task AnimateHeaderTapAsync(VisualElement header)
    {
        header.CancelAnimations();
        await header.FadeToAsync(0.65, 60, Easing.CubicOut);
        await header.FadeToAsync(1.0, 100, Easing.CubicOut);
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        MainActivity.Instance?.SetTabBarVisible(true);
        TabTransition.Prepare(RootGrid, myTabIndex: 3);
        var animationTask = TabTransition.SlideInAsync(RootGrid);

        // Decrypt the BYOK keys off the UI thread while the slide plays, then populate the
        // fields only after the slide finishes. Refreshing the controls (radios, update status,
        // translation section) while the animation ran competed for the UI thread and made the
        // Settings transition visibly stutter.
        await TranslationSettings.LoadKeysAsync();
        await animationTask;

        RefreshRadios(App.CurrentTheme);
        RefreshDownloadPath();
        RefreshAutoBackupSection();
        RefreshUpdateSection();
        RefreshTranslationSection();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        TabTransition.PrepareForTabLeave(myTabIndex: 3, RootGrid);
    }

    private async Task AnimateIn()
    {
        RootGrid.Opacity      = 1;
        RootGrid.TranslationY = 0;
        await Task.CompletedTask;
    }

    // ── Translation (bring-your-own-key) ──────────────────────────────────────

    // Preference order when the engine is Auto: the first provider that has a key wins.
    private static readonly TranslationEngine[] AutoOrder =
    [
        TranslationEngine.DeepL, TranslationEngine.Azure, TranslationEngine.OpenAI,
        TranslationEngine.Claude, TranslationEngine.Gemini
    ];

    private TranslationEngine _selectedEngine = TranslationEngine.Auto;
    private bool _isEngineSheetOpen;

    private void RefreshTranslationSection()
    {
        _selectedEngine = TranslationSettings.Engine;

        if (_translationLoaded)
        {
            SelectedEngineLabel.Text = EngineDisplayName(_selectedEngine);

            DeepLKeyEntry.Text    = TranslationSettings.GetKey(TranslationEngine.DeepL);
            AzureKeyEntry.Text    = TranslationSettings.GetKey(TranslationEngine.Azure);
            AzureRegionEntry.Text = TranslationSettings.AzureRegion;
            OpenAiKeyEntry.Text   = TranslationSettings.GetKey(TranslationEngine.OpenAI);
            ClaudeKeyEntry.Text   = TranslationSettings.GetKey(TranslationEngine.Claude);
            GeminiKeyEntry.Text   = TranslationSettings.GetKey(TranslationEngine.Gemini);

            OpenAiModelEntry.Text = TranslationSettings.GetModel(TranslationEngine.OpenAI);
            ClaudeModelEntry.Text = TranslationSettings.GetModel(TranslationEngine.Claude);
            GeminiModelEntry.Text = TranslationSettings.GetModel(TranslationEngine.Gemini);
        }

        RefreshEngineRadios();
        UpdateTranslationStatus();
    }

    private static string EngineDisplayName(TranslationEngine engine) => engine switch
    {
        TranslationEngine.DeepL  => "DeepL",
        TranslationEngine.Azure  => "Azure Translator",
        TranslationEngine.OpenAI => "OpenAI (ChatGPT)",
        TranslationEngine.Claude => "Claude",
        TranslationEngine.Gemini => "Gemini",
        TranslationEngine.Free   => "Free (Google / Bing / MyMemory)",
        _                        => "Auto"
    };

    private static bool HasKey(TranslationEngine provider)
        => !string.IsNullOrWhiteSpace(TranslationSettings.GetKey(provider));

    private void RefreshEngineRadios()
    {
        if (!_engineSheetLoaded)
            return;

        var on     = (string)Application.Current!.Resources["IconRadioOn"];
        var off    = (string)Application.Current.Resources["IconRadioOff"];
        var accent = (Color)Application.Current.Resources["Accent"];
        var muted  = (Color)Application.Current.Resources["TextMuted"];

        void Set(Label label, TranslationEngine engine)
        {
            bool selected = _selectedEngine == engine;
            label.Text      = selected ? on : off;
            label.TextColor = selected ? accent : muted;
        }

        Set(EngineRadioAuto,   TranslationEngine.Auto);
        Set(EngineRadioDeepL,  TranslationEngine.DeepL);
        Set(EngineRadioAzure,  TranslationEngine.Azure);
        Set(EngineRadioOpenAI, TranslationEngine.OpenAI);
        Set(EngineRadioClaude, TranslationEngine.Claude);
        Set(EngineRadioGemini, TranslationEngine.Gemini);
        Set(EngineRadioFree,   TranslationEngine.Free);
    }

    private void UpdateTranslationStatus()
    {
        string active;

        if (_selectedEngine == TranslationEngine.Free)
        {
            active = "Free — Google / Bing / MyMemory";
        }
        else if (_selectedEngine == TranslationEngine.Auto)
        {
            TranslationEngine? first = null;
            foreach (var provider in AutoOrder)
            {
                if (HasKey(provider)) { first = provider; break; }
            }
            active = first is { } f
                ? $"Auto — {EngineDisplayName(f)}"
                : "Auto — free engines (Google / Bing / MyMemory)";
        }
        else
        {
            active = HasKey(_selectedEngine)
                ? EngineDisplayName(_selectedEngine)
                : $"{EngineDisplayName(_selectedEngine)} — no key set, using free engines";
        }

        if (_translationLoaded)
            TranslationStatusLabel.Text = $"Active: {active}";
        TranslationSummaryLabel.Text = active;
    }

    // ── Translation engine dropdown sheet ─────────────────────────────────────

    private void OnEngineRowTapped(object sender, TappedEventArgs e) => _ = ShowEngineSheetAsync();

    private async Task ShowEngineSheetAsync()
    {
        if (_isEngineSheetOpen) return;
        EnsureEngineSheet();
        _isEngineSheetOpen = true;

        RefreshEngineRadios();

        // Sit the sheet above the persistent tab bar / system nav bar, and cap the
        // option list to the space actually visible above it so the last row is reachable.
        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        EngineSheet.Margin = new Thickness(12, 0, 12, bottomInset);

        // ~150 dip covers the sheet header + paddings; the remainder is the scrollable area.
        double maxOptions = Height - bottomInset - 150;
        EngineSheetScroll.MaximumHeightRequest = Math.Clamp(maxOptions, 160, 560);

        EngineSheetOverlay.IsVisible = true;
        EngineSheetOverlay.Opacity   = 0;
        EngineSheet.Opacity          = 0;
        EngineSheet.TranslationY     = 28;

        await Task.WhenAll(
            EngineSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            EngineSheet.FadeToAsync(1, 180, Easing.CubicOut),
            EngineSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));
    }

    private async Task HideEngineSheetAsync()
    {
        if (!_isEngineSheetOpen) return;
        _isEngineSheetOpen = false;

        await Task.WhenAll(
            EngineSheet.FadeToAsync(0, 140, Easing.CubicIn),
            EngineSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            EngineSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        EngineSheetOverlay.IsVisible = false;
    }

    private void OnEngineSheetOverlayTapped(object sender, TappedEventArgs e) => _ = HideEngineSheetAsync();

    private void OnEngineSheetTapped(object sender, TappedEventArgs e) { /* swallow */ }

    private void OnEngineSheetCloseTapped(object sender, TappedEventArgs e) => _ = HideEngineSheetAsync();

    private void OnEngineOptionTapped(object sender, TappedEventArgs e)
    {
        if (sender is Element element &&
            Enum.TryParse<TranslationEngine>(element.ClassId, out var engine))
        {
            _selectedEngine = engine;
            SelectedEngineLabel.Text = EngineDisplayName(engine);
            RefreshEngineRadios();
            UpdateTranslationStatus();
        }
        _ = HideEngineSheetAsync();
    }

    // ── API keys (expandable) ─────────────────────────────────────────────────

    private async void OnToggleKeysTapped(object sender, TappedEventArgs e)
    {
        KeysSection.IsVisible = !KeysSection.IsVisible;
        KeysChevron.Text      = KeysSection.IsVisible ? "\uE316" : "\uE313";

        if (KeysSection.IsVisible)
        {
            KeysSection.Opacity = 0;
            await KeysSection.FadeToAsync(1, 160, Easing.CubicOut);
        }
    }

    private async void OnSaveTranslationApiTapped(object sender, TappedEventArgs e)
    {
        if (sender is Grid grid)
        {
            await grid.ScaleToAsync(0.98, 80, Easing.CubicOut);
            await grid.ScaleToAsync(1.0, 80, Easing.CubicOut);
        }

        var keys = new Dictionary<TranslationEngine, string>
        {
            [TranslationEngine.DeepL]  = DeepLKeyEntry.Text ?? "",
            [TranslationEngine.Azure]  = AzureKeyEntry.Text ?? "",
            [TranslationEngine.OpenAI] = OpenAiKeyEntry.Text ?? "",
            [TranslationEngine.Claude] = ClaudeKeyEntry.Text ?? "",
            [TranslationEngine.Gemini] = GeminiKeyEntry.Text ?? ""
        };

        var models = new Dictionary<TranslationEngine, string>
        {
            [TranslationEngine.OpenAI] = OpenAiModelEntry.Text ?? "",
            [TranslationEngine.Claude] = ClaudeModelEntry.Text ?? "",
            [TranslationEngine.Gemini] = GeminiModelEntry.Text ?? ""
        };

        await TranslationSettings.SaveAsync(_selectedEngine, keys, models, AzureRegionEntry.Text ?? "");

        UpdateTranslationStatus();

        await DisplayAlertAsync("Translation",
            "Settings saved. They will be used for your next translation.", "OK");
    }

    // ── Theme ─────────────────────────────────────────────────────────────────

    private async void OnThemeObsidian(object sender, TappedEventArgs e)  
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Obsidian);
    }
    
    private async void OnThemeRosewood(object sender, TappedEventArgs e)  
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Rosewood);
    }
    
    private async void OnThemeSlate(object sender, TappedEventArgs e)     
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Slate);
    }
    
    private async void OnThemeParchment(object sender, TappedEventArgs e) 
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Frost);
    }

    private async void OnThemeAmoled(object sender, TappedEventArgs e)
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Amoled);
    }

    private async void OnThemeParchment2(object sender, TappedEventArgs e)
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Parchment);
    }

    private async void OnThemeBlossom(object sender, TappedEventArgs e)
    {
        await AnimateThemeSelection((Grid)sender);
        ApplyAndRefresh(AppTheme.Blossom);
    }

    private async Task AnimateThemeSelection(Grid themeGrid)
    {
        // Quick selection animation
        await themeGrid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await themeGrid.ScaleToAsync(1.0, 100, Easing.CubicOut);
        
        // Subtle flash effect
        var originalOpacity = themeGrid.Opacity;
        await themeGrid.FadeToAsync(0.7, 50);
        await themeGrid.FadeToAsync(originalOpacity, 150);
    }

    private async void ApplyAndRefresh(AppTheme theme)
    {
        App.ApplyTheme(theme);
        BackgroundColor = (Color)Application.Current!.Resources["BgPage"];
        
        // Animate theme change
        await AnimateThemeChange();
        RefreshRadios(theme);
        RefreshThemeDynamicColors();
    }

    private void RefreshThemeDynamicColors()
    {
        var res = Application.Current!.Resources;
        bool hasUpdate = _pendingRelease?.IsNewerThan(UpdateService.InstalledVersion) == true
                         || UpdateService.HasCachedUpdate();
        var statusColor = (Color)res[hasUpdate ? "Success" : "TextMuted"];
        if (_updateLoaded)
        {
            UpdateStatusLabel.TextColor = statusColor;
            UpdateActionIcon.TextColor  = (Color)res[hasUpdate ? "Success" : "AccentLight"];
        }
        UpdateSummaryLabel.TextColor = statusColor;
        RefreshEngineRadios();
        RefreshAutoBackupUnitButtons();
    }

    private async Task AnimateThemeChange()
    {
        // Subtle page flash to indicate theme change
        var mainContent = (Grid)Content;
        mainContent.CancelAnimations();
        await mainContent.FadeToAsync(0.8, 100);
        await mainContent.FadeToAsync(1.0, 200);
    }

    private void RefreshRadios(AppTheme theme)
    {
        AppearanceSummaryLabel.Text = $"Theme · {theme}";
        if (!_appearanceLoaded)
            return;

        var on     = (string)Application.Current!.Resources["IconRadioOn"];
        var off    = (string)Application.Current.Resources["IconRadioOff"];
        var accent = (Color)Application.Current.Resources["Accent"];
        var muted  = (Color)Application.Current.Resources["TextMuted"];

        RadioObsidian.Text       = theme == AppTheme.Obsidian  ? on : off;
        RadioRosewood.Text       = theme == AppTheme.Rosewood  ? on : off;
        RadioSlate.Text          = theme == AppTheme.Slate      ? on : off;
        RadioParchment.Text      = theme == AppTheme.Frost      ? on : off;
        RadioAmoled.Text         = theme == AppTheme.Amoled     ? on : off;
        RadioParchment2.Text     = theme == AppTheme.Parchment  ? on : off;
        RadioBlossom.Text        = theme == AppTheme.Blossom    ? on : off;

        RadioObsidian.TextColor  = theme == AppTheme.Obsidian  ? accent : muted;
        RadioRosewood.TextColor  = theme == AppTheme.Rosewood  ? accent : muted;
        RadioSlate.TextColor     = theme == AppTheme.Slate      ? accent : muted;
        RadioParchment.TextColor = theme == AppTheme.Frost      ? accent : muted;
        RadioAmoled.TextColor    = theme == AppTheme.Amoled     ? accent : muted;
        RadioParchment2.TextColor= theme == AppTheme.Parchment  ? accent : muted;
        RadioBlossom.TextColor   = theme == AppTheme.Blossom    ? accent : muted;
    }

    // ── Download location ─────────────────────────────────────────────────────

    private void RefreshDownloadPath()
    {
        string path = OutputDirectoryService.GetOutputDirectory();
        if (_downloadsLoaded)
            DownloadPathLabel.Text = path;
        DownloadsSummaryLabel.Text = path;
    }

    private async void OnChangeDownloadFolderTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

#if ANDROID
        // The SAF folder picker writes through DocumentsContract, so it needs no
        // storage permission at all on Android 11+ — no need to gate it behind All Files Access.
        if (MainActivity.Instance is { } activity)
        {
            var treeUri = await activity.PickFolderAsync();
            if (treeUri == null) return;

            OutputDirectoryService.SetOutputDirectoryFromUri(treeUri);
            await AnimatePathUpdate();
            RefreshDownloadPath();
            await DisplayAlertAsync("Saved",
                $"Downloads will now be saved to:\n{OutputDirectoryService.GetOutputDirectory()}", "OK");
            return;
        }
#else
        string current = OutputDirectoryService.GetOutputDirectory();
        string? result = await DisplayPromptAsync(
            "Download Location",
            "Enter the full folder path where EPUBs will be saved:",
            initialValue: current, maxLength: 300, keyboard: Keyboard.Url);

        if (result == null) return;
        result = result.Trim();
        if (string.IsNullOrWhiteSpace(result))
        {
            await DisplayAlertAsync("Invalid Path", "Path cannot be empty.", "OK");
            return;
        }
        try { Directory.CreateDirectory(result); }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Invalid Path", $"Could not create folder:\n{ex.Message}", "OK");
            return;
        }
        OutputDirectoryService.SetOutputDirectory(result);
        await AnimatePathUpdate();
        RefreshDownloadPath();
        await DisplayAlertAsync("Saved", $"Downloads will now be saved to:\n{result}", "OK");
#endif
    }

    private async Task AnimatePathUpdate()
    {
        // Animate the path label update
        await DownloadPathLabel.FadeToAsync(0.3, 150);
        await DownloadPathLabel.FadeToAsync(1.0, 150);
    }

    private async void OnResetDownloadFolderTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        OutputDirectoryService.ResetOutputDirectory();
        await AnimatePathUpdate();
        RefreshDownloadPath();
        await DisplayAlertAsync("Reset",
            $"Download location reset to default:\n{OutputDirectoryService.GetOutputDirectory()}", "OK");
    }

    // ── Misc ──────────────────────────────────────────────────────────────────

    private void OnAdBlockerToggled(object sender, ToggledEventArgs e)
    {
        AdBlockerService.Instance.IsEnabled = e.Value;
        SyncMiscSummary();

        System.Diagnostics.Debug.WriteLine($"[Settings] Ad blocker: {(e.Value ? "enabled" : "disabled")}");
    }

    private void OnJjwxcBrowseToggled(object sender, ToggledEventArgs e)
    {
        if (_isInitializingJjwxcToggle) return;
        DiscoverSourcesController.IsJjwxcEnabled = e.Value;
        MainPage.Instance?.RefreshDiscoverSourcesState();
        SyncMiscSummary();
    }

    private void SyncMiscSummary()
    {
        string adBlocker = AdBlockerService.Instance.IsEnabled ? "Ad blocker on" : "Ad blocker off";
        string jjwxc = DiscoverSourcesController.IsJjwxcEnabled ? "JJWXC on" : "JJWXC off";
        MiscSummaryLabel.Text = $"{adBlocker} · {jjwxc}";
    }

    // ── Update ────────────────────────────────────────────────────────────────

    private void SyncUpdateSummary()
    {
        if (!_updateLoaded)
        {
            bool hasCached = UpdateService.HasCachedUpdate();
            string statusText = hasCached ? "⬆ New version available" : "Up to date";
            UpdateSummaryLabel.Text = $"v{UpdateService.InstalledVersion} · {statusText}";
            UpdateSummaryLabel.TextColor = (Color)Application.Current!.Resources[hasCached ? "Success" : "TextMuted"];
            return;
        }

        UpdateSummaryLabel.Text      = $"v{UpdateService.InstalledVersion} · {UpdateStatusLabel.Text}";
        UpdateSummaryLabel.TextColor = UpdateStatusLabel.TextColor;
    }

    private void RefreshUpdateSection()
    {
        if (!_updateLoaded)
        {
            SyncUpdateSummary();
            return;
        }

        var installed = UpdateService.InstalledVersion;
        UpdateVersionLabel.Text = $"Installed: v{installed}";

        if (UpdateService.HasCachedUpdate())
        {
            UpdateStatusLabel.Text      = "⬆ New version available";
            UpdateStatusLabel.TextColor = (Color)Application.Current!.Resources["Success"];
            UpdateActionLabel.Text      = "Install Update";
            UpdateActionSub.Text        = "Tap to download and install";
            UpdateActionIcon.Text       = "\uF090"; // download icon
            UpdateActionIcon.TextColor  = (Color)Application.Current.Resources["Success"];
        }
        else
        {
            UpdateStatusLabel.Text      = "Up to date";
            UpdateStatusLabel.TextColor = (Color)Application.Current!.Resources["TextMuted"];
            UpdateActionLabel.Text      = "Check for Updates";
            UpdateActionSub.Text        = "Tap to check GitHub releases";
            UpdateActionIcon.Text       = "\uE923"; // system_update icon
            UpdateActionIcon.TextColor  = (Color)Application.Current.Resources["AccentLight"];
        }

        SyncUpdateSummary();
    }

    private async void OnUpdateTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        if (_isUpdating || _isCheckingUpdate) return;

        // If we already fetched a pending release, go straight to install
        if (_pendingRelease != null && _pendingRelease.IsNewerThan(UpdateService.InstalledVersion))
        {
            await StartInstallAsync(_pendingRelease);
            return;
        }

        // ── Step 1: Check for updates ─────────────────────────────────────────
        ReleaseInfo? release;
        _isCheckingUpdate = true;
        try
        {
            await SetUpdateUIWithAnimation(checking: true);
            release = await UpdateService.GetLatestReleaseAsync();
        }
        finally
        {
            _isCheckingUpdate = false;
        }

        if (release == null)
        {
            await SetUpdateUIWithAnimation(checking: false);
            await DisplayAlertAsync("Check Failed",
                "Could not reach GitHub. Check your internet connection.", "OK");
            return;
        }

        var installed = UpdateService.InstalledVersion;

        if (!release.IsNewerThan(installed))
        {
            await SetUpdateUIWithAnimation(checking: false);
            UpdateStatusLabel.Text      = $"Up to date (v{installed})";
            UpdateStatusLabel.TextColor = (Color)Application.Current!.Resources["TextMuted"];
            UpdateActionLabel.Text      = "Check for Updates";
            UpdateActionSub.Text        = "You have the latest version";
            SyncUpdateSummary();
            await DisplayAlertAsync("Up to Date",
                $"You're already on the latest version (v{installed}).", "OK");
            return;
        }

        // ── Step 2: Prompt to install ─────────────────────────────────────────
        _pendingRelease = release;
        await SetUpdateUIWithAnimation(checking: false);

        UpdateStatusLabel.Text      = $"⬆ v{release.Version} available";
        UpdateStatusLabel.TextColor = (Color)Application.Current!.Resources["Success"];
        UpdateActionLabel.Text      = "Install Update";
        UpdateActionSub.Text        = $"v{release.Version} · {release.SizeMb:F1} MB";
        UpdateActionIcon.Text       = "\uF090";
        UpdateActionIcon.TextColor  = (Color)Application.Current.Resources["Success"];
        SyncUpdateSummary();

        bool confirm = await DisplayAlertAsync(
            $"Update Available — v{release.Version}",
            $"A new version is available.\n\n" +
            $"Current: v{installed}\n" +
            $"Latest:  v{release.Version}\n" +
            $"Size:    {release.SizeMb:F1} MB\n\n" +
            "Download and install now?",
            "Install", "Later");

        if (!confirm) return;

        await StartInstallAsync(release);
    }

    private async Task SetUpdateUIWithAnimation(bool checking)
    {
        UpdateActionLabel.Text = checking ? "Checking..." : "Check for Updates";
        UpdateActionSub.Text   = checking ? "Contacting GitHub..." : "Tap to check GitHub releases";
        UpdateChevron.IsVisible = !checking;
        
        // Animate the status change
        if (checking)
        {
            await UpdateActionIcon.RotateToAsync(360, 1000, Easing.Linear);
            UpdateActionIcon.Rotation = 0;
        }
    }

    private async Task StartInstallAsync(ReleaseInfo release)
    {
        _isUpdating = true;
        UpdateChevron.IsVisible       = false;
        UpdateProgressStack.IsVisible = true;
        UpdateActionLabel.Text        = "Downloading...";
        UpdateActionSub.Text          = $"v{release.Version} · {release.SizeMb:F1} MB";

        // Animate progress stack appearance
        UpdateProgressStack.Opacity = 0;
        UpdateProgressStack.Scale = 0.8;
        await Task.WhenAll(
            UpdateProgressStack.FadeToAsync(1.0, 200),
            UpdateProgressStack.ScaleToAsync(1.0, 200)
        );

        try
        {
            var progress = new Progress<double>(p =>
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    UpdateProgressBar.Progress  = p;
                    UpdateProgressLabel.Text    = $"{(int)(p * 100)}%";
                    UpdateActionLabel.Text      = $"Downloading... {(int)(p * 100)}%";
                });
            });

            bool started = await UpdateService.DownloadAndInstallAsync(release, progress,
                log: msg => MainThread.BeginInvokeOnMainThread(
                    () => UpdateActionSub.Text = msg));

            if (!started)
            {
                // Permission was missing — settings opened for the user to grant it.
                // Reset the UI and show a prompt to come back and tap again.
                UpdateActionLabel.Text = "Install Update";
                UpdateActionSub.Text   = "Grant permission, then tap here again";
                await DisplayAlertAsync(
                    "Permission Required",
                    "Enable \"Install unknown apps\" for Shuka in the screen that just opened, then come back and tap Install Update again.",
                    "OK");
                return;
            }

            // The system installer takes over from here.
            UpdateActionLabel.Text = "Installer launched";
            UpdateActionSub.Text   = "Follow the system prompt to complete installation";
        }
        catch (Exception ex)
        {
            string msg = ex.Message;
            // "Package conflicts" means the installed APK has a different signing key
            // (e.g. a debug build installed via adb). User must uninstall first.
            if (msg.Contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE") ||
                msg.Contains("Package conflicts") ||
                msg.Contains("signatures do not match"))
            {
                await DisplayAlertAsync("Signature Mismatch",
                    "The installed version was signed with a different key (likely a debug build).\n\n" +
                    "Please uninstall Shuka first, then install the update.",
                    "OK");
            }
            else
            {
                await DisplayAlertAsync("Download Failed", msg, "OK");
            }
            UpdateActionLabel.Text = "Install Update";
            UpdateActionSub.Text   = "Tap to retry";
        }
        finally
        {
            _isUpdating                   = false;
            UpdateChevron.IsVisible       = true;
            
            // Animate progress stack disappearance
            await Task.WhenAll(
                UpdateProgressStack.FadeToAsync(0, 200),
                UpdateProgressStack.ScaleToAsync(0.8, 200)
            );
            UpdateProgressStack.IsVisible = false;
            UpdateProgressBar.Progress    = 0;
        }
    }

    private void SetUpdateUI(bool checking)
    {
        UpdateActionLabel.Text = checking ? "Checking..." : "Check for Updates";
        UpdateActionSub.Text   = checking ? "Contacting GitHub..." : "Tap to check GitHub releases";
        UpdateChevron.IsVisible = !checking;
    }

    // ── Bookmarks Backup & Restore ────────────────────────────────────────────

    /// <summary>Minimal DTO written to / read from the backup JSON.</summary>
    private sealed class BookmarkBackupEntry
    {
        [JsonPropertyName("url")]          public string        Url          { get; set; } = "";
        [JsonPropertyName("title")]        public string        Title        { get; set; } = "";
        [JsonPropertyName("siteName")]     public string        SiteName     { get; set; } = "";
        [JsonPropertyName("chapterCount")] public int           ChapterCount { get; set; }
        [JsonPropertyName("tags")]         public List<string>? Tags         { get; set; }
    }

    private static readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented = true,
    };

    private async void OnBackupBookmarksTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        await BookmarkService.Instance.LoadedTask;
        var allBookmarks = BookmarkService.Instance.GetExportSnapshot();
        if (allBookmarks.Count == 0)
        {
            await DisplayAlertAsync("Nothing to Backup",
                "You have no bookmarks saved yet.", "OK");
            return;
        }

        // Serialize to compact backup format
        var entries = allBookmarks.Select(b => new BookmarkBackupEntry
        {
            Url          = b.Url,
            Title        = b.Title,
            SiteName     = b.SiteName,
            ChapterCount = b.ChapterCount,
            Tags         = b.Tags != null ? new List<string>(b.Tags) : new List<string>(),
        }).ToList();

        string json = JsonSerializer.Serialize(entries, _jsonOpts);
        string suggestedName = $"shuka_bookmarks_{DateTime.Now:yyyy-MM-dd}.json";

        try
        {
#if ANDROID
            if (MainActivity.Instance is { } activity)
            {
                var uri = await activity.PickSaveFileAsync(suggestedName);
                if (uri == null) return;  // user cancelled

                activity.WriteStringToUri(uri, json);
                await DisplayAlertAsync("Backup Saved",
                    $"{allBookmarks.Count} bookmark(s) saved successfully.", "OK");
                return;
            }
#else
            // Non-Android fallback: ask for a path
            string defaultPath = System.IO.Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments),
                suggestedName);
            string? path = await DisplayPromptAsync(
                "Save Backup",
                "Enter the full path where the backup file will be saved:",
                initialValue: defaultPath, maxLength: 500, keyboard: Keyboard.Url);

            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Trim();

            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            await System.IO.File.WriteAllTextAsync(path, json);
            await DisplayAlertAsync("Backup Saved",
                $"{allBookmarks.Count} bookmark(s) saved to:\n{path}", "OK");
#endif
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Backup Failed",
                $"Could not save backup:\n{ex.Message}", "OK");
        }
    }

    /// <summary>Reads the JSON content for Restore — returns null if user cancelled.</summary>
    private async Task<string?> PickRestoreJsonAsync()
    {
#if ANDROID
        if (MainActivity.Instance is { } activity)
        {
            var uri = await activity.PickOpenFileAsync();
            if (uri == null) return null;  // user cancelled
            return activity.ReadUriToString(uri);
        }
#endif
        // Non-Android / fallback: prompt for path
        string? path = await DisplayPromptAsync(
            "Restore Backup",
            "Enter the full path of the backup JSON file:",
            maxLength: 500, keyboard: Keyboard.Url);
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!System.IO.File.Exists(path.Trim()))
        {
            await DisplayAlertAsync("File Not Found",
                "The specified file does not exist.", "OK");
            return null;
        }
        return await System.IO.File.ReadAllTextAsync(path.Trim());
    }

    private async void OnRestoreBookmarksTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        string? json;
        try
        {
            json = await PickRestoreJsonAsync();
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Read Failed",
                $"Could not read backup file:\n{ex.Message}", "OK");
            return;
        }

        if (json == null) return; // user cancelled
        // Parse
        List<BookmarkBackupEntry> entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<BookmarkBackupEntry>>(json, _jsonOpts)
                      ?? new List<BookmarkBackupEntry>();
        }
        catch
        {
            await DisplayAlertAsync("Invalid File",
                "The selected file does not appear to be a valid Shuka bookmark backup.", "OK");
            return;
        }

        if (entries.Count == 0)
        {
            await DisplayAlertAsync("Empty Backup",
                "The backup file contains no bookmarks.", "OK");
            return;
        }

        // Separate into new vs. duplicates
        await BookmarkService.Instance.LoadedTask;
        var service    = BookmarkService.Instance;
        var newEntries = new List<BookmarkBackupEntry>();
        var duplicates = new List<BookmarkBackupEntry>();

        foreach (var entry in entries)
        {
            if (service.IsBookmarked(entry.Url))
                duplicates.Add(entry);
            else
                newEntries.Add(entry);
        }

        static BookmarkItem ToBookmarkItem(BookmarkBackupEntry entry, BookmarkItem? existingBm = null)
        {
            var tags = entry.Tags != null
                ? entry.Tags.Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : (existingBm?.Tags != null ? new List<string>(existingBm.Tags) : new List<string>());

            return new BookmarkItem
            {
                Url          = entry.Url,
                Title        = entry.Title,
                SiteName     = entry.SiteName,
                ChapterCount = entry.ChapterCount,
                Author       = existingBm?.Author ?? "",
                BookmarkedAt = existingBm?.BookmarkedAt ?? DateTime.Now,
                Tags         = tags,
            };
        }

        // Restore the non-duplicate entries silently
        foreach (var entry in newEntries)
        {
            service.RestoreBookmark(ToBookmarkItem(entry), replace: false);
        }

        int added    = newEntries.Count;
        int replaced = 0;
        int skipped     = 0;
        bool skipAll    = false;
        bool replaceAll = false;

        // Handle duplicates one by one via the in-page sheet
        foreach (var entry in duplicates)
        {
            if (skipAll)
            {
                skipped++;
                continue;
            }

            var existingBm = service.Bookmarks
                .FirstOrDefault(b => string.Equals(b.Url, entry.Url,
                    StringComparison.OrdinalIgnoreCase));

            if (replaceAll)
            {
                service.RestoreBookmark(ToBookmarkItem(entry, existingBm), replace: true);
                replaced++;
                continue;
            }

            string? choice = await ShowDuplicateSheetAsync(entry, existingBm);

            switch (choice)
            {
                case "replace":
                    service.RestoreBookmark(ToBookmarkItem(entry, existingBm), replace: true);
                    replaced++;
                    break;

                case "replace_all":
                    service.RestoreBookmark(ToBookmarkItem(entry, existingBm), replace: true);
                    replaced++;
                    replaceAll = true;
                    break;

                case "skip_all":
                    skipAll = true;
                    skipped++;
                    break;

                default: // "keep" or dismissed
                    skipped++;
                    break;
            }
        }

        string summary = $"{added} added, {replaced} replaced, {skipped} skipped.";
        await DisplayAlertAsync("Restore Complete", summary, "OK");
    }

    // ── Duplicate Resolution Sheet ────────────────────────────────────────────

    private void UpdateDuplicateSheetMargin()
    {
        double bottomInset = 16;
#if ANDROID
        if (MainActivity.Instance is { } activity)
            bottomInset = Math.Max(bottomInset, activity.GetOverlayBottomInsetDip(14));
#endif
        DuplicateSheet.Margin = new Thickness(12, 0, 12, bottomInset);
    }

    private Task<string?> ShowDuplicateSheetAsync(BookmarkBackupEntry entry, BookmarkItem? existing)
    {
        if (_isDuplicateSheetOpen)
            return Task.FromResult<string?>(null);

        EnsureDuplicateSheet();
        _isDuplicateSheetOpen = true;
        _duplicateSheetTcs    = new TaskCompletionSource<string?>();

        // Populate labels
        DuplicateSheetTitle.Text = $"{entry.Title}  [{entry.SiteName}]";
        DuplicateSheetCurrentChapters.Text = (existing?.ChapterCount ?? 0).ToString();
        DuplicateSheetBackupChapters.Text  = entry.ChapterCount.ToString();

        UpdateDuplicateSheetMargin();

        DuplicateSheetOverlay.IsVisible = true;
        DuplicateSheetOverlay.Opacity   = 0;
        DuplicateSheet.Opacity          = 0;
        DuplicateSheet.TranslationY     = 28;

        _ = Task.WhenAll(
            DuplicateSheetOverlay.FadeToAsync(1, 160, Easing.CubicOut),
            DuplicateSheet.FadeToAsync(1, 180, Easing.CubicOut),
            DuplicateSheet.TranslateToAsync(0, 0, 180, Easing.CubicOut));

        return _duplicateSheetTcs.Task;
    }

    private async Task HideDuplicateSheetAsync(string? result)
    {
        if (!_isDuplicateSheetOpen) return;
        _isDuplicateSheetOpen = false;

        await Task.WhenAll(
            DuplicateSheet.FadeToAsync(0, 140, Easing.CubicIn),
            DuplicateSheet.TranslateToAsync(0, 24, 140, Easing.CubicIn),
            DuplicateSheetOverlay.FadeToAsync(0, 140, Easing.CubicIn));
        DuplicateSheetOverlay.IsVisible = false;

        _duplicateSheetTcs?.TrySetResult(result);
        _duplicateSheetTcs = null;
    }

    private void OnDuplicateSheetOverlayTapped(object sender, TappedEventArgs e)
        => _ = HideDuplicateSheetAsync("keep");

    private void OnDuplicateSheetTapped(object sender, TappedEventArgs e) { /* swallow */ }

    private void OnDuplicateSheetCloseTapped(object sender, TappedEventArgs e)
        => _ = HideDuplicateSheetAsync("keep");

    private void OnDuplicateKeepTapped(object sender, TappedEventArgs e)
        => _ = HideDuplicateSheetAsync("keep");

    private void OnDuplicateReplaceTapped(object sender, TappedEventArgs e)
        => _ = HideDuplicateSheetAsync("replace");

    private void OnDuplicateReplaceAllTapped(object sender, TappedEventArgs e)
        => _ = HideDuplicateSheetAsync("replace_all");

    private void OnDuplicateSkipAllTapped(object sender, TappedEventArgs e)
        => _ = HideDuplicateSheetAsync("skip_all");

    // ── Complete Backup & Restore ─────────────────────────────────────────────

    /// <summary>Names of the JSON entries inside a complete backup zip.</summary>
    private const string BackupKeyBookmarks = BackupService.BackupKeyBookmarks;
    private const string BackupKeyHistory   = BackupService.BackupKeyHistory;
    private const string BackupKeyDownloads = BackupService.BackupKeyDownloads;
    private const string BackupKeyPins      = BackupService.BackupKeyPins;
    private const string BackupCoversPrefix = BackupService.BackupCoversPrefix;

    private static string CoversDirPath => BackupService.CoversDirPath;

    // ── Backup sub-section toggles ────────────────────────────────────────────

    private async void OnToggleAutoBackupSectionTapped(object sender, TappedEventArgs e)
    {
        bool shouldOpen = !AutoBackupContent.IsVisible;
        AutoBackupContent.CancelAnimations();
        AutoBackupContent.IsVisible = shouldOpen;
        AutoBackupChevron.Text = shouldOpen ? "\uE316" : "\uE313";
        _ = AnimateHeaderTapAsync(AutoBackupHeaderRow);

        if (shouldOpen)
        {
            RefreshAutoBackupSection();
            AutoBackupContent.Opacity = 0;
            await AutoBackupContent.FadeToAsync(1, 160, Easing.CubicOut);
        }
    }

    private async void OnToggleManualBackupSectionTapped(object sender, TappedEventArgs e)
    {
        bool shouldOpen = !ManualBackupContent.IsVisible;
        ManualBackupContent.CancelAnimations();
        ManualBackupContent.IsVisible = shouldOpen;
        ManualBackupChevron.Text = shouldOpen ? "\uE316" : "\uE313";
        _ = AnimateHeaderTapAsync(ManualBackupHeaderRow);

        if (shouldOpen)
        {
            ManualBackupContent.Opacity = 0;
            await ManualBackupContent.FadeToAsync(1, 160, Easing.CubicOut);
        }
    }

    // ── Automatic Backup settings ─────────────────────────────────────────────

    private void RefreshAutoBackupSection()
    {
        bool enabled = BackupService.IsAutoBackupEnabled;
        int value = BackupService.IntervalValue;
        var unit = BackupService.IntervalUnit;
        string intervalText = BackupService.FormatInterval(value, unit);

        BackupSummaryLabel.Text = enabled
            ? $"Auto · {intervalText}"
            : "Full app backup & restore (.zip)";

        if (!_backupLoaded)
            return;

        _isInitializingAutoBackup = true;
        try
        {
            AutoBackupSwitch.IsToggled = enabled;
            AutoBackupValueEntry.Text = value.ToString();

            AutoBackupFrequencyLabel.Text = intervalText;
            RefreshAutoBackupUnitButtons();

            string locationDisplay = BackupService.GetBackupLocationDisplay();
            AutoBackupLocationLabel.Text = locationDisplay;
            AutoBackupResetFolderRow.IsVisible = BackupService.HasCustomLocation;

            string folderShort = BackupService.HasCustomLocation ? "Custom folder" : "Default Shuka folder";
            AutoBackupHeaderSummaryLabel.Text = enabled
                ? $"{intervalText} · {folderShort}"
                : "Off · tap to configure";

            var lastUtc = BackupService.LastBackupUtc;
            string lastStatus = BackupService.LastBackupStatus;
            if (lastUtc != null)
            {
                string localLast = lastUtc.Value.ToLocalTime().ToString("MMM d, yyyy h:mm tt");
                AutoBackupLastLabel.Text = lastStatus.StartsWith("Failed:", StringComparison.OrdinalIgnoreCase)
                    ? $"Last backup: {localLast} ({lastStatus})"
                    : $"Last backup: {localLast}";
            }
            else
            {
                AutoBackupLastLabel.Text = string.IsNullOrWhiteSpace(lastStatus)
                    ? "Last backup: Never"
                    : $"Last backup: {lastStatus}";
            }

            if (enabled)
            {
                var nextUtc = BackupService.NextBackupUtc;
                AutoBackupNextLabel.Text = nextUtc != null
                    ? $"Next backup: {nextUtc.Value.ToLocalTime():MMM d, yyyy h:mm tt}"
                    : "Next backup: Scheduled";
            }
            else
            {
                AutoBackupNextLabel.Text = "Next backup: Off";
            }
        }
        finally
        {
            _isInitializingAutoBackup = false;
        }
    }

    private void RefreshAutoBackupUnitButtons()
    {
        if (!_backupLoaded)
            return;

        var res = Application.Current!.Resources;
        var activeBg     = (Color)res["AccentContainer"];
        var activeStroke = (Color)res["AccentLight"];
        var activeText   = (Color)res["AccentLight"];
        var idleBg       = (Color)res["BgInput"];
        var idleStroke   = (Color)res["Stroke"];
        var idleText     = (Color)res["TextSecondary"];

        var selectedUnit = BackupService.IntervalUnit;

        void Style(Border border, Label label, AutoBackupUnit unit)
        {
            bool selected = selectedUnit == unit;
            border.BackgroundColor = selected ? activeBg : idleBg;
            border.Stroke = selected ? activeStroke : idleStroke;
            label.TextColor = selected ? activeText : idleText;
        }

        Style(AutoBackupUnitHoursBorder,  AutoBackupUnitHoursLabel,  AutoBackupUnit.Hours);
        Style(AutoBackupUnitDaysBorder,   AutoBackupUnitDaysLabel,   AutoBackupUnit.Days);
        Style(AutoBackupUnitMonthsBorder, AutoBackupUnitMonthsLabel, AutoBackupUnit.Months);
    }

    private async void OnAutoBackupToggled(object sender, ToggledEventArgs e)
    {
        if (_isInitializingAutoBackup) return;

        if (e.Value)
        {
            // Ask user first where to save automatic backups if no custom location is configured.
            if (!BackupService.HasCustomLocation)
            {
                bool pickFolder = await DisplayAlertAsync(
                    "Backup Location",
                    "Choose where automatic backups should be saved. If you skip, Shuka will save them in the default Shuka folder (Downloads/Shuka).",
                    "Choose Folder",
                    "Use Default");

                if (pickFolder)
                    await PickAutoBackupFolderAsync(showSavedAlert: false);
            }

            BackupService.IsAutoBackupEnabled = true;
        }
        else
        {
            BackupService.IsAutoBackupEnabled = false;
        }

        RefreshAutoBackupSection();
    }

    private void OnAutoBackupDecrementTapped(object sender, TappedEventArgs e)
    {
        int current = ParseAutoBackupEntryValue();
        int next = BackupService.ClampIntervalValue(current - 1, BackupService.IntervalUnit);
        BackupService.SetSchedule(next, BackupService.IntervalUnit);
        RefreshAutoBackupSection();
    }

    private void OnAutoBackupIncrementTapped(object sender, TappedEventArgs e)
    {
        int current = ParseAutoBackupEntryValue();
        int next = BackupService.ClampIntervalValue(current + 1, BackupService.IntervalUnit);
        BackupService.SetSchedule(next, BackupService.IntervalUnit);
        RefreshAutoBackupSection();
    }

    private void OnAutoBackupValueUnfocused(object sender, FocusEventArgs e) => ApplyAutoBackupEntryValue();

    private void OnAutoBackupValueCompleted(object sender, EventArgs e) => ApplyAutoBackupEntryValue();

    private int ParseAutoBackupEntryValue()
    {
        if (int.TryParse(AutoBackupValueEntry.Text?.Trim(), out int parsed) && parsed >= 1)
            return parsed;
        return BackupService.IntervalValue;
    }

    private void ApplyAutoBackupEntryValue()
    {
        if (_isInitializingAutoBackup) return;
        int val = BackupService.ClampIntervalValue(ParseAutoBackupEntryValue(), BackupService.IntervalUnit);
        BackupService.SetSchedule(val, BackupService.IntervalUnit);
        RefreshAutoBackupSection();
    }

    private void OnAutoBackupUnitTapped(object sender, TappedEventArgs e)
    {
        if (sender is not Element element ||
            !Enum.TryParse<AutoBackupUnit>(element.ClassId, out var unit))
            return;

        int current = ParseAutoBackupEntryValue();
        int clamped = BackupService.ClampIntervalValue(current, unit);
        BackupService.SetSchedule(clamped, unit);
        RefreshAutoBackupSection();
    }

    private async Task<bool> PickAutoBackupFolderAsync(bool showSavedAlert)
    {
#if ANDROID
        if (MainActivity.Instance is { } activity)
        {
            global::Android.Net.Uri? initialUri = null;
            try
            {
                initialUri = global::Android.Net.Uri.Parse(
                    "content://com.android.externalstorage.documents/tree/primary%3ADownload");
            }
            catch { }

            var treeUri = await activity.PickFolderAsync(initialUri);
            if (treeUri == null) return false;

            BackupService.SetCustomLocationFromUri(treeUri.ToString()!);
            if (showSavedAlert)
            {
                await DisplayAlertAsync("Backup Location Saved",
                    $"Automatic backups will be saved to:\n{BackupService.GetBackupLocationDisplay()}",
                    "OK");
            }
            return true;
        }
        return false;
#else
        string current = OutputDirectoryService.GetOutputDirectory();
        string? result = await DisplayPromptAsync(
            "Backup Location",
            "Enter the folder path where automatic backups will be saved:",
            initialValue: current, maxLength: 300, keyboard: Keyboard.Url);
        if (string.IsNullOrWhiteSpace(result)) return false;
        result = result.Trim();
        try
        {
            Directory.CreateDirectory(result);
            BackupService.SetCustomLocationFromUri(result);
            return true;
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Invalid Path", $"Could not create folder:\n{ex.Message}", "OK");
            return false;
        }
#endif
    }

    private async void OnChangeAutoBackupFolderTapped(object sender, TappedEventArgs e)
    {
        if (sender is Grid grid)
        {
            await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
            await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);
        }

        if (await PickAutoBackupFolderAsync(showSavedAlert: true))
            RefreshAutoBackupSection();
    }

    private async void OnResetAutoBackupFolderTapped(object sender, TappedEventArgs e)
    {
        if (sender is Grid grid)
        {
            await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
            await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);
        }

        BackupService.ResetToDefaultLocation();
        RefreshAutoBackupSection();
        await DisplayAlertAsync("Default Folder Set",
            $"Automatic backups will be saved to the default Shuka folder:\n{OutputDirectoryService.GetOutputDirectory()}",
            "OK");
    }

    private async void OnRunAutoBackupNowTapped(object sender, TappedEventArgs e)
    {
        if (_isAutoBackupRunning) return;

        if (sender is Grid grid)
        {
            await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
            await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);
        }

        _isAutoBackupRunning = true;
        AutoBackupRunNowLabel.Text = "Backing up...";
        try
        {
            var result = await BackupService.RunAutoBackupNowAsync(useLiveSnapshots: true);
            RefreshAutoBackupSection();

            if (result.Succeeded && result.Archive is { } a)
            {
                await DisplayAlertAsync("Backup Saved",
                    $"Automatic backup saved to:\n{result.LocationDescription}\n\n" +
                    $"Contents: {a.BookmarkCount} bookmark(s), {a.HistoryCount} history entr(y/ies), " +
                    $"{a.DownloadCount} download(s), {a.CoverCount} cover image(s), {a.PinCount} pinned source(s).",
                    "OK");
            }
            else
            {
                await DisplayAlertAsync("Backup Failed",
                    result.ErrorMessage ?? "Could not save automatic backup.",
                    "OK");
            }
        }
        finally
        {
            _isAutoBackupRunning = false;
            AutoBackupRunNowLabel.Text = "Back Up Now";
        }
    }

    private async void OnCreateBackupTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        try
        {
            var archive = await BackupService.BuildBackupArchiveAsync(useLiveSnapshots: true);
            if (archive.ZipBytes.Length == 0)
            {
                await DisplayAlertAsync("Backup Failed", "Could not build backup archive.", "OK");
                return;
            }

            // ── Save to user-chosen location ─────────────────────────────────
#if ANDROID
            if (MainActivity.Instance is { } activity)
            {
                string suggestedName = $"shuka_backup_{DateTime.Now:yyyy-MM-dd}.zip";
                var uri = await activity.PickSaveFileAsync(suggestedName, "application/zip");
                if (uri == null) return;  // user cancelled

                await Task.Run(() => activity.WriteBytesToUri(uri, archive.ZipBytes));
                await DisplayAlertAsync("Backup Saved",
                    "Complete backup saved successfully.\n\n" +
                    $"Contents: {archive.BookmarkCount} bookmark(s), {archive.HistoryCount} history entr(y/ies), " +
                    $"{archive.DownloadCount} download(s), {archive.CoverCount} cover image(s), {archive.PinCount} pinned source(s).",
                    "OK");
                return;
            }
#else
            string defaultPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                $"shuka_backup_{DateTime.Now:yyyy-MM-dd}.zip");
            string? path = await DisplayPromptAsync(
                "Save Backup",
                "Enter the full path where the backup zip will be saved:",
                initialValue: defaultPath, maxLength: 500, keyboard: Keyboard.Url);

            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Trim();

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, archive.ZipBytes);
            await DisplayAlertAsync("Backup Saved",
                "Complete backup saved successfully.\n\n" +
                $"Contents: {archive.BookmarkCount} bookmark(s), {archive.HistoryCount} history entr(y/ies), " +
                $"{archive.DownloadCount} download(s), {archive.CoverCount} cover image(s), {archive.PinCount} pinned source(s).\n\n{path}",
                "OK");
#endif
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Backup Failed", $"Could not save backup:\n{ex.Message}", "OK");
        }
    }

    private async void OnRestoreBackupTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        bool confirm = await DisplayAlertAsync(
            "Restore Backup",
            "This will merge backup data into your current app. Existing data will not be deleted. Continue?",
            "Restore", "Cancel");
        if (!confirm) return;

        byte[] zipBytes;
        try
        {
#if ANDROID
            if (MainActivity.Instance is { } activity)
            {
                var uri = await activity.PickOpenFileAsync("application/zip");
                if (uri is null)
                {
                    // Retry with broad filter in case the picker filtered out zips
                    uri = await activity.PickOpenFileAsync("*/*");
                    if (uri is null) return; // user cancelled
                }
                zipBytes = await Task.Run(() => activity.ReadUriToBytes(uri));
            }
            else
            {
                return;
            }
#else
            string? path = await DisplayPromptAsync(
                "Restore Backup",
                "Enter the full path of the backup zip file:",
                maxLength: 500, keyboard: Keyboard.Url);
            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Trim();
            if (!File.Exists(path))
            {
                await DisplayAlertAsync("File Not Found", "The specified file does not exist.", "OK");
                return;
            }
            zipBytes = await File.ReadAllBytesAsync(path);
#endif
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Read Failed", $"Could not read backup file:\n{ex.Message}", "OK");
            return;
        }

        // ── Parse the archive ─────────────────────────────────────────────────
        string? bookmarksJson = null, historyJson = null, downloadsJson = null, pinsJson = null;
        var coverEntries = new List<(string FileName, byte[] Data)>();

        try
        {
            using var ms = new MemoryStream(zipBytes);
            using var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read);

            foreach (var entry in zip.Entries)
            {
                if (entry.Length == 0 && string.IsNullOrEmpty(entry.Name)) continue;

                using var s = entry.Open();
                switch (entry.FullName)
                {
                    case BackupKeyBookmarks:
                        using (var r = new StreamReader(s)) bookmarksJson = await r.ReadToEndAsync();
                        break;
                    case BackupKeyHistory:
                        using (var r = new StreamReader(s)) historyJson = await r.ReadToEndAsync();
                        break;
                    case BackupKeyDownloads:
                        using (var r = new StreamReader(s)) downloadsJson = await r.ReadToEndAsync();
                        break;
                    case BackupKeyPins:
                        using (var r = new StreamReader(s)) pinsJson = await r.ReadToEndAsync();
                        break;
                    default:
                        if (entry.FullName.StartsWith(BackupCoversPrefix, StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrEmpty(entry.Name))
                        {
                            using var cms = new MemoryStream();
                            await s.CopyToAsync(cms);
                            lock (coverEntries) coverEntries.Add((entry.Name, cms.ToArray()));
                        }
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Invalid Backup",
                $"The selected file does not appear to be a valid Shuka backup.\n{ex.Message}", "OK");
            return;
        }

        if (bookmarksJson == null && historyJson == null && downloadsJson == null && pinsJson == null && coverEntries.Count == 0)
        {
            await DisplayAlertAsync("Invalid Backup",
                "The selected file does not appear to be a valid Shuka backup.", "OK");
            return;
        }

        // ── Restore each section ──────────────────────────────────────────────
        int bmAdded = 0, histAdded = 0, dlAdded = 0, coversAdded = 0, pinAdded = 0;

        try
        {
            // Bookmarks — merge, keep existing
            if (!string.IsNullOrWhiteSpace(bookmarksJson))
            {
                var bookmarkItems = JsonSerializer.Deserialize<List<BookmarkItem>>(bookmarksJson) ?? new();
                foreach (var item in bookmarkItems)
                {
                    if (string.IsNullOrWhiteSpace(item.Url)) continue;
                    bool existed = BookmarkService.Instance.IsBookmarked(item.Url);
                    BookmarkService.Instance.RestoreBookmark(item, replace: false);
                    if (!existed) bmAdded++;
                }
            }

            // History — merge entries not already present (by URL)
            if (!string.IsNullOrWhiteSpace(historyJson))
            {
                var historyEntries = JsonSerializer.Deserialize<List<HistoryEntry>>(historyJson) ?? new();
                var toAdd = historyEntries
                    .Where(h => !string.IsNullOrWhiteSpace(h.Url) &&
                                !HistoryService.Instance.Entries.Any(e =>
                                    string.Equals(e.Url, h.Url, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                if (toAdd.Count > 0)
                {
                    // Bulk-add with a single Reset notification instead of one Insert per entry,
                    // which posted thousands of UI dispatches and caused an ANR on large backups.
                    // Covers are restored separately below.
                    await MainThread.InvokeOnMainThreadAsync(
                        () => HistoryService.Instance.Entries.AddRange(toAdd));
                    histAdded = toAdd.Count;

                    await HistoryService.Instance.UnDismissRangeAsync(toAdd);
                    await HistoryService.Instance.SaveAsync();
                }
            }

            // Downloads — merge queue items not already present (by URL)
            if (!string.IsNullOrWhiteSpace(downloadsJson))
            {
                var downloadItems = JsonSerializer.Deserialize<List<DownloadItem>>(downloadsJson) ?? new();
                var toAdd = downloadItems
                    .Where(d => !string.IsNullOrWhiteSpace(d.Url) &&
                                !DownloadManager.Instance.Downloads.Any(x =>
                                    string.Equals(x.Url, d.Url, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                foreach (var item in toAdd)
                {
                    item.ResetCts();
                    if (item.Status is DownloadStatus.Downloading or DownloadStatus.Resuming
                        or DownloadStatus.Pending or DownloadStatus.WaitingForCF)
                    {
                        item.Status = DownloadStatus.Paused;
                        item.StatusText = "Paused (restored from backup)";
                    }
                    dlAdded++;
                }
                if (toAdd.Count > 0)
                {
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        foreach (var item in toAdd)
                            DownloadManager.Instance.Downloads.Insert(0, item);
                    });
                    await DownloadManager.Instance.SaveQueueAsync(includeExternalBackup: false);
                }
            }

            // Pinned sources — merge with existing
            if (!string.IsNullOrWhiteSpace(pinsJson))
            {
                var pins = JsonSerializer.Deserialize<List<string>>(pinsJson) ?? new();
                string current = Preferences.Default.Get("discover_pinned_sources", "");
                var merged = current
                    .Split('|', StringSplitOptions.RemoveEmptyEntries)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => p.Trim())
                    .ToList();

                foreach (var pin in pins)
                {
                    if (string.IsNullOrWhiteSpace(pin)) continue;
                    if (!merged.Contains(pin, StringComparer.OrdinalIgnoreCase))
                    {
                        merged.Add(pin);
                        pinAdded++;
                    }
                }
                Preferences.Default.Set("discover_pinned_sources", string.Join("|", merged));
            }

            // Covers — copy files back, skip existing
            try
            {
                Directory.CreateDirectory(CoversDirPath);
                foreach (var (fileName, data) in coverEntries)
                {
                    // Basic sanitization: only a flat filename is allowed
                    string safeName = Path.GetFileName(fileName);
                    if (string.IsNullOrEmpty(safeName) || safeName == "." || safeName == "..") continue;

                    string target = Path.Combine(CoversDirPath, safeName);
                    if (File.Exists(target)) continue;

                    await File.WriteAllBytesAsync(target, data);
                    coversAdded++;
                }
            }
            catch { /* covers are optional — don't fail the restore */ }

            // Refresh history cover availability flags now that covers exist
            MainThread.BeginInvokeOnMainThread(() =>
            {
                foreach (var entry in HistoryService.Instance.Entries)
                    entry.IsCoverAvailable = !string.IsNullOrWhiteSpace(entry.CoverLocalPath)
                        && File.Exists(entry.CoverLocalPath);
            });
        }
        catch (Exception ex)
        {
            await DisplayAlertAsync("Restore Failed",
                $"Backup was partially restored.\n{ex.Message}", "OK");
            return;
        }

        await DisplayAlertAsync("Restore Complete",
            $"Restored: {bmAdded} bookmark(s), {histAdded} history entr(y/ies), " +
            $"{dlAdded} download(s), {coversAdded} cover image(s), {pinAdded} pinned source(s).\n\n" +
            "Existing items were kept. Bookmarks and Discover will show the merged results.",
            "OK");
    }

    // ── Support ───────────────────────────────────────────────────────────────

    private async void OnBugReportTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        try { await Launcher.Default.OpenAsync(new Uri("https://github.com/seizue/Shuka/issues/new")); }
        catch { await DisplayAlertAsync("Error", "Could not open browser.", "OK"); }
    }

    private async void OnAboutTapped(object sender, TappedEventArgs e)
    {
        // Button press animation
        var grid = (Grid)sender;
        await grid.ScaleToAsync(0.95, 100, Easing.CubicOut);
        await grid.ScaleToAsync(1.0, 100, Easing.CubicOut);

        var topPage = Shell.Current?.Navigation?.NavigationStack?.LastOrDefault();
        if (topPage is AboutPage)
            return;

        await Navigation.PushAsync(new AboutPage());
    }
}
