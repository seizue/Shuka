using System.Collections.Concurrent;
using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
#pragma warning disable CS8602 // AndroidX nullability annotations are overly conservative

namespace Shuka.Android.Platforms.Android;

/// <summary>
/// A foreground service that keeps the download task alive when the app is
/// backgrounded or the screen turns off.
/// Note: On WAKE_LOCK
/// On Samsung/Xiaomi/OPPO/Vivo with aggressive battery optimizers, 
/// Users may also need to go to Settings -&gt; Battery -&gt; Shuka and set "No restrictions" or disable "Optimize battery usage".
/// This is a device-level restriction that no code change can override — it's standard guidance for long-running Android apps.
///
/// </summary>
[Service(ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeDataSync)]
public class DownloadForegroundService : Service
{
    private const string ChannelId            = "shuka_download_channel";
    private const string DoneChannelId        = "shuka_done_channel";
    private const int    NotificationId       = 1001;
    private const int    DoneNotificationBase = 20000;

    // PARTIAL_WAKE_LOCK prevents the CPU from deep-sleeping while the screen
    // is off. Without it, Task timers and HttpClient connections freeze after
    // ~5 minutes of background use on most Android OEMs.
    private PowerManager.WakeLock? _wakeLock;
    // WIFI_MODE_FULL_HIGH_PERF prevents the Wi-Fi radio from entering low-power
    // sleep mode while downloads run in the background with other apps open.
    private global::Android.Net.Wifi.WifiManager.WifiLock? _wifiLock;

    // Live progress for every in-flight download, keyed by item id. The ongoing notification
    // is rendered from the whole set rather than one shared title/progress, so two concurrent
    // downloads no longer overwrite each other and make the notification flicker.
    private static readonly ConcurrentDictionary<Guid, DownloadProgress> _progress = new();

    // Set while a hidden-WebView fetch (wtr-lab) is waiting for the app to return to the
    // foreground. Android can't render/clear the Turnstile for a WebView that isn't visible,
    // so the download is paused rather than failed; this only explains why progress stopped.
    private static volatile bool _backgroundPaused;

    private readonly record struct DownloadProgress(string Title, int Current, int Total);

    public static void Start()
    {
        var ctx = global::Android.App.Application.Context;
        var intent = new Intent(ctx, typeof(DownloadForegroundService));
#pragma warning disable CA1416
        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            ctx.StartForegroundService(intent);
        else
            ctx.StartService(intent);
#pragma warning restore CA1416
    }

    public static void Stop()
    {
        var ctx = global::Android.App.Application.Context;
        ctx.StopService(new Intent(ctx, typeof(DownloadForegroundService)));
        _backgroundPaused = false;
        _progress.Clear();
    }

    /// <summary>Removes a finished download from the live set so the shared notification stops
    /// reporting it. Call once for every item that reported progress via <see cref="UpdateProgress"/>.</summary>
    public static void CompleteProgress(Guid id)
    {
        _progress.TryRemove(id, out _);
        RefreshNotification();
    }

    private static long _lastNotificationMs = 0;

    /// <summary>
    /// Records live chapter progress for one download and refreshes the ongoing notification.
    /// Call this from the download progress callback. Throttled to at most once per second.
    /// </summary>
    public static void UpdateProgress(Guid id, string title, int current, int total)
    {
        _progress[id] = new DownloadProgress(title, current, total);

        long now = System.Environment.TickCount64;
        bool isDone = total > 0 && current >= total;
        if (!isDone && (now - _lastNotificationMs) < 1000)
            return;
        _lastNotificationMs = now;

        RefreshNotification();
    }

    /// <summary>
    /// Flags the ongoing notification as paused because a hidden-WebView fetch (wtr-lab) can't
    /// render while Shuka is backgrounded. The download resumes automatically once the app
    /// returns, so this only tells the user why progress stopped. Safe to call from any thread.
    /// </summary>
    public static void SetBackgroundPaused(bool paused)
    {
        if (_backgroundPaused == paused) return;
        _backgroundPaused = paused;
        // Only touch the notification when a download is actually in flight — the WebView
        // fetcher is also used by the reader, which must not post a stray "paused" notice.
        if (!_progress.IsEmpty)
            RefreshNotification();
    }

    private static Intent CreateDownloadsLaunchIntent(global::Android.Content.Context ctx)
    {
        var launchIntent = ctx.PackageManager
            ?.GetLaunchIntentForPackage(ctx.PackageName ?? "")
            ?.SetFlags(ActivityFlags.SingleTop)
            ?? new Intent(ctx, typeof(global::Shuka.Android.MainActivity)).SetFlags(ActivityFlags.SingleTop);
        launchIntent.PutExtra("navigate_to", "DownloadsPage");
        return launchIntent;
    }

    /// <summary>Builds the single ongoing notification from the live set of downloads and posts it.
    /// One download shows that book's title and chapter; several show an aggregate, so the
    /// notification stays stable instead of flickering between books.</summary>
    private static void RefreshNotification()
    {
        var ctx = global::Android.App.Application.Context;
        EnsureProgressChannel(ctx);

        var launchIntent = CreateDownloadsLaunchIntent(ctx);

#pragma warning disable CA1416
        var pendingFlags = Build.VERSION.SdkInt >= BuildVersionCodes.M
            ? PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable
            : PendingIntentFlags.UpdateCurrent;
#pragma warning restore CA1416

        var pendingIntent = PendingIntent.GetActivity(ctx, 0, launchIntent, pendingFlags);

        var (title, contentText, progress, max) = Summarize();

        var builder = new NotificationCompat.Builder(ctx, ChannelId)
            .SetContentTitle(title)
            .SetContentText(contentText)
            .SetSmallIcon(global::Android.Resource.Drawable.StatSysDownload)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(pendingIntent)
            .SetPriority(NotificationCompat.PriorityLow);

        if (max > 0)
            builder.SetProgress(max, progress, false);
        else
            builder.SetProgress(0, 0, true); // indeterminate

        try
        {
            var mgr = NotificationManagerCompat.From(ctx);
            mgr?.Notify(NotificationId, builder.Build()!);
        }
        catch { }
    }

    /// <summary>Collapses the live downloads into a title / detail line / progress pair.</summary>
    private static (string Title, string Text, int Progress, int Max) Summarize()
    {
        var active = _progress.Values.ToList();
        if (active.Count == 0)
            return ("Downloading novel\u2026", "Preparing\u2026", 0, 0);

        // Paused while backgrounded because a hidden-WebView chapter (wtr-lab) can't render
        // until the app is visible again. Say so instead of showing a frozen chapter count.
        if (_backgroundPaused)
        {
            if (active.Count == 1)
            {
                var p = active[0];
                return ("Download paused",
                    p.Total > 0
                        ? $"Chapter {p.Current} of {p.Total} \u2014 return to Shuka to continue"
                        : "Return to Shuka to continue",
                    p.Current, p.Total);
            }
            return ($"Downloading {active.Count} novels", "Paused \u2014 return to Shuka to continue", 0, 0);
        }

        if (active.Count == 1)
        {
            var p = active[0];
            return p.Total > 0
                ? (p.Title, $"Chapter {p.Current} of {p.Total}", p.Current, p.Total)
                : (p.Title, "Preparing\u2026", 0, 0);
        }

        int current = active.Sum(p => Math.Max(p.Current, 0));
        int total   = active.Sum(p => Math.Max(p.Total, 0));
        string detail = string.Join(" \u00b7 ",
            active.Select(p => p.Total > 0 ? $"{p.Current}/{p.Total}" : "\u2026"));
        return ($"Downloading {active.Count} novels", detail, current, total);
    }

    /// <summary>
    /// Post a "download complete" heads-up notification with an "Open" action.
    /// Safe to call from any thread.
    /// </summary>
    public static void NotifyDone(string title, string epubPath, int untranslatedCount = 0, IList<int>? failedChapters = null, string? itemId = null, bool translated = true)
    {
        var ctx = global::Android.App.Application.Context;
        EnsureDoneChannel(ctx);

        // Derive every request/notification id from the download's item GUID so
        // same-titled novels from different sources no longer collide, and so ids stay
        // stable across process runs (string.GetHashCode is salted per run).
        int idBase = DeriveId(itemId, title);

        // Main tap action: open the app
        var launchIntent = CreateDownloadsLaunchIntent(ctx);
        if (untranslatedCount > 0 && !string.IsNullOrEmpty(itemId))
        {
            launchIntent.PutExtra("retranslate_item_id", itemId);
        }

#pragma warning disable CA1416
        var pendingFlags = Build.VERSION.SdkInt >= BuildVersionCodes.M
            ? PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable
            : PendingIntentFlags.UpdateCurrent;
#pragma warning restore CA1416

        var launchPendingIntent = PendingIntent.GetActivity(
            ctx, idBase, launchIntent, pendingFlags);

        // "Open" action: open the EPUB file
        Intent? openIntent = null;
        PendingIntent? openPendingIntent = null;

        try
        {
            // Check if it's a content URI (SAF) or file path
            if (epubPath.StartsWith("content://"))
            {
                var uri = global::Android.Net.Uri.Parse(epubPath);
                openIntent = new Intent(Intent.ActionView);
                openIntent.SetDataAndType(uri, "application/epub+zip");
                openIntent.AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
            }
            else if (System.IO.File.Exists(epubPath))
            {
                var file = new Java.IO.File(epubPath);
                var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
                    ctx, "com.seizue.shuka.fileprovider", file);
                openIntent = new Intent(Intent.ActionView);
                openIntent.SetDataAndType(uri, "application/epub+zip");
                openIntent.AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
            }

            if (openIntent != null)
            {
                openPendingIntent = PendingIntent.GetActivity(
                    ctx, idBase + 1, openIntent, pendingFlags);
            }
        }
        catch
        {
            // If we can't create the open intent, just skip the action button
        }

        string notifTitle = untranslatedCount > 0
            ? $"Download complete ({untranslatedCount} {(translated ? "untranslated" : "failed")})"
            : "Download complete";

        string notifText;
        if (untranslatedCount > 0)
        {
            string chStr = (failedChapters != null && failedChapters.Count > 0)
                ? (failedChapters.Count == 1 ? $"Chapter {failedChapters[0]}" : $"Chapters {string.Join(", ", failedChapters.Take(4))}{(failedChapters.Count > 4 ? "..." : "")}")
                : $"{untranslatedCount} chapter(s)";
            notifText = translated
                ? $"{title} — {chStr} is not translated. Translate again?"
                : $"{title} — {chStr} could not be downloaded. Retry?";
        }
        else
        {
            notifText = title;
        }

        var builder = new NotificationCompat.Builder(ctx, DoneChannelId)
            .SetContentTitle(notifTitle)
            .SetContentText(notifText)
            .SetStyle(new NotificationCompat.BigTextStyle().BigText(notifText))
            .SetSmallIcon(global::Android.Resource.Drawable.StatSysDownloadDone)
            .SetAutoCancel(true)
            .SetContentIntent(launchPendingIntent)
            .SetPriority(NotificationCompat.PriorityDefault);

        // Add a recover action if chapters were untranslated or could not be downloaded
        if (untranslatedCount > 0)
        {
            var retransIntent = CreateDownloadsLaunchIntent(ctx);
            if (!string.IsNullOrEmpty(itemId))
                retransIntent.PutExtra("retranslate_item_id", itemId);

            var retransPending = PendingIntent.GetActivity(
                ctx, idBase + 2, retransIntent, pendingFlags);

            if (retransPending != null)
            {
                builder.AddAction(
                    global::Android.Resource.Drawable.StatNotifySync,
                    translated ? "Translate Again" : "Retry Failed Chapters",
                    retransPending);
            }
        }

        // Add "Open" action button if we successfully created the intent
        if (openPendingIntent != null)
        {
            builder.AddAction(
                global::Android.Resource.Drawable.IcMenuView,
                "Open",
                openPendingIntent);
        }

        var notification = builder.Build()!;

        var mgr = NotificationManagerCompat.From(ctx);
        // Unique per item id so multiple completions don't collapse into one, and disjoint
        // from DownloadNotifier's CF alert range (3000..11999) and foreground id (1001).
        mgr?.Notify(DoneNotificationBase + (idBase % 9000), notification);
    }

    /// <summary>
    /// Derives a positive id for pending intents / notifications from the download's item GUID.
    /// Falls back to the title when no item id is supplied. Masked to leave headroom for the
    /// +1/+2 pending-intent offsets without overflowing.
    /// </summary>
    private static int DeriveId(string? itemId, string title)
    {
        if (Guid.TryParse(itemId, out var guid))
        {
            unchecked
            {
                int hash = 17;
                foreach (byte b in guid.ToByteArray())
                    hash = hash * 31 + b;
                return hash & 0x3FFFFFFF;
            }
        }
        return title.GetHashCode() & 0x3FFFFFFF;
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        CreateNotificationChannel();

        var notification = BuildNotification();
#pragma warning disable CA1416
        if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            StartForeground(NotificationId, notification,
                global::Android.Content.PM.ForegroundService.TypeDataSync);
        else
            StartForeground(NotificationId, notification);
#pragma warning restore CA1416

        // AcquireWakeLock so the CPU stays alive while the screen is off.
        // Without this, .NET Tasks and HttpClient connections freeze on most OEMs
        // when another app is in the foreground for more than ~5 minutes.
        AcquireWakeLock();
        AcquireWifiLock();

        // RedeliverIntent — if the OS kills this service under memory pressure,
        // Android will restart it and re-deliver the last intent so the download
        // process can be resumed from the checkpoint. NotSticky would drop the
        // download silently.
        return StartCommandResult.RedeliverIntent;
    }

    public override void OnDestroy()
    {
        ReleaseWakeLock();
        ReleaseWifiLock();
#pragma warning disable CA1416, CA1422
        if (Build.VERSION.SdkInt >= BuildVersionCodes.N)
            StopForeground(StopForegroundFlags.Remove);
        else
            StopForeground(true);
#pragma warning restore CA1416, CA1422
        base.OnDestroy();
    }

    private void AcquireWakeLock()
    {
        try
        {
            if (_wakeLock?.IsHeld == true) return;
            var pm = (PowerManager?)GetSystemService(PowerService);
            _wakeLock = pm?.NewWakeLock(WakeLockFlags.Partial, "shuka:download_wakelock");
            _wakeLock?.SetReferenceCounted(false);
            _wakeLock?.Acquire(); // held until download stops or service is destroyed
        }
        catch { /* never crash on wake lock */ }
    }

    private void ReleaseWakeLock()
    {
        try
        {
            if (_wakeLock?.IsHeld == true)
                _wakeLock.Release();
            _wakeLock = null;
        }
        catch { }
    }

    private void AcquireWifiLock()
    {
        try
        {
            if (_wifiLock?.IsHeld == true) return;
            var wm = (global::Android.Net.Wifi.WifiManager?)GetSystemService(WifiService);
            _wifiLock = wm?.CreateWifiLock(global::Android.Net.WifiMode.FullHighPerf, "shuka:download_wifilock");
            _wifiLock?.SetReferenceCounted(false);
            _wifiLock?.Acquire(); // held until download stops or service is destroyed
        }
        catch { /* never crash on wifi lock */ }
    }

    private void ReleaseWifiLock()
    {
        try
        {
            if (_wifiLock?.IsHeld == true)
                _wifiLock.Release();
            _wifiLock = null;
        }
        catch { }
    }

  
    private Notification BuildNotification()
    {
        var ctx = global::Android.App.Application.Context;

        var launchIntent = CreateDownloadsLaunchIntent(ctx);

#pragma warning disable CA1416
        var pendingFlags = Build.VERSION.SdkInt >= BuildVersionCodes.M
            ? PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable
            : PendingIntentFlags.UpdateCurrent;
#pragma warning restore CA1416

        var pendingIntent = PendingIntent.GetActivity(ctx, 0, launchIntent, pendingFlags);

        var (title, contentText, progress, max) = Summarize();

        var builder = new NotificationCompat.Builder(ctx, ChannelId)
            .SetContentTitle(title)
            .SetContentText(contentText)
            .SetSmallIcon(global::Android.Resource.Drawable.StatSysDownload)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(pendingIntent)
            .SetPriority(NotificationCompat.PriorityLow);

        if (max > 0)
            builder.SetProgress(max, progress, false);
        else
            builder.SetProgress(0, 0, true);

        return builder.Build()!;
    }

    private void CreateNotificationChannel() => EnsureProgressChannel(this);

    private static void EnsureProgressChannel(global::Android.Content.Context ctx)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;

#pragma warning disable CA1416
        var mgr = (NotificationManager?)ctx.GetSystemService(NotificationService);
        if (mgr?.GetNotificationChannel(ChannelId) != null) return;

        var channel = new NotificationChannel(
            ChannelId,
            "Downloads",
            NotificationImportance.Low)
        {
            Description = "Shuka novel download progress"
        };
        mgr?.CreateNotificationChannel(channel);
#pragma warning restore CA1416
    }

    private static void EnsureDoneChannel(global::Android.Content.Context ctx)
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O) return;

#pragma warning disable CA1416
        var mgr = (NotificationManager?)ctx.GetSystemService(NotificationService);
        if (mgr?.GetNotificationChannel(DoneChannelId) != null) return;

        var channel = new NotificationChannel(
            DoneChannelId,
            "Download complete",
            NotificationImportance.Default)
        {
            Description = "Notifies when a novel EPUB has finished downloading"
        };
        mgr?.CreateNotificationChannel(channel);
#pragma warning restore CA1416
    }
}
