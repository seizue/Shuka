using System.Text;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="AtomicFile"/> — the crash-safe persistent-file writer (B8): content is
/// written to a sibling <c>.tmp</c> file and moved into place, so a reader never observes a
/// half-written file and the destination folder is created on demand.
/// </summary>
public class AtomicFileTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "shuka-atomicfile-test-" + Guid.NewGuid().ToString("N"));

    public AtomicFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    [Fact]
    public void WriteAllText_CreatesFileWithContent_AndNoTempLeftBehind()
    {
        string path = Path.Combine(_dir, "out.txt");

        AtomicFile.WriteAllText(path, "hello");

        Assert.True(File.Exists(path));
        Assert.Equal("hello", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void WriteAllText_CreatesMissingParentDirectory()
    {
        // B1: writing must create the destination folder rather than failing on a missing path.
        string path = Path.Combine(_dir, "nested", "deeper", "out.txt");

        AtomicFile.WriteAllText(path, "x");

        Assert.True(File.Exists(path));
        Assert.Equal("x", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllText_OverwritesExistingContent()
    {
        string path = Path.Combine(_dir, "out.txt");
        AtomicFile.WriteAllText(path, "first");

        AtomicFile.WriteAllText(path, "second");

        Assert.Equal("second", File.ReadAllText(path));
    }

    [Fact]
    public void WriteAllText_WritesUtf8WithoutBom()
    {
        string path = Path.Combine(_dir, "out.txt");

        AtomicFile.WriteAllText(path, "abc");

        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal(new UTF8Encoding(false).GetBytes("abc"), bytes);
    }

    [Fact]
    public void AppendAllLines_CreatesFileThenAppends()
    {
        string path = Path.Combine(_dir, "log.txt");

        AtomicFile.AppendAllLines(path, ["one", "two"]);
        AtomicFile.AppendAllLines(path, ["three"]);

        string[] lines = File.ReadAllLines(path);
        Assert.Equal(new[] { "one", "two", "three" }, lines);
        Assert.False(File.Exists(path + ".tmp"));
    }
}
