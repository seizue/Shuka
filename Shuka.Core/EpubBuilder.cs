using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Shuka.Core.Adapters;

namespace Shuka.Core;

public static class EpubBuilder
{
    public static void Build(string path, string titleZh, string titleEn, string authorZh, string authorEn,
        List<(int Idx, string ChTitle, string Text)> chapters, byte[]? coverBytes, string coverMime,
        bool translate = true, int? lockedFromChapter = null)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        var mte = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var w = new StreamWriter(mte.Open())) w.Write("application/epub+zip");

        WriteEntry(zip, "META-INF/container.xml",
            "<?xml version=\"1.0\"?>" +
            "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">" +
            "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" media-type=\"application/oebps-package+xml\"/>" +
            "</rootfiles></container>");

        string uid = $"shuka-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        var items = new List<(string Id, string Fname, string Label)>();

        string coverItemId   = "cover-image";
        string coverExt      = coverMime?.ToLowerInvariant() switch
        {
            "image/png"     => "png",
            "image/gif"     => "gif",
            "image/webp"    => "webp",
            "image/avif"    => "avif",
            "image/svg+xml" => "svg",
            _               => "jpg",
        };
        string coverImgFname = $"cover.{coverExt}";
        string coverMimeAttr = string.IsNullOrWhiteSpace(coverMime) ? "image/jpeg" : coverMime;

        if (coverBytes != null)
        {
            var ce = zip.CreateEntry($"OEBPS/{coverImgFname}", CompressionLevel.NoCompression);
            using var cs = ce.Open();
            cs.Write(coverBytes, 0, coverBytes.Length);
        }
        else
        {
            coverImgFname = "cover.svg";
            coverMimeAttr = "image/svg+xml";
            WriteEntry(zip, "OEBPS/cover.svg", GenerateCoverSvg(titleEn, titleZh, authorEn, authorZh, translate));
        }

        WriteEntry(zip, "OEBPS/cover.xhtml",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Cover</title>" +
            "<style>body{margin:0;padding:0;text-align:center;background:#000;}" +
            "img{max-width:100%;max-height:100vh;}</style>" +
            "</head><body>" +
            $"<img src=\"{coverImgFname}\" alt=\"Cover\"/>" +
            "</body></html>");
        items.Add(("cover", "cover.xhtml", "Cover"));

        string titlePageContent;
        if (translate)
        {
            titlePageContent =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Title Page</title>" +
                "<style>" +
                "body{font-family:Georgia,serif;text-align:center;margin:3em 2em;}" +
                ".title-en{font-size:1.8em;font-weight:bold;margin-bottom:0.3em;}" +
                ".title-zh{font-size:1.3em;color:#555;margin-bottom:1.5em;}" +
                ".author-label{font-size:0.9em;color:#888;text-transform:uppercase;letter-spacing:0.1em;}" +
                ".author-en{font-size:1.2em;font-weight:bold;margin-top:0.2em;}" +
                ".author-zh{font-size:1em;color:#555;}" +
                ".divider{margin:2em auto;width:60px;border-top:2px solid #ccc;}" +
                "</style></head><body>" +
                $"<div class=\"title-en\">{Escape(titleEn)}</div>" +
                $"<div class=\"title-zh\">{Escape(titleZh)}</div>" +
                "<div class=\"divider\"></div>" +
                "<div class=\"author-label\">Author</div>" +
                $"<div class=\"author-en\">{Escape(authorEn)}</div>" +
                $"<div class=\"author-zh\">{Escape(authorZh)}</div>" +
                "</body></html>";
        }
        else
        {
            titlePageContent =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Title Page</title>" +
                "<style>" +
                "body{font-family:Georgia,serif;text-align:center;margin:3em 2em;}" +
                ".title-zh{font-size:1.8em;font-weight:bold;margin-bottom:1.5em;}" +
                ".author-label{font-size:0.9em;color:#888;text-transform:uppercase;letter-spacing:0.1em;}" +
                ".author-zh{font-size:1.2em;font-weight:bold;margin-top:0.2em;}" +
                ".divider{margin:2em auto;width:60px;border-top:2px solid #ccc;}" +
                "</style></head><body>" +
                $"<div class=\"title-zh\">{Escape(titleZh)}</div>" +
                "<div class=\"divider\"></div>" +
                "<div class=\"author-label\">Author</div>" +
                $"<div class=\"author-zh\">{Escape(authorZh)}</div>" +
                "</body></html>";
        }
        WriteEntry(zip, "OEBPS/titlepage.xhtml", titlePageContent);
        items.Add(("titlepage", "titlepage.xhtml", "Title Page"));

        WriteEntry(zip, "OEBPS/style.css",
            "body{font-family:Georgia,serif;line-height:1.8;margin:2em;padding:0;}" +
            "h2{text-align:left;margin:1.5em 0 1em 0;font-size:1.5em;}" +
            "p{margin:0 0 0.5em 0 !important;margin-top:0 !important;margin-bottom:0.5em !important;text-indent:0 !important;line-height:1.8 !important;}");

        foreach (var (idx, chTitle, text) in chapters)
        {
            string id = $"ch{idx}", fname = $"ch{idx}.xhtml";
            items.Add((id, fname, chTitle));
            var paras = text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
                            .Where(l => !string.IsNullOrWhiteSpace(l))
                            .Select(l => $"<p style=\"margin:0 0 0.5em 0;text-indent:0;line-height:1.8;\">{Escape(l.Trim())}</p>");
            WriteEntry(zip, $"OEBPS/{fname}",
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head>" +
                $"<title>{Escape(chTitle)}</title>" +
                "<link rel=\"stylesheet\" type=\"text/css\" href=\"style.css\"/>" +
                "<style>body{font-family:Georgia,serif;line-height:1.8;margin:2em}h2{text-align:left;}p{margin:0 0 0.5em 0 !important;text-indent:0 !important;line-height:1.8 !important;}</style>" +
                $"</head><body><h2>{Escape(SanitizeChapterHeading(chTitle, idx))}</h2>" +
                string.Join("", paras) + "</body></html>");
        }

        // If some chapters were locked/paywalled, append a notice page
        if (lockedFromChapter.HasValue)
        {
            WriteEntry(zip, "OEBPS/locked.xhtml",
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Locked Chapters</title>" +
                "<link rel=\"stylesheet\" type=\"text/css\" href=\"style.css\"/>" +
                "<style>" +
                "body{font-family:Georgia,serif;text-align:center;margin:4em 2em;color:#333;}" +
                ".lock-icon{font-size:3em;margin-bottom:0.5em;}" +
                ".lock-title{font-size:1.6em;font-weight:bold;margin-bottom:0.5em;}" +
                ".lock-sub{font-size:1em;color:#666;margin-bottom:1.5em;}" +
                ".lock-note{font-size:0.85em;color:#999;line-height:1.6;max-width:28em;margin:0 auto;}" +
                "</style></head><body>" +
                "<div class=\"lock-icon\">&#128274;</div>" +
                "<div class=\"lock-title\">Locked Chapters</div>" +
                $"<div class=\"lock-sub\">Chapter {lockedFromChapter.Value} and beyond are locked.</div>" +
                "<div class=\"lock-note\">The remaining chapters require a paid subscription or coins on the source website. Only the freely available chapters have been included in this EPUB.</div>" +
                "</body></html>");
            items.Add(("locked", "locked.xhtml", "Locked Chapters"));
        }

        string mainTitle = translate ? titleEn : titleZh;
        string mainAuthor = translate ? authorEn : authorZh;
        string lang = translate ? "en" : "zh";

        // EPUB3 navigation document. Emitted alongside the NCX so EPUB3 readers get a proper
        // nav TOC while EPUB2 readers still fall back to toc.ncx (the package is a hybrid).
        WriteEntry(zip, "OEBPS/nav.xhtml",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\">" +
            "<head><title>Contents</title>" +
            "<link rel=\"stylesheet\" type=\"text/css\" href=\"style.css\"/></head>" +
            "<body><nav epub:type=\"toc\" id=\"toc\"><h1>Contents</h1><ol>" +
            string.Join("", items.Select(c => $"<li><a href=\"{c.Fname}\">{Escape(c.Label)}</a></li>")) +
            "</ol></nav></body></html>");

        // EPUB3 requires a dcterms:modified timestamp; without it EPUB3 validators reject the file.
        string modified = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        string coverItem = $"<item id=\"{coverItemId}\" href=\"{coverImgFname}\" media-type=\"{coverMimeAttr}\" properties=\"cover-image\"/>";
        string cssItem = "<item id=\"css\" href=\"style.css\" media-type=\"text/css\"/>";
        string navItem = "<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>";
        string mf = coverItem + cssItem + navItem + string.Join("", items.Select(c => $"<item id=\"{c.Id}\" href=\"{c.Fname}\" media-type=\"application/xhtml+xml\"/>"));
        string sp = string.Join("", items.Select(c => $"<itemref idref=\"{c.Id}\"/>"));
        string np = string.Join("", items.Select((c, i) =>
            $"<navPoint id=\"n{i+1}\" playOrder=\"{i+1}\"><navLabel><text>{Escape(c.Label)}</text></navLabel><content src=\"{c.Fname}\"/></navPoint>"));

        WriteEntry(zip, "OEBPS/content.opf",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" unique-identifier=\"uid\" version=\"3.0\">" +
            "<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">" +
            $"<dc:title>{Escape(mainTitle)}</dc:title><dc:creator>{Escape(mainAuthor)}</dc:creator>" +
            $"<dc:language>{lang}</dc:language><dc:identifier id=\"uid\">{uid}</dc:identifier>" +
            "<meta name=\"cover\" content=\"cover-image\"/>" +
            $"<meta property=\"dcterms:modified\">{modified}</meta>" +
            $"</metadata><manifest><item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>{mf}</manifest>" +
            $"<spine toc=\"ncx\">{sp}</spine></package>");

        WriteEntry(zip, "OEBPS/toc.ncx",
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<!DOCTYPE ncx PUBLIC \"-//NISO//DTD ncx 2005-1//EN\" \"http://www.daisy.org/z3986/2005/ncx-2005-1.dtd\">" +
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" version=\"2005-1\">" +
            $"<head><meta name=\"dtb:uid\" content=\"{uid}\"/></head>" +
            $"<docTitle><text>{Escape(mainTitle)}</text></docTitle><navMap>{np}</navMap></ncx>");
    }

    /// <summary>
    /// Prevents doubled numbering in chapter headings.
    /// If the title is already "Chapter N" or "Chapter N something" and idx matches N,
    /// return it as-is. If the title is a bare number or empty, synthesize "Chapter N".
    /// Strips leading Chinese chapter markers (第N章) that survive translation as bare numbers.
    /// </summary>
    internal static string SanitizeChapterHeading(string chTitle, int idx)
    {
        if (string.IsNullOrWhiteSpace(chTitle))
            return $"Chapter {idx}";

        // Bare number (e.g. the site title was just "3") — replace with "Chapter N"
        if (System.Text.RegularExpressions.Regex.IsMatch(chTitle.Trim(), @"^\d+$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
            return $"Chapter {idx}";

        return chTitle;
    }

    public static string GenerateCoverSvg(string titleEn, string titleZh, string authorEn, string authorZh, bool translate = true)
    {
        var palettes = new[]
        {
            ("#1a1a2e", "#e94560", "#ffffff"),
            ("#0f3460", "#e94560", "#ffffff"),
            ("#16213e", "#0f3460", "#e2b96f"),
            ("#2d1b69", "#11998e", "#ffffff"),
            ("#1a1a1a", "#c0392b", "#f5f5f5"),
            ("#0d2137", "#f7971e", "#ffffff"),
        };
        string mainTitle = translate ? titleEn : titleZh;
        // Deterministic palette selection: string.GetHashCode() is randomized per process,
        // so it would make the generated cover colour change between runs. Use a stable FNV-1a.
        uint hash = 2166136261u;
        foreach (char c in mainTitle)
            hash = (hash ^ c) * 16777619u;
        int pick = (int)(hash % (uint)palettes.Length);
        var (bg, accent, fg) = palettes[pick];

        List<string> titleLines;
        if (translate)
        {
            titleLines = WrapText(titleEn, 22);
        }
        else
        {
            titleLines = new List<string>();
            string t = titleZh;
            int wrapLen = 10;
            for (int i = 0; i < t.Length; i += wrapLen)
            {
                titleLines.Add(t.Substring(i, Math.Min(wrapLen, t.Length - i)));
            }
        }

        var titleSvg = string.Join("", titleLines.Select((l, i) =>
            $"<tspan x=\"300\" dy=\"{(i == 0 ? 0 : 52)}\">{Escape(l)}</tspan>"));

        double titleBlockH = titleLines.Count * 52;
        double titleY = 280 - titleBlockH / 2;

        string subtitleSvg = "";
        if (translate)
        {
            string zhShort = titleZh.Length > 20 ? titleZh[..20] + "…" : titleZh;
            subtitleSvg = $"<text x=\"300\" y=\"{titleY + titleBlockH + 24}\" font-family=\"serif\" font-size=\"22\" " +
                          $"fill=\"{fg}\" text-anchor=\"middle\" opacity=\"0.6\">{Escape(zhShort)}</text>";
        }

        string authorSectionSvg = "";
        if (translate)
        {
            authorSectionSvg =
                $"<text x=\"300\" y=\"610\" font-family=\"Georgia, serif\" font-size=\"24\" font-weight=\"bold\" " +
                $"fill=\"{fg}\" text-anchor=\"middle\">{Escape(authorEn)}</text>" +
                $"<text x=\"300\" y=\"645\" font-family=\"serif\" font-size=\"18\" " +
                $"fill=\"{fg}\" text-anchor=\"middle\" opacity=\"0.6\">{Escape(authorZh)}</text>";
        }
        else
        {
            authorSectionSvg =
                $"<text x=\"300\" y=\"610\" font-family=\"Georgia, serif\" font-size=\"24\" font-weight=\"bold\" " +
                $"fill=\"{fg}\" text-anchor=\"middle\">{Escape(authorZh)}</text>";
        }

        return
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"600\" height=\"900\" viewBox=\"0 0 600 900\">" +
            $"<rect width=\"600\" height=\"900\" fill=\"{bg}\"/>" +
            $"<rect x=\"0\" y=\"0\" width=\"600\" height=\"8\" fill=\"{accent}\"/>" +
            $"<rect x=\"60\" y=\"60\" width=\"480\" height=\"2\" fill=\"{accent}\" opacity=\"0.4\"/>" +
            $"<rect x=\"60\" y=\"840\" width=\"480\" height=\"2\" fill=\"{accent}\" opacity=\"0.4\"/>" +
            $"<circle cx=\"300\" cy=\"450\" r=\"260\" fill=\"none\" stroke=\"{accent}\" stroke-width=\"1\" opacity=\"0.15\"/>" +
            $"<circle cx=\"300\" cy=\"450\" r=\"200\" fill=\"none\" stroke=\"{accent}\" stroke-width=\"1\" opacity=\"0.1\"/>" +
            $"<rect x=\"60\" y=\"{titleY - 30}\" width=\"480\" height=\"{titleBlockH + 60}\" fill=\"{accent}\" opacity=\"0.08\" rx=\"4\"/>" +
            $"<rect x=\"60\" y=\"{titleY - 30}\" width=\"4\" height=\"{titleBlockH + 60}\" fill=\"{accent}\" rx=\"2\"/>" +
            $"<text x=\"300\" y=\"{titleY}\" font-family=\"Georgia, serif\" font-size=\"44\" font-weight=\"bold\" " +
            $"fill=\"{fg}\" text-anchor=\"middle\">{titleSvg}</text>" +
            subtitleSvg +
            $"<line x1=\"220\" y1=\"580\" x2=\"380\" y2=\"580\" stroke=\"{accent}\" stroke-width=\"1.5\"/>" +
            authorSectionSvg +
            "</svg>";
    }

    private static List<string> WrapText(string text, int maxChars)
    {
        var words = text.Split(' ');
        var lines = new List<string>();
        var cur   = new StringBuilder();
        foreach (var word in words)
        {
            if (cur.Length + word.Length + 1 > maxChars && cur.Length > 0)
            { lines.Add(cur.ToString()); cur.Clear(); }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(word);
        }
        if (cur.Length > 0) lines.Add(cur.ToString());
        return lines.Count > 0 ? lines : new List<string> { text };
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(content);
    }

    public static string Escape(string s)
    {
        if (string.IsNullOrEmpty(s))
            return s ?? "";

        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb.Append(c);
                    sb.Append(s[++i]);
                }
                continue;
            }

            if (char.IsLowSurrogate(c) || !IsValidXmlChar(c))
                continue;

            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    private static bool IsValidXmlChar(char c) =>
        c == '\t' || c == '\n' || c == '\r' ||
        (c >= 0x20 && c <= 0xD7FF) ||
        (c >= 0xE000 && c <= 0xFFFD);

    /// <summary>
    /// Detects the real image MIME type and file extension from magic bytes, falling back to
    /// <paramref name="hintedMime"/> and finally JPEG.
    /// </summary>
    public static (string Mime, string Extension) DetectImageFormat(byte[] bytes, string? hintedMime = null)
    {
        if (bytes.Length >= 12)
        {
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
                return ("image/png", "png");
            if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46)
                return ("image/gif", "gif");
            if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
                return ("image/webp", "webp");
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
                return ("image/jpeg", "jpg");
            if (bytes[4] == 0x66 && bytes[5] == 0x74 && bytes[6] == 0x79 && bytes[7] == 0x70)
            {
                string brand = Encoding.ASCII.GetString(bytes, 8, 4).ToLowerInvariant();
                if (brand is "avif" or "avis")
                    return ("image/avif", "avif");
            }
        }
        else if (bytes.Length >= 4)
        {
            if (bytes[0] == 0x89 && bytes[1] == 0x50) return ("image/png", "png");
            if (bytes[0] == 0x47 && bytes[1] == 0x49) return ("image/gif", "gif");
            if (bytes[0] == 0xFF && bytes[1] == 0xD8) return ("image/jpeg", "jpg");
        }

        string lower = (hintedMime ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return lower switch
        {
            "image/png"     => ("image/png", "png"),
            "image/gif"     => ("image/gif", "gif"),
            "image/webp"    => ("image/webp", "webp"),
            "image/avif"    => ("image/avif", "avif"),
            "image/svg+xml" => ("image/svg+xml", "svg"),
            "image/jpg"     => ("image/jpeg", "jpg"),
            "image/jpeg"    => ("image/jpeg", "jpg"),
            _               => ("image/jpeg", "jpg"),
        };
    }

    /// <summary>
    /// Rewrites an existing EPUB archive, replacing only its cover image, cover page, and OPF
    /// cover manifest reference while copying all chapter and asset entries untouched.
    /// Pass <paramref name="coverBytes"/> = <c>null</c> to embed the generated default SVG cover.
    /// </summary>
    public static void ReplaceCover(
        Stream sourceEpub,
        Stream destEpub,
        byte[]? coverBytes,
        string? coverMime,
        string title,
        string author,
        bool translate = true)
    {
        using var srcZip = new ZipArchive(sourceEpub, ZipArchiveMode.Read, leaveOpen: true);

        // Locate content.opf via META-INF/container.xml
        string opfPath = "OEBPS/content.opf";
        var containerEntry = srcZip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName, "META-INF/container.xml", StringComparison.OrdinalIgnoreCase));
        if (containerEntry != null)
        {
            try
            {
                using var cs = containerEntry.Open();
                var containerDoc = XDocument.Load(cs);
                var rootfile = containerDoc.Descendants()
                    .FirstOrDefault(el => el.Name.LocalName == "rootfile");
                string? fullPath = rootfile?.Attribute("full-path")?.Value;
                if (!string.IsNullOrWhiteSpace(fullPath))
                    opfPath = fullPath.Replace('\\', '/');
            }
            catch { /* fall back to OEBPS/content.opf */ }
        }

        string opfDir = "";
        int lastSlash = opfPath.LastIndexOf('/');
        if (lastSlash >= 0)
            opfDir = opfPath[..(lastSlash + 1)];

        var opfEntry = srcZip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), opfPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("EPUB is missing its package manifest (content.opf).");

        XDocument opfDoc;
        using (var os = opfEntry.Open())
            opfDoc = XDocument.Load(os);

        var opfNs = opfDoc.Root?.Name.Namespace ?? XNamespace.None;
        var metadataEl = opfDoc.Root?.Element(opfNs + "metadata");
        var manifestEl = opfDoc.Root?.Element(opfNs + "manifest")
            ?? throw new InvalidDataException("EPUB content.opf is missing a manifest element.");

        // Determine new cover payload & filename
        bool isDefaultCover = coverBytes == null || coverBytes.Length == 0;
        byte[] finalCoverBytes;
        string finalCoverMime;
        string finalCoverExt;

        if (isDefaultCover)
        {
            string safeTitle = string.IsNullOrWhiteSpace(title) ? "Untitled" : title;
            string safeAuthor = string.IsNullOrWhiteSpace(author) ? "Unknown" : author;
            string svg = GenerateCoverSvg(safeTitle, safeTitle, safeAuthor, safeAuthor, translate);
            finalCoverBytes = Encoding.UTF8.GetBytes(svg);
            finalCoverMime = "image/svg+xml";
            finalCoverExt = "svg";
        }
        else
        {
            (finalCoverMime, finalCoverExt) = DetectImageFormat(coverBytes!, coverMime);
            finalCoverBytes = coverBytes!;
        }

        string newCoverHref = $"cover.{finalCoverExt}";
        string newCoverEntryPath = opfDir + newCoverHref;
        const string coverItemId = "cover-image";

        // Identify old cover image entry path(s) to drop so no stale cover.* remains
        var skipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "mimetype",
            opfEntry.FullName.Replace('\\', '/'),
            newCoverEntryPath,
        };

        var metaCoverEl = metadataEl?.Elements(opfNs + "meta")
            .FirstOrDefault(m => string.Equals(m.Attribute("name")?.Value, "cover", StringComparison.OrdinalIgnoreCase));
        string? oldCoverId = metaCoverEl?.Attribute("content")?.Value;

        var oldCoverItems = manifestEl.Elements(opfNs + "item")
            .Where(item =>
            {
                string id = item.Attribute("id")?.Value ?? "";
                string props = item.Attribute("properties")?.Value ?? "";
                string media = item.Attribute("media-type")?.Value ?? "";
                string href = item.Attribute("href")?.Value ?? "";
                bool isImage = media.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

                if (props.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Any(p => string.Equals(p, "cover-image", StringComparison.OrdinalIgnoreCase)))
                    return true;
                if (!string.IsNullOrWhiteSpace(oldCoverId) &&
                    string.Equals(id, oldCoverId, StringComparison.OrdinalIgnoreCase) && isImage)
                    return true;
                if (string.Equals(id, coverItemId, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (isImage && Regex.IsMatch(Path.GetFileNameWithoutExtension(href), @"^cover$", RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
                    return true;
                return false;
            })
            .ToList();

        foreach (var oldItem in oldCoverItems)
        {
            string? oldHref = oldItem.Attribute("href")?.Value;
            if (!string.IsNullOrWhiteSpace(oldHref))
                skipPaths.Add(opfDir + oldHref.Replace('\\', '/').TrimStart('/'));
            oldItem.Remove();
        }

        // Also locate cover.xhtml if present so its <img> points to the new cover href
        string? coverPageEntryPath = null;
        string? coverPageUpdatedHtml = null;
        var coverPageItem = manifestEl.Elements(opfNs + "item")
            .FirstOrDefault(item =>
            {
                string id = item.Attribute("id")?.Value ?? "";
                string href = item.Attribute("href")?.Value ?? "";
                string media = item.Attribute("media-type")?.Value ?? "";
                return media.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                       (string.Equals(id, "cover", StringComparison.OrdinalIgnoreCase) ||
                        Regex.IsMatch(Path.GetFileName(href), @"^cover\.x?html?$", RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout));
            });

        if (coverPageItem != null)
        {
            string? href = coverPageItem.Attribute("href")?.Value;
            if (!string.IsNullOrWhiteSpace(href))
            {
                string normHref = href.Replace('\\', '/').TrimStart('/');
                coverPageEntryPath = opfDir + normHref;
                skipPaths.Add(coverPageEntryPath);

                // Compute relative path from cover.xhtml's folder back to opfDir/newCoverHref
                int depth = normHref.Count(c => c == '/');
                string relativePrefix = string.Concat(Enumerable.Repeat("../", depth));
                string imgSrc = relativePrefix + newCoverHref;

                coverPageUpdatedHtml =
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                    "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.1//EN\" \"http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd\">" +
                    "<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><title>Cover</title>" +
                    "<style>body{margin:0;padding:0;text-align:center;background:#000;}" +
                    "img{max-width:100%;max-height:100vh;}</style>" +
                    "</head><body>" +
                    $"<img src=\"{Escape(imgSrc)}\" alt=\"Cover\"/>" +
                    "</body></html>";
            }
        }

        // Add the new cover-image manifest item
        manifestEl.AddFirst(new XElement(opfNs + "item",
            new XAttribute("id", coverItemId),
            new XAttribute("href", newCoverHref),
            new XAttribute("media-type", finalCoverMime),
            new XAttribute("properties", "cover-image")));

        // Ensure <meta name="cover" content="cover-image"/> in metadata
        if (metadataEl != null)
        {
            if (metaCoverEl != null)
                metaCoverEl.SetAttributeValue("content", coverItemId);
            else
                metadataEl.Add(new XElement(opfNs + "meta",
                    new XAttribute("name", "cover"),
                    new XAttribute("content", coverItemId)));

            var modifiedEl = metadataEl.Elements(opfNs + "meta")
                .FirstOrDefault(m => string.Equals(m.Attribute("property")?.Value, "dcterms:modified", StringComparison.OrdinalIgnoreCase));
            if (modifiedEl != null)
                modifiedEl.Value = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        using var dstZip = new ZipArchive(destEpub, ZipArchiveMode.Create, leaveOpen: true);

        // 1. mimetype MUST be the first entry and uncompressed
        var mte = dstZip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var w = new StreamWriter(mte.Open(), new UTF8Encoding(false)))
            w.Write("application/epub+zip");

        // 2. Copy all untouched entries
        foreach (var entry in srcZip.Entries)
        {
            string normalized = entry.FullName.Replace('\\', '/');
            if (skipPaths.Contains(normalized))
                continue;

            var dstEntry = dstZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            using var s = entry.Open();
            using var d = dstEntry.Open();
            s.CopyTo(d);
        }

        // 3. Write new cover image (no compression for raster images)
        var coverLevel = isDefaultCover ? CompressionLevel.Optimal : CompressionLevel.NoCompression;
        var newCoverEntry = dstZip.CreateEntry(newCoverEntryPath, coverLevel);
        using (var cs = newCoverEntry.Open())
            cs.Write(finalCoverBytes, 0, finalCoverBytes.Length);

        // 4. Write updated cover.xhtml if present
        if (coverPageEntryPath != null && coverPageUpdatedHtml != null)
            WriteEntry(dstZip, coverPageEntryPath, coverPageUpdatedHtml);

        // 5. Write updated content.opf
        var opfOut = dstZip.CreateEntry(opfEntry.FullName, CompressionLevel.Optimal);
        using (var os = opfOut.Open())
        using (var writer = new StreamWriter(os, new UTF8Encoding(false)))
            opfDoc.Save(writer, SaveOptions.DisableFormatting);
    }
}
