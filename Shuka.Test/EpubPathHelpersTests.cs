using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="EpubPathHelpers"/> — the pure path/name logic used by the Android
/// History "scan for moved EPUB" feature: SAF document-id decoding and filename scoring.
/// </summary>
public class EpubPathHelpersTests
{
    // ── DecodeDocumentId ────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("noColonHere")]
    public void DecodeDocumentId_Invalid_ReturnsNull(string? docId)
    {
        Assert.Null(EpubPathHelpers.DecodeDocumentId(docId, "/storage/emulated/0"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void DecodeDocumentId_PrimaryWithoutRoot_ReturnsNull(string? primaryRoot)
    {
        Assert.Null(EpubPathHelpers.DecodeDocumentId("primary:Download/foo.epub", primaryRoot));
    }

    [Fact]
    public void DecodeDocumentId_Primary_BareVolume_ReturnsRoot()
    {
        Assert.Equal("/storage/emulated/0",
            EpubPathHelpers.DecodeDocumentId("primary:", "/storage/emulated/0"));
    }

    [Fact]
    public void DecodeDocumentId_Primary_RelativePath_IsJoined()
    {
        Assert.Equal("/storage/emulated/0/Download/Shuka/foo.epub",
            EpubPathHelpers.DecodeDocumentId("primary:Download/Shuka/foo.epub", "/storage/emulated/0"));
    }

    [Fact]
    public void DecodeDocumentId_Primary_TrailingSlashOnRoot_NotDoubled()
    {
        Assert.Equal("/storage/emulated/0/Download/foo.epub",
            EpubPathHelpers.DecodeDocumentId("primary:Download/foo.epub", "/storage/emulated/0/"));
    }

    [Fact]
    public void DecodeDocumentId_Primary_LeadingSlashOnRel_NotDoubled()
    {
        Assert.Equal("/storage/emulated/0/Download/foo.epub",
            EpubPathHelpers.DecodeDocumentId("primary:/Download/foo.epub", "/storage/emulated/0"));
    }

    [Fact]
    public void DecodeDocumentId_PrimaryVolumeName_IsCaseInsensitive()
    {
        Assert.Equal("/storage/emulated/0/Books/foo.epub",
            EpubPathHelpers.DecodeDocumentId("PRIMARY:Books/foo.epub", "/storage/emulated/0"));
    }

    [Fact]
    public void DecodeDocumentId_RemovableVolume_BareVolume_ReturnsMountRoot()
    {
        Assert.Equal("/storage/1A2B-3C4D",
            EpubPathHelpers.DecodeDocumentId("1A2B-3C4D:", "/storage/emulated/0"));
    }

    [Fact]
    public void DecodeDocumentId_RemovableVolume_RelativePath_IsJoined()
    {
        Assert.Equal("/storage/1A2B-3C4D/Books/Cat1/foo.epub",
            EpubPathHelpers.DecodeDocumentId("1A2B-3C4D:Books/Cat1/foo.epub", "/storage/emulated/0"));
    }

    [Theory]
    [InlineData("primary:../../etc/passwd", "/storage/emulated/0/etc/passwd")]
    [InlineData("primary:/../../etc/passwd", "/storage/emulated/0/etc/passwd")]
    [InlineData("primary:Download/../../foo.epub", "/storage/emulated/0/foo.epub")]
    [InlineData("primary:Books/../Magic/foo.epub", "/storage/emulated/0/Magic/foo.epub")]
    public void DecodeDocumentId_ParentTraversal_IsClampedToRoot(string docId, string expected)
    {
        Assert.Equal(expected, EpubPathHelpers.DecodeDocumentId(docId, "/storage/emulated/0"));
    }

    [Fact]
    public void DecodeDocumentId_DotSegments_AreCollapsed()
    {
        Assert.Equal("/storage/emulated/0/Download/foo.epub",
            EpubPathHelpers.DecodeDocumentId("primary:./Download/./foo.epub", "/storage/emulated/0"));
    }

    // ── SanitizeFileName ────────────────────────────────────────────────────

    [Fact]
    public void SanitizeFileName_PlainName_Unchanged()
    {
        Assert.Equal("My Book", EpubPathHelpers.SanitizeFileName("My Book"));
    }

    [Fact]
    public void SanitizeFileName_Empty_StaysEmpty()
    {
        Assert.Equal("", EpubPathHelpers.SanitizeFileName(""));
    }

    [Fact]
    public void SanitizeFileName_InvalidChar_ReplacedWithUnderscore()
    {
        // '/' is an invalid filename char on every supported platform.
        Assert.Equal("a_b", EpubPathHelpers.SanitizeFileName("a/b"));
    }

    [Fact]
    public void SanitizeFileName_RunsOfUnderscores_Collapse()
    {
        Assert.Equal("a_b", EpubPathHelpers.SanitizeFileName("a///b"));
        Assert.Equal("a_b", EpubPathHelpers.SanitizeFileName("a__b"));
    }

    [Fact]
    public void SanitizeFileName_LeadingAndTrailingUnderscores_Trimmed()
    {
        Assert.Equal("foo", EpubPathHelpers.SanitizeFileName("__foo__"));
    }

    [Fact]
    public void SanitizeFileName_At80Chars_NotTruncated()
    {
        string name = new('a', 80);
        Assert.Equal(80, EpubPathHelpers.SanitizeFileName(name).Length);
    }

    [Fact]
    public void SanitizeFileName_LongerThan80Chars_TruncatedTo80()
    {
        string name = new('a', 120);
        Assert.Equal(80, EpubPathHelpers.SanitizeFileName(name).Length);
    }

    // ── ScoreEpubName ───────────────────────────────────────────────────────

    [Fact]
    public void ScoreEpubName_StoredStemExactMatch_Scores100()
    {
        Assert.Equal(100, EpubPathHelpers.ScoreEpubName("foo", null, null, "foo.epub"));
    }

    [Fact]
    public void ScoreEpubName_StoredKey_WithPathAndCase_Scores100()
    {
        Assert.Equal(100, EpubPathHelpers.ScoreEpubName("foo", null, null, "/a/b/FOO.epub"));
    }

    [Fact]
    public void ScoreEpubName_SlugExactMatch_Scores95()
    {
        Assert.Equal(95, EpubPathHelpers.ScoreEpubName("foo", "foo", null, null));
    }

    [Fact]
    public void ScoreEpubName_TitleExactMatch_Scores90()
    {
        Assert.Equal(90, EpubPathHelpers.ScoreEpubName("foo", null, "foo", null));
    }

    [Fact]
    public void ScoreEpubName_SlugPrefix_Scores85()
    {
        Assert.Equal(85, EpubPathHelpers.ScoreEpubName("foobar", "foo", null, null));
    }

    [Fact]
    public void ScoreEpubName_TitlePrefix_Scores82()
    {
        Assert.Equal(82, EpubPathHelpers.ScoreEpubName("foobar", null, "foo", null));
    }

    [Fact]
    public void ScoreEpubName_SlugContains_Scores80()
    {
        Assert.Equal(80, EpubPathHelpers.ScoreEpubName("xfoox", "foo", null, null));
    }

    [Fact]
    public void ScoreEpubName_TitleContains_Scores78()
    {
        Assert.Equal(78, EpubPathHelpers.ScoreEpubName("xfoox", null, "foo", null));
    }

    [Fact]
    public void ScoreEpubName_NoMatch_Scores0()
    {
        Assert.Equal(0, EpubPathHelpers.ScoreEpubName("bar", "foo", "baz", null));
    }

    [Fact]
    public void ScoreEpubName_OnlyName_NoKeys_Scores0()
    {
        Assert.Equal(0, EpubPathHelpers.ScoreEpubName("foo", null, null, null));
    }

    [Fact]
    public void ScoreEpubName_StoredOutranksSlugAndTitle()
    {
        Assert.Equal(100, EpubPathHelpers.ScoreEpubName("foo", "foo", "foo", "foo.epub"));
    }

    [Fact]
    public void ScoreEpubName_SlugOutranksTitle()
    {
        Assert.Equal(95, EpubPathHelpers.ScoreEpubName("foo", "foo", "foo", null));
    }
}
