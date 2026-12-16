using System.Text;

namespace Shuka.Core;

/// <summary>
/// Crash-safe writes for small persistent text files (state, logs). Content is written to a
/// sibling <c>.tmp</c> file and published with <see cref="File.Move(string, string, bool)"/> so
/// a reader never observes a half-written file and an interruption leaves the previous contents
/// intact. Callers that may run concurrently must serialise calls with a shared lock.
/// </summary>
public static class AtomicFile
{
    /// <summary>Writes <paramref name="content"/> to <paramref name="path"/> atomically (UTF-8, no BOM).</summary>
    public static void WriteAllText(string path, string content)
    {
        EpubPathHelpers.EnsureParentDirectory(path);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// Appends <paramref name="lines"/> (each followed by a newline) to <paramref name="path"/> in
    /// one atomic publish: the existing content is read, combined and moved into place, so a
    /// concurrent reader never sees a partial line and an interrupted write cannot truncate the file.
    /// </summary>
    public static void AppendAllLines(string path, IEnumerable<string> lines)
    {
        string existing = File.Exists(path) ? File.ReadAllText(path) : "";
        var sb = new StringBuilder(existing);
        if (existing.Length > 0 && !existing.EndsWith('\n'))
            sb.Append(Environment.NewLine);
        foreach (string line in lines)
            sb.Append(line).Append(Environment.NewLine);
        WriteAllText(path, sb.ToString());
    }
}
