using System.Runtime.InteropServices;

namespace Shuka;

/// <summary>
/// Canonical on-disk locations for user data. Everything lives under
/// %LocalAppData%\Shuka so download progress survives OS temp cleanup
/// (Storage Sense, Disk Cleanup, "clear temp files") — the temp dir is
/// not a safe home for a multi-day download's checkpoints.
/// </summary>
internal static class ShukaPaths
{
    public static string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Shuka");

    /// <summary>Directory holding per-book checkpoint folders.</summary>
    public static string CheckpointDir => Path.Combine(AppDataDir, "checkpoints");

    /// <summary>
    /// FOLDERID_Downloads — the shell-known Downloads folder id, so a redirected location
    /// (moved folder, OneDrive) is honoured instead of hardcoding %USERPROFILE%\Downloads.
    /// </summary>
    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    /// <summary>
    /// The user's Downloads folder, resolved from the shell known folder and created on first use
    /// (nothing else guarantees it exists — a relocated or missing folder would otherwise make
    /// every download fail with an unhelpful path error).
    /// </summary>
    public static string DownloadsDir
    {
        get
        {
            string dir = ResolveDownloadsFolder();
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string ResolveDownloadsFolder()
    {
        try
        {
            Guid id = FolderIdDownloads;
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    string? path = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(path)) return path;
                }
                finally { Marshal.FreeCoTaskMem(ptr); }
            }
        }
        catch { /* fall back to the conventional location below */ }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
