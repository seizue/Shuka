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
    /// Replaces characters invalid in a filename with '_', collapses runs of '_', trims
    /// surrounding '_' and caps the result at 80 characters.
    /// </summary>
    public static string SanitizeFileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = Regex.Replace(name, @"_+", "_", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim('_');
        return name.Length > 80 ? name[..80] : name;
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
}
