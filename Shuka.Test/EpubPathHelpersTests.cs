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

    [Theory]
    [InlineData("CON")]
    [InlineData("NUL")]
    [InlineData("AUX")]
    [InlineData("COM1")]
    [InlineData("LPT9")]
    [InlineData("con")]      // reserved names are case-insensitive
    [InlineData("nul.txt")]  // reserved even with an extension
    public void SanitizeFileName_ReservedDeviceName_IsPrefixed(string name)
    {
        // B2: Windows refuses to create a file with a DOS device name; it must be adjusted.
        string result = EpubPathHelpers.SanitizeFileName(name);
        Assert.NotEqual(name, result);
        Assert.Equal("_" + name, result);
    }

    [Theory]
    [InlineData("foo.", "foo")]
    [InlineData("foo ", "foo")]
    [InlineData("foo. . ", "foo")]
    [InlineData("foo...", "foo")]
    public void SanitizeFileName_TrailingDotsOrSpaces_AreStripped(string input, string expected)
    {
        // B2: Windows silently strips a trailing dot/space, so the stored name would differ.
        Assert.Equal(expected, EpubPathHelpers.SanitizeFileName(input));
    }

    [Fact]
    public void SanitizeFileName_ControlChar_ReplacedWithUnderscore()
    {
        Assert.Equal("a_b", EpubPathHelpers.SanitizeFileName("a\u0001b"));
    }

    [Fact]
    public void SanitizeFileName_TrailingSpaceAfterInvalidChar_Stripped()
    {
        // A title like "AC/DC " must not keep the (now trailing) space.
        Assert.Equal("AC_DC", EpubPathHelpers.SanitizeFileName("AC/DC "));
    }

    // ── TruncateOnCharBoundary ──────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void TruncateOnCharBoundary_NullOrEmpty_ReturnsEmpty(string? value)
    {
        Assert.Equal("", EpubPathHelpers.TruncateOnCharBoundary(value, 10));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void TruncateOnCharBoundary_NonPositiveMax_ReturnsEmpty(int maxLength)
    {
        Assert.Equal("", EpubPathHelpers.TruncateOnCharBoundary("abc", maxLength));
    }

    [Fact]
    public void TruncateOnCharBoundary_ShorterThanMax_Unchanged()
    {
        Assert.Equal("abc", EpubPathHelpers.TruncateOnCharBoundary("abc", 10));
        Assert.Equal("abc", EpubPathHelpers.TruncateOnCharBoundary("abc", 3));
    }

    [Fact]
    public void TruncateOnCharBoundary_TruncatesToMax()
    {
        Assert.Equal("abc", EpubPathHelpers.TruncateOnCharBoundary("abcdef", 3));
    }

    [Fact]
    public void TruncateOnCharBoundary_SplitsSurrogatePair_DropsHighSurrogate()
    {
        // "ab" + U+1F600 (a surrogate pair) = 4 UTF-16 code units. A cut at 3 would split
        // the pair, so the high surrogate must be dropped instead of left dangling.
        string value = "ab" + char.ConvertFromUtf32(0x1F600);

        string result = EpubPathHelpers.TruncateOnCharBoundary(value, 3);

        Assert.Equal("ab", result);
        Assert.DoesNotContain(result, char.IsHighSurrogate);
    }

    [Fact]
    public void TruncateOnCharBoundary_CutOnPairBoundary_KeepsWholeValue()
    {
        string value = "ab" + char.ConvertFromUtf32(0x1F600);
        Assert.Equal(value, EpubPathHelpers.TruncateOnCharBoundary(value, 4));
    }

    // ── EnsureParentDirectory ───────────────────────────────────────────────

    [Fact]
    public void EnsureParentDirectory_CreatesMissingParents()
    {
        // B1: writers must create the destination folder so a missing/relocated Downloads
        // folder does not make every write fail with an unhelpful path error.
        string root = Path.Combine(Path.GetTempPath(), "shuka-ensure-dir-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(root, "nested", "deeper", "out.epub");
        try
        {
            Assert.False(Directory.Exists(Path.GetDirectoryName(file)));

            string returned = EpubPathHelpers.EnsureParentDirectory(file);

            Assert.Equal(file, returned);
            Assert.True(Directory.Exists(Path.GetDirectoryName(file)));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void EnsureParentDirectory_BareFileName_DoesNotThrow()
    {
        // No directory part: nothing to create, must be a no-op rather than throwing.
        Assert.Equal("out.epub", EpubPathHelpers.EnsureParentDirectory("out.epub"));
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

    // ── ResolveUniqueBaseName ───────────────────────────────────────────────

    [Fact]
    public void ResolveUniqueBaseName_NoCollision_ReturnsOriginal()
    {
        Assert.Equal("MyNovel", EpubPathHelpers.ResolveUniqueBaseName("MyNovel", _ => false));
    }

    [Fact]
    public void ResolveUniqueBaseName_SingleCollision_AppendsNumberTwo()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "MyNovel" };
        Assert.Equal("MyNovel (2)", EpubPathHelpers.ResolveUniqueBaseName("MyNovel", existing.Contains));
    }

    [Fact]
    public void ResolveUniqueBaseName_MultipleCollisions_PicksFirstUnusedNumber()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MyNovel",
            "MyNovel (2)",
            "MyNovel (3)",
        };
        Assert.Equal("MyNovel (4)", EpubPathHelpers.ResolveUniqueBaseName("MyNovel", existing.Contains));
    }

    // ── BuildEpubFileName ───────────────────────────────────────────────────

    [Fact]
    public void BuildEpubFileName_NormalTitle_ReturnsSanitizedEpubName()
    {
        Assert.Equal("My Novel.epub",
            EpubPathHelpers.BuildEpubFileName("My Novel", "https://example.com/book/123"));
    }

    [Fact]
    public void BuildEpubFileName_TitleSanitizesToEmpty_FallsBackToUrlSlug()
    {
        Assert.Equal("clgajm.epub",
            EpubPathHelpers.BuildEpubFileName("///", "https://czbooks.net/n/clgajm/"));
    }

    [Fact]
    public void BuildEpubFileName_TitleAndUrlSlugEmpty_FallsBackToHostOrUnknown()
    {
        Assert.Equal("example.com.epub",
            EpubPathHelpers.BuildEpubFileName("___", "https://example.com/"));
        Assert.Equal("unknown.epub",
            EpubPathHelpers.BuildEpubFileName("___", ""));
    }

    [Fact]
    public void BuildEpubFileName_WithRange_AppendsChapterRangeSuffix()
    {
        Assert.Equal("My Novel_ch100-149.epub",
            EpubPathHelpers.BuildEpubFileName("My Novel", "https://example.com/book/1", chapterFrom: 100, chapterLimit: 50, total: 50));
    }

    [Fact]
    public void BuildEpubFileName_LongTitle_TruncatesTo60CharsBeforeExtension()
    {
        string longTitle = new('a', 80);
        Assert.Equal(new string('a', 60) + ".epub",
            EpubPathHelpers.BuildEpubFileName(longTitle, "https://example.com/book/1"));
    }

    // ── IsAcceptedEpubFile ──────────────────────────────────────────────────

    [Theory]
    [InlineData("novel.epub", null, true)]
    [InlineData("NOVEL.EPUB", "application/octet-stream", true)]
    [InlineData("folder/my book.epub", "application/epub+zip", true)]
    [InlineData("archive.zip", "application/zip", false)]
    [InlineData("archive.zip", "application/epub+zip", false)]
    [InlineData("document.pdf", "application/pdf", false)]
    [InlineData("cover.jpg", "image/jpeg", false)]
    [InlineData("no_extension", "application/epub+zip", true)]
    [InlineData("no_extension", "image/png", false)]
    [InlineData("", "application/epub+zip", true)]
    [InlineData("", null, false)]
    [InlineData(null, null, false)]
    public void IsAcceptedEpubFile_AcceptsOnlyEpubFiles(string? fileName, string? mimeType, bool expected)
    {
        Assert.Equal(expected, EpubPathHelpers.IsAcceptedEpubFile(fileName, mimeType));
    }

    // ── MatchesEpubTarget ───────────────────────────────────────────────────

    [Fact]
    public void MatchesEpubTarget_MatchesByResolvedOrStoredPath()
    {
        Assert.True(EpubPathHelpers.MatchesEpubTarget(
            entryStoredPath: "/storage/emulated/0/Download/Shuka/Book.epub",
            entryResolvedPath: "/storage/emulated/0/Download/Shuka/Book.epub",
            entryTitle: "Book",
            pickedPath: "content://com.android.externalstorage.documents/document/primary%3ADownload%2FShuka%2FBook.epub",
            pickedResolvedPath: "/storage/emulated/0/Download/Shuka/Book.epub",
            pickedFileName: "Book.epub",
            pickedTitle: "Different Metadata Title"));
    }

    [Fact]
    public void MatchesEpubTarget_FallsBackToFileNameAndTitle_WhenSafPathIsOpaque()
    {
        Assert.True(EpubPathHelpers.MatchesEpubTarget(
            entryStoredPath: "/storage/emulated/0/Download/Shuka/MyNovel.epub",
            entryResolvedPath: "/storage/emulated/0/Download/Shuka/MyNovel.epub",
            entryTitle: "My Novel",
            pickedPath: "content://com.android.providers.downloads.documents/document/msf%3A42",
            pickedResolvedPath: "content://com.android.providers.downloads.documents/document/msf%3A42",
            pickedFileName: "MyNovel.epub",
            pickedTitle: "My Novel"));
    }

    [Fact]
    public void MatchesEpubTarget_DoesNotMatchDifferentTitleWithSameGenericFileName()
    {
        Assert.False(EpubPathHelpers.MatchesEpubTarget(
            entryStoredPath: "/storage/emulated/0/Download/Shuka/novel.epub",
            entryResolvedPath: "/storage/emulated/0/Download/Shuka/novel.epub",
            entryTitle: "Book One",
            pickedPath: "content://com.android.providers.downloads.documents/document/msf%3A99",
            pickedResolvedPath: "content://com.android.providers.downloads.documents/document/msf%3A99",
            pickedFileName: "novel.epub",
            pickedTitle: "Book Two"));
    }
}
