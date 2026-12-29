using System.IO.Compression;
using System.Net;
using System.Xml.Linq;
using Shuka.Core.Adapters;

namespace Shuka.Core;

public sealed record EpubBasicMetadata(string Title, string Author, bool Translate);

public sealed record CoverPayload(byte[] Bytes, string Mime);

public sealed record CoverFetchResult(bool Succeeded, CoverPayload? Payload, string? ErrorMessage = null);

public sealed record CoverRebuildResult(
    bool Succeeded,
    string? ErrorMessage = null,
    IReadOnlyList<string>? ValidationErrors = null);

/// <summary>
/// Platform-agnostic pipeline for reading basic EPUB metadata, validating and downloading cover
/// images, and rewriting an EPUB's cover with integrity validation before promoting the result.
/// Platform hosts (Android, Windows) supply their own UI, pickers, storage streams (e.g. SAF),
/// and optional HTTP fetcher (e.g. WebView/Cloudflare-cookie-aware fetcher on Android).
/// </summary>
public static class CoverRebuildService
{
    public delegate Task<byte[]?> CoverBytesFetcher(Uri uri, string? referer, CancellationToken ct);

    private static readonly HttpClient _defaultHttp = CreateDefaultHttpClient();

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
            "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
        return client;
    }

    /// <summary>
    /// Reads <c>dc:title</c>, <c>dc:creator</c>, and <c>dc:language</c> from an EPUB stream,
    /// falling back to <paramref name="fallbackTitle"/> / <c>"Unknown"</c> / <c>true</c>.
    /// </summary>
    public static EpubBasicMetadata ReadMetadata(Stream epubStream, string fallbackTitle = "Untitled")
    {
        string title = string.IsNullOrWhiteSpace(fallbackTitle) ? "Untitled" : fallbackTitle;
        string author = "Unknown";
        bool translate = true;

        try
        {
            using var zip = new ZipArchive(epubStream, ZipArchiveMode.Read, leaveOpen: true);
            string opfPath = "OEBPS/content.opf";

            var container = zip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "META-INF/container.xml", StringComparison.OrdinalIgnoreCase));
            if (container != null)
            {
                using var cs = container.Open();
                var cDoc = XDocument.Load(cs);
                string? fp = cDoc.Descendants()
                    .FirstOrDefault(el => el.Name.LocalName == "rootfile")
                    ?.Attribute("full-path")?.Value;
                if (!string.IsNullOrWhiteSpace(fp))
                    opfPath = fp.Replace('\\', '/');
            }

            var opfEntry = zip.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName.Replace('\\', '/'), opfPath, StringComparison.OrdinalIgnoreCase));
            if (opfEntry != null)
            {
                using var os = opfEntry.Open();
                var opfDoc = XDocument.Load(os);
                var metadata = opfDoc.Descendants().FirstOrDefault(el => el.Name.LocalName == "metadata");
                if (metadata != null)
                {
                    string? dcTitle = metadata.Elements().FirstOrDefault(el => el.Name.LocalName == "title")?.Value?.Trim();
                    string? dcAuthor = metadata.Elements().FirstOrDefault(el => el.Name.LocalName == "creator")?.Value?.Trim();
                    string? dcLang = metadata.Elements().FirstOrDefault(el => el.Name.LocalName == "language")?.Value?.Trim();

                    if (!string.IsNullOrWhiteSpace(dcTitle)) title = dcTitle;
                    if (!string.IsNullOrWhiteSpace(dcAuthor)) author = dcAuthor;
                    if (!string.IsNullOrWhiteSpace(dcLang) && dcLang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                        translate = false;
                }
            }
        }
        catch { /* fall back to defaults */ }

        return new EpubBasicMetadata(title, author, translate);
    }

    public static EpubBasicMetadata ReadMetadataFromFile(string epubPath)
    {
        string fallback = Path.GetFileNameWithoutExtension(epubPath);
        try
        {
            using var fs = File.OpenRead(epubPath);
            return ReadMetadata(fs, fallback);
        }
        catch
        {
            return new EpubBasicMetadata(string.IsNullOrWhiteSpace(fallback) ? "Untitled" : fallback, "Unknown", true);
        }
    }

    /// <summary>
    /// Validates a cover URL, downloads its bytes (using <paramref name="customFetcher"/> when
    /// provided), verifies it is an actual image payload, and detects its real MIME type.
    /// </summary>
    public static async Task<CoverFetchResult> FetchCoverFromUrlAsync(
        string rawUrl,
        CoverBytesFetcher? customFetcher = null,
        CancellationToken ct = default)
    {
        string trimmed = rawUrl?.Trim() ?? "";
        if (!LinkSafety.IsSafeLinkTarget(trimmed) || !Uri.TryCreate(trimmed, UriKind.Absolute, out var coverUri))
            return new CoverFetchResult(false, null, "Please enter a valid http:// or https:// image URL.");

        string fetchUrl = NoveldexAdapter.NormalizeCoverUrl(trimmed) ?? trimmed;
        if (!Uri.TryCreate(fetchUrl, UriKind.Absolute, out var fetchUri))
            fetchUri = coverUri;

        string referer = NoveldexAdapter.GetCoverReferer(fetchUrl)
            ?? $"{fetchUri.Scheme}://{fetchUri.Host}/";

        try
        {
            byte[]? bytes;
            string? contentType = null;

            if (customFetcher != null)
            {
                bytes = await customFetcher(fetchUri, referer, ct);
            }
            else
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, fetchUri);
                try { req.Headers.Referrer = new Uri(referer); } catch { }

                using var resp = await _defaultHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                if (!resp.IsSuccessStatusCode)
                    return new CoverFetchResult(false, null,
                        $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase ?? ""}".Trim());

                contentType = resp.Content.Headers.ContentType?.MediaType;
                if (!ImageResponseValidation.IsAcceptedImageMediaType(contentType))
                    return new CoverFetchResult(false, null,
                        $"URL did not return an image (Content-Type: {contentType ?? "unknown"}).");

                bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            }

            if (bytes == null || bytes.Length == 0 || ImageResponseValidation.LooksLikeHtml(bytes))
                return new CoverFetchResult(false, null,
                    "Could not download a valid image from that URL.");

            var (mime, _) = EpubBuilder.DetectImageFormat(bytes, contentType);
            return new CoverFetchResult(true, new CoverPayload(bytes, mime));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CoverFetchResult(false, null, ex.Message);
        }
    }

    /// <summary>
    /// Rewrites the EPUB cover from <paramref name="sourceEpub"/> into a temporary file, validates
    /// the rebuilt archive with <see cref="EpubValidator.Validate"/>, and calls
    /// <paramref name="commitAsync"/> with the verified temp file path only if validation succeeds.
    /// Always cleans up the temporary file afterward.
    /// </summary>
    public static async Task<CoverRebuildResult> RebuildValidatedAsync(
        Stream sourceEpub,
        byte[]? coverBytes,
        string? coverMime,
        string title,
        string author,
        bool translate,
        Func<string, Task> commitAsync,
        string? tempDirectory = null,
        bool disposeSourceBeforeCommit = false,
        CancellationToken ct = default)
    {
        string tempDir = string.IsNullOrWhiteSpace(tempDirectory) ? Path.GetTempPath() : tempDirectory;
        Directory.CreateDirectory(tempDir);
        string tempPath = Path.Combine(tempDir, $"cover_rebuild_{Guid.NewGuid():N}.epub");

        try
        {
            ct.ThrowIfCancellationRequested();

            using (var dst = File.Create(tempPath))
            {
                EpubBuilder.ReplaceCover(sourceEpub, dst, coverBytes, coverMime, title, author, translate);
            }

            if (disposeSourceBeforeCommit)
                await sourceEpub.DisposeAsync();

            ct.ThrowIfCancellationRequested();

            var validation = EpubValidator.Validate(tempPath);
            if (!validation.IsValid)
            {
                return new CoverRebuildResult(
                    Succeeded: false,
                    ErrorMessage: "Validation failed; original EPUB was left untouched.",
                    ValidationErrors: validation.Errors);
            }

            await commitAsync(tempPath);
            return new CoverRebuildResult(Succeeded: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CoverRebuildResult(Succeeded: false, ErrorMessage: ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    /// <summary>
    /// Rebuilds the cover of an EPUB file on disk, validating the rewritten archive before
    /// replacing the original file (attempts same-directory atomic move first, falling back to
    /// overwrite copy if needed).
    /// </summary>
    public static async Task<CoverRebuildResult> RebuildFileInPlaceAsync(
        string epubPath,
        byte[]? coverBytes,
        string? coverMime,
        string title,
        string author,
        bool translate,
        string? tempDirectory = null,
        CancellationToken ct = default)
    {
        string? dir = Path.GetDirectoryName(epubPath);
        string workDir = !string.IsNullOrWhiteSpace(tempDirectory)
            ? tempDirectory
            : (!string.IsNullOrWhiteSpace(dir) ? dir : Path.GetTempPath());

        using var src = File.OpenRead(epubPath);
        return await RebuildValidatedAsync(
            src,
            coverBytes,
            coverMime,
            title,
            author,
            translate,
            commitAsync: tempPath =>
            {
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    string siblingTmp = Path.Combine(dir, $".{Path.GetFileName(epubPath)}.{Guid.NewGuid():N}.tmp");
                    try
                    {
                        if (string.Equals(Path.GetFullPath(Path.GetDirectoryName(tempPath) ?? ""),
                                          Path.GetFullPath(dir),
                                          StringComparison.OrdinalIgnoreCase))
                        {
                            File.Move(tempPath, epubPath, overwrite: true);
                            return Task.CompletedTask;
                        }

                        File.Copy(tempPath, siblingTmp, overwrite: true);
                        File.Move(siblingTmp, epubPath, overwrite: true);
                        return Task.CompletedTask;
                    }
                    catch
                    {
                        try { if (File.Exists(siblingTmp)) File.Delete(siblingTmp); } catch { }
                    }
                }

                File.Copy(tempPath, epubPath, overwrite: true);
                return Task.CompletedTask;
            },
            tempDirectory: workDir,
            disposeSourceBeforeCommit: true,
            ct: ct);
    }
}
