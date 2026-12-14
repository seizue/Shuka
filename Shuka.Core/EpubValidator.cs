using System.IO.Compression;
using System.Xml.Linq;

namespace Shuka.Core;

/// <summary>
/// Validates a generated EPUB after EpubBuilder writes it, so a corrupted
/// archive is caught at build time instead of when the user opens the file.
///
/// Checks performed:
///  - the file exists and is non-empty
///  - the ZIP opens (central directory / EOCD parse) and every entry's
///    compressed stream decompresses fully (CRC32 is verified by the reader)
///  - required EPUB structure entries are present
///    (mimetype, META-INF/container.xml, OEBPS/content.opf, OEBPS/toc.ncx, cover)
///  - mimetype content is "application/epub+zip"
///  - content.opf and toc.ncx are well-formed XML
///  - every manifest href resolves to an existing zip entry
///  - every spine itemref resolves to a manifest item
///  - every chapter document (chN.xhtml) is well-formed XML and non-empty
/// </summary>
public static class EpubValidator
{
    public sealed class Result
    {
        public bool IsValid => Errors.Count == 0;
        public List<string> Errors { get; } = new();
        public int EntriesChecked { get; set; }
        public int DocumentsChecked { get; set; }
    }

    /// <summary>
    /// Runs the full validation suite on the EPUB at <paramref name="path"/>.
    /// Never throws for a bad EPUB — failures are collected in the result.
    /// Only infrastructure errors (e.g. file locked by the OS) surface as a
    /// single error entry.
    /// </summary>
    public static Result Validate(string path)
    {
        var result = new Result();

        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists)
            {
                result.Errors.Add("EPUB file was not created.");
                return result;
            }
            if (fi.Length == 0)
            {
                result.Errors.Add("EPUB file is empty (0 bytes).");
                return result;
            }

            using var zip = ZipFile.Open(path, ZipArchiveMode.Read);
            if (zip.Entries.Count == 0)
            {
                result.Errors.Add("EPUB contains no entries — the ZIP is truncated or corrupt.");
                return result;
            }

            // Index entries by full name (case-insensitive, forward slashes)
            var entries = new Dictionary<string, ZipArchiveEntry>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var e in zip.Entries)
            {
                result.EntriesChecked++;
                if (!entries.TryAdd(e.FullName.Replace('\\', '/'), e))
                    result.Errors.Add($"Duplicate entry: {e.FullName}");
            }

            // Fully read every entry — the ZIP reader verifies each entry's
            // CRC32 as the stream is consumed, so any corrupted entry fails here.
            // Drain into Stream.Null: the bytes are discarded, so a large entry
            // (e.g. a 500MB EPUB) is never buffered in memory just to be checked.
            foreach (var e in zip.Entries)
            {
                try
                {
                    if (e.Length == 0 && string.IsNullOrEmpty(e.Name))
                        continue; // directory entry
                    using var s = e.Open();
                    s.CopyTo(Stream.Null);
                }
                catch (InvalidDataException ex)
                {
                    result.Errors.Add($"Entry '{e.FullName}' failed CRC/decompression check: {ex.Message}");
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"Entry '{e.FullName}' is unreadable: {ex.Message}");
                }
            }

            // ── Required structure ────────────────────────────────────────────
            string[] required =
            {
                "mimetype",
                "META-INF/container.xml",
                "OEBPS/content.opf",
                "OEBPS/toc.ncx",
                "OEBPS/cover.xhtml",
            };
            foreach (var req in required)
                if (!entries.ContainsKey(req))
                    result.Errors.Add($"Missing required entry: {req}");

            // mimetype content must be the EPUB media type
            if (entries.TryGetValue("mimetype", out var mimeEntry))
            {
                using var s = mimeEntry.Open();
                using var r = new StreamReader(s, System.Text.Encoding.ASCII);
                string mime = r.ReadToEnd().Trim();
                if (mime != "application/epub+zip")
                    result.Errors.Add($"mimetype entry is '{mime}', expected 'application/epub+zip'.");
            }

            // Cover: at least one cover image entry must exist when referenced
            if (!entries.Keys.Any(k =>
                    k.StartsWith("OEBPS/cover.", StringComparison.OrdinalIgnoreCase) &&
                    (k.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                     k.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                     k.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                     k.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                     k.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                     k.EndsWith(".avif", StringComparison.OrdinalIgnoreCase) ||
                     k.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))))
            {
                result.Errors.Add("Missing cover image entry (OEBPS/cover.*).");
            }

            // ── content.opf: well-formed XML + manifest/spine cross-checks ───
            XDocument? opf = null;
            if (entries.TryGetValue("OEBPS/content.opf", out var opfEntry))
            {
                try
                {
                    using var s = opfEntry.Open();
                    opf = XDocument.Load(s, LoadOptions.None);
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"content.opf is not well-formed XML: {ex.Message}");
                }
            }

            if (opf != null)
            {
                XNamespace opfNs = "http://www.idpf.org/2007/opf";
                var manifestItems = opf.Root?.Element(opfNs + "manifest")?.Elements(opfNs + "item")
                    .ToList() ?? new List<XElement>();
                var spineRefs = opf.Root?.Element(opfNs + "spine")?.Elements(opfNs + "itemref")
                    .ToList() ?? new List<XElement>();

                if (manifestItems.Count == 0)
                    result.Errors.Add("content.opf manifest is empty.");

                // manifest href → zip entry
                var manifestIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in manifestItems)
                {
                    string? id = (string?)item.Attribute("id");
                    string? href = (string?)item.Attribute("href");
                    if (id == null || href == null) continue;
                    manifestIds.Add(id);

                    string entryName = $"OEBPS/{href}";
                    if (!entries.ContainsKey(entryName))
                        result.Errors.Add($"Manifest item '{id}' references missing file '{entryName}'.");
                }

                // spine idref → manifest item
                foreach (var itemref in spineRefs)
                {
                    string? idref = (string?)itemref.Attribute("idref");
                    if (idref == null) continue;
                    if (!manifestIds.Contains(idref))
                        result.Errors.Add($"Spine itemref '{idref}' has no matching manifest item.");
                }

                if (spineRefs.Count == 0)
                    result.Errors.Add("content.opf spine is empty — the EPUB has no reading order.");
            }

            // ── toc.ncx: well-formed XML ─────────────────────────────────────
            if (entries.TryGetValue("OEBPS/toc.ncx", out var ncxEntry))
            {
                try
                {
                    using var s = ncxEntry.Open();
                    XDocument.Load(s, LoadOptions.None);
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"toc.ncx is not well-formed XML: {ex.Message}");
                }
            }

            // ── chapter documents: well-formed + non-empty ──────────────────
            foreach (var kv in entries)
            {
                if (!kv.Key.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase) &&
                    !kv.Key.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    continue;

                result.DocumentsChecked++;
                try
                {
                    using var s = kv.Value.Open();
                    var doc = XDocument.Load(s, LoadOptions.None);
                    if (doc.Root == null)
                        result.Errors.Add($"Document '{kv.Key}' has no root element.");
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"Document '{kv.Key}' is not well-formed XML: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            // ZipFile.Open or entry enumeration failed — the archive is unusable
            result.Errors.Add($"EPUB archive could not be opened: {ex.Message}");
        }

        return result;
    }
}
