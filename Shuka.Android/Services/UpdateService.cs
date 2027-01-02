using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Android.Services;

/// <summary>
/// Checks GitHub Releases for a newer APK and handles download + install.
/// Uses the public GitHub API — no auth token required.
/// </summary>
public static class UpdateService
{
    private const string ApiUrl     = "https://api.github.com/repos/seizue/Shuka/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/seizue/Shuka/releases";
    private const string UserAgent  = "Shuka-Android-Updater/1.0";
    private const string PrefKeyLastCheck = "update_last_check_utc";
    private const string PrefKeyLatestTag = "update_latest_tag";

    private static readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    static UpdateService()
    {
        _http.DefaultRequestHeaders.Add("User-Agent", UserAgent);
        _http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>Current installed version from the app package.</summary>
    public static Version InstalledVersion
    {
        get
        {
#if ANDROID
            var ctx = global::Android.App.Application.Context;
            var info = ctx.PackageManager?.GetPackageInfo(ctx.PackageName ?? "", 0);
            string? vname = info?.VersionName;
            if (Version.TryParse(vname?.TrimStart('v'), out var v)) return v;
#endif
            // Fallback: read from assembly
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            var ver = asm.GetName().Version;
            return ver ?? new Version(1, 0, 0);
        }
    }

    /// <summary>
    /// Fetches the latest release from GitHub.
    /// Returns null if the request fails or there is no APK asset.
    /// </summary>
    public static async Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default)
    {
        try
        {
            string json = await _http.GetStringAsync(ApiUrl, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.GetProperty("tag_name").GetString() ?? "";
            string body    = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            string releasePageUrl = root.TryGetProperty("html_url", out var h)
                ? (h.GetString() ?? ReleasesPageUrl)
                : ReleasesPageUrl;

            // Find the Android APK asset
            string? apkUrl  = null;
            long    apkSize = 0;

            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                    {
                        apkUrl  = asset.GetProperty("browser_download_url").GetString();
                        apkSize = asset.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0;
                        break;
                    }
                }
            }

            if (apkUrl == null) return null;

            // Parse version from tag (e.g. "v1.2.3" or "v1.2.3.4")
            string vStr = tagName.TrimStart('v');
            if (!Version.TryParse(vStr, out var latestVersion)) return null;

            // Cache the latest tag so we can show badge without re-fetching
            Preferences.Default.Set(PrefKeyLatestTag, tagName);
            Preferences.Default.Set(PrefKeyLastCheck,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());

            return new ReleaseInfo(tagName, latestVersion, apkUrl, apkSize, body, releasePageUrl);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Returns true if the app was just updated (version changed since last launch).
    /// Used to detect when SAF tree URI permissions may have been revoked by Android.
    /// </summary>
    public static bool DetectAndRecordVersionChange()
    {
        const string PrefKeyLastLaunchVersion = "last_launch_version";
        string current = InstalledVersion.ToString();
        string last = Preferences.Default.Get(PrefKeyLastLaunchVersion, "");
        Preferences.Default.Set(PrefKeyLastLaunchVersion, current);
        // Return true only when the version actually changed (not first install)
        return !string.IsNullOrEmpty(last) && last != current;
    }

#if ANDROID
    private const string PrefKeyDownloadTreeUri = "download_tree_uri";
    private const string PrefKeyAutoBackupTreeUri = "auto_backup_tree_uri";

    /// <summary>
    /// Returns true if the download folder's SAF tree URI is saved but is no longer valid
    /// (permission was revoked — typically after an in-app APK update).
    /// </summary>
    public static bool IsDownloadSafPermissionRevoked()
        => IsTreeUriPermissionRevoked(PrefKeyDownloadTreeUri);

    /// <summary>
    /// Returns true if the automatic-backup folder's SAF tree URI is saved but is no longer
    /// valid (permission was revoked — typically after an in-app APK update).
    /// </summary>
    public static bool IsAutoBackupSafPermissionRevoked()
        => IsTreeUriPermissionRevoked(PrefKeyAutoBackupTreeUri);

    /// <summary>
    /// Returns true if any saved SAF tree URI (download or automatic-backup folder) is no
    /// longer valid, so the user can be prompted to re-grant access after an update.
    /// </summary>
    public static bool IsSafPermissionRevoked()
        => IsDownloadSafPermissionRevoked() || IsAutoBackupSafPermissionRevoked();

    private static bool IsTreeUriPermissionRevoked(string prefKey)
    {
        string treeUriStr = Preferences.Default.Get(prefKey, "");
        if (string.IsNullOrWhiteSpace(treeUriStr)) return false;

        try
        {
            var ctx = global::Android.App.Application.Context;
            var cr = ctx.ContentResolver!;
            var persistedPerms = cr.PersistedUriPermissions;
            if (persistedPerms == null) return true;

            foreach (var perm in persistedPerms)
            {
                if (perm.Uri != null &&
                    string.Equals(perm.Uri.ToString(), treeUriStr, StringComparison.OrdinalIgnoreCase))
                {
                    return false; // still valid
                }
            }
            return true; // URI saved but not in persisted permissions — revoked
        }
        catch
        {
            return false;
        }
    }
#endif

    /// <summary>
    /// Returns true if a cached newer version is known without hitting the network.
    /// Used for the badge on app startup.
    /// </summary>
    public static bool HasCachedUpdate()
    {
        string tag = Preferences.Default.Get(PrefKeyLatestTag, "");
        if (string.IsNullOrWhiteSpace(tag)) return false;
        string vStr = tag.TrimStart('v');
        return Version.TryParse(vStr, out var v) && v > InstalledVersion;
    }

    /// <summary>
    /// Downloads the APK to the cache directory and triggers the system installer.
    /// Reports progress 0.0–1.0 via <paramref name="progress"/>.
    /// Returns false if the install-unknown-apps permission is missing (settings opened instead).
    /// </summary>
    public static async Task<bool> DownloadAndInstallAsync(
        ReleaseInfo release,
        IProgress<double>? progress = null,
        Action<string>? log = null,
        CancellationToken ct = default)
    {
#if ANDROID
        var ctx = global::Android.App.Application.Context;

        // ── Check install-unknown-apps permission BEFORE downloading ───────────
        // On Android 8+, apps must be individually granted the right to install
        // unknown packages. Check now — before wasting time downloading — and
        // send the user to the settings screen if the grant is missing.
#pragma warning disable CA1416
        if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.O)
        {
            if (ctx.PackageManager?.CanRequestPackageInstalls() == false)
            {
                log?.Invoke("Requesting install-unknown-apps permission...");
                var settingsIntent = new global::Android.Content.Intent(
                    global::Android.Provider.Settings.ActionManageUnknownAppSources,
                    global::Android.Net.Uri.Parse($"package:{ctx.PackageName}"));
                settingsIntent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
                ctx.StartActivity(settingsIntent);
                // Return false — the caller should re-attempt after the user grants permission
                return false;
            }
        }
#pragma warning restore CA1416

        // Save to app-private cache — no storage permission needed
        string cacheDir = ctx.CacheDir!.AbsolutePath;
        string apkPath  = Path.Combine(cacheDir, $"shuka-update-{release.Tag}.apk");

        // Each release uses a distinct tag, so without cleanup one APK per version would pile up
        // in the cache forever. Remove stale update APKs from previous versions/attempts; keep the
        // current file so the system installer can still read it while the user completes the install.
        try
        {
            foreach (string stale in Directory.EnumerateFiles(cacheDir, "shuka-update-*.apk"))
            {
                if (!string.Equals(stale, apkPath, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(stale); } catch { }
                }
            }
        }
        catch { }

        log?.Invoke($"Downloading {release.Tag} ({release.SizeMb:F1} MB)...");

        // Stream download with progress
        using var resp = await _http.GetAsync(release.ApkUrl,
            HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        long total = resp.Content.Headers.ContentLength ?? release.Size;
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var file   = File.Create(apkPath);

        var buffer  = new byte[81920];
        long downloaded = 0;
        int  read;

        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
            downloaded += read;
            if (total > 0) progress?.Report((double)downloaded / total);
        }

        file.Close();
        log?.Invoke("Download complete. Launching installer...");

        InstallApk(ctx, apkPath);
        return true;
#else
        await Task.CompletedTask;
        log?.Invoke("Auto-install is only supported on Android.");
        return false;
#endif
    }

#if ANDROID
    private static void InstallApk(global::Android.Content.Context ctx, string apkPath)
    {
        // Use FileProvider on Android 7+ to share the file securely
        var apkFile = new Java.IO.File(apkPath);
        global::Android.Net.Uri uri;

        if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.N)
        {
            uri = AndroidX.Core.Content.FileProvider.GetUriForFile(
                ctx,
                $"{ctx.PackageName}.fileprovider",
                apkFile)!;
        }
        else
        {
            uri = global::Android.Net.Uri.FromFile(apkFile)!;
        }

        var intent = new global::Android.Content.Intent(
            global::Android.Content.Intent.ActionView);
        intent.SetDataAndType(uri, "application/vnd.android.package-archive");
        intent.AddFlags(global::Android.Content.ActivityFlags.NewTask);
        intent.AddFlags(global::Android.Content.ActivityFlags.GrantReadUriPermission);

        ctx.StartActivity(intent);
    }
#endif
}

/// <summary>Metadata for a GitHub release.</summary>
public record ReleaseInfo(
    string  Tag,
    Version Version,
    string  ApkUrl,
    long    Size,
    string  Notes,
    string  ReleasePageUrl)
{
    public double SizeMb => Size / 1_048_576.0;
    public bool IsNewerThan(Version installed) => Version > installed;
}
