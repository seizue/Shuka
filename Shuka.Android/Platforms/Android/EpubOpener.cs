using Android.Content;
using Android.OS;
using AndroidX.Core.Content;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Maui.Storage;
using Shuka.Core.Adapters;

namespace Shuka.Android.Platforms.Android;

/// <summary>
/// Opens or shares EPUB files using native Android intents with proper
/// URI permission granting. Handles both SAF <c>content://</c> URIs and
/// regular file paths via FileProvider.
/// </summary>
public static class EpubOpener
{
    private const string Authority = "com.seizue.shuka.fileprovider";

    /// <summary>
    /// Returns <c>true</c> if the given EPUB path is accessible — either a
    /// SAF <c>content://</c> URI (verified via content resolver) or a file that exists on disk.
    /// </summary>
    public static bool IsAccessible(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            // Primary check: try opening via ContentResolver.
            try
            {
                var ctx = global::Android.App.Application.Context;
                var uri = global::Android.Net.Uri.Parse(path);
                if (uri != null)
                {
                    using var fd = ctx.ContentResolver?.OpenFileDescriptor(uri, "r");
                    if (fd != null)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[EpubOpener.IsAccessible] ContentResolver OK for '{path}'");
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[EpubOpener.IsAccessible] ContentResolver failed for '{path}': {ex.Message}");
            }

            // Fallback: ContentResolver can throw SecurityException after app restart
            // for SAF URIs even though the physical file still exists on disk.
            // Decode the document URI to a real filesystem path and check File.Exists.
            try
            {
                string? realPath = SafContentUriToRealPath(path);
                if (realPath != null && File.Exists(realPath))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[EpubOpener.IsAccessible] ContentResolver failed but real path exists: '{realPath}'");
                    return true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[EpubOpener.IsAccessible] SAF real-path fallback failed: {ex.Message}");
            }

            return false;
        }
        return File.Exists(path);
    }

    /// <summary>
    /// Attempts to decode a SAF <c>content://</c> document URI to a real filesystem path.
    /// Only works for primary storage (internal storage) documents.
    /// Returns <c>null</c> for external/SD-card URIs or on any error.
    /// </summary>
    public static string? SafContentUriToRealPath(string? contentUri)
    {
        if (string.IsNullOrWhiteSpace(contentUri)) return null;
        if (!contentUri.StartsWith("content://", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var uri = global::Android.Net.Uri.Parse(contentUri);
            if (uri == null) return null;

            // GetDocumentId works on a document URI (not a tree URI).
            string? docId = global::Android.Provider.DocumentsContract.GetDocumentId(uri);
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.SafContentUriToRealPath] contentUri='{contentUri}' docId='{docId}'");

            string? realPath = DecodeDocumentIdToRealPath(docId);
            if (realPath != null)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[EpubOpener.SafContentUriToRealPath] realPath='{realPath}' exists={File.Exists(realPath)}");
                return realPath;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.SafContentUriToRealPath] failed for '{contentUri}': {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Decodes a SAF document id to a real filesystem path. Handles both the internal primary
    /// volume (<c>primary:rel/path</c>) and removable volumes such as SD cards
    /// (<c>1A2B-3C4D:rel/path</c>, mounted at <c>/storage/&lt;volume-id&gt;</c>).
    /// Returns <c>null</c> when the volume cannot be mapped.
    /// </summary>
    private static string? DecodeDocumentIdToRealPath(string? docId)
    {
        string? primaryRoot;
#pragma warning disable CA1422
        primaryRoot = global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath;
#pragma warning restore CA1422
        return Shuka.Core.EpubPathHelpers.DecodeDocumentId(docId, primaryRoot);
    }

    /// <summary>
    /// Returns <c>true</c> if the given EPUB is accessible and is a valid non-corrupted ZIP/EPUB file.
    /// </summary>
    public static bool IsValidEpub(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (!IsAccessible(path)) return false;
        try
        {
            if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            {
                var ctx = global::Android.App.Application.Context;
                var uri = global::Android.Net.Uri.Parse(path);
                if (uri == null) return false;
                using var stream = ctx.ContentResolver?.OpenInputStream(uri);
                if (stream == null) return false;
                using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
                return archive.Entries.Count > 0;
            }
            else
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                return zip.Entries.Count > 0;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Open an EPUB file in an external reader app using <c>ACTION_VIEW</c>.
    /// </summary>
    /// <exception cref="FileNotFoundException">The EPUB file doesn't exist on disk.</exception>
    /// <exception cref="InvalidOperationException">No EPUB reader app is installed.</exception>
    public static void Open(string epubPath)
    {
        var intent = BuildViewIntent(epubPath);
        Launch(intent, "No EPUB reader app is installed. Install one from the Play Store and try again.");
    }

    /// <summary>
    /// Share an EPUB file via the system share sheet using <c>ACTION_SEND</c>.
    /// </summary>
    /// <exception cref="FileNotFoundException">The EPUB file doesn't exist on disk.</exception>
    /// <exception cref="InvalidOperationException">No app found to share the EPUB file.</exception>
    public static void Share(string epubPath, string title)
    {
        var sendIntent = BuildSendIntent(epubPath, title);
        var chooser = Intent.CreateChooser(sendIntent, "Share EPUB")!;
        chooser.AddFlags(ActivityFlags.GrantReadUriPermission);
        Launch(chooser, "No app found to share the EPUB file.");
    }

    /// <summary>
    /// Share one or more EPUB files via the system share sheet. Uses <c>ACTION_SEND</c>
    /// for a single file and <c>ACTION_SEND_MULTIPLE</c> (with <c>ClipData</c> so read
    /// permission propagates to every URI on modern Android) for multiple files.
    /// </summary>
    /// <exception cref="FileNotFoundException">None of the provided EPUB files could be accessed.</exception>
    /// <exception cref="InvalidOperationException">No app found to share the EPUB files.</exception>
    public static void ShareMultiple(IReadOnlyList<(string Path, string Title)> items)
    {
        if (items == null || items.Count == 0)
            throw new FileNotFoundException("No EPUB files to share.");

        var ctx = global::Android.App.Application.Context;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uris = new List<global::Android.Net.Uri>();
        var titles = new List<string>();

        foreach (var (path, title) in items)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            var uri = ResolveShareUri(ctx, path);
            if (uri == null) continue;
            if (!seen.Add(uri.ToString() ?? path)) continue;
            uris.Add(uri);
            titles.Add(title);
        }

        if (uris.Count == 0)
            throw new FileNotFoundException("No accessible EPUB files found to share.");

        if (uris.Count == 1)
        {
            var singleIntent = new Intent(Intent.ActionSend);
            singleIntent.SetType("application/epub+zip");
            singleIntent.PutExtra(Intent.ExtraStream, uris[0]);
            singleIntent.PutExtra(Intent.ExtraSubject, titles[0]);
            singleIntent.ClipData = ClipData.NewRawUri(titles[0], uris[0]);
            singleIntent.AddFlags(ActivityFlags.GrantReadUriPermission);

            var singleChooser = Intent.CreateChooser(singleIntent, "Share EPUB")!;
            singleChooser.AddFlags(ActivityFlags.GrantReadUriPermission);
            Launch(singleChooser, "No app found to share the EPUB file.");
            return;
        }

        var parcelables = new List<global::Android.OS.IParcelable>(uris.Count);
        ClipData? clipData = null;
        foreach (var uri in uris)
        {
            parcelables.Add(uri);
            if (clipData == null)
                clipData = ClipData.NewRawUri("EPUB files", uri);
            else
                clipData.AddItem(new ClipData.Item(uri));
        }

        var multiIntent = new Intent(Intent.ActionSendMultiple);
        multiIntent.SetType("application/epub+zip");
        multiIntent.PutParcelableArrayListExtra(Intent.ExtraStream, parcelables);
        multiIntent.PutExtra(Intent.ExtraSubject, $"{uris.Count} EPUB files");
        multiIntent.ClipData = clipData;
        multiIntent.AddFlags(ActivityFlags.GrantReadUriPermission);

        var chooser = Intent.CreateChooser(multiIntent, $"Share {uris.Count} EPUBs")!;
        chooser.AddFlags(ActivityFlags.GrantReadUriPermission);
        Launch(chooser, "No app found to share the EPUB files.");
    }

    private static global::Android.Net.Uri? ResolveShareUri(global::Android.Content.Context ctx, string epubPath)
    {
        if (epubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return global::Android.Net.Uri.Parse(epubPath);

        if (File.Exists(epubPath))
        {
            var file = new Java.IO.File(epubPath);
            return AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, Authority, file);
        }

        return null;
    }

    // ── Intent builders ─────────────────────────────────────────────────────

    private static Intent BuildViewIntent(string epubPath)
    {
        var ctx = global::Android.App.Application.Context;

        if (epubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = global::Android.Net.Uri.Parse(epubPath)!;
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "application/epub+zip");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            return intent;
        }

        if (File.Exists(epubPath))
        {
            var file = new Java.IO.File(epubPath);
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, Authority, file);
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "application/epub+zip");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            return intent;
        }

        throw new FileNotFoundException("EPUB file not found.", epubPath);
    }

    private static Intent BuildSendIntent(string epubPath, string title)
    {
        var ctx = global::Android.App.Application.Context;

        if (epubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = global::Android.Net.Uri.Parse(epubPath)!;
            var intent = new Intent(Intent.ActionSend);
            intent.SetType("application/epub+zip");
            intent.PutExtra(Intent.ExtraStream, uri);
            intent.PutExtra(Intent.ExtraSubject, title);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            return intent;
        }

        if (File.Exists(epubPath))
        {
            var file = new Java.IO.File(epubPath);
            var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(ctx, Authority, file);
            var intent = new Intent(Intent.ActionSend);
            intent.SetType("application/epub+zip");
            intent.PutExtra(Intent.ExtraStream, uri);
            intent.PutExtra(Intent.ExtraSubject, title);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            return intent;
        }

        throw new FileNotFoundException("EPUB file not found.", epubPath);
    }

    // ── Launch helper ───────────────────────────────────────────────────────

    private static void Launch(Intent intent, string noAppMessage)
    {
        var ctx = global::Android.App.Application.Context;

        // NOTE: Do NOT check ResolveActivity() here — on Android 11+
        // (API 30) package-visibility restrictions cause it to return null
        // for implicit intents even when capable apps are installed.
        // StartActivity() itself is unaffected and resolves correctly.

        try
        {
            // Prefer the current Activity for proper back-stack behaviour
            var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            if (activity != null)
            {
                activity.StartActivity(intent);
            }
            else
            {
                intent.AddFlags(ActivityFlags.NewTask);
                ctx.StartActivity(intent);
            }
        }
        catch (global::Android.Content.ActivityNotFoundException)
        {
            throw new InvalidOperationException(noAppMessage);
        }
        catch (Java.Lang.SecurityException ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EpubOpener.Launch] SecurityException: {ex.Message}");
            throw new InvalidOperationException("Permission denied opening EPUB: " + ex.Message, ex);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[EpubOpener.Launch] Exception: {ex.Message}");
            throw new InvalidOperationException("Could not open EPUB: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Searches the SAF tree URI for a file with the given display name and returns its content URI if found.
    /// </summary>
    public static string? FindFileInSafTree(string treeUriStr, string displayName)
    {
        try
        {
            var ctx = global::Android.App.Application.Context;
            var treeUri = global::Android.Net.Uri.Parse(treeUriStr);
            if (treeUri == null) return null;

            var treeDocId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
            var childrenUri = global::Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(treeUri, treeDocId!);
            if (childrenUri == null) return null;

            var cr = ctx.ContentResolver;
            if (cr == null) return null;

            string[] projection = {
                global::Android.Provider.DocumentsContract.Document.ColumnDocumentId,
                global::Android.Provider.DocumentsContract.Document.ColumnDisplayName
            };

            using var cursor = cr.Query(childrenUri, projection, null, null, null);
            if (cursor != null)
            {
                while (cursor.MoveToNext())
                {
                    string? name = cursor.GetString(1);
                    if (string.Equals(name, displayName, StringComparison.OrdinalIgnoreCase))
                    {
                        string? docId = cursor.GetString(0);
                        if (docId == null) continue;
                        var docUri = global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
                        return docUri?.ToString();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[SAF] FindFileInSafTree error: {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Resolves the best accessible EPUB path for a history/download entry.
    /// Checks the stored path first, then scans every known download location.
    /// Returns a filesystem path when possible (heals stale SAF content URIs).
    /// </summary>
    public static string? ResolveAccessiblePath(string? storedPath, string? title, string? url = null)
    {
        string? resolved = ResolveAccessiblePathCore(storedPath, title, url);
        if (resolved == null) return null;

        // The stored path was unusable and we healed to another path. If that healed copy sits in
        // the SAME folder as the stale stored path, prefer a copy the user moved to a different
        // folder — so History/Scan relink to the book's new location instead of a leftover
        // duplicate the app once regenerated in the old folder.
        if (!string.Equals(resolved, storedPath, StringComparison.Ordinal))
            resolved = PreferCopyInDifferentFolder(resolved, storedPath);

        return resolved;
    }

    private static string? ResolveAccessiblePathCore(string? storedPath, string? title, string? url = null)
    {
        System.Diagnostics.Debug.WriteLine(
            $"[EpubOpener.ResolveAccessiblePath] storedPath='{storedPath ?? "null"}' " +
            $"title='{title ?? "null"}' url='{url ?? "null"}'");

        // 1. Stored path (as-is, then decoded real path for content:// URIs)
        if (TryResolveSinglePath(storedPath, "stored", out string? resolved))
            return resolved;

        // 2. Filename from stored path — title sanitization may have changed since download
        string? storedFileName = GetEpubFileName(storedPath);
        if (!string.IsNullOrWhiteSpace(storedFileName))
        {
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.ResolveAccessiblePath] scanning by stored filename '{storedFileName}'");
            if (TryFindByFileName(storedFileName, storedPath, out resolved))
                return resolved;
        }

        // 3. URL slug (czbooks/quanben book id) — often the actual on-disk filename
        if (!string.IsNullOrWhiteSpace(url))
        {
            resolved = TryFindByUrlSlug(url, storedPath);
            if (resolved != null)
                return resolved;
        }

        // 4. Title-derived filename across all download locations
        if (!string.IsNullOrWhiteSpace(title))
        {
            resolved = FindExistingEpub(title, storedPath);
            if (resolved != null)
                return resolved;
        }

        // 5. Last resort: scan download folders for any .epub matching slug or title
        resolved = ScanDownloadFolders(storedPath, title, url);
        if (resolved != null)
            return resolved;

        System.Diagnostics.Debug.WriteLine("[EpubOpener.ResolveAccessiblePath] no accessible EPUB found");
        return null;
    }

    /// <summary>
    /// When the healed path sits in the same folder as the stale stored path, look for an
    /// accessible copy of the same file in a different folder (e.g. the user's category folder)
    /// and prefer that. Returns <paramref name="resolved"/> unchanged when no such copy exists.
    /// </summary>
    private static string PreferCopyInDifferentFolder(string resolved, string? storedPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(storedPath)) return resolved;

            string? storedReal = storedPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
                ? SafContentUriToRealPath(storedPath)
                : storedPath;
            if (string.IsNullOrWhiteSpace(storedReal)) return resolved;

            string? resolvedReal = resolved.StartsWith("content://", StringComparison.OrdinalIgnoreCase)
                ? SafContentUriToRealPath(resolved)
                : resolved;
            if (string.IsNullOrWhiteSpace(resolvedReal)) return resolved;

            string storedDir   = Path.GetDirectoryName(Path.GetFullPath(storedReal))   ?? "";
            string resolvedDir = Path.GetDirectoryName(Path.GetFullPath(resolvedReal)) ?? "";
            if (!string.Equals(storedDir, resolvedDir, StringComparison.OrdinalIgnoreCase))
                return resolved; // already relinked to a different folder

            string fileName = Path.GetFileName(resolvedReal);
            if (string.IsNullOrWhiteSpace(fileName)) return resolved;

            foreach (string other in FindAllExistingPaths(fileName))
            {
                try
                {
                    string otherDir = Path.GetDirectoryName(Path.GetFullPath(other)) ?? "";
                    if (string.Equals(otherDir, storedDir, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!IsAccessible(other)) continue;

                    string preferred = PreferFilesystemPath(other);
                    System.Diagnostics.Debug.WriteLine(
                        $"[EpubOpener.PreferCopyInDifferentFolder] '{resolved}' \u2192 '{preferred}'");
                    return preferred;
                }
                catch { }
            }
        }
        catch { }

        return resolved;
    }

    /// <summary>
    /// Prefer a real filesystem path over a SAF content URI for opening/sharing.
    /// </summary>
    public static string PreferFilesystemPath(string path)
    {
        if (!path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
            return path;

        string? realPath = SafContentUriToRealPath(path);
        if (realPath != null && File.Exists(realPath))
        {
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.PreferFilesystemPath] '{path}' → '{realPath}'");
            return realPath;
        }

        return path;
    }

    /// <summary>
    /// Checks every known download location for an EPUB matching the given title.
    /// Optionally uses <paramref name="storedPath"/> to recover the original filename.
    /// </summary>
    public static string? FindExistingEpub(string title, string? storedPath = null)
    {
        string fileName = Shuka.Core.EpubPathHelpers.SanitizeFileName(title) + ".epub";
        System.Diagnostics.Debug.WriteLine(
            $"[EpubOpener.FindExistingEpub] title='{title}' fileName='{fileName}' storedPath='{storedPath ?? "null"}'");

        if (TryFindByFileName(fileName, storedPath, out string? resolved))
            return resolved;

        System.Diagnostics.Debug.WriteLine(
            $"[EpubOpener.FindExistingEpub] No EPUB found for '{title}'");
        return null;
    }

    /// <summary>
    /// Returns every accessible on-disk path (real filesystem paths) whose file name matches
    /// <paramref name="fileName"/> exactly, across the shallow download directories and the
    /// recursive EPUB index. Used by the download pipeline to reuse or overwrite an existing
    /// copy that the user moved into a category folder (possibly on an SD card) instead of
    /// writing a duplicate next to it.
    /// </summary>
    public static IEnumerable<string> FindAllExistingPaths(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return Array.Empty<string>();

        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        foreach (string dir in EnumerateDownloadDirectories())
        {
            try
            {
                string candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate) && seen.Add(candidate))
                    result.Add(candidate);
            }
            catch { }
        }

        var index = TryGetCachedEpubIndexByName();
        if (index != null && index.TryGetValue(fileName, out var matches))
        {
            foreach (string candidate in matches)
            {
                try
                {
                    if (File.Exists(candidate) && seen.Add(candidate))
                        result.Add(candidate);
                }
                catch { }
            }
        }

        return result;
    }

    private static bool TryResolveSinglePath(string? path, string source, out string? resolved)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.TryResolveSinglePath] ({source}) path is null/empty");
            return false;
        }

        if (IsAccessible(path))
        {
            resolved = PreferFilesystemPath(path);
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.TryResolveSinglePath] ({source}) accessible: '{path}' → '{resolved}'");
            return true;
        }

        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            string? realPath = SafContentUriToRealPath(path);
            bool exists = realPath != null && File.Exists(realPath);
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.TryResolveSinglePath] ({source}) content URI not accessible via resolver; " +
                $"realPath='{realPath ?? "null"}' exists={exists}");
            if (exists)
            {
                resolved = realPath;
                return true;
            }
        }
        else
        {
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.TryResolveSinglePath] ({source}) file path not accessible: '{path}' exists={File.Exists(path)}");
        }

        return false;
    }

    private static bool TryFindByFileName(string fileName, string? hintPath, out string? resolved)
    {
        resolved = null;

        string treeUriStr = Preferences.Default.Get("download_tree_uri", "");
        if (!string.IsNullOrWhiteSpace(treeUriStr))
        {
            string? safUri = FindFileInSafTree(treeUriStr, fileName);
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.TryFindByFileName] SAF content-URI for '{fileName}': '{safUri ?? "null"}'");
            if (safUri != null && TryResolveSinglePath(safUri, "saf-uri", out resolved))
                return true;
        }

        foreach (string dir in EnumerateDownloadDirectories(hintPath))
        {
            string candidate = Path.Combine(dir, fileName);
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.TryFindByFileName] checking '{candidate}'");
            if (TryResolveSinglePath(candidate, "scan", out resolved))
                return true;
        }

        // Recursive index — finds EPUBs moved into user category folders (incl. SD card) that
        // the shallow directory list above cannot reach. Only consulted when already warmed.
        var index = TryGetCachedEpubIndexByName();
        if (index != null && index.TryGetValue(fileName, out var indexedMatches))
        {
            foreach (string candidate in indexedMatches)
            {
                if (TryResolveSinglePath(candidate, "index", out resolved))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns every directory that may contain downloaded EPUBs (default, custom, SAF-decoded, and common user folders).
    /// </summary>
    public static IEnumerable<string> EnumerateDownloadDirectories(string? hintPath = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string full = Path.GetFullPath(dir);
                if (seen.Add(full))
                    System.Diagnostics.Debug.WriteLine(
                        $"[EpubOpener.EnumerateDownloadDirectories] + '{full}'");
            }
            catch { /* invalid path */ }
        }

        void TryAddWithSubs(string? parentDir)
        {
            if (string.IsNullOrWhiteSpace(parentDir)) return;
            TryAdd(parentDir);
            try
            {
                if (Directory.Exists(parentDir))
                {
                    foreach (var sub in Directory.EnumerateDirectories(parentDir))
                    {
                        TryAdd(sub);
                    }
                }
            }
            catch { }
        }

        // Downloads directory and its subdirectories (e.g. Downloads/Shuka, Downloads/Novels, Downloads/Books)
        try
        {
            var dlDir = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDownloads);
            if (dlDir != null && !string.IsNullOrWhiteSpace(dlDir.AbsolutePath))
            {
                string dlPath = dlDir.AbsolutePath;
                TryAdd(Path.Combine(dlPath, "Shuka"));
                TryAddWithSubs(dlPath);
            }
        }
        catch { }

        // Documents directory and its subdirectories
        try
        {
            var docDir = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDocuments);
            if (docDir != null && !string.IsNullOrWhiteSpace(docDir.AbsolutePath))
            {
                string docPath = docDir.AbsolutePath;
                TryAdd(Path.Combine(docPath, "Shuka"));
                TryAddWithSubs(docPath);
            }
        }
        catch { }

        // Standard library / book folders on primary external storage
        try
        {
            var extDir = global::Android.OS.Environment.ExternalStorageDirectory;
            if (extDir != null && !string.IsNullOrWhiteSpace(extDir.AbsolutePath))
            {
                string root = extDir.AbsolutePath;
                TryAdd(Path.Combine(root, "Books"));
                TryAdd(Path.Combine(root, "eBooks"));
                TryAdd(Path.Combine(root, "Novels"));
                TryAdd(Path.Combine(root, "Shuka"));
            }
        }
        catch { }

        // Configured custom paths
        try
        {
            string savedPath = Preferences.Default.Get("download_output_path", "");
            TryAddWithSubs(savedPath);

            string? safDir = DecodeSafTreeDirectory();
            TryAddWithSubs(safDir);
        }
        catch { }

        // Include the parent folder from a stored path (covers previous or custom locations)
        if (!string.IsNullOrWhiteSpace(hintPath))
        {
            try
            {
                if (hintPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    string? realPath = SafContentUriToRealPath(hintPath);
                    if (!string.IsNullOrWhiteSpace(realPath))
                        TryAddWithSubs(Path.GetDirectoryName(realPath));
                }
                else
                {
                    TryAddWithSubs(Path.GetDirectoryName(hintPath));
                }
            }
            catch { }
        }

        // Include parent folders of existing history items
        try
        {
            foreach (var h in Services.HistoryService.Instance.Entries)
            {
                if (!string.IsNullOrWhiteSpace(h.EpubPath) && !h.EpubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    try { TryAdd(Path.GetDirectoryName(h.EpubPath)); } catch { }
                }
            }
        }
        catch { }

        return seen;
    }

    private static string? DecodeSafTreeDirectory()
    {
        string treeUriStr = Preferences.Default.Get("download_tree_uri", "");
        if (string.IsNullOrWhiteSpace(treeUriStr)) return null;

        try
        {
            var treeUri = global::Android.Net.Uri.Parse(treeUriStr);
            if (treeUri == null) return null;

            string? docId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
            return DecodeDocumentIdToRealPath(docId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.DecodeSafTreeDirectory] failed: {ex.Message}");
            return null;
        }
    }

    private static string? GetEpubFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        if (path.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
        {
            string? realPath = SafContentUriToRealPath(path);
            if (!string.IsNullOrWhiteSpace(realPath))
                return Path.GetFileName(realPath);

            // Last segment of the URI may encode the filename
            try
            {
                var uri = global::Android.Net.Uri.Parse(path);
                string? last = uri?.LastPathSegment;
                if (!string.IsNullOrWhiteSpace(last))
                    return Uri.UnescapeDataString(last);
            }
            catch { }
            return null;
        }

        return Path.GetFileName(path);
    }

    /// <summary>Extracts the book id slug from czbooks/quanben-style URLs.</summary>
    public static string? ExtractBookSlug(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var m = System.Text.RegularExpressions.Regex.Match(
            url, @"/n/([^/?#]+)",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? TryFindByUrlSlug(string url, string? hintPath)
    {
        string? slug = ExtractBookSlug(url);
        if (string.IsNullOrWhiteSpace(slug)) return null;

        System.Diagnostics.Debug.WriteLine(
            $"[EpubOpener.TryFindByUrlSlug] slug='{slug}'");

        string[] candidates =
        [
            Shuka.Core.EpubPathHelpers.SanitizeFileName(slug) + ".epub",
            slug + ".epub",
        ];

        foreach (string fileName in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (TryFindByFileName(fileName, hintPath, out string? resolved))
                return resolved;
        }

        return null;
    }

    /// <summary>
    /// Lists .epub files in all download directories and picks the best match by slug or title.
    /// </summary>
    private static string? ScanDownloadFolders(string? hintPath, string? title, string? url)
    {
        string? slug = ExtractBookSlug(url);
        string? slugKey = slug != null ? Shuka.Core.EpubPathHelpers.SanitizeFileName(slug).ToLowerInvariant() : null;
        string? titleKey = !string.IsNullOrWhiteSpace(title)
            ? Shuka.Core.EpubPathHelpers.SanitizeFileName(title).ToLowerInvariant()
            : null;
        string? storedKey = GetEpubFileName(hintPath)?.ToLowerInvariant();

        if (slugKey == null && titleKey == null && storedKey == null)
            return null;

        System.Diagnostics.Debug.WriteLine(
            $"[EpubOpener.ScanDownloadFolders] slugKey='{slugKey}' titleKey='{titleKey}' storedKey='{storedKey}'");

        string? bestPath = null;
        int bestScore = 0;

        // Prefer the cached recursive index (covers SD card + nested user folders). Fall back to
        // a shallow per-directory scan when the index has not been warmed yet.
        IEnumerable<string> candidateFiles =
            TryGetCachedEpubIndexFiles() ?? EnumerateEpubFilesInDownloadDirs(hintPath);

        foreach (string file in candidateFiles)
        {
            try
            {
                string name = Path.GetFileName(file);
                string nameKey = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
                int score = Shuka.Core.EpubPathHelpers.ScoreEpubName(nameKey, slugKey, titleKey, storedKey);
                if (score > bestScore && TryResolveSinglePath(file, "folder-scan", out _))
                {
                    bestScore = score;
                    bestPath = PreferFilesystemPath(file);
                    System.Diagnostics.Debug.WriteLine(
                        $"[EpubOpener.ScanDownloadFolders] candidate '{file}' score={score}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[EpubOpener.ScanDownloadFolders] error for '{file}': {ex.Message}");
            }
        }

        // If filename didn't match with high confidence, inspect EPUB metadata as a last resort.
        // Bounded so a stale index with many files cannot stall path resolution.
        if (bestScore < 75 && !string.IsNullOrWhiteSpace(title))
        {
            int metadataChecks = 0;
            foreach (string file in candidateFiles)
            {
                if (metadataChecks++ >= 40) break;
                try
                {
                    if (IsEpubTitleMatch(file, title) && TryResolveSinglePath(file, "metadata-scan", out _))
                    {
                        bestScore = 90;
                        bestPath = PreferFilesystemPath(file);
                        System.Diagnostics.Debug.WriteLine(
                            $"[EpubOpener.ScanDownloadFolders] OPF metadata matched '{file}' for title '{title}'");
                        break;
                    }
                }
                catch { }
            }
        }

        if (bestPath != null)
            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener.ScanDownloadFolders] best match: '{bestPath}' score={bestScore}");

        return bestScore >= 75 ? bestPath : null;
    }

    /// <summary>
    /// Shallow fallback used when the recursive EPUB index has not been warmed: lists .epub files
    /// directly inside every known download directory.
    /// </summary>
    private static List<string> EnumerateEpubFilesInDownloadDirs(string? hintPath)
    {
        var files = new List<string>();
        foreach (string dir in EnumerateDownloadDirectories(hintPath))
        {
            if (!Directory.Exists(dir)) continue;
            try { files.AddRange(Directory.EnumerateFiles(dir, "*.epub")); } catch { }
        }
        return files;
    }

    private static bool IsEpubTitleMatch(string filePath, string targetTitle)
    {
        try
        {
            if (!File.Exists(filePath)) return false;
            using var stream = File.OpenRead(filePath);
            using var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
            var opf = archive.GetEntry("OEBPS/content.opf");
            if (opf == null) return false;

            using var reader = new StreamReader(opf.Open());
            string opfText = reader.ReadToEnd();
            var tMatch = System.Text.RegularExpressions.Regex.Match(
                opfText, @"<dc:title[^>]*>(.*?)</dc:title>",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (tMatch.Success && !string.IsNullOrWhiteSpace(tMatch.Groups[1].Value))
            {
                string epubTitle = System.Net.WebUtility.HtmlDecode(tMatch.Groups[1].Value.Trim());
                return string.Equals(epubTitle, targetTitle, StringComparison.OrdinalIgnoreCase) ||
                       (epubTitle.Length > 3 && targetTitle.Contains(epubTitle, StringComparison.OrdinalIgnoreCase)) ||
                       (targetTitle.Length > 3 && epubTitle.Contains(targetTitle, StringComparison.OrdinalIgnoreCase));
            }
        }
        catch { }
        return false;
    }

    /// <summary>
    /// Deletes an EPUB file from disk or SAF storage if present.
    /// Returns <c>true</c> if the file was deleted or is no longer accessible.
    /// </summary>
    public static bool DeleteFile(string? storedPath, string? resolvedPath = null)
    {
        var candidates = new List<string>();
        void AddCandidate(string? p)
        {
            if (!string.IsNullOrWhiteSpace(p) &&
                !candidates.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(p);
            }
        }

        AddCandidate(resolvedPath);
        AddCandidate(storedPath);
        if (resolvedPath?.StartsWith("content://", StringComparison.OrdinalIgnoreCase) == true)
            AddCandidate(SafContentUriToRealPath(resolvedPath));
        if (storedPath?.StartsWith("content://", StringComparison.OrdinalIgnoreCase) == true)
            AddCandidate(SafContentUriToRealPath(storedPath));

        if (candidates.Count == 0)
            return true;

        var ctx = global::Android.App.Application.Context;

        foreach (string candidate in candidates)
        {
            try
            {
                if (candidate.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    var uri = global::Android.Net.Uri.Parse(candidate);
                    if (uri != null && ctx.ContentResolver != null)
                    {
                        global::Android.Provider.DocumentsContract.DeleteDocument(ctx.ContentResolver, uri);
                    }
                }
                else if (File.Exists(candidate))
                {
                    File.Delete(candidate);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[EpubOpener.DeleteFile] Failed to delete '{candidate}': {ex.Message}");
            }
        }

        return !candidates.Any(IsAccessible);
    }

    // ── Recursive EPUB index ─────────────────────────────────────────────────
    //
    // History entries store the path an EPUB had when it was downloaded. Users often move the
    // file into their own category folders afterwards — frequently on a removable SD card. The
    // shallow EnumerateDownloadDirectories list cannot reach those, and walking every candidate
    // folder on every resolution would be far too slow. Instead we build a filename → paths map
    // of every EPUB under the known storage roots once, cache it briefly, and consult it during
    // path resolution. The index is only ever built off the UI thread (via WarmEpubIndexAsync).

    // Directories never worth descending into while indexing.
    private static readonly HashSet<string> EpubIndexSkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Android", ".android_secure", "$RECYCLE.BIN", "System Volume Information",
        "LOST.DIR", ".thumbnails", "cache", ".trash",
    };

    private const int EpubIndexTtlMs    = 60_000;
    private const int EpubIndexMaxDepth = 4;
    private const int EpubIndexMaxDirs  = 4000;

    private static readonly object _epubIndexLock      = new();
    private static readonly object _epubIndexBuildGate = new();
    private static List<string>? _epubIndexFiles;
    private static Dictionary<string, List<string>>? _epubIndexByName;
    private static long _epubIndexBuiltTick = long.MinValue;

    /// <summary>
    /// Rebuilds the recursive EPUB index on a background thread when it is missing or stale.
    /// Safe to call frequently — the scan is skipped while the index is still fresh.
    /// </summary>
    public static Task WarmEpubIndexAsync() => Task.Run(() =>
    {
        try { EnsureEpubIndex(); } catch { /* index is best-effort */ }
    });

    /// <summary>
    /// Forces a fresh rebuild of the recursive EPUB index on a background thread, ignoring the TTL.
    /// Used by the History "Scan" action so a manual scan always reflects the current filesystem.
    /// </summary>
    public static Task ForceRebuildEpubIndexAsync() => Task.Run(() =>
    {
        try
        {
            lock (_epubIndexLock)
            {
                _epubIndexFiles     = null;
                _epubIndexByName    = null;
                _epubIndexBuiltTick = long.MinValue;
            }
            EnsureEpubIndex();
        }
        catch { /* index is best-effort */ }
    });

    private static void EnsureEpubIndex()
    {
        lock (_epubIndexLock)
        {
            if (_epubIndexFiles != null && System.Environment.TickCount64 - _epubIndexBuiltTick < EpubIndexTtlMs)
                return;
        }

        // Serialize concurrent builds so two warm calls do not scan in parallel.
        lock (_epubIndexBuildGate)
        {
            lock (_epubIndexLock)
            {
                if (_epubIndexFiles != null && System.Environment.TickCount64 - _epubIndexBuiltTick < EpubIndexTtlMs)
                    return;
            }

            var files  = new List<string>();
            var byName = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            int dirBudget = EpubIndexMaxDirs;

            foreach (string root in GetEpubScanRoots())
                CollectEpubFiles(root, files, byName, ref dirBudget);

            lock (_epubIndexLock)
            {
                _epubIndexFiles     = files;
                _epubIndexByName    = byName;
                _epubIndexBuiltTick = System.Environment.TickCount64;
            }

            System.Diagnostics.Debug.WriteLine(
                $"[EpubOpener] EPUB index built: {files.Count} file(s)");
        }
    }

    private static List<string>? TryGetCachedEpubIndexFiles()
    {
        lock (_epubIndexLock) { return _epubIndexFiles; }
    }

    private static Dictionary<string, List<string>>? TryGetCachedEpubIndexByName()
    {
        lock (_epubIndexLock) { return _epubIndexByName; }
    }

    /// <summary>
    /// Roots to walk when building the EPUB index. Removable volumes (SD cards) are walked in
    /// full (bounded depth) because users categorise books anywhere on them; the internal primary
    /// volume is only walked in the usual book folders to keep the scan cheap. Deliberately does
    /// not reuse <see cref="EnumerateDownloadDirectories"/> — that list is also used for writing
    /// history/dismissed backups and must not gain raw SD-card roots.
    /// </summary>
    private static IEnumerable<string> GetEpubScanRoots()
    {
        var seen  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new List<string>();

        void Add(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                string full = Path.GetFullPath(dir);
                if (seen.Add(full)) roots.Add(full);
            }
            catch { }
        }

        // Removable volumes (SD cards) — user category folders typically live here.
        foreach (string vol in GetSecondaryStorageRoots())
            Add(vol);

        // Internal primary volume — only the usual locations.
        try
        {
            var dl = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDownloads);
            if (dl != null) Add(dl.AbsolutePath);

            var doc = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDocuments);
            if (doc != null) Add(doc.AbsolutePath);
        }
        catch { }

#pragma warning disable CA1422
        var extDir = global::Android.OS.Environment.ExternalStorageDirectory;
#pragma warning restore CA1422
        if (extDir != null && !string.IsNullOrWhiteSpace(extDir.AbsolutePath))
        {
            string root = extDir.AbsolutePath;
            Add(Path.Combine(root, "Books"));
            Add(Path.Combine(root, "eBooks"));
            Add(Path.Combine(root, "Novels"));
            Add(Path.Combine(root, "Shuka"));
        }

        // Configured download folder and the parents of existing history entries.
        try
        {
            Add(Preferences.Default.Get("download_output_path", ""));
            Add(DecodeSafTreeDirectory());

            foreach (var h in Services.HistoryService.Instance.Entries)
            {
                if (!string.IsNullOrWhiteSpace(h.EpubPath) &&
                    !h.EpubPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase))
                {
                    try { Add(Path.GetDirectoryName(h.EpubPath)); } catch { }
                }
            }
        }
        catch { }

        return roots;
    }

    /// <summary>
    /// Mount roots of removable storage volumes (SD cards), excluding the internal primary volume
    /// (which <see cref="GetEpubScanRoots"/> scans selectively instead).
    /// </summary>
    private static IEnumerable<string> GetSecondaryStorageRoots()
    {
        var roots = new List<string>();
        try
        {
            var ctx  = global::Android.App.Application.Context;
            var dirs = ctx.GetExternalFilesDirs(null); // <volume>/Android/data/<pkg>/files per volume
            if (dirs != null)
            {
                foreach (var dir in dirs)
                {
                    if (dir == null || string.IsNullOrWhiteSpace(dir.AbsolutePath)) continue;
                    string path = dir.AbsolutePath;
                    int idx = path.IndexOf("/Android/", StringComparison.OrdinalIgnoreCase);
                    string root = idx > 0 ? path[..idx] : path;
                    if (!string.IsNullOrWhiteSpace(root)) roots.Add(root);
                }
            }
        }
        catch { }

        string? primary = null;
        try
        {
#pragma warning disable CA1422
            primary = global::Android.OS.Environment.ExternalStorageDirectory?.AbsolutePath;
#pragma warning restore CA1422
        }
        catch { }

        return roots
            .Where(r => string.IsNullOrWhiteSpace(primary)
                        || !string.Equals(r.TrimEnd('/'), primary!.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Depth- and count-bounded recursive walk collecting every <c>.epub</c> file under
    /// <paramref name="root"/> into <paramref name="files"/> and <paramref name="byName"/>.
    /// </summary>
    private static void CollectEpubFiles(
        string root, List<string> files, Dictionary<string, List<string>> byName, ref int dirBudget)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;

        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0 && dirBudget > 0)
        {
            var (dir, depth) = stack.Pop();
            dirBudget--;

            try
            {
                foreach (string file in Directory.EnumerateFiles(dir))
                {
                    if (!file.EndsWith(".epub", StringComparison.OrdinalIgnoreCase)) continue;

                    files.Add(file);
                    string key = Path.GetFileName(file);
                    if (!byName.TryGetValue(key, out var list))
                    {
                        list = new List<string>();
                        byName[key] = list;
                    }
                    list.Add(file);
                }
            }
            catch { }

            if (depth >= EpubIndexMaxDepth) continue;

            try
            {
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);
                    if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
                    if (EpubIndexSkipDirs.Contains(name)) continue;
                    stack.Push((sub, depth + 1));
                }
            }
            catch { }
        }
    }
}
