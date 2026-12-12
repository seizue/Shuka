using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="EpubBuilder.Escape"/> and <see cref="EpubBuilder.SanitizeChapterHeading"/>,
/// the two pure helpers that decide whether generated XHTML survives an XML parse.
/// </summary>
public class EpubBuilderTextTests
{
    [Fact]
    public void Escape_NullOrEmpty_ReturnsEmpty()
    {
        Assert.Equal("", EpubBuilder.Escape(null!));
        Assert.Equal("", EpubBuilder.Escape(""));
    }

    [Fact]
    public void Escape_EncodesXmlSignificantChars()
    {
        Assert.Equal("a &amp; b &lt;c&gt; &quot;d&quot;",
            EpubBuilder.Escape("a & b <c> \"d\""));
    }

    [Fact]
    public void Escape_LeavesApostropheAndPlainTextAlone()
    {
        Assert.Equal("it's fine", EpubBuilder.Escape("it's fine"));
    }

    [Fact]
    public void Escape_DropsCharactersThatAreIllegalInXml()
    {
        Assert.Equal("ab", EpubBuilder.Escape("a\u0001b"));
        Assert.Equal("ab", EpubBuilder.Escape("a\u000Bb"));
    }

    [Fact]
    public void Escape_KeepsTabNewlineAndCarriageReturn()
    {
        Assert.Equal("a\tb\nc\rd", EpubBuilder.Escape("a\tb\nc\rd"));
    }

    [Fact]
    public void Escape_DropsLoneSurrogatesButKeepsValidPairs()
    {
        Assert.Equal("x", EpubBuilder.Escape("\ud800x"));
        Assert.Equal("x", EpubBuilder.Escape("x\udc00"));
        Assert.Equal("\U0001F600", EpubBuilder.Escape("\U0001F600"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("3")]
    [InlineData("  42  ")]
    public void SanitizeChapterHeading_SynthesizesHeadingForBareOrEmptyTitles(string? title)
    {
        Assert.Equal("Chapter 7", EpubBuilder.SanitizeChapterHeading(title!, 7));
    }

    [Theory]
    [InlineData("Chapter 3")]
    [InlineData("Chapter 3 The Arrival")]
    [InlineData("第三章")]
    public void SanitizeChapterHeading_LeavesRealTitlesUntouched(string title)
    {
        Assert.Equal(title, EpubBuilder.SanitizeChapterHeading(title, 3));
    }
}

/// <summary>
/// Build → validate round trips for <see cref="EpubBuilder"/>. Every test asserts the archive
/// passes <see cref="EpubValidator"/>, which catches ZIP corruption, missing structure and
/// malformed XHTML/OPF/NCX — exactly the failures users used to hit when opening the file.
/// </summary>
public class EpubBuilderBuildTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "shuka-epub-test-" + Guid.NewGuid().ToString("N"));

    public EpubBuilderBuildTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static readonly List<(int Idx, string ChTitle, string Text)> Chapters =
    [
        (1, "Chapter 1", "First paragraph.\n\nSecond paragraph."),
        (2, "Chapter 2", "Only paragraph."),
    ];

    private static void AssertValid(string path)
    {
        var result = EpubValidator.Validate(path);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    private static string ReadEntry(string path, string entryName)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Read);
        var entry = zip.GetEntry(entryName);
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static bool HasEntry(string path, string entryName)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Read);
        return zip.GetEntry(entryName) != null;
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0, index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    [Fact]
    public void Build_WithGeneratedCover_ProducesValidEpub()
    {
        string path = Path.Combine(_dir, "generated-cover.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", translate: true);

        AssertValid(path);

        var result = EpubValidator.Validate(path);
        Assert.True(result.EntriesChecked > 0);
        Assert.True(result.DocumentsChecked >= 2);
        Assert.True(HasEntry(path, "OEBPS/cover.svg"));
    }

    [Fact]
    public void Build_WithPngCover_PacksCoverAndStaysValid()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
        string path = Path.Combine(_dir, "png-cover.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, png, "image/png", true);

        AssertValid(path);
        Assert.True(HasEntry(path, "OEBPS/cover.png"));
    }

    [Fact]
    public void Build_EmitsEpub3NavDocumentAlongsideNcx()
    {
        string path = Path.Combine(_dir, "nav.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", true);

        AssertValid(path);

        // Package declares EPUB3 and carries the nav document as the toc.
        string opf = ReadEntry(path, "OEBPS/content.opf");
        Assert.Contains("version=\"3.0\"", opf);
        Assert.Contains("<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>", opf);

        string nav = ReadEntry(path, "OEBPS/nav.xhtml");
        Assert.Contains("epub:type=\"toc\"", nav);
        Assert.Contains("href=\"ch1.xhtml\"", nav);
        Assert.Contains("href=\"ch2.xhtml\"", nav);

        // NCX is still emitted so EPUB2 readers keep working.
        Assert.Contains("<navPoint", ReadEntry(path, "OEBPS/toc.ncx"));
    }

    [Fact]
    public void Build_EveryChapterReachesManifestSpineAndToc()
    {
        string path = Path.Combine(_dir, "structure.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", true);

        string opf = ReadEntry(path, "OEBPS/content.opf");
        Assert.Contains("idref=\"ch1\"", opf);
        Assert.Contains("idref=\"ch2\"", opf);

        string ncx = ReadEntry(path, "OEBPS/toc.ncx");
        Assert.Equal(4, CountOccurrences(ncx, "<navPoint")); // cover + title page + 2 chapters
    }

    [Fact]
    public void Build_BareNumberChapterTitle_IsReplacedWithChapterHeading()
    {
        string path = Path.Combine(_dir, "bare-title.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author",
            [(3, "3", "Body text.")], null, "", true);

        AssertValid(path);
        Assert.Contains("<h2>Chapter 3</h2>", ReadEntry(path, "OEBPS/ch3.xhtml"));
    }

    [Fact]
    public void Build_EmptyChapterTitle_IsReplacedWithChapterHeading()
    {
        string path = Path.Combine(_dir, "empty-title.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author",
            [(4, "   ", "Body text.")], null, "", true);

        AssertValid(path);
        Assert.Contains("<h2>Chapter 4</h2>", ReadEntry(path, "OEBPS/ch4.xhtml"));
    }

    [Fact]
    public void Build_BlankLinesAreNotEmittedAsParagraphs()
    {
        string path = Path.Combine(_dir, "paragraphs.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author",
            [(1, "Chapter 1", "first\n\n   \nsecond")], null, "", true);

        AssertValid(path);
        Assert.Equal(2, CountOccurrences(ReadEntry(path, "OEBPS/ch1.xhtml"), "<p "));
    }

    [Fact]
    public void Build_XmlSpecialCharsInMetadataAndText_StillParse()
    {
        string path = Path.Combine(_dir, "escaping.epub");
        EpubBuilder.Build(path,
            "书名 <script>", "Rock & Roll <\"Loud\">", "作者 & Co", "A < B",
            [(1, "Chapter <1> & \"two\"", "Text with & < > \" quotes.")], null, "", true);

        // The validator parses every .xhtml, content.opf and toc.ncx as XML, so unescaped
        // characters would show up as well-formedness errors here.
        AssertValid(path);
    }

    [Fact]
    public void Build_SurrogatePairsAndStraySurrogatesDoNotBreakTheArchive()
    {
        string path = Path.Combine(_dir, "surrogates.epub");
        EpubBuilder.Build(path, "书名", "Emoji 😀 Book", "作者", "The Author",
            [(1, "Chapter 1", "Emoji \U0001F600 and a stray \ud800 surrogate.")], null, "", true);

        AssertValid(path);
        Assert.Contains("Emoji \U0001F600", ReadEntry(path, "OEBPS/ch1.xhtml"));
    }

    [Fact]
    public void Build_WithLockedChapters_AddsNoticePageAndStaysValid()
    {
        string path = Path.Combine(_dir, "locked.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters,
            null, "", translate: true, lockedFromChapter: 10);

        AssertValid(path);
        Assert.True(HasEntry(path, "OEBPS/locked.xhtml"));
        Assert.Contains("Chapter 10 and beyond are locked.", ReadEntry(path, "OEBPS/locked.xhtml"));
    }

    [Fact]
    public void Build_WithoutTranslation_UsesChineseTitleAndLanguage()
    {
        string path = Path.Combine(_dir, "zh.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", translate: false);

        AssertValid(path);
        string opf = ReadEntry(path, "OEBPS/content.opf");
        Assert.Contains("<dc:title>书名</dc:title>", opf);
        Assert.Contains("<dc:language>zh</dc:language>", opf);
    }

    [Fact]
    public void Build_Translated_DeclaresEnglishLanguage()
    {
        string path = Path.Combine(_dir, "en.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", translate: true);

        string opf = ReadEntry(path, "OEBPS/content.opf");
        Assert.Contains("<dc:title>My Book</dc:title>", opf);
        Assert.Contains("<dc:language>en</dc:language>", opf);
    }

    [Fact]
    public void Build_CoverPageReferencesTheGeneratedCover()
    {
        string path = Path.Combine(_dir, "cover-ref.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", true);

        Assert.Contains("src=\"cover.svg\"", ReadEntry(path, "OEBPS/cover.xhtml"));
    }

    [Fact]
    public void Build_ProducesWellFormedOpfParsableAsXml()
    {
        string path = Path.Combine(_dir, "opf.epub");
        EpubBuilder.Build(path, "书名", "My Book", "作者", "The Author", Chapters, null, "", true);

        var doc = XDocument.Parse(ReadEntry(path, "OEBPS/content.opf"));
        XNamespace opfNs = "http://www.idpf.org/2007/opf";
        Assert.Equal(2, doc.Root!.Element(opfNs + "spine")!.Elements(opfNs + "itemref").Count(r =>
            ((string?)r.Attribute("idref"))?.StartsWith("ch") == true));
    }
}

/// <summary>
/// <see cref="EpubValidator"/> must report problems, never throw, so a bad archive is caught
/// at build time rather than by the reader.
/// </summary>
public class EpubValidatorTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "shuka-validator-test-" + Guid.NewGuid().ToString("N"));

    public EpubValidatorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    [Fact]
    public void Validate_MissingFile_ReportsError()
    {
        var result = EpubValidator.Validate(Path.Combine(_dir, "nope.epub"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("was not created"));
    }

    [Fact]
    public void Validate_EmptyFile_ReportsError()
    {
        string path = Path.Combine(_dir, "empty.epub");
        File.WriteAllBytes(path, []);

        var result = EpubValidator.Validate(path);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("empty"));
    }

    [Fact]
    public void Validate_NonZipFile_ReportsArchiveError()
    {
        string path = Path.Combine(_dir, "garbage.epub");
        File.WriteAllText(path, "this is definitely not a zip archive");

        var result = EpubValidator.Validate(path);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("could not be opened"));
    }

    [Fact]
    public void Validate_ZipWithoutEpubStructure_ReportsEveryMissingEntry()
    {
        string path = Path.Combine(_dir, "flat.epub");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("readme.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("hello");
        }

        var result = EpubValidator.Validate(path);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Missing required entry: mimetype"));
        Assert.Contains(result.Errors, e => e.Contains("Missing required entry: OEBPS/content.opf"));
    }
}
