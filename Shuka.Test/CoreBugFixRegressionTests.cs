using System.Globalization;
using System.IO.Compression;
using System.Text;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Regression tests for bugs fixed in <c>Shuka.Core</c>:
///  1. Chapter-number/ID parsing that crashed with <see cref="OverflowException"/> on values
///     larger than <see cref="int.MaxValue"/> (six adapters).
///  2. Generated cover palette that changed between runs (<c>string.GetHashCode()</c> is
///     randomized per process).
///  3. <c>dcterms:modified</c> timestamp that was culture-dependent.
///  4. A failed title/author translation discarding the successful other translation.
///  5. <c>StopOnFirstLockedChapter</c> adapters waiting for 3 locked chapters instead of 1.
/// </summary>
public class CoreBugFixRegressionTests
{
    // ── 1. Chapter-number overflow guards ────────────────────────────────────────

    [Fact]
    public void Sto9_ParseChapterList_ChapterIdBeyondInt32_DoesNotThrowAndOrdersNumerically()
    {
        const string html =
            "<a href=\"/txt/123/2.html\">Second</a>" +
            "<a href=\"/txt/123/9999999999.html\">Huge</a>";

        var chapters = new Sto9Adapter().ParseChapterList(html, "https://sto9.com/book/123");

        Assert.Equal(2, chapters.Count);
        Assert.Equal(0, chapters.FindIndex(c => c.Url.Contains("/2.html")));
        Assert.Equal(1, chapters.FindIndex(c => c.Url.Contains("/9999999999.html")));
    }

    [Fact]
    public void Shubaow_ParseIndex_ChapterIdBeyondInt32_DoesNotThrow()
    {
        const string html =
            "<a href=\"/book/123/2.html\">Two</a>" +
            "<a href=\"/book/123/9999999999.html\">Huge</a>";

        var info = new ShubaowAdapter().ParseIndex(html, "https://www.shubaow.net/book/123.html");

        Assert.Equal(2, info.ChapterUrls.Count);
    }

    [Fact]
    public void Uukanshu_ParseIndex_ChapterIdBeyondInt32_DoesNotThrow()
    {
        const string html =
            "<a href=\"/book/123/2.html\">Two</a>" +
            "<a href=\"/book/123/9999999999.html\">Huge</a>";

        var info = new UukanshuAdapter().ParseIndex(html, "https://uukanshu.cc/book/123/");

        Assert.Equal(2, info.ChapterUrls.Count);
    }

    [Fact]
    public void Dmxs_ParseIndex_ChapterNumberBeyondInt32_DoesNotThrow()
    {
        const string html =
            "<a href=\"/view/11-1840-2.html\">Two</a>" +
            "<a href=\"/view/11-1840-9999999999.html\">Huge</a>";

        var info = new DmxsAdapter().ParseIndex(html, "https://www.dmxs.org/GLBH/1840.html");

        Assert.Equal(2, info.ChapterUrls.Count);
    }

    [Fact]
    public void Jpxs_ParseIndex_ChapterNumberBeyondInt32_DoesNotThrow()
    {
        const string html =
            "<a href=\"/cyjk/11624/2.html\">Two</a>" +
            "<a href=\"/cyjk/11624/9999999999.html\">Huge</a>";

        var info = new JpxsAdapter().ParseIndex(html, "https://jpxs123.com/cyjk/11624.html");

        Assert.Equal(2, info.ChapterUrls.Count);
    }

    [Fact]
    public void CzBooks_ParseIndex_LegacyChapterNumberBeyondInt32_DoesNotThrow()
    {
        // Only the legacy ?chapterNumber= form carries a bare number; a value beyond Int32 used to
        // throw from int.Parse before the results were even materialised.
        const string html = "<a href=\"/n/abc123/ch1?chapterNumber=9999999999\">One</a>";

        var info = new CzBooksAdapter().ParseIndex(html, "https://czbooks.net/n/abc123");

        Assert.Single(info.ChapterUrls);
    }

    // ── 2. Deterministic cover palette ───────────────────────────────────────────

    [Theory]
    [InlineData("The Great Novel")]
    [InlineData("Testing determinism")]
    [InlineData("Shuka")]
    [InlineData("A")]
    [InlineData("")]
    public void GenerateCoverSvg_PaletteIsAFixedFunctionOfTheTitle(string title)
    {
        string[] palettes =
        [
            "#1a1a2e", "#0f3460", "#16213e", "#2d1b69", "#1a1a1a", "#0d2137"
        ];

        // Stable FNV-1a (matches EpubBuilder.GenerateCoverSvg). The buggy version used
        // string.GetHashCode(), which is randomized per process, so this fixed-value check
        // would (overwhelmingly) not match for a set of titles.
        uint hash = 2166136261u;
        foreach (char c in title)
            hash = (hash ^ c) * 16777619u;
        string expectedBg = palettes[(int)(hash % (uint)palettes.Length)];

        string svg = EpubBuilder.GenerateCoverSvg(title, "中文", "Author", "作者", translate: true);

        Assert.Contains($"<rect width=\"600\" height=\"900\" fill=\"{expectedBg}\"/>", svg);
    }

    // ── 3. Culture-independent dcterms:modified ──────────────────────────────────

    [Fact]
    public void Build_ModifiedTimestamp_KeepsGregorianYearUnderNonGregorianCulture()
    {
        var original = CultureInfo.CurrentCulture;
        string path = Path.Combine(Path.GetTempPath(), "shuka-reg-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            // Thai Buddhist calendar maps CE 2026 -> BE 2569; a culture-sensitive ToString would
            // write the Buddhist year into the EPUB3 dcterms:modified field.
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            EpubBuilder.Build(path, "书", "Book", "作者", "Author",
                [(1, "Chapter 1", "Text")], null, "", translate: true);
            CultureInfo.CurrentCulture = original;

            string opf = ReadEntry(path, "OEBPS/content.opf");
            int gregorianYear = DateTime.UtcNow.Year;

            Assert.Contains($"<meta property=\"dcterms:modified\">{gregorianYear}-", opf);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ── 4. Independent title/author translation assignment ───────────────────────

    [Fact]
    public async Task ProcessBook_OneTranslationFails_KeepsTheSuccessfulOther()
    {
        using var service = new BookService(new PlainFetcher(), new TitleFailsTranslator());
        var chapters = new List<ChapterRef> { new("https://fake.test/ch0.html", "第1章") };
        var book = new BookInfo("https://fake.test/book", "测试书", "测试作者",
            chapters, 1, 0, null, new PlainAdapter());

        string outPath = Path.Combine(Path.GetTempPath(), "shuka-reg-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            await service.ProcessBook(book, outPath, translate: true);

            // The title translation threw, so the original title is kept...
            Assert.Equal("测试书", book.TitleEn);
            // ...but the author's successful translation must not be discarded with it.
            Assert.Equal("Author EN", book.AuthorEn);
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    // ── 5. StopOnFirstLockedChapter stops on the first locked chapter ────────────

    [Fact]
    public async Task ProcessBook_StopOnFirstLockedChapter_StopsAtFirstLockedEvenWithLaterContent()
    {
        var adapter = new StopOnFirstAdapter();
        var chapters = new List<ChapterRef>
        {
            new("https://fake.test/1.html", "第1章"),
            new("https://fake.test/2.html", "第2章"),
            new("https://fake.test/3.html", "第3章"),
            new("https://fake.test/4.html", "第4章"),
        };
        var book = new BookInfo("https://fake.test/book", "书", "作者",
            chapters, chapters.Count, 0, null, adapter);

        using var service = new BookService(new LockAwareFetcher(), new PlainTranslator());
        string outPath = Path.Combine(Path.GetTempPath(), "shuka-reg-" + Guid.NewGuid().ToString("N") + ".epub");
        try
        {
            await service.ProcessBook(book, outPath, translate: false);

            // Chapter 2 is locked; chapters 3-4 still have text. A StopOnFirstLockedChapter adapter
            // must still stop at chapter 2 (before the fix it waited for 3 consecutive locks and
            // would download everything).
            Assert.Equal(2, service.LastLockedFromChapter);
            Assert.True(HasEntry(outPath, "OEBPS/locked.xhtml"));
            Assert.Contains("Chapter 2 and beyond are locked.", ReadEntry(outPath, "OEBPS/locked.xhtml"));
        }
        finally
        {
            if (File.Exists(outPath)) File.Delete(outPath);
        }
    }

    // ── helpers ──────────────────────────────────────────────────────────────────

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

    private sealed class PlainAdapter : ISiteAdapter
    {
        public string SiteName => "Fake";
        public bool Matches(string url) => url.Contains("fake.test");
        public string NormalizeUrl(string url) => url;
        public IndexInfo ParseIndex(string html, string indexUrl) => new("T", "A", [], null);
        public List<string> ExtractChapterText(string html) =>
            html.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    private sealed class StopOnFirstAdapter : ISiteAdapter
    {
        public string SiteName => "Fake";
        public bool StopOnFirstLockedChapter => true;
        public bool Matches(string url) => url.Contains("fake.test");
        public string NormalizeUrl(string url) => url;
        public IndexInfo ParseIndex(string html, string indexUrl) => new("T", "A", [], null);
        public List<string> ExtractChapterText(string html) =>
            html.Contains("LOCKED", StringComparison.Ordinal)
                ? []
                : ["Fetched chapter body"];
    }

    private sealed class PlainFetcher : IBrowserFetcher
    {
        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            Task.FromResult("第1章正文内容");
    }

    private sealed class LockAwareFetcher : IBrowserFetcher
    {
        public Task<string> FetchAsync(string url, Action<string>? log = null,
            CancellationToken ct = default, bool forceBypass = false) =>
            Task.FromResult(url.EndsWith("/2.html", StringComparison.Ordinal)
                ? "<p>LOCKED</p>"
                : "<p>Readable text</p>");
    }

    private sealed class PlainTranslator : ITextTranslator
    {
        public Task<string> Translate(string text, Action<string>? log = null,
            CancellationToken ct = default) =>
            Task.FromResult("Translated");
    }

    private sealed class TitleFailsTranslator : ITextTranslator
    {
        public Task<string> Translate(string text, Action<string>? log = null,
            CancellationToken ct = default)
        {
            if (text == "测试书") return Task.FromException<string>(new InvalidOperationException("title boom"));
            if (text == "测试作者") return Task.FromResult("Author EN");
            return Task.FromResult("Translated body");
        }
    }
}
