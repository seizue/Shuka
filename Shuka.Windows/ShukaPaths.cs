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
}
