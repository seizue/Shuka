using System.Text.RegularExpressions;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Services;

/// <summary>
/// Resolves where downloaded EPUBs are written and moves them there. On Android the
/// user picks a folder via SAF, so the destination can be either a plain filesystem
/// path or a <c>content://</c> tree URI; this service hides that split (and the
/// scoped-storage fallbacks) from the download pipeline. Extracted from
/// <see cref="DownloadManager"/>.
/// </summary>
internal static class OutputDirectoryService
{
    private const string PrefKeyDownloadPath    = "download_output_path";
    private const string PrefKeyDownloadTreeUri = "download_tree_uri";

    /// <summary>
    /// True when the app may write to public storage paths directly (legacy write access).
    /// On Android 11+ this requires All Files Access (MANAGE_EXTERNAL_STORAGE); without it,
    /// files must be written through SAF (DocumentsContract) instead.
    /// </summary>
    private static bool HasLegacyStorageWriteAccess()
    {
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            return global::Android.OS.Environment.IsExternalStorageManager;
        return true;
#else
        return true;
#endif
    }

    /// <summary>
    /// Copies the EPUB from the app cache to the user's chosen output folder.
    /// On Android uses SAF DocumentsContract when a tree URI is set so scoped
    /// storage restrictions are bypassed. Falls back to a plain File.Move on
    /// other platforms or when no tree URI is configured.
    /// Returns the final file path (or content URI string on Android SAF).
    /// </summary>
    public static async Task<string> CopyToOutputAsync(
        string sourcePath, string baseName, CancellationToken ct, bool overwrite = false)
    {
#if ANDROID
        string treeUriStr = Preferences.Default.Get(PrefKeyDownloadTreeUri, "");
        if (!string.IsNullOrWhiteSpace(treeUriStr))
        {
            try
            {
                var treeUri = global::Android.Net.Uri.Parse(treeUriStr)!;
                var ctx     = global::Android.App.Application.Context;
                var cr      = ctx.ContentResolver!;
                string fileName = baseName + ".epub";

                if (!overwrite)
                {
                    // Reuse an existing on-disk copy before creating a new SAF document.
                    foreach (string fsPath in ExistingCopies(baseName))
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[DownloadManager] EPUB already on disk \u2014 reusing: {fsPath}");
                        try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                        return fsPath;
                    }
                }
                else if (HasLegacyStorageWriteAccess())
                {
                    // Overwrite mode (retranslate): overwrite an existing on-disk copy directly —
                    // including one the user moved into a category folder (reached via the recursive
                    // EPUB index) so we never leave a duplicate behind in the output folder.
                    // Only safe with legacy write access — under scoped storage this raw File.Move
                    // throws EACCES, so fall through to the SAF document path below instead.
                    foreach (string fsPath in ExistingCopies(baseName))
                    {
                        try
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[DownloadManager] Overwriting existing EPUB on disk: {fsPath}");
                            File.Move(sourcePath, fsPath, overwrite: true);
                            return fsPath;
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[DownloadManager] Could not overwrite '{fsPath}' \u2014 trying next: {ex.Message}");
                        }
                    }
                }

                global::Android.Net.Uri? docUri;
                if (overwrite)
                {
                    // Try to find existing file first — pass the original tree URI
                    docUri = FindFileInSafTree(cr, treeUri, fileName);
                }
                else
                {
                    // Never overwrite an existing SAF document when overwrite is false;
                    // choose a unique display name instead.
                    docUri = null;
                    baseName = EpubPathHelpers.ResolveUniqueBaseName(
                        baseName,
                        candidate => FindFileInSafTree(cr, treeUri, candidate + ".epub") != null);
                }

                if (docUri == null)
                {
                    // Build parent document URI to create the file under
                    var treeDocId  = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
                    var parentUri  = global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, treeDocId!);

                    // Create the document via SAF
                    docUri = global::Android.Provider.DocumentsContract.CreateDocument(
                        cr, parentUri!, "application/epub+zip", baseName);
                }

                if (docUri == null)
                    throw new Exception("Could not create document in selected folder.");

                // Stream the file into the SAF URI (mode "wt" truncates before writing)
                await using var src  = File.OpenRead(sourcePath);
                await using var dest = cr.OpenOutputStream(docUri, "wt")
                    ?? throw new Exception("Could not open output stream for SAF URI.");

                await src.CopyToAsync(dest, ct);

                try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                return docUri.ToString()!;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"[SAF] copy failed: {ex.Message}\n{ex}");
                // Surface the failure to the user so they know the EPUB ended up in app storage.
                _ = MainThread.InvokeOnMainThreadAsync(() =>
                {
                    var page = Microsoft.Maui.Controls.Application.Current?.Windows
                                   .FirstOrDefault()?.Page;
                    if (page != null)
                        _ = page.DisplayAlertAsync(
                            "Save Location Issue",
                            $"Could not save to your chosen Downloads folder (SAF write failed: {ex.Message}). The EPUB was saved to app storage instead. Go to Settings → Download Location to pick a folder again.",
                            "OK");
                });
            }
        }
#endif
        string dir       = GetOutputDirectory();
        string finalPath = Path.Combine(dir, baseName + ".epub");

        if (!overwrite)
        {
            // Reuse any existing on-disk copy — including one the user moved into a category
            // folder (reached via the recursive EPUB index) — instead of writing a duplicate.
            foreach (string fsPath in ExistingCopies(baseName))
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[DownloadManager] EPUB already on disk \u2014 reusing: {fsPath}");
                try { if (File.Exists(sourcePath)) File.Delete(sourcePath); } catch { }
                return fsPath;
            }
        }
        else
        {
            // Overwrite mode (retranslate): replace the existing copy on disk if one is found.
            foreach (string fsPath in ExistingCopies(baseName))
            {
                try
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DownloadManager] Overwriting existing EPUB on disk: {fsPath}");
                    File.Move(sourcePath, fsPath, overwrite: true);
                    return fsPath;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[DownloadManager] Could not overwrite '{fsPath}' \u2014 trying next: {ex.Message}");
                }
            }
        }

        if (overwrite)
        {
            File.Move(sourcePath, finalPath, overwrite: true);
            return finalPath;
        }

        string uniquePath = ResolveUniqueFilePath(dir, baseName);
        File.Move(sourcePath, uniquePath, overwrite: false);
        return uniquePath;
    }

    /// <summary>
    /// Every existing on-disk EPUB matching <paramref name="baseName"/> — whether in a known
    /// download folder or one the user moved it to (incl. an SD-card category folder, reached
    /// via the recursive EPUB index). Lets the pipeline reuse/overwrite the moved file instead
    /// of writing a duplicate into the output folder.
    /// </summary>
    private static IEnumerable<string> ExistingCopies(string baseName)
    {
#if ANDROID
        return Platforms.Android.EpubOpener.FindAllExistingPaths(baseName + ".epub");
#else
        return Array.Empty<string>();
#endif
    }

    private static global::Android.Net.Uri? FindFileInSafTree(global::Android.Content.ContentResolver cr, global::Android.Net.Uri treeUri, string fileName)
    {
        try
        {
            // Must use GetTreeDocumentId (not GetDocumentId) for a tree URI
            var treeDocId   = global::Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri);
            var childrenUri = global::Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(
                treeUri, treeDocId!);

            string[] projection =
            {
                global::Android.Provider.DocumentsContract.Document.ColumnDocumentId,
                global::Android.Provider.DocumentsContract.Document.ColumnDisplayName
            };

            using var cursor = cr.Query(childrenUri!, projection, null, null, null);
            if (cursor == null) return null;

            int idIdx   = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDocumentId);
            int nameIdx = cursor.GetColumnIndex(global::Android.Provider.DocumentsContract.Document.ColumnDisplayName);

            while (cursor.MoveToNext())
            {
                string? name = cursor.GetString(nameIdx);
                if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    string? docId = cursor.GetString(idIdx);
                    if (docId == null) continue;
                    return global::Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(treeUri, docId);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[DownloadManager] FindFileInSafTree error: {ex.Message}");
        }
        return null;
    }

    public static string GetOutputDirectory()
    {
        // Prefer the tree-URI path (set via folder picker)
#if ANDROID
        string treeUriStr = Preferences.Default.Get(PrefKeyDownloadTreeUri, "");
        if (!string.IsNullOrWhiteSpace(treeUriStr))
        {
            try
            {
                var uri  = global::Android.Net.Uri.Parse(treeUriStr)!;
                var docId = global::Android.Provider.DocumentsContract.GetTreeDocumentId(uri);
                // Convert content URI → real file path for the public Downloads tree
                if (docId != null && docId.StartsWith("primary:"))
                {
                    string rel  = docId["primary:".Length..];
#pragma warning disable CA1422
                    string root = global::Android.OS.Environment
                        .ExternalStorageDirectory!.AbsolutePath;
#pragma warning restore CA1422
                    string path = Path.Combine(root, rel);
                    Directory.CreateDirectory(path);
                    return path;
                }
            }
            catch { /* fall through */ }
        }
#endif
        string saved = Preferences.Default.Get(PrefKeyDownloadPath, "");
        if (!string.IsNullOrWhiteSpace(saved))
        {
            try { Directory.CreateDirectory(saved); return saved; }
            catch { /* fall through to default */ }
        }
        return GetDefaultOutputDirectory();
    }

    public static void SetOutputDirectory(string path)
    {
        Directory.CreateDirectory(path);
        Preferences.Default.Set(PrefKeyDownloadPath, path);
    }

#if ANDROID
    /// <summary>Persist a folder chosen via ACTION_OPEN_DOCUMENT_TREE.</summary>
    public static void SetOutputDirectoryFromUri(global::Android.Net.Uri treeUri)    {
        Preferences.Default.Set(PrefKeyDownloadTreeUri, treeUri.ToString());
        Preferences.Default.Remove(PrefKeyDownloadPath); // clear any old manual path
    }
#endif

    public static void ResetOutputDirectory()
    {
        Preferences.Default.Remove(PrefKeyDownloadPath);
        Preferences.Default.Remove(PrefKeyDownloadTreeUri);
    }

    private static string GetDefaultOutputDirectory()
    {
#if ANDROID
        // Prefer the public Downloads/Shuka folder — accessible from any file manager.
        // This works when the SAF tree URI has been granted (CopyToOutputAsync uses SAF),
        // or on devices where direct filesystem access to Downloads is still allowed.
        // Falls back to app-specific external storage (no-permission-needed) as a safety net.
        try
        {
            var downloads = global::Android.OS.Environment.GetExternalStoragePublicDirectory(
                global::Android.OS.Environment.DirectoryDownloads)!.AbsolutePath;
            string dir = Path.Combine(downloads, "Shuka");
            Directory.CreateDirectory(dir);
            return dir;
        }
        catch
        {
            // Android 10+ scoped storage: fall back to app-specific external storage.
            // User can grant proper Downloads access via the first-launch folder prompt.
            var externalFilesDir = global::Android.App.Application.Context
                .GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads);
            string dir = externalFilesDir != null
                ? Path.Combine(externalFilesDir.AbsolutePath, "Shuka")
                : Path.Combine(FileSystem.AppDataDirectory, "Shuka");
            Directory.CreateDirectory(dir);
            return dir;
        }
#else
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Shuka");
        Directory.CreateDirectory(dir);
        return dir;
#endif
    }

    public static string BuildOutputBaseName(BookInfo book, DownloadItem item)
    {
        string baseName = SanitizeFileName(book.TitleEn ?? book.Title);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = SanitizeFileName(book.Title);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = SanitizeFileName(Regex.Match(book.IndexUrl, @"/n/([^/?#]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value);
        if (string.IsNullOrWhiteSpace(baseName))
            baseName = $"novel_{item.Id:N8}";

        int from  = book.ChapterFrom > 0 ? book.ChapterFrom : item.ChapterFrom;
        int limit = book.ChapterLimit > 0 ? book.ChapterLimit : item.Chapters;
        int startCh = from > 0 ? from : 1;
        string rangeSuffix = (from > 1 || limit > 0) && book.Total > 0
            ? $"_ch{startCh}-{startCh + book.Total - 1}"
            : "";

        bool isOriginal = !BookService.ShouldTranslate(book.IndexUrl, item.Translate)
                       && BookService.ShouldTranslate(book.IndexUrl, true);
        string suffix = rangeSuffix + (isOriginal ? "-original" : "");

        if (suffix.Length > 0)
        {
            string stem = baseName[..Math.Min(baseName.Length, 60)].TrimEnd('_');
            baseName = (string.IsNullOrEmpty(stem) ? $"novel_{item.Id:N8}" : stem) + suffix;
        }
        return baseName;
    }

    public static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = Regex.Replace(name, @"_+", "_", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim('_');
        return name.Length > 80 ? name[..80] : name;
    }

    /// <summary>
    /// Returns a path that doesn't collide with any existing file.
    /// e.g. Title.epub → Title (2).epub → Title (3).epub …
    /// </summary>
    private static string ResolveUniqueFilePath(string dir, string baseName)
    {
        string uniqueBase = EpubPathHelpers.ResolveUniqueBaseName(
            baseName,
            candidate => File.Exists(Path.Combine(dir, candidate + ".epub")));
        return Path.Combine(dir, uniqueBase + ".epub");
    }
}
