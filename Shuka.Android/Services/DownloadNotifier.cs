namespace Shuka.Android.Services;

/// <summary>
/// Posts and cancels the Android notifications that tell the user Cloudflare human
/// verification is required for a download, and routes notification taps back into the app.
/// Extracted from <see cref="DownloadManager"/> so notification plumbing is not entangled
/// with queue processing.
/// </summary>
internal static class DownloadNotifier
{
    /// <summary>
    /// Posts a notification telling the user that Cloudflare human verification is needed.
    /// Tapping the notification opens the app to DownloadsPage and immediately launches
    /// the interactive WebView overlay so the user can check the human verification box.
    /// </summary>
    public static void NotifyCloudflareCookieExpired(string siteHost, Guid itemId, string? bookTitle = null)
    {
#if ANDROID
        const string ChannelId = "shuka_cf_channel";
        var ctx = global::Android.App.Application.Context;

        // Ensure notification channel exists
        if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.O)
        {
#pragma warning disable CA1416
            var nm = (global::Android.App.NotificationManager?)
                ctx.GetSystemService(global::Android.Content.Context.NotificationService);
            if (nm?.GetNotificationChannel(ChannelId) == null)
            {
                var ch = new global::Android.App.NotificationChannel(
                    ChannelId, "Cloudflare Alerts",
                    global::Android.App.NotificationImportance.High)
                {
                    Description = "Alerts when Cloudflare human verification is needed"
                };
                nm?.CreateNotificationChannel(ch);
            }
#pragma warning restore CA1416
        }

        // Tapping the notification resumes the item with interactiveCf=true so the
        // verification WebView opens immediately for the user to check the box.
        var intent = new global::Android.Content.Intent(ctx, typeof(MainActivity));
        intent.SetAction(global::Android.Content.Intent.ActionMain);
        intent.AddCategory(global::Android.Content.Intent.CategoryLauncher);
        intent.AddFlags(global::Android.Content.ActivityFlags.NewTask | global::Android.Content.ActivityFlags.SingleTop);
        intent.PutExtra("resume_cf_item_id", itemId.ToString());

#pragma warning disable CA1416
        var pendingFlags = global::Android.OS.Build.VERSION.SdkInt >=
                           global::Android.OS.BuildVersionCodes.M
            ? global::Android.App.PendingIntentFlags.UpdateCurrent |
              global::Android.App.PendingIntentFlags.Immutable
            : global::Android.App.PendingIntentFlags.UpdateCurrent;
#pragma warning restore CA1416

        var pi = global::Android.App.PendingIntent.GetActivity(
            ctx, siteHost.GetHashCode(), intent, pendingFlags);

        if (pi == null) return;

        string targetLabel = !string.IsNullOrWhiteSpace(bookTitle) && bookTitle != "Loading..."
            ? $"\"{bookTitle}\""
            : siteHost;

#pragma warning disable CS8602
        var notification = new AndroidX.Core.App.NotificationCompat.Builder(ctx, ChannelId)
            .SetContentTitle("Cloudflare verification needed")
            .SetContentText($"Tap to verify you're human on {siteHost} and resume {targetLabel}.")
            .SetSmallIcon(global::Android.Resource.Drawable.StatSysWarning)
            .SetAutoCancel(true)
            .SetContentIntent(pi)
            .SetPriority(AndroidX.Core.App.NotificationCompat.PriorityHigh)
            .Build()!;
#pragma warning restore CS8602

        var mgr = AndroidX.Core.App.NotificationManagerCompat.From(ctx);
        mgr?.Notify(GetCfNotificationId(siteHost), notification);
#endif
    }

    private static int GetCfNotificationId(string siteHost)
        => Math.Abs(siteHost.GetHashCode() % 9000) + 3000;

    public static void CancelCloudflareNotification(string siteHost)
    {
#if ANDROID
        try
        {
            if (string.IsNullOrWhiteSpace(siteHost)) return;
            var ctx = global::Android.App.Application.Context;
            var mgr = AndroidX.Core.App.NotificationManagerCompat.From(ctx);
            mgr?.Cancel(GetCfNotificationId(siteHost));
        }
        catch { }
#endif
    }
}
