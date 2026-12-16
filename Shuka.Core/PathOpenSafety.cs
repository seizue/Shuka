namespace Shuka.Core;

/// <summary>
/// Guards against launching arbitrary executables through <c>ShellExecute</c>. The TUI only
/// ever reveals documents (EPUBs, logs) and folders in Explorer, so any path the shell would
/// treat as a program is refused — a download whose file name ends in <c>.exe</c>/<c>.bat</c>
/// etc. can therefore never be executed automatically on the user's behalf.
/// </summary>
public static class PathOpenSafety
{
    private static readonly HashSet<string> ExecutableExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".com", ".bat", ".cmd", ".msi", ".msp", ".scr", ".pif", ".cpl",
            ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
            ".hta", ".lnk", ".url", ".reg", ".inf", ".jar", ".sct", ".gadget", ".msc",
            ".dll", ".sys", ".ocx", ".ade", ".adp", ".app", ".application", ".chm",
        };

    /// <summary>
    /// True when <paramref name="path"/> is safe to hand to the shell (documents and folders).
    /// A path with an executable/script extension is rejected.
    /// </summary>
    public static bool IsSafeToOpen(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        // Windows silently strips trailing dots and spaces, so normalise before inspecting
        // the extension — otherwise "evil.exe." would slip past the blocklist.
        string trimmed = path.Trim().TrimEnd('.', ' ');
        if (trimmed.Length == 0) return false;

        string ext = Path.GetExtension(trimmed);
        return !ExecutableExtensions.Contains(ext);
    }
}
