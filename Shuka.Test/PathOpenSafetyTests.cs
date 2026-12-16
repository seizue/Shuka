using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="PathOpenSafety"/> — the gate that stops the TUI from launching arbitrary
/// executables via ShellExecute (audit item S5).
/// </summary>
public class PathOpenSafetyTests
{
    [Theory]
    [InlineData(@"C:\Users\me\Downloads\book.epub")]
    [InlineData(@"C:\Users\me\Downloads")]
    [InlineData(@"C:\Users\me\AppData\Local\Shuka\logs")]
    [InlineData(@"C:\logs\translation.log")]
    [InlineData(@"C:\Downloads\book.epub.txt")]
    [InlineData("/home/me/book.epub")]
    public void IsSafeToOpen_DocumentOrFolder_IsTrue(string path)
    {
        Assert.True(PathOpenSafety.IsSafeToOpen(path));
    }

    [Theory]
    [InlineData(@"C:\Downloads\evil.exe")]
    [InlineData(@"C:\Downloads\evil.com")]
    [InlineData(@"C:\Downloads\evil.bat")]
    [InlineData(@"C:\Downloads\evil.cmd")]
    [InlineData(@"C:\Downloads\evil.lnk")]
    [InlineData(@"C:\Downloads\evil.url")]
    [InlineData(@"C:\Downloads\evil.ps1")]
    [InlineData(@"C:\Downloads\evil.vbs")]
    [InlineData(@"C:\Downloads\evil.js")]
    [InlineData(@"C:\Downloads\evil.hta")]
    [InlineData(@"C:\Downloads\evil.scr")]
    [InlineData(@"C:\Downloads\evil.msi")]
    [InlineData(@"C:\Downloads\evil.reg")]
    public void IsSafeToOpen_ExecutableOrScript_IsFalse(string path)
    {
        Assert.False(PathOpenSafety.IsSafeToOpen(path));
    }

    [Theory]
    [InlineData("C:\\Downloads\\evil.exe.")]  // Windows strips the trailing dot
    [InlineData("C:\\Downloads\\evil.exe ")]  // Windows strips the trailing space
    public void IsSafeToOpen_ExecutableWithTrailingDotOrSpace_IsFalse(string path)
    {
        Assert.False(PathOpenSafety.IsSafeToOpen(path));
    }

    [Fact]
    public void IsSafeToOpen_MixedCaseExtension_IsFalse()
    {
        Assert.False(PathOpenSafety.IsSafeToOpen(@"C:\Downloads\EVIL.EXE"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void IsSafeToOpen_Blank_IsFalse(string? path)
    {
        Assert.False(PathOpenSafety.IsSafeToOpen(path));
    }
}
