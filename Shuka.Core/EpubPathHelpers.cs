using System.Text.RegularExpressions;
using Shuka.Core.Adapters;

namespace Shuka.Core;

/// <summary>
/// Pure, platform-independent helpers for locating EPUB files: decoding Android SAF
/// document ids to filesystem paths and scoring candidate filenames against a known
/// stored name, URL slug and title. Kept here (rather than in the Android layer) so the
/// logic can be unit tested without any Android APIs.
/// </summary>
public static class EpubPathHelpers
{
    /// <summary>
    /// Decodes a SAF document id to a filesystem path. Handles the internal primary volume
    /// (<c>primary:rel/path</c>) and removable volumes such as SD cards
    /// (<c>1A2B-3C4D:rel/path</c>, mounted at <c>/storage/&lt;volume-id&gt;</c>).
    /// <paramref name="primaryRoot"/> is the primary volume root (Android passes
    /// <c>Environment.ExternalStorageDirectory</c>). Returns <c>null</c> when it cannot be mapped.
    /// Always uses '/' separators, matching Android's filesystem.
    /// </summary>
    public static string? DecodeDocumentId(string? docId, string? primaryRoot)
    {
        if (string.IsNullOrWhiteSpace(docId)) return null;

        int sep = docId.IndexOf(':');
        if (sep < 0) return null;

        string volume = docId[..sep];
        string rel    = docId[(sep + 1)..];

        string? root = string.Equals(volume, "primary", StringComparison.OrdinalIgnoreCase)
            ? primaryRoot
            : $"/storage/{volume}";

        if (string.IsNullOrWhiteSpace(root)) return null;

        // Normalise the relative segment so a crafted document id
        // (e.g. "primary:../../etc/passwd") cannot escape the volume root.
        rel = NormalizeRelativePath(rel);

        if (string.IsNullOrWhiteSpace(rel)) return root;

        return $"{root.TrimEnd('/')}/{rel}";
    }

    /// <summary>
    /// Collapses <c>.</c>/empty segments and resolves <c>..</c> by popping the previous segment,
    /// clamping at the root (a leading <c>..</c> is dropped rather than climbing above the volume).
    /// Returns a '/'-separated path with no leading or trailing slash.
    /// </summary>
    private static string NormalizeRelativePath(string rel)
    {
        var segments = new List<string>();
        foreach (string seg in rel.Split('/'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..")
            {
                if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(seg);
        }
        return string.Join('/', segments);
    }

    /// <summary>
    /// Windows treats these names as DOS devices and refuses to create a file with them
    /// (even with an extension), so a title like "CON" must be adjusted before use.
    /// </summary>
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly Regex ControlCharRegex =
        new(@"[\u0000-\u001f]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

    /// <summary>
    /// Makes <paramref name="name"/> safe to use as a file name: replaces invalid characters and
    /// control characters with '_', collapses runs of '_', trims surrounding '_' plus the trailing
    /// dots/spaces Windows silently strips, guards the reserved DOS device names, and caps the
    /// result at 80 characters without splitting a surrogate pair.
    /// </summary>
    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;

        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = ControlCharRegex.Replace(name, "_");
        name = Regex.Replace(name, @"_+", "_", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim('_');

        // Windows silently drops a trailing dot or space, which would make the stored name differ
        // from what we asked for; strip them (and any '_' left behind) ourselves.
        name = name.TrimEnd('.', ' ').TrimEnd('_');

        // A reserved device name is unusable even with an extension ("NUL.txt"); prefix so the
        // write succeeds instead of throwing IOException.
        if (IsReservedDeviceName(name)) name = "_" + name;

        return TruncateOnCharBoundary(name, 80);
    }

    private static bool IsReservedDeviceName(string name)
    {
        int dot = name.IndexOf('.');
        string stem = dot >= 0 ? name[..dot] : name;
        return ReservedDeviceNames.Contains(stem);
    }

    /// <summary>
    /// Truncates <paramref name="value"/> to at most <paramref name="maxLength"/> UTF-16 code units
    /// without splitting a surrogate pair: when the cut lands on a high surrogate it is dropped
    /// whole rather than leaving an invalid lone surrogate in the result.
    /// </summary>
    public static string TruncateOnCharBoundary(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || maxLength <= 0) return "";
        if (value.Length <= maxLength) return value;

        int len = maxLength;
        if (char.IsHighSurrogate(value[len - 1])) len--;
        return value[..len];
    }

    /// <summary>
    /// Builds a safe, truncated EPUB file name from a book title, falling back to a sanitized
    /// segment of <paramref name="indexUrl"/> (and finally <c>"unknown"</c>) when the title
    /// sanitizes to empty. Appends <c>_ch{start}-{end}</c> when a chapter range is active.
    /// </summary>
    public static string BuildEpubFileName(
        string? title,
        string indexUrl,
        int chapterFrom = 0,
        int chapterLimit = 0,
        int total = 0)
    {
        string safeName = SanitizeFileName(title ?? "");
        if (string.IsNullOrWhiteSpace(safeName))
        {
            string fallback = "";
            if (Uri.TryCreate(indexUrl, UriKind.Absolute, out var uri))
            {
                string pathSegment = uri.AbsolutePath.TrimEnd('/');
                int lastSlash = pathSegment.LastIndexOf('/');
                fallback = lastSlash >= 0 ? pathSegment[(lastSlash + 1)..] : pathSegment;
                if (string.IsNullOrWhiteSpace(fallback))
                    fallback = uri.Host;
            }
            else
            {
                fallback = Regex.Match(indexUrl ?? "", @"/([^/?#]+?)/?(?:[?#].*)?$",
                    RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value;
            }

            safeName = SanitizeFileName(fallback);
        }

        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "unknown";

        int startCh = chapterFrom > 0 ? chapterFrom : 1;
        int endCh   = startCh + total - 1;
        string rangeSuffix = (chapterFrom > 0 || chapterLimit > 0) && total > 0
            ? $"_ch{startCh}-{endCh}"
            : "";

        return TruncateOnCharBoundary(safeName, 60) + rangeSuffix + ".epub";
    }

    /// <summary>
    /// Ensures the directory that will contain <paramref name="filePath"/> exists, creating it
    /// (and any missing parents) when necessary. Output writers must call this so a relocated or
    /// not-yet-created target folder (e.g. a redirected Downloads folder) does not make the write
    /// fail. Returns <paramref name="filePath"/> unchanged for convenient chaining.
    /// </summary>
    public static string EnsureParentDirectory(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        return filePath;
    }

    /// <summary>
    /// Scores how well a candidate file's name (without extension, lower-cased) matches the
    /// known stored filename, URL slug and title. Higher is better; 0 means no match.
    /// </summary>
    public static int ScoreEpubName(string nameKey, string? slugKey, string? titleKey, string? storedKey)
    {
        string? storedStem = storedKey != null
            ? Path.GetFileNameWithoutExtension(storedKey).ToLowerInvariant()
            : null;

        if (storedStem != null && nameKey == storedStem) return 100;
        if (slugKey != null && nameKey == slugKey) return 95;
        if (titleKey != null && nameKey == titleKey) return 90;
        if (slugKey != null && nameKey.StartsWith(slugKey, StringComparison.Ordinal)) return 85;
        if (titleKey != null && nameKey.StartsWith(titleKey, StringComparison.Ordinal)) return 82;
        if (slugKey != null && nameKey.Contains(slugKey, StringComparison.Ordinal)) return 80;
        if (titleKey != null && nameKey.Contains(titleKey, StringComparison.Ordinal)) return 78;
        return 0;
    }

    /// <summary>
    /// Returns a base name (without extension) that does not collide with an existing file
    /// according to <paramref name="fileExists"/>: <c>Title</c>, then <c>Title (2)</c>,
    /// <c>Title (3)</c>, etc. Used when saving outputs with <c>overwrite: false</c>.
    /// </summary>
    public static string ResolveUniqueBaseName(string baseName, Func<string, bool> fileExists)
    {
        if (!fileExists(baseName))
            return baseName;

        int n = 2;
        string candidate;
        do
        {
            candidate = $"{baseName} ({n})";
            n++;
        }
        while (fileExists(candidate));

        return candidate;
    }

    /// <summary>
    /// Returns true only when <paramref name="fileName"/> has a <c>.epub</c> extension
    /// (case-insensitive), or when no extension is present and <paramref name="mimeType"/>
    /// is <c>application/epub+zip</c>.
    /// </summary>
    public static bool IsAcceptedEpubFile(string? fileName, string? mimeType = null)
    {
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            string ext = Path.GetExtension(fileName.Trim());
            if (!string.IsNullOrEmpty(ext))
                return string.Equals(ext, ".epub", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(mimeType?.Trim(), "application/epub+zip", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true when a history entry (identified by its stored/resolved path and title)
    /// corresponds to a picked EPUB file (identified by its URI/path, resolved path, file name,
    /// and metadata title), so cover updates on the file can refresh the matching History card.
    /// </summary>
    public static bool MatchesEpubTarget(
        string? entryStoredPath,
        string? entryResolvedPath,
        string? entryTitle,
        string? pickedPath,
        string? pickedResolvedPath,
        string? pickedFileName,
        string? pickedTitle)
    {
        static bool NonEmptyEquals(string? a, string? b) =>
            !string.IsNullOrWhiteSpace(a) &&
            !string.IsNullOrWhiteSpace(b) &&
            string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        if (NonEmptyEquals(entryStoredPath, pickedPath) ||
            NonEmptyEquals(entryStoredPath, pickedResolvedPath) ||
            NonEmptyEquals(entryResolvedPath, pickedPath) ||
            NonEmptyEquals(entryResolvedPath, pickedResolvedPath))
        {
            return true;
        }

        string? entryName = Path.GetFileName((entryResolvedPath ?? entryStoredPath)?.Trim());
        string? pickedName = Path.GetFileName(pickedFileName?.Trim());
        return NonEmptyEquals(entryName, pickedName) &&
               NonEmptyEquals(entryTitle, pickedTitle);
    }
}
