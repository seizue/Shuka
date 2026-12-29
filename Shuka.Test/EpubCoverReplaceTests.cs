using System.IO.Compression;
using System.Xml.Linq;
using Shuka.Core;

namespace Shuka.Test;

public class EpubCoverReplaceTests
{
    private static byte[] MakePngStub() => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static byte[] MakeJpgStub() => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];

    private static Dictionary<string, byte[]> ReadAllEntries(string epubPath)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var zip = ZipFile.OpenRead(epubPath);
        foreach (var entry in zip.Entries)
        {
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            map[entry.FullName] = ms.ToArray();
        }
        return map;
    }

    [Fact]
    public void ReplaceCover_PreservesAllNonCoverEntriesByteForByte()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"shuka_cover_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string origPath = Path.Combine(tempDir, "orig.epub");
            string pngPath  = Path.Combine(tempDir, "png.epub");
            string defPath  = Path.Combine(tempDir, "default.epub");

            var chapters = new List<(int, string, string)>
            {
                (1, "Chapter 1: Dawn", "Line one.\nLine two.\nSpecial chars: <>&\""),
                (2, "Chapter 2: Dusk", "Paragraph A.\n\nParagraph B."),
            };

            EpubBuilder.Build(
                origPath,
                titleZh: "测试小说",
                titleEn: "Test Novel",
                authorZh: "作者",
                authorEn: "Test Author",
                chapters: chapters,
                coverBytes: MakeJpgStub(),
                coverMime: "image/jpeg",
                translate: true);

            var origEntries = ReadAllEntries(origPath);
            var origOpf = XDocument.Parse(System.Text.Encoding.UTF8.GetString(origEntries["OEBPS/content.opf"]));
            var origNs = origOpf.Root!.Name.Namespace;
            var dcNs = XNamespace.Get("http://purl.org/dc/elements/1.1/");

            // 1. Replace JPG cover with PNG cover
            byte[] newPng = MakePngStub();
            using (var src = File.OpenRead(origPath))
            using (var dst = File.Create(pngPath))
            {
                EpubBuilder.ReplaceCover(src, dst, newPng, "image/png", "Test Novel", "Test Author", translate: true);
            }

            var validationPng = EpubValidator.Validate(pngPath);
            Assert.True(validationPng.IsValid, string.Join("; ", validationPng.Errors));

            var pngEntries = ReadAllEntries(pngPath);
            Assert.True(pngEntries.ContainsKey("OEBPS/cover.png"));
            Assert.False(pngEntries.ContainsKey("OEBPS/cover.jpg"));
            Assert.Equal(newPng, pngEntries["OEBPS/cover.png"]);

            // Every non-cover entry must be byte-for-byte identical
            string[] changed = ["OEBPS/cover.jpg", "OEBPS/cover.png", "OEBPS/cover.xhtml", "OEBPS/content.opf"];
            foreach (var (name, bytes) in origEntries)
            {
                if (changed.Contains(name)) continue;
                Assert.True(pngEntries.ContainsKey(name), $"Missing entry {name}");
                Assert.Equal(bytes, pngEntries[name]);
            }

            // Metadata (except dcterms:modified) and spine must be identical
            var pngOpf = XDocument.Parse(System.Text.Encoding.UTF8.GetString(pngEntries["OEBPS/content.opf"]));
            Assert.Equal(
                origOpf.Root.Element(origNs + "metadata")!.Element(dcNs + "title")!.Value,
                pngOpf.Root!.Element(origNs + "metadata")!.Element(dcNs + "title")!.Value);
            Assert.Equal(
                origOpf.Root.Element(origNs + "metadata")!.Element(dcNs + "creator")!.Value,
                pngOpf.Root.Element(origNs + "metadata")!.Element(dcNs + "creator")!.Value);
            Assert.Equal(
                origOpf.Root.Element(origNs + "metadata")!.Element(dcNs + "identifier")!.Value,
                pngOpf.Root.Element(origNs + "metadata")!.Element(dcNs + "identifier")!.Value);
            Assert.Equal(
                origOpf.Root.Element(origNs + "spine")!.ToString(SaveOptions.DisableFormatting),
                pngOpf.Root.Element(origNs + "spine")!.ToString(SaveOptions.DisableFormatting));

            // mimetype must be first entry and uncompressed
            using (var zip = ZipFile.OpenRead(pngPath))
            {
                Assert.Equal("mimetype", zip.Entries[0].FullName);
                Assert.Equal(zip.Entries[0].Length, zip.Entries[0].CompressedLength);
            }

            // 2. Replace PNG cover with default generated SVG cover
            using (var src = File.OpenRead(pngPath))
            using (var dst = File.Create(defPath))
            {
                EpubBuilder.ReplaceCover(src, dst, null, null, "Test Novel", "Test Author", translate: true);
            }

            var validationDef = EpubValidator.Validate(defPath);
            Assert.True(validationDef.IsValid, string.Join("; ", validationDef.Errors));

            var defEntries = ReadAllEntries(defPath);
            Assert.True(defEntries.ContainsKey("OEBPS/cover.svg"));
            Assert.False(defEntries.ContainsKey("OEBPS/cover.png"));
            Assert.Contains("<svg", System.Text.Encoding.UTF8.GetString(defEntries["OEBPS/cover.svg"]));
            Assert.Contains("src=\"cover.svg\"", System.Text.Encoding.UTF8.GetString(defEntries["OEBPS/cover.xhtml"]));

            foreach (var (name, bytes) in origEntries)
            {
                if (name is "OEBPS/cover.jpg" or "OEBPS/cover.xhtml" or "OEBPS/content.opf") continue;
                Assert.Equal(bytes, defEntries[name]);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ReplaceCover_SubfolderCoverPage_UsesRelativeImgSrc()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"shuka_cover_sub_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string srcPath = Path.Combine(tempDir, "src.epub");
            string dstPath = Path.Combine(tempDir, "dst.epub");

            using (var zip = ZipFile.Open(srcPath, ZipArchiveMode.Create))
            {
                var m = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
                using (var w = new StreamWriter(m.Open())) w.Write("application/epub+zip");

                void AddText(string name, string text)
                {
                    var e = zip.CreateEntry(name);
                    using var w = new StreamWriter(e.Open());
                    w.Write(text);
                }

                AddText("META-INF/container.xml",
                    "<?xml version=\"1.0\"?><container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">" +
                    "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles></container>");
                AddText("OEBPS/content.opf",
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                    "<package xmlns=\"http://www.idpf.org/2007/opf\" unique-identifier=\"uid\" version=\"3.0\">" +
                    "<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
                    "<dc:title>Book</dc:title><dc:creator>Author</dc:creator><dc:language>en</dc:language><dc:identifier id=\"uid\">1</dc:identifier>" +
                    "<meta name=\"cover\" content=\"cov\"/></metadata>" +
                    "<manifest>" +
                    "<item id=\"cov\" href=\"Images/cover.jpg\" media-type=\"image/jpeg\" properties=\"cover-image\"/>" +
                    "<item id=\"cover\" href=\"Text/cover.xhtml\" media-type=\"application/xhtml+xml\"/>" +
                    "<item id=\"ch1\" href=\"Text/ch1.xhtml\" media-type=\"application/xhtml+xml\"/>" +
                    "<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>" +
                    "</manifest><spine toc=\"ncx\"><itemref idref=\"cover\"/><itemref idref=\"ch1\"/></spine></package>");
                AddText("OEBPS/toc.ncx",
                    "<?xml version=\"1.0\"?><ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\"><head/><docTitle><text>Book</text></docTitle><navMap/></ncx>");
                AddText("OEBPS/Text/cover.xhtml", "<html><body><img src=\"../Images/cover.jpg\"/></body></html>");
                AddText("OEBPS/Text/ch1.xhtml", "<html><body><p>Hello chapter 1</p></body></html>");
                AddText("OEBPS/Images/cover.jpg", "old-jpg");
            }

            using (var src = File.OpenRead(srcPath))
            using (var dst = File.Create(dstPath))
            {
                EpubBuilder.ReplaceCover(src, dst, MakePngStub(), "image/png", "Book", "Author", true);
            }

            var entries = ReadAllEntries(dstPath);
            Assert.False(entries.ContainsKey("OEBPS/Images/cover.jpg"));
            Assert.True(entries.ContainsKey("OEBPS/cover.png"));
            Assert.Contains("src=\"../cover.png\"", System.Text.Encoding.UTF8.GetString(entries["OEBPS/Text/cover.xhtml"]));
            Assert.Equal("<html><body><p>Hello chapter 1</p></body></html>",
                System.Text.Encoding.UTF8.GetString(entries["OEBPS/Text/ch1.xhtml"]));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CoverRebuildService_ReadsMetadata_FetchesWithCustomDelegate_AndRebuildsInPlace()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"shuka_cover_svc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string epubPath = Path.Combine(tempDir, "novel.epub");
            EpubBuilder.Build(
                epubPath,
                titleZh: "测试书",
                titleEn: "Service Test Book",
                authorZh: "作者",
                authorEn: "Service Author",
                chapters: [(1, "Ch 1", "Body text.")],
                coverBytes: MakeJpgStub(),
                coverMime: "image/jpeg",
                translate: true);

            var meta = CoverRebuildService.ReadMetadataFromFile(epubPath);
            Assert.Equal("Service Test Book", meta.Title);
            Assert.Equal("Service Author", meta.Author);
            Assert.True(meta.Translate);

            // Reject unsafe URL scheme
            var badUrl = await CoverRebuildService.FetchCoverFromUrlAsync("javascript:alert(1)");
            Assert.False(badUrl.Succeeded);

            // Accept image payload via custom fetcher delegate
            byte[] png = MakePngStub();
            var fetched = await CoverRebuildService.FetchCoverFromUrlAsync(
                "https://example.com/cover",
                customFetcher: (_, _, _) => Task.FromResult<byte[]?>(png));
            Assert.True(fetched.Succeeded);
            Assert.NotNull(fetched.Payload);
            Assert.Equal("image/png", fetched.Payload!.Mime);

            var rebuild = await CoverRebuildService.RebuildFileInPlaceAsync(
                epubPath, fetched.Payload.Bytes, fetched.Payload.Mime, meta.Title, meta.Author, meta.Translate);
            Assert.True(rebuild.Succeeded, rebuild.ErrorMessage);
            Assert.True(EpubValidator.Validate(epubPath).IsValid);

            var entries = ReadAllEntries(epubPath);
            Assert.True(entries.ContainsKey("OEBPS/cover.png"));
            Assert.False(entries.ContainsKey("OEBPS/cover.jpg"));
            Assert.Equal(png, entries["OEBPS/cover.png"]);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
