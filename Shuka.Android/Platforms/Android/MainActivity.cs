using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidUri = Android.Net.Uri;
using Microsoft.Maui.Platform;
using AndroidX.Core.View;

namespace Shuka.Android;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges =
        ConfigChanges.ScreenSize | ConfigChanges.Orientation |
        ConfigChanges.UiMode | ConfigChanges.ScreenLayout |
        ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    public static MainActivity? Instance { get; private set; }
    public static bool PendingNavigationToDownloads = false;
    public static string? PendingRetranslateItemId = null;
    public static string? PendingCfItemId = null;
    /// <summary>True while the activity is in the foreground (between OnResume and OnStop).</summary>
    public static bool IsAppInForeground { get; private set; }
    private int _navigationRetryCount = 0;
    private int _persistentTabBarHeightPx;
    private int _systemNavBarInsetPx;
    private float _swipeStartX;
    private float _swipeStartY;
    private bool _isSwipeTracking = false;
    private static bool _isSwipeNavigating = false;

    // Folder picker support
    public const int FolderPickerRequestCode = 9001;
    private TaskCompletionSource<AndroidUri?>? _folderPickerTcs;

    // File save/open picker support
    public const int FileSavePickerRequestCode = 9002;
    public const int FileOpenPickerRequestCode = 9003;
    private TaskCompletionSource<AndroidUri?>? _fileSavePickerTcs;
    private TaskCompletionSource<AndroidUri?>? _fileOpenPickerTcs;
    private bool _fileOpenRequestWrite;

    /// <summary>
    /// Opens the system folder picker and returns the selected tree URI, or null if cancelled.
    /// </summary>
    public Task<AndroidUri?> PickFolderAsync()
        => PickFolderAsync(initialUri: null);

    /// <summary>
    /// Opens the system folder picker, optionally pre-navigated to <paramref name="initialUri"/>,
    /// and returns the selected tree URI, or null if cancelled.
    /// </summary>
    public Task<AndroidUri?> PickFolderAsync(AndroidUri? initialUri)
    {
        _folderPickerTcs = new TaskCompletionSource<AndroidUri?>();
        var intent = new Intent(Intent.ActionOpenDocumentTree);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
        if (initialUri != null)
            intent.PutExtra("android.provider.extra.INITIAL_URI", initialUri);
        StartActivityForResult(intent, FolderPickerRequestCode);
        return _folderPickerTcs.Task;
    }

    /// <summary>
    /// Opens the system file-save picker (CREATE_DOCUMENT) so the user can choose where
    /// to save a file with the given suggested name. Returns the chosen URI or null.
    /// </summary>
    public Task<AndroidUri?> PickSaveFileAsync(string suggestedName)
        => PickSaveFileAsync(suggestedName, "application/json");

    /// <summary>
    /// Opens the system file-save picker (CREATE_DOCUMENT) with an explicit MIME type
    /// so the user can choose where to save a file with the given suggested name.
    /// Returns the chosen URI or null.
    /// </summary>
    public Task<AndroidUri?> PickSaveFileAsync(string suggestedName, string mimeType)
    {
        _fileSavePickerTcs = new TaskCompletionSource<AndroidUri?>();
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.SetType(mimeType);
        intent.PutExtra(Intent.ExtraTitle, suggestedName);
        intent.AddFlags(ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantReadUriPermission);
        StartActivityForResult(intent, FileSavePickerRequestCode);
        return _fileSavePickerTcs.Task;
    }

    /// <summary>
    /// Opens the system file-open picker (OPEN_DOCUMENT) filtered to the given MIME type.
    /// When <paramref name="strictMimeFilter"/> is false and <paramref name="mimeType"/> is
    /// <c>application/epub+zip</c>, broad fallback MIME types are attached for older file managers;
    /// set <paramref name="strictMimeFilter"/> to true to restrict selection to EPUB only.
    /// Returns the chosen URI or null.
    /// </summary>
    public Task<AndroidUri?> PickOpenFileAsync(
        string mimeType = "application/json",
        bool requestWriteAccess = false,
        bool strictMimeFilter = false)
    {
        _fileOpenPickerTcs = new TaskCompletionSource<AndroidUri?>();
        _fileOpenRequestWrite = requestWriteAccess;
        var intent = new Intent(Intent.ActionOpenDocument);
        intent.SetType(mimeType);
        intent.AddCategory(Intent.CategoryOpenable);
        var flags = ActivityFlags.GrantReadUriPermission;
        if (requestWriteAccess)
            flags |= ActivityFlags.GrantWriteUriPermission;
        intent.AddFlags(flags);
        if (!strictMimeFilter && mimeType == "application/epub+zip")
        {
            // Support broad picker filters so users can select .epub files reliably across different file managers
            intent.PutExtra(Intent.ExtraMimeTypes, new[] { "application/epub+zip", "application/zip", "application/octet-stream", "*/*" });
        }
        StartActivityForResult(intent, FileOpenPickerRequestCode);
        return _fileOpenPickerTcs.Task;
    }

    /// <summary>
    /// Reads the entire contents of a content URI as a UTF-8 string.
    /// </summary>
    public string ReadUriToString(AndroidUri uri)
    {
        using var stream = ContentResolver!.OpenInputStream(uri)
            ?? throw new IOException("Cannot open URI for reading.");
        using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// Writes a UTF-8 string to a content URI (truncates any existing content).
    /// </summary>
    public void WriteStringToUri(AndroidUri uri, string content)
    {
        using var stream = ContentResolver!.OpenOutputStream(uri, "wt")
            ?? throw new IOException("Cannot open URI for writing.");
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>
    /// Writes raw bytes to a content URI (truncates any existing content).
    /// Used for binary backups (.zip).
    /// </summary>
    public void WriteBytesToUri(AndroidUri uri, byte[] data)
    {
        using var stream = ContentResolver!.OpenOutputStream(uri, "wt")
            ?? throw new IOException("Cannot open URI for writing.");
        stream.Write(data, 0, data.Length);
    }

    /// <summary>
    /// Reads the entire contents of a content URI as a byte array.
    /// Used for binary backups (.zip).
    /// </summary>
    public byte[] ReadUriToBytes(AndroidUri uri)
    {
        using var stream = ContentResolver!.OpenInputStream(uri)
            ?? throw new IOException("Cannot open URI for reading.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode == FolderPickerRequestCode)
        {
            if (resultCode == Result.Ok && data?.Data is AndroidUri uri)
            {
                // Persist permission across reboots
                var flags = ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission;
                ContentResolver?.TakePersistableUriPermission(uri, flags);
                _folderPickerTcs?.TrySetResult(uri);
            }
            else
            {
                _folderPickerTcs?.TrySetResult(null);
            }
            _folderPickerTcs = null;
        }
        else if (requestCode == FileSavePickerRequestCode)
        {
            if (resultCode == Result.Ok && data?.Data is AndroidUri saveUri)
            {
                var flags = ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantReadUriPermission;
                ContentResolver?.TakePersistableUriPermission(saveUri, flags);
                _fileSavePickerTcs?.TrySetResult(saveUri);
            }
            else
            {
                _fileSavePickerTcs?.TrySetResult(null);
            }
            _fileSavePickerTcs = null;
        }
        else if (requestCode == FileOpenPickerRequestCode)
        {
            bool wantWrite = _fileOpenRequestWrite;
            _fileOpenRequestWrite = false;
            if (resultCode == Result.Ok && data?.Data is AndroidUri openUri)
            {
                if (wantWrite)
                {
                    try
                    {
                        var rwFlags = ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission;
                        ContentResolver?.TakePersistableUriPermission(openUri, rwFlags);
                    }
                    catch
                    {
                        try { ContentResolver?.TakePersistableUriPermission(openUri, ActivityFlags.GrantReadUriPermission); } catch { }
                    }
                }
                else
                {
                    try
                    {
                        var flags = ActivityFlags.GrantReadUriPermission;
                        ContentResolver?.TakePersistableUriPermission(openUri, flags);
                    }
                    catch { }
                }
                _fileOpenPickerTcs?.TrySetResult(openUri);
            }
            else
            {
                _fileOpenPickerTcs?.TrySetResult(null);
            }
            _fileOpenPickerTcs = null;
        }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Instance = this;

        // Apply system bar colors immediately after base.OnCreate (before permission checks
        // or overlay creation) so the theme matches before the first layout pass completes.
        var bgColor  = (Microsoft.Maui.Graphics.Color)Microsoft.Maui.Controls.Application.Current!.Resources["BgPage"];
        var navColor = (Microsoft.Maui.Graphics.Color)Microsoft.Maui.Controls.Application.Current!.Resources["NavBar"];
        bool lightIcons = App.CurrentTheme != AppTheme.Frost
                       && App.CurrentTheme != AppTheme.Parchment
                       && App.CurrentTheme != AppTheme.Blossom;

        var androidBg  = global::Android.Graphics.Color.Argb(
            (int)(bgColor.Alpha * 255), (int)(bgColor.Red * 255),
            (int)(bgColor.Green * 255), (int)(bgColor.Blue * 255));
        var androidNav = global::Android.Graphics.Color.Argb(
            (int)(navColor.Alpha * 255), (int)(navColor.Red * 255),
            (int)(navColor.Green * 255), (int)(navColor.Blue * 255));

        ApplyStatusBarColor(androidBg,  lightIcons);
        ApplyNavBarColor(androidNav, lightIcons);

        HandleNotificationIntent(Intent);

#if DEBUG
        // Enable WebView debugging for logcat output
        global::Android.Webkit.WebView.SetWebContentsDebuggingEnabled(true);
        System.Diagnostics.Debug.WriteLine("[MainActivity] WebView debugging enabled");
#endif

        // Request POST_NOTIFICATIONS permission on Android 13+
#pragma warning disable CA1416
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu)
        {
            if (CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications)
                != global::Android.Content.PM.Permission.Granted)
            {
                RequestPermissions(
                    [global::Android.Manifest.Permission.PostNotifications], 1002);
            }
        }
#pragma warning restore CA1416

        // Add the persistent tab bar as a native overlay on the DecorView.
        // This places it completely outside the MAUI/Shell/fragment hierarchy
        // so it is never affected by page transition animations.
        AddPersistentTabBar();
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleNotificationIntent(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        IsAppInForeground = true;
        TriggerPendingNavigationIfAny();
        MainThread.BeginInvokeOnMainThread(AppShell.SyncTabBarToCurrentPage);
#if ANDROID
        // One-time first-launch folder permission prompt.
        // Runs after the UI is fully visible (OnResume fires after OnCreate + first draw).
        _ = TriggerFirstLaunchFolderPromptAsync();
#endif
    }

    protected override void OnStop()
    {
        base.OnStop();
        IsAppInForeground = false;
    }

    protected override void OnDestroy()
    {
        // Clear the static reference on activity recreation (theme toggle, locale,
        // rotation) so the finished activity isn't leaked and Instance never points
        // at a dead activity. Guarded so a newer activity's reference isn't clobbered.
        if (Instance == this) Instance = null;
        _persistentTabBar = null;
        _tabBarBackdrop = null;
        _folderPickerTcs?.TrySetResult(null);
        _folderPickerTcs = null;
        _fileSavePickerTcs?.TrySetResult(null);
        _fileSavePickerTcs = null;
        _fileOpenPickerTcs?.TrySetResult(null);
        _fileOpenPickerTcs = null;

        base.OnDestroy();
    }

    private const string PrefKeyFolderPromptDone = "folder_prompt_done_v1";
    private const string PrefKeyFileAccessPromptShown = "file_access_prompt_shown_v1";
    private bool _promptRunning = false;

    private async Task TriggerFirstLaunchFolderPromptAsync()
    {
        // Guard against double-resume race (OnResume can fire twice quickly on some devices)
        if (_promptRunning) return;
        // Already fully handled
        if (Preferences.Default.Get(PrefKeyFolderPromptDone, false)) return;

        _promptRunning = true;
        try
        {
#pragma warning disable CA1416
            if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
            {
                if (global::Android.OS.Environment.IsExternalStorageManager)
                {
                    if (Preferences.Default.Get(PrefKeyFileAccessPromptShown, false))
                    {
                        Preferences.Default.Set(PrefKeyFolderPromptDone, true);
                        await MainThread.InvokeOnMainThreadAsync(() =>
                        {
                            var ctx = global::Android.App.Application.Context;
                            global::Android.Widget.Toast
                                .MakeText(ctx, "All Files Access granted — downloads will save to Downloads/Shuka.", global::Android.Widget.ToastLength.Long)
                                ?.Show();
                        });
                    }
                    else
                    {
                        Preferences.Default.Set(PrefKeyFolderPromptDone, true);
                    }
                    return;
                }

                await Task.Delay(1200);

                // All Files Access is not granted. The SAF folder picker writes through
                // DocumentsContract and needs no storage permission on Android 11+, so offer
                // it as the primary option rather than pushing the user into system settings.
                Pages.MainPage.FileAccessChoice choice = Pages.MainPage.FileAccessChoice.Skip;
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var page = Microsoft.Maui.Controls.Application.Current?.Windows
                                   .FirstOrDefault()?.Page;
                    if (page is Pages.MainPage mainPage)
                        choice = await mainPage.ShowFileAccessRequiredSheetAsync();
                    else if (page != null)
                        choice = await page.DisplayAlertAsync(
                            "Choose Download Folder",
                            "Pick a folder for your EPUBs — no extra permission needed. Or open settings to grant All Files Access.",
                            "Choose Folder", "Skip")
                            ? Pages.MainPage.FileAccessChoice.ChooseFolder
                            : Pages.MainPage.FileAccessChoice.Skip;
                });

                if (choice == Pages.MainPage.FileAccessChoice.OpenSettings)
                {
                    Preferences.Default.Set(PrefKeyFileAccessPromptShown, true);
                    var intent = new Intent(global::Android.Provider.Settings.ActionManageAllFilesAccessPermission);
                    intent.AddFlags(ActivityFlags.NewTask);
                    global::Android.App.Application.Context.StartActivity(intent);
                    // Keep the prompt pending so it re-evaluates when the user returns.
                    return;
                }

                Preferences.Default.Set(PrefKeyFolderPromptDone, true);

                if (choice == Pages.MainPage.FileAccessChoice.ChooseFolder)
                {
                    AndroidUri? initialFolderUri = null;
                    try
                    {
                        initialFolderUri = AndroidUri.Parse(
                            "content://com.android.externalstorage.documents/tree/primary%3ADownload");
                    }
                    catch { }

                    try
                    {
                        var treeUri = await PickFolderAsync(initialFolderUri);
                        if (treeUri != null)
                            Services.OutputDirectoryService.SetOutputDirectoryFromUri(treeUri);
                    }
                    catch { }
                }

                return;
            }
#pragma warning restore CA1416

            // Android 10 and below: SAF folder picker
            if (!string.IsNullOrEmpty(Preferences.Default.Get("download_tree_uri", ""))) return;

            Preferences.Default.Set(PrefKeyFolderPromptDone, true);
            await Task.Delay(1200);

            AndroidUri? initialUri = null;
            try
            {
                initialUri = AndroidUri.Parse(
                    "content://com.android.externalstorage.documents/tree/primary%3ADownload");
            }
            catch { }

            bool proceed = false;
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var page = Microsoft.Maui.Controls.Application.Current?.Windows
                               .FirstOrDefault()?.Page;
                if (page == null) return;
                proceed = await page.DisplayAlertAsync(
                    "Choose Download Folder",
                    "Shuka saves novels to your Downloads/Shuka folder so you can find them in any file manager.\n\nTap OK to grant access — your Downloads folder will open automatically.",
                    "OK", "Skip");
            });

            if (!proceed) return;

            try
            {
                var treeUri = await PickFolderAsync(initialUri);
                if (treeUri != null)
                    Services.OutputDirectoryService.SetOutputDirectoryFromUri(treeUri);
            }
            catch { }
        }
        finally
        {
            _promptRunning = false;
        }
    }

    private void HandleNotificationIntent(Intent? intent)
    {
        if (intent == null) return;

        // CF notification tap: resume the waiting download so FetchWithPersistentWebViewAsync
        // restarts and naturally shows the CF challenge overlay — same as tapping
        // "Resume (force retry CF)" in the Downloads options sheet.
        string? cfItemId = intent.GetStringExtra("resume_cf_item_id");
        if (!string.IsNullOrEmpty(cfItemId))
        {
            intent.RemoveExtra("resume_cf_item_id");
            // OnNewIntent runs on the main thread. Resume queues a BeginInvokeOnMainThread
            // internally, so OnAppearing may see WaitingForCF or Pending depending on timing.
            // Both are handled by the status switch in OnAppearing.
            if (Guid.TryParse(cfItemId, out var cfId))
            {
                Services.DownloadManager.Instance.ResumeById(cfId, interactiveCf: true);
            }
            // Navigate to Downloads so the item is visible during the ~2s wait for the CF overlay.
            PendingCfItemId = cfItemId;
            PendingNavigationToDownloads = true;
            TriggerPendingNavigationIfAny();
            return;
        }

        if (intent.GetStringExtra("navigate_to") == "DownloadsPage")
        {
            intent.RemoveExtra("navigate_to"); // Avoid re-navigating on config changes/recreation
            string? retransId = intent.GetStringExtra("retranslate_item_id");
            if (!string.IsNullOrEmpty(retransId))
            {
                intent.RemoveExtra("retranslate_item_id");
                PendingRetranslateItemId = retransId;
            }
            PendingNavigationToDownloads = true;
            TriggerPendingNavigationIfAny();
        }
    }

    private void TriggerPendingNavigationIfAny()
    {
        if (PendingNavigationToDownloads)
        {
            if (Shell.Current != null)
            {
                PendingNavigationToDownloads = false;
                _navigationRetryCount = 0;
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    try
                    {
                        Controls.CustomTabBar.SetActive(1);
                        await Shell.Current.GoToAsync("//DownloadsPage", animate: false);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[MainActivity] Pending navigation failed: {ex.Message}");
                    }
                });
            }
            else if (_navigationRetryCount < 30) // Up to 3 seconds retry
            {
                _navigationRetryCount++;
                MainThread.BeginInvokeOnMainThread(async () =>
                {
                    await Task.Delay(100);
                    TriggerPendingNavigationIfAny();
                });
            }
            else
            {
                PendingNavigationToDownloads = false;
                _navigationRetryCount = 0;
            }
        }
    }

    private global::Android.Views.View? _persistentTabBar;
    private Platforms.TabBarBackdropView? _tabBarBackdrop;

    /// <summary>
    /// Show or hide the persistent tab bar overlay.
    /// Call SetTabBarVisible(false) on pages that shouldn't show the tab bar (e.g. WebBrowsePage).
    /// </summary>
    public void SetTabBarVisible(bool visible)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var state = visible
                ? global::Android.Views.ViewStates.Visible
                : global::Android.Views.ViewStates.Gone;
            if (_persistentTabBar != null)
                _persistentTabBar.Visibility = state;
            if (_tabBarBackdrop != null)
                _tabBarBackdrop.Visibility = state;
        });
    }

    /// <summary>
    /// Inflates a single CustomTabBar into the DecorView's content frame so it
    /// sits above all pages and is never part of any fragment transaction.
    /// Respects the system navigation bar inset so it isn't covered by gesture/button nav.
    /// </summary>
    private void AddPersistentTabBar()
    {
        try
        {
            var decorContent = FindViewById<FrameLayout>(global::Android.Resource.Id.Content);
            if (decorContent == null) return;

            var mauiContext = Microsoft.Maui.Controls.Application.Current?.Handler?.MauiContext
                           ?? (Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()
                                  ?.Handler?.MauiContext);
            if (mauiContext == null) return;

            float density  = Resources!.DisplayMetrics!.Density;
            int   tabBarPx = (int)(76 * density);
            _persistentTabBarHeightPx = tabBarPx;

            // How far the floating bar is inset from its 76dp slot (matches BarRoot's
            // Margin="34,8,34,8" in CustomTabBar.xaml) and its corner radius.
            int  sidePadPx = (int)(34 * density);
            int  vertPadPx = (int)(8 * density);
            const float cornerDip = 28f;

            // Frosted glass: a real blur of whatever the page renders behind the bar.
            // GPU blur needs Android 12+. Tell the bar before it inflates so it picks the
            // lighter glass tint; otherwise it keeps its near-solid fallback tint.
            bool frosted = OperatingSystem.IsAndroidVersionAtLeast(31);
            Controls.CustomTabBar.BackdropBlurAvailable = frosted;

            var tabBar = new Controls.CustomTabBar();
            var nativeTabBar = tabBar.ToPlatform(mauiContext);
            _persistentTabBar = nativeTabBar;

            if (frosted)
            {
                var sources = new List<global::Android.Views.View>();
                for (int i = 0; i < decorContent.ChildCount; i++)
                    if (decorContent.GetChildAt(i) is { } child)
                        sources.Add(child);

                var backdrop = new Platforms.TabBarBackdropView(this, blurRadiusDip: 20f, cornerRadiusDip: cornerDip);
                backdrop.SetSources(sources);

                // Match the *visible* pill, not the 72dp slot: BarRoot is inset 10dp top/bottom
                // (Margin="30,10,30,10"), so the glass is 52dp tall and floats 10dp above the nav bar.
                int glassHeightPx = tabBarPx - (vertPadPx * 2);

                var blurLp = new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent, glassHeightPx, GravityFlags.Bottom)
                {
                    LeftMargin   = sidePadPx,
                    RightMargin  = sidePadPx,
                    BottomMargin = vertPadPx,
                };
                decorContent.AddView(backdrop, blurLp);
                _tabBarBackdrop = backdrop;

                ViewCompat.SetOnApplyWindowInsetsListener(backdrop,
                    new WindowInsetsCallback(this, blurLp, backdrop, glassHeightPx, vertPadPx));
            }

            var lp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                tabBarPx,
                GravityFlags.Bottom);

            decorContent.AddView(nativeTabBar, lp);

            // Apply window insets so the tab bar sits above the system nav bar,
            // not behind it. This handles both gesture nav and 3-button nav.
            ViewCompat.SetOnApplyWindowInsetsListener(nativeTabBar, new WindowInsetsCallback(this, lp, nativeTabBar, tabBarPx));
        }
        catch { /* never crash on tab bar setup */ }
    }

    private sealed class WindowInsetsCallback : Java.Lang.Object, AndroidX.Core.View.IOnApplyWindowInsetsListener
    {
        private readonly MainActivity _activity;
        private readonly FrameLayout.LayoutParams _lp;
        private readonly global::Android.Views.View _view;
        private readonly int _heightPx;
        private readonly int _extraBottomPx;

        public WindowInsetsCallback(MainActivity activity, FrameLayout.LayoutParams lp, global::Android.Views.View view, int heightPx, int extraBottomPx = 0)
        {
            _activity     = activity;
            _lp           = lp;
            _view         = view;
            _heightPx     = heightPx;
            _extraBottomPx = extraBottomPx;
        }

        public AndroidX.Core.View.WindowInsetsCompat? OnApplyWindowInsets(
            global::Android.Views.View? v,
            AndroidX.Core.View.WindowInsetsCompat? insets)
        {
            if (insets == null) return insets;

            var navInsets    = insets!.GetInsets(AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars());
            int navBarHeight = navInsets?.Bottom ?? 0;
            _activity._systemNavBarInsetPx = navBarHeight;

            // Sit the tab bar (or its glass backdrop) just above the system navigation bar
            _lp.BottomMargin       = navBarHeight + _extraBottomPx;
            _lp.Height             = _heightPx;
            _view.LayoutParameters = _lp;

            return insets;
        }
    }

    /// <summary>
    /// Returns a recommended bottom inset (in MAUI dips) for overlays that should sit
    /// above the persistent tab bar and system navigation bar.
    /// </summary>
    public double GetOverlayBottomInsetDip(double extraDip = 16)
    {
        float density = Resources?.DisplayMetrics?.Density ?? 1f;
        double insetDip = (_persistentTabBarHeightPx + _systemNavBarInsetPx) / density;
        return insetDip + extraDip;
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
            StyleBottomNavigationView();
    }

    /// <summary>
    /// Finds the native BottomNavigationView in the view hierarchy and applies
    /// the pill-style active indicator matching the current Shuka theme.
    /// </summary>
    public void StyleBottomNavigationView()
    {
        try
        {
            var bottomNav = FindBottomNavigationView(Window?.DecorView);
            if (bottomNav == null) return;

            var app = Microsoft.Maui.Controls.Application.Current;
            if (app?.Resources == null) return;

            Microsoft.Maui.Graphics.Color accentBg   = app.Resources.TryGetValue("AccentContainer",  out var ab) ? (Microsoft.Maui.Graphics.Color)ab : Microsoft.Maui.Graphics.Color.FromArgb("#2A1E2E");
            Microsoft.Maui.Graphics.Color accent      = app.Resources.TryGetValue("AccentLight",       out var a)  ? (Microsoft.Maui.Graphics.Color)a  : Microsoft.Maui.Graphics.Color.FromArgb("#8B5E5F");
            Microsoft.Maui.Graphics.Color unselected  = app.Resources.TryGetValue("NavBarUnselected",  out var u)  ? (Microsoft.Maui.Graphics.Color)u  : Microsoft.Maui.Graphics.Color.FromArgb("#4A5270");
            Microsoft.Maui.Graphics.Color navBg       = app.Resources.TryGetValue("NavBar",            out var nb) ? (Microsoft.Maui.Graphics.Color)nb : Microsoft.Maui.Graphics.Color.FromArgb("#1A1D27");

            var androidAccentBg   = ToAndroidColor(accentBg);
            var androidAccent     = ToAndroidColor(accent);
            var androidUnselected = ToAndroidColor(unselected);
            var androidNavBg      = ToAndroidColor(navBg);

            bottomNav.SetBackgroundColor(androidNavBg);

            // Pill indicator color
            bottomNav.ItemActiveIndicatorEnabled = true;
            bottomNav.ItemActiveIndicatorColor   = global::Android.Content.Res.ColorStateList.ValueOf(androidAccentBg);

            // Icon + label tint
            var states   = new int[][] { [global::Android.Resource.Attribute.StateChecked], [] };
            var colors   = new int[] { androidAccent, androidUnselected };
            var tintList = new global::Android.Content.Res.ColorStateList(states, colors);
            bottomNav.ItemIconTintList = tintList;
            bottomNav.ItemTextColor    = tintList;

            // Remove ripple
            bottomNav.ItemRippleColor = global::Android.Content.Res.ColorStateList.ValueOf(global::Android.Graphics.Color.Transparent);

            // Always show labels
            bottomNav.LabelVisibilityMode = Google.Android.Material.BottomNavigation.LabelVisibilityMode.LabelVisibilityLabeled;
        }
        catch { /* never crash on styling */ }
    }

    private static Google.Android.Material.BottomNavigation.BottomNavigationView? FindBottomNavigationView(global::Android.Views.View? root)
    {
        if (root is Google.Android.Material.BottomNavigation.BottomNavigationView bnv)
            return bnv;
        if (root is global::Android.Views.ViewGroup vg)
        {
            for (int i = 0; i < vg.ChildCount; i++)
            {
                var found = FindBottomNavigationView(vg.GetChildAt(i));
                if (found != null) return found;
            }
        }
        return null;
    }

    private static global::Android.Graphics.Color ToAndroidColor(Microsoft.Maui.Graphics.Color c) =>
        global::Android.Graphics.Color.Argb(
            (int)(c.Alpha * 255), (int)(c.Red * 255),
            (int)(c.Green * 255), (int)(c.Blue * 255));

    /// <summary>
    /// Updates the status bar and navigation bar background and icon tint to match the current theme.
    /// </summary>
#pragma warning disable CA1416, CA1422
    public void ApplyStatusBarColor(global::Android.Graphics.Color bgColor, bool lightIcons)
    {
        if (Window is null) return;

        // ── Status bar ────────────────────────────────────────────────────────
        Window.SetStatusBarColor(bgColor);

        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            int appearance = 0;
            if (!lightIcons) appearance |= (int)WindowInsetsControllerAppearance.LightStatusBars;
            Window.InsetsController?.SetSystemBarsAppearance(
                appearance,
                (int)WindowInsetsControllerAppearance.LightStatusBars);
        }
        else if (Build.VERSION.SdkInt >= BuildVersionCodes.M)
        {
            var flags = Window.DecorView.SystemUiFlags;
            Window.DecorView.SystemUiFlags = lightIcons
                ? flags & ~SystemUiFlags.LightStatusBar
                : flags | SystemUiFlags.LightStatusBar;
        }
    }

    /// <summary>
    /// Updates the bottom navigation bar (gesture bar / button bar) color and icon tint.
    /// Effective on API 26+ for icon tint, API 21+ for color.
    /// </summary>
    public void ApplyNavBarColor(global::Android.Graphics.Color navColor, bool lightIcons)
    {
        if (Window is null) return;

        Window.SetNavigationBarColor(navColor);

        if (Build.VERSION.SdkInt >= BuildVersionCodes.R)
        {
            // API 30+: WindowInsetsController
            int appearance = 0;
            if (!lightIcons) appearance |= (int)WindowInsetsControllerAppearance.LightNavigationBars;
            Window.InsetsController?.SetSystemBarsAppearance(
                appearance,
                (int)WindowInsetsControllerAppearance.LightNavigationBars);
        }
        else if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
        {
            // API 26–29: SystemUiFlags.LightNavigationBar
            var flags = Window.DecorView.SystemUiFlags;
            Window.DecorView.SystemUiFlags = lightIcons
                ? flags & ~SystemUiFlags.LightNavigationBar
                : flags | SystemUiFlags.LightNavigationBar;
        }
        // API 21–25: color set above, no icon tint control
    }
#pragma warning restore CA1416, CA1422

    // ── Platform Horizontal Swipe Navigation Interceptor ───────────────────

    public override bool DispatchTouchEvent(MotionEvent? ev)
    {
        if (ev == null) return base.DispatchTouchEvent(ev);

        switch (ev.ActionMasked)
        {
            case MotionEventActions.Down:
                _swipeStartX = ev.GetX();
                _swipeStartY = ev.GetY();
                _isSwipeTracking = IsCurrentPageTab();
                break;

            case MotionEventActions.Move:
                if (_isSwipeTracking)
                {
                    if (_isSwipeNavigating)
                        break; // Keep tracking but wait until transition completes

                    float diffX = ev.GetX() - _swipeStartX;
                    float diffY = ev.GetY() - _swipeStartY;

                    float density = Resources?.DisplayMetrics?.Density ?? 1f;
                    float threshold = 40 * density; // Responsive 40 dp gesture threshold

                    // Guard: If vertical scrolling is dominant and exceeds a small scroll threshold,
                    // disarm swipe tracking for this gesture sequence to avoid accidental tab switches.
                    if (Math.Abs(diffY) > 20 * density && Math.Abs(diffY) > Math.Abs(diffX) * 1.5f)
                    {
                        _isSwipeTracking = false;
                        break;
                    }

                    // Check if swipe distance is reached and horizontal action is dominant (more forgiving 1.2x ratio)
                    if (Math.Abs(diffX) > threshold && Math.Abs(diffX) > Math.Abs(diffY) * 1.2f)
                    {
                        int delta = diffX > 0 ? -1 : 1;
                        int currentIndex = Controls.CustomTabBar.ActiveIndex;
                        int targetIndex = currentIndex + delta;

                        if (targetIndex >= 0 && targetIndex < AppShell.TabRoutes.Length)
                        {
                            _isSwipeTracking = false; // Prevent multiple triggers in same stream
                            NavigateToTab(delta);

                            // Cleanly abort ongoing touch states in child views (like ScrollViews or buttons)
                            var cancelEvent = MotionEvent.Obtain(
                                ev.DownTime,
                                ev.EventTime,
                                MotionEventActions.Cancel,
                                ev.GetX(),
                                ev.GetY(),
                                0);
                            if (cancelEvent != null)
                            {
                                base.DispatchTouchEvent(cancelEvent);
                                cancelEvent.Recycle();
                            }

                            return true; // Consume this move event
                        }
                        else
                        {
                            // Out of bounds swipe (e.g. swipe right on home page or left on settings page)
                            // Kill tracking for this gesture to avoid spamming checks
                            _isSwipeTracking = false;
                        }
                    }
                }
                break;

            case MotionEventActions.Up:
            case MotionEventActions.Cancel:
                _isSwipeTracking = false;
                break;
        }

        return base.DispatchTouchEvent(ev);
    }

    public void NavigateToTab(int delta)
    {
        if (_isSwipeNavigating) return;

        if (!IsCurrentPageTab()) return;

        int currentIndex = Controls.CustomTabBar.ActiveIndex;
        int targetIndex = currentIndex + delta;
        if (targetIndex < 0 || targetIndex >= AppShell.TabRoutes.Length)
            return;

        _isSwipeNavigating = true;
        string route = "//" + AppShell.TabRoutes[targetIndex];

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                Controls.CustomTabBar.SetActive(targetIndex);
                await Shell.Current.GoToAsync(route, animate: false);
            }
            catch (Exception ex)
            {
                Controls.CustomTabBar.SetActive(currentIndex);
                System.Diagnostics.Debug.WriteLine($"[SwipeNavigation] Platform swipe failed: {ex.Message}");
            }
            finally
            {
                // Brief debounce matching the tab slide cadence to prevent double-swiping
                await Task.Delay((int)Behaviors.TabTransition.SlideDurationMs);
                _isSwipeNavigating = false;
            }
        });
    }

    private static bool IsCurrentPageTab()
    {
        var currentPage = Shell.Current?.CurrentPage;
        if (currentPage == null) return false;

        string name = currentPage.GetType().Name;
        return name is "MainPage" or "DownloadsPage" or "HistoryPage" or "SettingsPage";
    }
}
