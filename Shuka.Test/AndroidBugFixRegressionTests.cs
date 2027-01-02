using System.Text.RegularExpressions;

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

    [Fact]
    public void SourceBrowsePage_Top500_forwards_cancellation_token()
    {
        string src = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");

        Assert.Contains("GetTop500PageAsync(_source, _page, linkedCts.Token)", src);
        Assert.Contains("GetTop500PageAsync(IBrowsableAdapter source, int page, CancellationToken ct)", src);
    }

    [Fact]
    public void NovelCardBuilder_checks_navigation_stack_before_creating_WebBrowsePage()
    {
        string src = Read("Shuka.Android/Controls/NovelCardBuilder.cs");
        string normalized = src.Replace("\r\n", "\n");

        int navCheck = normalized.IndexOf("if (nav != null && !(nav.NavigationStack?.LastOrDefault() is WebBrowsePage))", StringComparison.Ordinal);
        int webCtor  = normalized.IndexOf("var webPage = new WebBrowsePage(novel.Url)", StringComparison.Ordinal);

        Assert.True(navCheck >= 0);
        Assert.True(webCtor > navCheck);
    }

    [Fact]
    public void DownloadForegroundService_uses_MainActivity_fallback_and_disjoint_done_notification_ids()
    {
        string src = Read("Shuka.Android/Platforms/Android/DownloadForegroundService.cs");

        Assert.DoesNotContain("?? new Intent(ctx, typeof(DownloadForegroundService))", src);
        Assert.Contains("?? new Intent(ctx, typeof(global::Shuka.Android.MainActivity))", src);
        Assert.Contains("DoneNotificationBase = 20000", src);
    }

    [Fact]
    public void Browser_pages_cancel_BookInfoPanel_when_popped_and_lock_site_detection_cache()
    {
        string webBrowse = Read("Shuka.Android/Pages/WebBrowsePage.xaml.cs");
        string webView   = Read("Shuka.Android/Controls/WebBrowserView.xaml.cs");

        Assert.Contains("CancelBookInfoIfPopped", webBrowse);
        Assert.Contains("_siteDetectionCacheLock", webView);
    }

    [Fact]
    public void SettingsPage_guards_update_checks_and_normalizes_restored_download_statuses()
    {
        string src = Read("Shuka.Android/Pages/SettingsPage.xaml.cs");

        Assert.Contains("_isCheckingUpdate", src);
        Assert.Contains("DownloadStatus.Paused", src);
        Assert.Contains("Paused (restored from backup)", src);
    }

    [Fact]
    public void TabTransition_hides_outgoing_tabs_guards_pending_slide_and_blocks_reentrant_taps()
    {
        string tabTransition = Read("Shuka.Android/Behaviors/TabTransition.cs");
        string customTabBar  = Read("Shuka.Android/Controls/CustomTabBar.xaml.cs");
        string mainPage      = Read("Shuka.Android/Pages/MainPage.xaml.cs");

        Assert.Contains("_hasPendingSlide", tabTransition);
        Assert.Contains("PrepareForTabLeave", tabTransition);
        Assert.Contains("_isNavigating", customTabBar);
        Assert.Contains("PrepareForTabLeave", mainPage);
        Assert.Contains("TranslateToAsync(targetX, 0, SlideMs", customTabBar);
    }

    [Fact]
    public void BookmarksPage_hides_custom_tab_bar_and_restores_on_pop()
    {
        string bookmarks = Read("Shuka.Android/Pages/BookmarksPage.xaml.cs");
        string webView   = Read("Shuka.Android/Controls/WebBrowserView.xaml.cs");

        Assert.Contains("SetTabBarVisible(false)", bookmarks);
        Assert.Contains("SetTabBarVisible(true)", bookmarks);
        Assert.Contains("is not Pages.BookmarksPage", webView);
    }

    [Fact]
    public void SourceBrowsePage_downscales_and_caches_non_hd_thumbnails_and_appends_incrementally()
    {
        string cacheService = Read("Shuka.Android/Services/CoverImageCacheService.cs");
        string collectionEx = Read("Shuka.Android/Services/ObservableCollectionEx.cs");
        string sourceBrowse = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");
        string sourceXaml   = Read("Shuka.Android/Pages/SourceBrowsePage.xaml");

        Assert.Contains("CreateScaledBitmap", cacheService);
        Assert.Contains("GetOrFetchThumbnailImageAsync", cacheService);
        Assert.Contains("NotifyCollectionChangedAction.Add", collectionEx);
        Assert.Contains("GetOrFetchThumbnailImageAsync", sourceBrowse);
        Assert.Contains("GetCachedThumbnailImage", sourceBrowse);
        Assert.Contains("SetItemAnimator(null)", sourceBrowse);
        Assert.Contains("ItemSizingStrategy=\"MeasureFirstItem\"", sourceXaml);
    }

    [Fact]
    public void ExternalBackupJson_writes_only_to_app_external_backups_folder()
    {
        string history    = Read("Shuka.Android/Services/HistoryService.cs");
        string queueStore = Read("Shuka.Android/Services/DownloadQueueStore.cs");

        Assert.Contains("GetExternalFilesDir(null)", history);
        Assert.Contains("Path.Combine(extRoot.AbsolutePath, \"backups\")", history);
        Assert.Contains("SaveExternalBackupFileAsync", history);
        Assert.Contains("SaveExternalBackupFileAsync", queueStore);
        Assert.DoesNotContain("GetExternalBackupDirs()", history);
        Assert.DoesNotContain("GetExternalBackupDirs()", queueStore);
        Assert.DoesNotContain("File.WriteAllTextAsync(backupPath", queueStore);
    }

    [Fact]
    public void UpdateRecovery_prompts_for_both_download_and_auto_backup_folder_grants()
    {
        string updateService = Read("Shuka.Android/Services/UpdateService.cs");
        string app           = Read("Shuka.Android/App.xaml.cs");

        // The revocation check must cover the auto-backup folder, not just the download folder.
        Assert.Contains("PrefKeyAutoBackupTreeUri = \"auto_backup_tree_uri\"", updateService);
        Assert.Contains("IsDownloadSafPermissionRevoked()", updateService);
        Assert.Contains("IsAutoBackupSafPermissionRevoked()", updateService);

        // The post-update prompt must consult both folders and guide the user to re-grant each.
        Assert.Contains("UpdateService.IsDownloadSafPermissionRevoked()", app);
        Assert.Contains("UpdateService.IsAutoBackupSafPermissionRevoked()", app);
        Assert.Contains("Auto-backup → Change Backup Folder", app);
    }

    [Fact]
    public void HistoryCards_and_HistoryPage_support_reading_progress_percentage()
    {
        string entry    = Read("Shuka.Android/Services/HistoryEntry.cs");
        string card     = Read("Shuka.Android/Pages/HistoryCard.cs");
        string pageXaml = Read("Shuka.Android/Pages/HistoryPage.xaml");
        string pageCs   = Read("Shuka.Android/Pages/HistoryPage.xaml.cs");

        Assert.Contains("public int      ReadProgress", entry);
        Assert.Contains("NotifyProgressChanged", card);
        Assert.Contains("ApplyProgress", card);
        Assert.Contains("_gridProgressBadge", card);
        Assert.Contains("_listProgressRow", card);
        Assert.Contains("_fileStatusDot", card);
        Assert.Contains("ProgressSheetOverlay", pageXaml);
        Assert.Contains("OptionsSheetMissingBanner", pageXaml);
        Assert.Contains("OptionsSheetScanBtn", pageXaml);
        Assert.Contains("OnProgressSaveTapped", pageCs);
        Assert.Contains("OnOptionsSheetScanTapped", pageCs);
    }

    [Fact]
    public void HistoryService_initializes_InitialDefaultTags_before_Instance_singleton()
    {
        string src = Read("Shuka.Android/Services/HistoryService.cs");

        int tagsIdx     = src.IndexOf("InitialDefaultTags =", StringComparison.Ordinal);
        int instanceIdx = src.IndexOf("public static readonly HistoryService Instance = new();", StringComparison.Ordinal);

        Assert.True(tagsIdx >= 0, "Expected InitialDefaultTags declaration in HistoryService.cs");
        Assert.True(instanceIdx >= 0, "Expected HistoryService.Instance declaration in HistoryService.cs");
        Assert.True(tagsIdx < instanceIdx, "InitialDefaultTags must be declared before Instance so LoadDefaultTags() does not see null.");
    }

    [Fact]
    public void HistoryPage_selection_action_bar_shows_Tags_icon_and_text()
    {
        string xaml = Read("Shuka.Android/Pages/HistoryPage.xaml").Replace("\r\n", "\n");

        int barStart = xaml.IndexOf("x:Name=\"SelectionActionBar\"", StringComparison.Ordinal);
        int barEnd   = xaml.IndexOf("<!-- Modal overlays are lazy-inflated", StringComparison.Ordinal);
        Assert.True(barStart >= 0 && barEnd > barStart);

        string bar = xaml[barStart..barEnd];
        int iconIdx = bar.IndexOf("Text=\"&#xE893;\"", StringComparison.Ordinal);
        int textIdx = bar.IndexOf("Text=\"Tags\"", StringComparison.Ordinal);
        int tapIdx  = bar.IndexOf("Tapped=\"OnTagSelectedTapped\"", StringComparison.Ordinal);

        Assert.True(iconIdx >= 0 && textIdx > iconIdx && tapIdx > textIdx);
    }

    [Fact]
    public void DownloadsPage_menu_sheet_uses_AccentLight_for_non_destructive_icons_and_keeps_TextPrimary_labels()
    {
        string xaml = Read("Shuka.Android/Pages/DownloadsPage.xaml").Replace("\r\n", "\n");

        int menuStart = xaml.IndexOf("x:Name=\"PageActionsSheetOverlay\"", StringComparison.Ordinal);
        int menuEnd   = xaml.IndexOf("x:Name=\"CategoryPickerOverlay\"", StringComparison.Ordinal);
        Assert.True(menuStart >= 0 && menuEnd > menuStart);

        string menu = xaml[menuStart..menuEnd];

        Assert.Contains("Text=\"&#xE034;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", menu);
        Assert.Contains("Text=\"&#xE037;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", menu);
        Assert.Contains("Text=\"&#xE872;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", menu);
        Assert.Contains("Text=\"&#xE164;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", menu);
        Assert.DoesNotContain("TextColor=\"{DynamicResource TextSecondary}\"", menu);
        Assert.Contains("Text=\"Pause All Downloads\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", menu);
        Assert.Contains("Text=\"Resume All Downloads\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", menu);
        Assert.Contains("Text=\"Clear Completed Downloads\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", menu);
        Assert.Contains("Text=\"Sort Downloads\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", menu);
    }

    [Fact]
    public void DownloadsPage_filter_by_status_sheet_uses_AccentLight_for_non_danger_icons()
    {
        string xaml = Read("Shuka.Android/Pages/DownloadsPage.xaml").Replace("\r\n", "\n");

        int pickerStart = xaml.IndexOf("x:Name=\"CategoryPickerOverlay\"", StringComparison.Ordinal);
        int pickerEnd   = xaml.IndexOf("x:Name=\"SortSheetOverlay\"", StringComparison.Ordinal);
        Assert.True(pickerStart >= 0 && pickerEnd > pickerStart);

        string picker = xaml[pickerStart..pickerEnd];

        Assert.Contains("Text=\"&#xE2C4;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", picker);
        Assert.Contains("Text=\"&#xE8B6;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", picker);
        Assert.Contains("Text=\"&#xE034;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", picker);
        Assert.Contains("Text=\"&#xE876;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource AccentLight}\"", picker);
        Assert.Contains("Text=\"&#xE5CD;\" FontFamily=\"MaterialSymbols\" FontSize=\"18\" TextColor=\"{DynamicResource Danger}\"", picker);
        Assert.Contains("Text=\"Downloading\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", picker);
        Assert.Contains("Text=\"Queued\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", picker);
        Assert.Contains("Text=\"Paused\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", picker);
        Assert.Contains("Text=\"Completed\" FontSize=\"13\" FontAttributes=\"Bold\" TextColor=\"{DynamicResource TextPrimary}\"", picker);
    }

    [Fact]
    public void BookmarksPage_filter_by_tag_sheet_uses_AccentLight_for_icons_and_keeps_TextPrimary_labels()
    {
        string cs = Read("Shuka.Android/Pages/BookmarksPage.xaml.cs").Replace("\r\n", "\n");

        int fnStart = cs.IndexOf("private Border CreateTagFilterRow(", StringComparison.Ordinal);
        int fnEnd   = cs.IndexOf("private void OnTagFilterSelectorTapped(", StringComparison.Ordinal);
        Assert.True(fnStart >= 0 && fnEnd > fnStart);

        string fn = cs[fnStart..fnEnd];

        Assert.Contains("icon.SetDynamicResource(Label.TextColorProperty, \"AccentLight\");", fn);
        Assert.DoesNotContain("icon.SetDynamicResource(Label.TextColorProperty, isActive ? \"AccentLight\" : \"TextSecondary\");", fn);
        Assert.Contains("title.SetDynamicResource(Label.TextColorProperty, \"TextPrimary\");", fn);
    }

    [Fact]
    public void SourceBrowsePage_card_options_sheet_uses_AccentLight_for_action_icons()
    {
        string xaml = Read("Shuka.Android/Pages/SourceBrowsePage.xaml").Replace("\r\n", "\n");

        int menuStart = xaml.IndexOf("x:Name=\"ImageContextMenuOverlay\"", StringComparison.Ordinal);
        int menuEnd   = xaml.IndexOf("x:Name=\"ImageActionToast\"", StringComparison.Ordinal);
        Assert.True(menuStart >= 0 && menuEnd > menuStart);

        string menu = xaml[menuStart..menuEnd];

        foreach (string label in new[]
        {
            "Fetch to Download",
            "Copy novel title",
            "Copy link address",
            "Open image in new tab",
            "Copy image",
            "Copy image URL"
        })
        {
            int labelIdx = menu.IndexOf($"Text=\"{label}\"", StringComparison.Ordinal);
            Assert.True(labelIdx >= 0, $"Expected option '{label}' in Card Options");
            int rowStart = menu.LastIndexOf("<Border ", labelIdx, StringComparison.Ordinal);
            string rowBeforeLabel = menu[rowStart..labelIdx];
            Assert.Contains("TextColor=\"{DynamicResource AccentLight}\"", rowBeforeLabel);
        }
    }

    [Fact]
    public void HistoryPage_rebuild_cover_from_file_uses_strict_epub_picker_and_allows_reselecting()
    {
        string xaml     = Read("Shuka.Android/Pages/HistoryPage.xaml").Replace("\r\n", "\n");
        string cs       = Read("Shuka.Android/Pages/HistoryPage.xaml.cs").Replace("\r\n", "\n");
        string activity = Read("Shuka.Android/Platforms/Android/MainActivity.cs").Replace("\r\n", "\n");

        // Strict EPUB picker without wildcard fallback
        Assert.Contains("bool strictMimeFilter = false", activity);
        Assert.Contains("if (!strictMimeFilter && mimeType == \"application/epub+zip\")", activity);
        Assert.Contains("PickOpenFileAsync(\"application/epub+zip\", requestWriteAccess: true, strictMimeFilter: true)", cs);
        Assert.Contains("EpubPathHelpers.IsAcceptedEpubFile(displayName, mime)", cs);

        // No */* fallback inside PickEpubFileForCoverRebuildAsync
        int pickStart = cs.IndexOf("private async Task<(string Uri, string DisplayName, Shuka.Core.EpubBasicMetadata Meta)?> PickEpubFileForCoverRebuildAsync()", StringComparison.Ordinal);
        int pickEnd   = cs.IndexOf("private static string? GetSafDisplayName(", StringComparison.Ordinal);
        Assert.True(pickStart >= 0 && pickEnd > pickStart);
        string pickFn = cs[pickStart..pickEnd];
        Assert.DoesNotContain("\"*/*\"", pickFn);

        // File row with Change button wired to reselect handler
        Assert.Contains("x:Name=\"RebuildCoverFileRow\"", xaml);
        Assert.Contains("x:Name=\"RebuildCoverSelectedFileLabel\"", xaml);
        Assert.Contains("Tapped=\"OnRebuildCoverChangeFileTapped\"", xaml);
        Assert.Contains("private async void OnRebuildCoverChangeFileTapped(", cs);
        Assert.Contains("RebuildCoverFileRow.IsVisible = true;", cs);
        Assert.Contains("RebuildCoverFileRow.IsVisible = false;", cs);
    }

    [Fact]
    public void HistoryPage_rebuild_cover_from_file_refreshes_matching_history_entries()
    {
        string cs = Read("Shuka.Android/Pages/HistoryPage.xaml.cs").Replace("\r\n", "\n");

        Assert.Contains("if (!savedAsCopy)", cs);
        Assert.Contains("await SyncMatchingHistoryEntriesCoverAsync(", cs);
        Assert.Contains("EpubPathHelpers.MatchesEpubTarget(", cs);
        Assert.Contains("await HistoryService.Instance.ReplaceCoverAsync(item, coverBytes, coverMime, newCoverUrl);", cs);
        Assert.Contains("NotifyDisplayEntry(item.Id, d => d.NotifyCoverChanged());", cs);
    }

    [Fact]
    public void Startup_defers_AppShell_tab_prewarm_and_loads_bookmarks_off_ui_thread()
    {
        string shell   = Read("Shuka.Android/AppShell.xaml.cs").Replace("\r\n", "\n");
        string service = Read("Shuka.Android/Services/BookmarkService.cs").Replace("\r\n", "\n");
        string page    = Read("Shuka.Android/Pages/BookmarksPage.xaml.cs").Replace("\r\n", "\n");
        string backup  = Read("Shuka.Android/Services/BackupService.cs").Replace("\r\n", "\n");

        Assert.Contains("_ = PrewarmTabsAsync();", shell);
        Assert.Contains("_mainPageFirstFrameTcs.Task", shell);
        Assert.DoesNotContain("Dispatcher.Dispatch(() =>", shell);

        Assert.Contains("_ = LoadBookmarksAsync();", service);
        Assert.Contains("public Task LoadedTask => _loadedTcs.Task;", service);
        Assert.Contains("await Task.Run(() =>", service);
        Assert.Contains("await BookmarkService.Instance.LoadedTask;", page);
        Assert.Contains("await BookmarkService.Instance.LoadedTask;", backup);
    }

    [Fact]
    public void Tab_pages_lock_header_row_height_use_sync_status_bar_padding_and_MainPage_badge_uses_opacity()
    {
        string appXaml      = Read("Shuka.Android/App.xaml");
        string appCs        = Read("Shuka.Android/App.xaml.cs");
        string mainXaml     = Read("Shuka.Android/Pages/MainPage.xaml");
        string mainCs       = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string downloads    = Read("Shuka.Android/Pages/DownloadsPage.xaml");
        string history      = Read("Shuka.Android/Pages/HistoryPage.xaml");
        string settings     = Read("Shuka.Android/Pages/SettingsPage.xaml");

        Assert.Contains("x:Key=\"StatusBarTopPadding\"", appXaml);
        Assert.Contains("ApplyStatusBarTopPadding();", appCs);
        Assert.Contains("GetIdentifier(\"status_bar_height\", \"dimen\", \"android\")", appCs);
        Assert.Contains("(px / (double)density) + 5", appCs);

        Assert.Contains("<Grid x:Name=\"RootGrid\" RowDefinitions=\"110,48,*\" Padding=\"{DynamicResource StatusBarTopPadding}\" Opacity=\"1\" SafeAreaEdges=\"None, None, None, SoftInput\">", mainXaml);
        Assert.Contains("<Grid x:Name=\"RootGrid\" RowDefinitions=\"110,Auto,*\" Padding=\"{DynamicResource StatusBarTopPadding}\" Opacity=\"0\" SafeAreaEdges=\"None, None, None, SoftInput\">", downloads);
        Assert.Contains("<Grid x:Name=\"RootGrid\" RowDefinitions=\"110,Auto,Auto,*\" Padding=\"{DynamicResource StatusBarTopPadding}\" Opacity=\"0\" SafeAreaEdges=\"None, None, None, SoftInput\">", history);
        Assert.Contains("<Grid x:Name=\"RootGrid\" RowDefinitions=\"110,*\" Padding=\"{DynamicResource StatusBarTopPadding}\" Opacity=\"0\" SafeAreaEdges=\"None, None, None, SoftInput\">", settings);

        foreach (string xaml in new[] { mainXaml, downloads, history, settings })
        {
            Assert.Contains("Padding=\"20,52,20,16\"", xaml);
            Assert.Contains("HeightRequest=\"110\"", xaml);
            Assert.Contains("SafeAreaEdges=\"None\"", xaml);
        }

        Assert.Contains("BookmarksBadge.Opacity = count > 0 ? 1 : 0;", mainCs);
        Assert.DoesNotContain("BookmarksBadge.IsVisible", mainCs);
    }

    [Fact]
    public void HistoryGrid_uses_tuned_recycler_pool_layout_free_progress_and_rgb565_thumbnails()
    {
        string service = Read("Shuka.Android/Services/HistoryService.cs");
        string card    = Read("Shuka.Android/Pages/HistoryCard.cs");
        string pageCs  = Read("Shuka.Android/Pages/HistoryPage.xaml.cs");

        Assert.Contains("private const int CoverThumbnailMaxEdge = 240;", service);
        Assert.Contains("Bitmap.Config.Rgb565", service);
        Assert.Contains("WarmCoverLookupCacheAsync", service);

        Assert.Contains("PlaceholderLilySource", card);
        Assert.Contains("_progressFillBar.ScaleX", card);
        Assert.Contains("_checkOverlay.Opacity", card);
        Assert.Contains("_coverImg.WidthRequest = innerW;", card);
        Assert.Contains("_coverImg.HeightRequest = innerH;", card);

        Assert.Contains("ConfigureCollectionViewRecycler(HistoryGridCollectionView, fixedItemSize: true, itemCacheSize: 8, maxPoolPerType: 28, prewarmPoolCount: 12);", pageCs);
        Assert.Contains("PrewarmRecyclerPoolAsync", pageCs);
        Assert.Contains("SetItemViewCacheSize(itemCacheSize);", pageCs);
        Assert.Contains("SetMaxRecycledViews(viewType, maxPoolPerType);", pageCs);
        Assert.Contains("await HistoryService.WarmCoverLookupCacheAsync(coverPaths);", pageCs);
        Assert.Contains("WarmAndRefreshThumbnailsAsync(coverPaths);", pageCs);
    }

    [Fact]
    public void DownloadsList_uses_tuned_recycler_pool_and_disables_reset_animator()
    {
        string pageCs = Read("Shuka.Android/Pages/DownloadsPage.xaml.cs");

        // The Downloads list recycles 100+ completed cards, so it needs the same RecyclerView
        // tuning as the History grid: no reset animator, an item-view cache, a per-type recycled
        // pool and a few spare ViewHolders.
        Assert.Contains("ConfigureCollectionViewRecycler(DownloadsCollectionView,", pageCs);
        Assert.Contains("fixedItemSize: false, itemCacheSize: 6, maxPoolPerType: 12, prewarmPoolCount: 6);", pageCs);
        Assert.Contains("PrewarmRecyclerPoolAsync", pageCs);
        Assert.Contains("SetItemAnimator(null);", pageCs);
        Assert.Contains("rv.HasFixedSize = fixedItemSize;", pageCs);
        Assert.Contains("SetItemViewCacheSize(itemCacheSize);", pageCs);
        Assert.Contains("SetMaxRecycledViews(viewType, maxPoolPerType);", pageCs);
    }

    [Fact]
    public void BookmarksGrid_uses_tuned_recycler_pool_file_backed_thumbnails_and_opacity_swaps()
    {
        string xaml   = Read("Shuka.Android/Pages/BookmarksPage.xaml");
        string pageCs = Read("Shuka.Android/Pages/BookmarksPage.xaml.cs");
        string card   = Read("Shuka.Android/Pages/BookmarkCard.cs");

        Assert.Contains("ItemSizingStrategy=\"MeasureFirstItem\"", xaml);
        Assert.DoesNotContain("RemainingItemsThresholdReached", xaml);

        Assert.Contains("ConfigureCollectionViewRecycler(BookmarksGridCollectionView, fixedItemSize: true, itemCacheSize: 8, maxPoolPerType: 28, prewarmPoolCount: 12);", pageCs);
        Assert.Contains("ConfigureCollectionViewRecycler(BookmarksListCollectionView, fixedItemSize: false, itemCacheSize: 6, maxPoolPerType: 10, prewarmPoolCount: 6);", pageCs);
        Assert.Contains("while (_isVisible && rv.IsAttachedToWindow)", pageCs);
        Assert.Contains("PrewarmRecyclerPoolAsync", pageCs);
        Assert.Contains("_displayedEntries.Reset(_allDisplayEntries);", pageCs);
        Assert.Contains("GetCachedThumbnailImage", pageCs);
        Assert.Contains("GetOrFetchThumbnailImageAsync", pageCs);

        Assert.Contains("PlaceholderLilySource", card);
        Assert.Contains("GetCachedThumbnailImage", card);
        Assert.Contains("_coverImg.WidthRequest = innerW;", card);
        Assert.Contains("_coverImg.HeightRequest = innerH;", card);
        Assert.Contains("_checkOverlay.Opacity = isSelected ? 1 : 0;", card);
    }

    [Fact]
    public void BookmarkCoverThumbnailCache_holds_a_full_library_without_evicting_disk_thumbs()
    {
        string cacheService = Read("Shuka.Android/Services/CoverImageCacheService.cs");

        // Eviction from the thumbnail LRU also deletes the on-disk thumbnail (RegisterThumbnailPath),
        // so the cap must exceed a full bookmark library. Below the bookmark count, scrolling past the
        // cap deletes covers already loaded and scrolling back re-downloads them over the network.
        Assert.Contains("private const int MaxCachedThumbnails = 600;", cacheService);
        Assert.Contains("File.Delete(evictedPath);", cacheService);
    }

    [Fact]
    public void SourceBrowsePage_locks_cover_dimensions_prewarms_recycler_pool_and_skips_http_semaphore_for_disk_thumbs()
    {
        string xaml         = Read("Shuka.Android/Pages/SourceBrowsePage.xaml");
        string cs           = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");
        string cacheService = Read("Shuka.Android/Services/CoverImageCacheService.cs");

        Assert.Contains("RemainingItemsThreshold=\"12\"", xaml);
        Assert.Contains("ConfigureNovelCollectionViewRecycler(NovelCollectionView, itemCacheSize: 8, maxPoolPerType: 28, prewarmPoolCount: 14);", cs);
        Assert.Contains("PrewarmRecyclerPoolAsync", cs);
        Assert.Contains("PlaceholderLilySource", cs);
        Assert.Contains("_coverImg.WidthRequest = innerW;", cs);
        Assert.Contains("_coverImg.HeightRequest = innerH;", cs);

        string normalizedCache = cacheService.Replace("\r\n", "\n");
        int diskCheckIdx = normalizedCache.IndexOf("string targetPath = GetThumbnailCacheFilePath(coverUrl);", StringComparison.Ordinal);
        int semWaitIdx   = normalizedCache.IndexOf("await _coverHttpSemaphore.WaitAsync(cancellationToken);", StringComparison.Ordinal);
        Assert.True(diskCheckIdx >= 0 && semWaitIdx > diskCheckIdx);
        Assert.Contains("if (targetImg.WidthRequest <= 0 || targetImg.HeightRequest <= 0)", cacheService);
    }

    [Fact]
    public void DiscoverSearch_routes_Jjwxc_via_SelectedSource_and_Settings_toggle_controls_Pinned_and_modal_visibility()
    {
        string mainXaml     = Read("Shuka.Android/Pages/MainPage.xaml");
        string mainCs       = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string settingsXaml = Read("Shuka.Android/Pages/SettingsPage.xaml").Replace("\r\n", "\n");
        string settingsCs   = Read("Shuka.Android/Pages/SettingsPage.xaml.cs");
        string sourcesCs    = Read("Shuka.Android/Controls/DiscoverSourcesController.cs");
        string controller   = Read("Shuka.Android/Controls/DiscoverSearchController.cs");
        string discover     = Read("Shuka.Core/DiscoverService.cs");

        // Chip next to Pinned Only was removed; Select Search Source modal + Settings toggle used instead.
        Assert.DoesNotContain("ChipJjwxcZhugong", mainXaml);
        Assert.DoesNotContain("OnChipJjwxcZhugongTapped", mainCs);
        Assert.Contains("x:Name=\"JjwxcBackBanner\"", mainXaml);
        Assert.Contains("OnJjwxcBackBannerTapped", mainCs);
        Assert.Contains("RefreshDiscoverSourcesState", mainCs);

        // Ad Blocker + JJWXC toggles now live together in the collapsible "Misc" card
        // (placed after Backup, before Update), default disabled.
        int adIdx     = settingsXaml.IndexOf("x:Name=\"AdBlockerSwitch\"", StringComparison.Ordinal);
        int jjwxcIdx  = settingsXaml.IndexOf("x:Name=\"JjwxcBrowseSwitch\"", StringComparison.Ordinal);
        int miscIdx   = settingsXaml.IndexOf("x:Name=\"MiscCard\"", StringComparison.Ordinal);
        int updateIdx = settingsXaml.IndexOf("x:Name=\"UpdateCard\"", StringComparison.Ordinal);
        Assert.True(miscIdx >= 0 && adIdx > miscIdx && jjwxcIdx > adIdx && updateIdx > jjwxcIdx);
        Assert.Contains("OnJjwxcBrowseToggled", settingsCs);
        Assert.Contains("DiscoverSourcesController.IsJjwxcEnabled", settingsCs);

        Assert.Contains("Preferences.Default.Get(PrefKeyJjwxcEnabled, false)", sourcesCs);
        Assert.Contains("IsSourceEnabled", sourcesCs);
        Assert.Contains("DiscoverService.GroupSourcesForBrowse(", sourcesCs);
        Assert.Contains("MakeSectionHeader(header)", sourcesCs);
        Assert.Contains("if (source is JjwxcBrowse)", discover);
        Assert.Contains("groups.Add((\"BROWSE\", browse))", discover);
        Assert.Contains("Text = \"Browse\"", sourcesCs);
        Assert.Contains(".Where(IsSourceEnabled)", sourcesCs);

        Assert.Contains("_sourcesController.SelectedSource is JjwxcBrowse", controller);
        Assert.Contains("RunJjwxcZhugongSearchAsync", controller);
        Assert.Contains("ReturnToJjwxcResults", controller);
        Assert.Contains("JjwxcBrowse.ExtractMirrorSearchTitle", controller);
        Assert.Contains("ExecuteSourceSearchAsync(", controller);
        Assert.Contains("s is not JjwxcBrowse", controller);
        Assert.Contains("new JjwxcBrowse()", discover);
    }

    [Fact]
    public void SourceBrowsePage_JjwxcZhugong_detail_sheet_provides_FindInSources_across_Global_Selected_Pinned()
    {
        string browseXaml = Read("Shuka.Android/Pages/SourceBrowsePage.xaml");
        string browseCs   = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");
        string sheetsCs   = Read("Shuka.Android/Controls/SourceBrowseSheetsController.cs");
        string mainCs     = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string searchCs   = Read("Shuka.Android/Controls/DiscoverSearchController.cs");

        Assert.Contains("x:Name=\"DetailTagsLabel\"", browseXaml);
        Assert.Contains("x:Name=\"DetailFindScopeRow\"", browseXaml);
        Assert.Contains("x:Name=\"DetailFindInSourcesBtn\"", browseXaml);
        Assert.Contains("OnDetailScopeGlobalTapped", browseCs);
        Assert.Contains("OnDetailScopeSelectedTapped", browseCs);
        Assert.Contains("OnDetailScopePinnedTapped", browseCs);
        Assert.Contains("OnDetailFindInSourcesTapped", browseCs);
        Assert.Contains("_source is JjwxcBrowse", browseCs);

        Assert.Contains("FindInSourcesFromDetailAsync", sheetsCs);
        Assert.Contains("SetFindScope", sheetsCs);
        Assert.Contains("JjwxcBrowse.ExtractMirrorSearchTitle", sheetsCs);
        Assert.Contains("_source is not JjwxcBrowse && !string.IsNullOrWhiteSpace(novelUrl)", sheetsCs);
        Assert.Contains("SearchDiscoverFromDetailAsync", mainCs);
        Assert.Contains("SearchFromExternalAsync", searchCs);
    }

    [Fact]
    public void SourceBrowsePage_Jjwxc_uses_grouped_checkable_filter_sheet_and_live_english_tags()
    {
        string browseXaml       = Read("Shuka.Android/Pages/SourceBrowsePage.xaml");
        string browseCs         = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");
        string filterController = Read("Shuka.Android/Controls/JjwxcFilterSheetController.cs");
        string jjwxcBrowse      = Read("Shuka.Core/Adapters/JjwxcBrowse.cs");

        Assert.Contains("x:Name=\"JjwxcFilterSheetOverlay\"", browseXaml);
        Assert.Contains("x:Name=\"JjwxcFilterGroupsHost\"", browseXaml);
        Assert.Contains("OnJjwxcFilterApplyTapped", browseCs);
        Assert.Contains("_filterController.BuildBrowseUrl(", browseCs);
        Assert.Contains("JjwxcBrowse.BuildFilterUrl(", filterController);

        Assert.Contains("JjwxcBrowse.FetchLiveTagsAsync", filterController);
        Assert.Contains("CreateMultiCheckSection", filterController);
        Assert.Contains("CreateTagsSection", filterController);
        Assert.Contains("BuildSheetStructureOnce", filterController);
        Assert.Contains("BuildCoverUrl(novelId)", jjwxcBrowse);
        Assert.Contains("JjwxcTagCatalog.TranslateTags", jjwxcBrowse);
    }

    [Fact]
    public void MainPage_search_results_use_virtualized_CollectionView_and_recycled_cover_loading()
    {
        string mainXaml         = Read("Shuka.Android/Pages/MainPage.xaml");
        string mainCs           = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string searchController = Read("Shuka.Android/Controls/DiscoverSearchController.cs");
        string searchCells      = Read("Shuka.Android/Controls/SearchResultCells.cs");

        Assert.Contains("x:Name=\"SearchResultsCollectionView\"", mainXaml);
        Assert.Contains("x:Name=\"SearchResultsFooterSpacer\"", mainXaml);
        Assert.DoesNotContain("x:Name=\"SearchResultsList\"", mainXaml);

        Assert.Contains("UiSearchResultsCollectionView", mainCs);
        Assert.DoesNotContain("UiSearchResultsList", mainCs);

        Assert.Contains("ObservableCollectionEx<SearchDisplayItem>", searchController);
        Assert.Contains("new SearchResultTemplateSelector(", searchController);
        Assert.Contains("SetItemAnimator(null)", searchController);
        Assert.Contains("SetItemViewCacheSize(", searchController);
        Assert.Contains("SetMaxRecycledViews(", searchController);

        Assert.Contains("GetCachedThumbnailImage", searchCells);
        Assert.Contains("GetOrFetchThumbnailImageAsync", searchCells);
        Assert.Contains("CancelCoverLoad", searchCells);
        Assert.Contains("Opacity", searchCells);
    }

    [Fact]
    public void DiscoverSearch_supports_multi_source_selection_in_SelectSearchSources_modal()
    {
        string mainXaml         = Read("Shuka.Android/Pages/MainPage.xaml");
        string mainCs           = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string sourcesCs        = Read("Shuka.Android/Controls/DiscoverSourcesController.cs");
        string searchController = Read("Shuka.Android/Controls/DiscoverSearchController.cs");
        string sheetsController = Read("Shuka.Android/Controls/SourceBrowseSheetsController.cs");

        Assert.Contains("x:Name=\"SourceSelectAllBtn\"", mainXaml);
        Assert.Contains("x:Name=\"SourceSelectClearBtn\"", mainXaml);
        Assert.Contains("x:Name=\"SourceSelectApplyBtn\"", mainXaml);
        Assert.Contains("OnSourceSelectApplyTapped", mainCs);
        Assert.Contains("SelectedDiscoverSourcesSummary", mainCs);

        Assert.Contains("PrefKeyLastSelectedSources", sourcesCs);
        Assert.Contains("SelectedSources", sourcesCs);
        Assert.Contains("ApplyPendingSourceSelectionAsync", sourcesCs);
        Assert.Contains("SelectAllPendingSources", sourcesCs);
        Assert.Contains("ClearPendingSources", sourcesCs);

        Assert.Contains("SelectedSources.Count == 1", searchController);
        Assert.Contains("isSingleSelectedSource", searchController);
        Assert.Contains("MergeAndRankResults(results, query)", searchController);
        Assert.Contains("SelectedDiscoverSourcesSummary", sheetsController);
    }

    [Fact]
    public void MainPage_search_result_download_shows_DiscoverQueuedBanner_and_updates_button_state()
    {
        string mainXaml    = Read("Shuka.Android/Pages/MainPage.xaml");
        string mainCs      = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string searchCells = Read("Shuka.Android/Controls/SearchResultCells.cs");

        Assert.Contains("x:Name=\"DiscoverQueuedBanner\"", mainXaml);
        Assert.Contains("x:Name=\"DiscoverQueuedBannerTitle\"", mainXaml);
        Assert.Contains("OnDiscoverQueuedBannerTapped", mainXaml);

        Assert.Contains("if (_discoverPanelLoaded && DiscoverPanel.IsVisible)", mainCs);
        Assert.Contains("ShowDiscoverQueuedBannerAsync", mainCs);
        Assert.Contains("DiscoverQueuedBanner.Margin", mainCs);

        Assert.Contains("UpdateDownloadButtonVisual", searchCells);
        Assert.Contains("FindMatchingDownloadFast", searchCells);
        Assert.Contains("Download started:", searchCells);
    }

    [Fact]
    public void DiscoverSearch_streams_completed_sources_immediately_with_pending_sources_at_bottom()
    {
        string discoverCore   = Read("Shuka.Core/DiscoverService.cs");
        string globalSearch   = Read("Shuka.Android/Services/GlobalSearchService.cs");
        string searchCells    = Read("Shuka.Android/Controls/SearchResultCells.cs");
        string searchCtrl     = Read("Shuka.Android/Controls/DiscoverSearchController.cs");

        Assert.Contains("SearchSourcesStreamingAsync(", discoverCore);
        Assert.Contains("onSourceCompleted?.Invoke(result)", discoverCore);
        Assert.Contains("SearchSourcesStreamingAsync(", globalSearch);
        Assert.Contains("Action<SourceSearchResult>? onSourceCompleted = null", globalSearch);

        Assert.Contains("SearchPendingHeaderItem", searchCells);
        Assert.Contains("SearchPendingSourceItem", searchCells);
        Assert.Contains("SearchPendingHeaderView", searchCells);
        Assert.Contains("SearchPendingSourceView", searchCells);
        Assert.Contains("HasSameCards(", searchCells);

        Assert.Contains("useStreaming", searchCtrl);
        Assert.Contains("OnStreamingSourceCompleted", searchCtrl);
        Assert.Contains("SyncNovelRowsInDisplayItems", searchCtrl);
        Assert.Contains("_pendingSourceItems", searchCtrl);
    }

    [Fact]
    public void DiscoverTab_prewarms_and_animates_without_mid_slide_rebuild_and_cleans_up_search_resources()
    {
        string mainCs       = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string sourcesCs    = Read("Shuka.Android/Controls/DiscoverSourcesController.cs");
        string statusCs     = Read("Shuka.Android/Services/SourceStatusService.cs");
        string searchCtrl   = Read("Shuka.Android/Controls/DiscoverSearchController.cs");
        string searchCells  = Read("Shuka.Android/Controls/SearchResultCells.cs");
        string globalSearch = Read("Shuka.Android/Services/GlobalSearchService.cs");

        // Pre-warm and build before sliding; use native ViewPropertyAnimator on Android and guard inset updates.
        Assert.Contains("EnsureDiscoverBuilt()", mainCs);
        Assert.Contains("_panelAnimGeneration", mainCs);
        Assert.Contains("_lastDiscoverBottomInset", mainCs);
        Assert.DoesNotContain("Dispatcher.Dispatch(() => _sourcesController.RebuildSourceList())", mainCs);

        // Batch card insertion and only notify UI when IsDown visibility changes.
        Assert.Contains("container.BatchBegin()", sourcesCs);
        Assert.Contains("container.BatchCommit()", sourcesCs);
        Assert.Contains("wasDown != isDown", statusCs);

        // Search cleanup & bounded cache & CTS disposal.
        Assert.Contains("MaxCacheEntries", globalSearch);
        Assert.Contains("cts.Dispose()", searchCtrl);
        Assert.Contains("_attachedRecyclerView.ChildViewAttachedToWindow -= _recyclerAttachedHandler", searchCtrl);
        Assert.Contains("Interlocked.CompareExchange(ref _coverCts, null, cts) == cts", searchCells);
        Assert.Contains("OnHandlerChanging(HandlerChangingEventArgs args)", searchCells);
    }

    [Fact]
    public void ShukaAndroid_cleans_up_page_card_service_and_platform_resources_to_prevent_leaks()
    {
        string downloadCard   = Read("Shuka.Android/Pages/DownloadCard.cs");
        string bookmarkCard   = Read("Shuka.Android/Pages/BookmarkCard.cs");
        string historyCard    = Read("Shuka.Android/Pages/HistoryCard.cs");
        string bookmarksPage  = Read("Shuka.Android/Pages/BookmarksPage.xaml.cs");
        string historyPage    = Read("Shuka.Android/Pages/HistoryPage.xaml.cs");
        string sourceBrowse   = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");
        string browseSheets   = Read("Shuka.Android/Controls/SourceBrowseSheetsController.cs");
        string webBrowse      = Read("Shuka.Android/Pages/WebBrowsePage.xaml.cs");
        string webBrowserView = Read("Shuka.Android/Controls/WebBrowserView.xaml.cs");
        string mainPage       = Read("Shuka.Android/Pages/MainPage.xaml.cs");
        string downloadItem   = Read("Shuka.Android/Services/DownloadItem.cs");
        string downloadMgr    = Read("Shuka.Android/Services/DownloadManager.cs");
        string jobService     = Read("Shuka.Android/Platforms/Android/AutoBackupJobService.cs");
        string backdropView   = Read("Shuka.Android/Platforms/Android/TabBarBackdropView.cs");
        string mainActivity   = Read("Shuka.Android/Platforms/Android/MainActivity.cs");

        // Cards detach PropertyChanged and cover loads on Handler disconnect.
        Assert.Contains("OnHandlerChanging(HandlerChangingEventArgs args)", downloadCard);
        Assert.Contains("_item.PropertyChanged -= OnItemPropertyChanged", downloadCard);
        Assert.Contains("OnHandlerChanging(HandlerChangingEventArgs args)", bookmarkCard);
        Assert.Contains("_entry.PropertyChanged -= OnEntryPropertyChanged", bookmarkCard);
        Assert.Contains("OnHandlerChanging(HandlerChangingEventArgs args)", historyCard);
        Assert.Contains("_display.PropertyChanged -= OnDisplayPropertyChanged", historyCard);

        // CollectionView RecyclerView handlers unsubscribe previous listener; search debounce CTS disposed.
        Assert.Contains("attachedRv.ChildViewAttachedToWindow -= attachedHandler", bookmarksPage);
        Assert.Contains("CancelAndDisposeSearchDebounce()", bookmarksPage);
        Assert.Contains("attachedRv.ChildViewAttachedToWindow -= attachedHandler", historyPage);
        Assert.Contains("CancelAndDisposeSearchDebounce()", historyPage);

        // SourceBrowsePage disposes DiscoverService, sheet CTSs, and card listeners on pop/disconnect.
        Assert.Contains("_service.Dispose()", sourceBrowse);
        Assert.Contains("_sheets.Cleanup()", sourceBrowse);
        Assert.Contains("attachedRv.ChildViewAttachedToWindow -= attachedHandler", sourceBrowse);
        Assert.Contains("OnHandlerChanging(HandlerChangingEventArgs args)", sourceBrowse);
        Assert.Contains("public void Cleanup()", browseSheets);

        // WebBrowsePage, WebBrowserView, MainPage, DownloadItem/Manager, JobService, and MainActivity clean up CTS & refs.
        Assert.Contains("Interlocked.CompareExchange(ref _bookInfoCts, null, cts) == cts", webBrowse);
        Assert.Contains("_lifecycleCts", webBrowserView);
        Assert.Contains("Interlocked.CompareExchange(ref _discoverQueuedCts, null, cts) == cts", mainPage);
        Assert.Contains("ResetCts()", downloadItem);
        Assert.Contains("CancelAndDisposeCts()", downloadItem);
        Assert.Contains("cookieRefreshCts.Dispose()", downloadMgr);
        Assert.Contains("Interlocked.CompareExchange(ref _cts, null, cts) == cts", jobService);
        Assert.Contains("_sources = []", backdropView);
        Assert.Contains("_folderPickerTcs?.TrySetResult(null)", mainActivity);
    }

    [Fact]
    public void SourceBrowsePage_wires_MtlNovel_and_pretranslated_grouped_filters_and_infinite_scroll()
    {
        string sourceBrowse = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");
        string factory      = Read("Shuka.Android/Controls/SourceFilterSheetFactory.cs");
        string groupedSheet = Read("Shuka.Android/Controls/GroupedFilterSheetController.cs");

        Assert.Contains("SourceFilterSheetFactory.TryCreate", sourceBrowse);
        Assert.Contains("_filterController.BuildBrowseUrl", sourceBrowse);
        Assert.Contains("MinViewportFillCount", sourceBrowse);
        Assert.Contains("_pendingLoadMore", sourceBrowse);
        Assert.Contains("MtlNovelBrowse => CreateMtlNovelController", factory);
        Assert.Contains("WtrLabBrowse => CreateWtrLabController", factory);
        Assert.Contains("MtlverseBrowse => CreateMtlverseController", factory);
        Assert.Contains("NoveldexBrowse => CreateNoveldexController", factory);
        Assert.Contains("ISourceFilterSheetController", groupedSheet);
    }

    [Fact]
    public void DiscoverSourcesController_groups_pretranslated_and_raw_chinese_sources()
    {
        string discoverSources = Read("Shuka.Android/Controls/DiscoverSourcesController.cs");

        Assert.Contains("DiscoverService.GroupSourcesForBrowse(", discoverSources);
        Assert.Contains("DiscoverService.GroupSourcesByLanguage(", discoverSources);
    }

    [Fact]
    public void SourceFilterSheetFactory_wires_raw_chinese_sources()
    {
        string factory = Read("Shuka.Android/Controls/SourceFilterSheetFactory.cs");

        foreach (string adapterName in new[]
        {
            "Sto9Browse", "ShubaBrowse", "IshukuBrowse", "YamiboBrowse",
            "ShukuBrowse", "ShubaowBrowse", "DmxsBrowse", "FushuwBrowse",
            "JpxsBrowse", "QuanbenBrowse", "CzBooksBrowse", "XbanxiaBrowse",
            "BiqugeTwBrowse",
        })
        {
            Assert.Contains(adapterName, factory);
        }
    }

    [Fact]
    public void CloudflareBrowse_does_not_abort_silent_bypass_on_fastpath_or_30s_timeout()
    {
        string bypass       = Read("Shuka.Android/Platform/WebViewCloudflareBypass.cs");
        string sourceBrowse = Read("Shuka.Android/Pages/SourceBrowsePage.xaml.cs");

        Assert.DoesNotContain("catch (OperationCanceledException) { throw; }", bypass);
        Assert.Contains("catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }", bypass);
        Assert.Contains("_source.RequiresCfBypass ? 65 : 90", sourceBrowse);
        Assert.Contains("browseTimeoutCts.IsCancellationRequested && !activeCts.IsCancellationRequested", sourceBrowse);
        Assert.Contains("timedOut && _source.RequiresCfBypass", sourceBrowse);
    }

    [Fact]
    public void Startup_tab_transitions_prewarm_native_views_sync_after_layout_and_keep_constructors_light()
    {
        string shell         = Read("Shuka.Android/AppShell.xaml.cs").Replace("\r\n", "\n");
        string mainPage      = Read("Shuka.Android/Pages/MainPage.xaml.cs").Replace("\r\n", "\n");
        string tabTransition = Read("Shuka.Android/Behaviors/TabTransition.cs").Replace("\r\n", "\n");
        string downloads     = Read("Shuka.Android/Pages/DownloadsPage.xaml.cs").Replace("\r\n", "\n");
        string history       = Read("Shuka.Android/Pages/HistoryPage.xaml.cs").Replace("\r\n", "\n");
        string settings      = Read("Shuka.Android/Pages/SettingsPage.xaml.cs").Replace("\r\n", "\n");
        string skeleton      = Read("Shuka.Android/Controls/HistoryLoadingSkeleton.xaml.cs").Replace("\r\n", "\n");

        // AppShell waits for MainPage's first frame, yields during active slides, and pre-realizes
        // native Android views + initial Measure/Layout before prewarming page data.
        Assert.Contains("NotifyMainPageFirstFrame", mainPage);
        Assert.Contains("PrewarmPlatformView", shell);
        Assert.Contains("page.ToPlatform(mauiContext)", shell);
        Assert.Contains("pv.Measure(", shell);
        Assert.Contains("pv.Layout(", shell);
        Assert.Contains("TabTransition.WaitForIdleAsync()", shell);

        // TabTransition waits for attach + PreDraw/layout completion and uses a hardware layer.
        Assert.Contains("ScheduleSlideAfterLayout", tabTransition);
        Assert.Contains("OneShotPreDrawListener", tabTransition);
        Assert.Contains("OneShotAttachListener", tabTransition);
        Assert.Contains(".WithLayer()", tabTransition);
        Assert.Contains("IsAnimating", tabTransition);
        Assert.Contains("WaitForIdleAsync", tabTransition);

        // Tab constructors stay light; background data population runs via PrewarmData* or OnAppearing.
        int dlCtorStart = downloads.IndexOf("public DownloadsPage()", StringComparison.Ordinal);
        int dlPrewarm   = downloads.IndexOf("internal void PrewarmData()", StringComparison.Ordinal);
        Assert.True(dlCtorStart >= 0 && dlPrewarm > dlCtorStart);
        Assert.DoesNotContain("RefreshUI(", downloads[dlCtorStart..dlPrewarm]);

        int histCtorStart = history.IndexOf("public HistoryPage()", StringComparison.Ordinal);
        int histPrewarm   = history.IndexOf("internal async Task PrewarmDataAsync()", StringComparison.Ordinal);
        Assert.True(histCtorStart >= 0 && histPrewarm > histCtorStart);
        Assert.DoesNotContain("LoadInitialBatch(", history[histCtorStart..histPrewarm]);

        int setCtorStart = settings.IndexOf("public SettingsPage()", StringComparison.Ordinal);
        int setEnsure    = settings.IndexOf("private void EnsureSectionContent(", StringComparison.Ordinal);
        Assert.True(setCtorStart >= 0 && setEnsure > setCtorStart);
        string settingsCtor = settings[setCtorStart..setEnsure];
        Assert.DoesNotContain("RefreshRadios(", settingsCtor);
        Assert.DoesNotContain("RefreshDownloadPath(", settingsCtor);
        Assert.DoesNotContain("RefreshAutoBackupSection(", settingsCtor);
        Assert.DoesNotContain("RefreshUpdateSection(", settingsCtor);
        Assert.DoesNotContain("UpdateTranslationStatus(", settingsCtor);

        // Skeleton shimmer waits until the control is loaded in the visual tree.
        Assert.Contains("OnSkeletonLoaded", skeleton);
        Assert.Contains("OnSkeletonUnloaded", skeleton);
        Assert.Contains("IsLoaded", skeleton);

        // Heavy modal sheets, DiscoverPanel, and collapsed Settings sections are lazy-inflated
        // from DataTemplates rather than instantiated during startup / initial tab prewarm.
        string appCs         = Read("Shuka.Android/App.xaml.cs").Replace("\r\n", "\n");
        string transSettings = Read("Shuka.Android/Services/TranslationSettings.cs").Replace("\r\n", "\n");
        string mainXaml      = Read("Shuka.Android/Pages/MainPage.xaml").Replace("\r\n", "\n");
        string dlXaml        = Read("Shuka.Android/Pages/DownloadsPage.xaml").Replace("\r\n", "\n");
        string histXaml      = Read("Shuka.Android/Pages/HistoryPage.xaml").Replace("\r\n", "\n");
        string setXaml       = Read("Shuka.Android/Pages/SettingsPage.xaml").Replace("\r\n", "\n");

        Assert.Contains("Task.Run(() =>", appCs);
        Assert.Contains("Task.Run(() => RunLoadAsync(tcs))", transSettings);
        Assert.Contains("PrewarmDiscover()", shell);

        Assert.Contains("x:Key=\"DiscoverPanelTemplate\"", mainXaml);
        Assert.Contains("x:Key=\"FileAccessSheetTemplate\"", mainXaml);
        Assert.Contains("x:Key=\"SourceSelectModalTemplate\"", mainXaml);
        Assert.Contains("EnsureDiscoverPanel()", mainPage);

        Assert.Contains("x:Key=\"OptionsSheetTemplate\"", dlXaml);
        Assert.Contains("x:Key=\"LogSheetTemplate\"", dlXaml);
        Assert.Contains("EnsureOptionsSheet()", downloads);

        Assert.Contains("x:Key=\"OptionsSheetTemplate\"", histXaml);
        Assert.Contains("x:Key=\"RebuildCoverSheetTemplate\"", histXaml);
        Assert.Contains("EnsureOptionsSheet()", history);

        Assert.Contains("x:Key=\"AppearanceContentTemplate\"", setXaml);
        Assert.Contains("x:Key=\"BackupContentTemplate\"", setXaml);
        Assert.Contains("x:Key=\"EngineSheetTemplate\"", setXaml);
        Assert.Contains("EnsureSectionContent(", settings);
    }

    [Fact]
    public void WtrLab_transient_bot_check_retries_without_escalating_to_cloudflare_ux()
    {
        string src = Read("Shuka.Android/Platform/WebViewCloudflareBypass.cs").Replace("\r\n", "\n");

        // The chapter wait reports an outcome so the wtr-lab paths can tell a rendered or
        // genuinely locked/not-released chapter from a transient Turnstile (no-content) result.
        Assert.Contains("private enum WtrLabChapterWaitResult", src);
        Assert.Contains("ContentReady,", src);
        Assert.Contains("Locked,", src);
        Assert.Contains("Retryable,", src);
        Assert.Contains("private static async Task<WtrLabChapterWaitResult> WaitForWtrLabChapterAsync(", src);

        // The DOM probe distinguishes a locked / not-logged-in page from rendered content.
        Assert.Contains("return 'locked';", src);
        Assert.Contains("? 'content' : 'wait';", src);
        Assert.Contains("return WtrLabChapterWaitResult.Retryable;", src);

        // Both wtr-lab call sites (persistent + one-shot WebView) consume the result.
        Assert.Equal(2, Regex.Matches(src, @"var wtrWait = await WaitForWtrLabChapterAsync\(").Count);

        // A genuine locked/not-released chapter still falls back to the raw page (skipped as
        // before). Every other no-content outcome is a plain retryable failure — NOT a
        // CloudflareExpiredException, which would pop the user-facing "Cloudflare verification"
        // flow for a site that is not Cloudflare-fronted (RequiresCfBypass == false).
        var branches = Regex.Matches(src,
            @"else if \(wtrWait == WtrLabChapterWaitResult\.Locked\)\s*\{(?<locked>[\s\S]*?)\n\s*\}\n\s*else\s*\{(?<retry>[\s\S]*?)\n\s*\}");
        Assert.Equal(2, branches.Count);
        foreach (Match m in branches)
        {
            Assert.Contains("GetPageHtmlAsync", m.Groups["locked"].Value);
            string retry = m.Groups["retry"].Value;
            Assert.Contains("TimeoutException", retry);
            Assert.DoesNotContain("CloudflareExpiredException", retry);
        }
    }

    [Fact]
    public void WtrLab_paces_chapter_fetches_even_when_translation_is_off()
    {
        // wtr-lab is English-only, so Shuka's translate-gated pacing never runs and chapters
        // are fetched back-to-back — which trips the site's per-request Turnstile rate limit.
        Assert.True(new Shuka.Core.Adapters.WtrLabAdapter().ChapterFetchDelayMs > 0);

        string iface = Read("Shuka.Core/Models.cs");
        Assert.Contains("int ChapterFetchDelayMs => 0;", iface);

        // BookService applies the adapter delay regardless of translation mode.
        string book = Read("Shuka.Core/BookService.cs").Replace("\r\n", "\n");
        Assert.Contains("int sourcePaceMs = book.Adapter.ChapterFetchDelayMs;", book);
        Assert.Contains("int delayMs = Math.Max(chDelayMs, sourcePaceMs);", book);
    }

    [Fact]
    public void Ishuku_reader_session_is_declared_by_the_adapter_and_established_by_the_fetcher_on_401()
    {
        // ishuku.net serves the first chapter without a session but answers 401
        // (chapter_session_required) for every later chapter until the client POSTs
        // /api/reader/session, which replies 204 with a books_reader cookie scoped Path=/api/.
        // Without this handshake the Android download/redownload path failed with
        // "Response status code does not indicate success: 401 (Unauthorized)".
        Assert.Equal("https://ishuku.net/api/reader/session",
            new Shuka.Core.Adapters.IshukuAdapter().ReaderSessionUrl);

        string iface = Read("Shuka.Core/Models.cs");
        Assert.Contains("string? ReaderSessionUrl => null;", iface);

        // HttpFetcher establishes the session on the first 401 and retries, then replays the
        // captured cookie (via the per-host jar) on the follow-up request.
        string fetcher = Read("Shuka.Core/HttpFetcher.cs").Replace("\r\n", "\n");
        Assert.Contains("(int)resp.StatusCode == 401 && !sessionRefreshed", fetcher);
        Assert.Contains("string? sessionUrl = ReaderSessionUrlFor(url);", fetcher);
        Assert.Contains("await EstablishReaderSessionAsync(sessionUrl, log, ct);", fetcher);
        Assert.Contains("_readerCookies[uri.Host] = cookie;", fetcher);
        Assert.Contains("req.Headers.TryAddWithoutValidation(\"Cookie\", cookieHeader);", fetcher);
    }
}
