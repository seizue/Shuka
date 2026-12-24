namespace Shuka.Android.Services;

/// <summary>
/// Shared bounded LRU cache + Android bitmap downsampling + HTTP fetcher for novel covers,
/// plus image-to-clipboard download helper.
/// </summary>
public static class CoverImageCacheService
{
    private const int MaxCachedCovers = 150;
    private const int MaxCachedThumbnails = 200;
    public const int BrowseThumbMaxWidth = 180;
    public const int BrowseThumbMaxHeight = 260;

    private static readonly Dictionary<string, byte[]> _coverBytesCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> _coverCacheOrder = new();
    private static readonly object _coverImageLock = new();

    private static readonly Dictionary<string, (string Path, ImageSource Source)> _thumbnailFileCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> _thumbnailCacheOrder = new();
    private static readonly object _thumbnailLock = new();
    private static volatile bool _thumbDirEnsured;

    private static readonly SemaphoreSlim _coverHttpSemaphore = new(3, 3);

    private static readonly HttpClient _coverHttp = CreateCoverHttpClient();

    private static HttpClient CreateCoverHttpClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
#if ANDROID
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", Shuka.Android.Platform.AppUserAgent.Value);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "zh-TW,zh;q=0.9,zh-CN;q=0.8,en-US;q=0.7");
#else
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
#endif
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
            "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8");
        return client;
    }

    private static async Task<byte[]?> FetchImageBytesWithBypassAsync(
        Uri coverUri, string? referrerUrl, CancellationToken cancellationToken)
    {
        bool shouldTryBypass = false;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, coverUri);
            if (!string.IsNullOrWhiteSpace(referrerUrl))
            {
                try { req.Headers.Referrer = new Uri(referrerUrl); } catch { }
            }

#if ANDROID
            string? cookies = Shuka.Android.Platform.WebViewCloudflareBypass.GetCookiesForHost(
                coverUri.AbsoluteUri, referrerUrl);
            if (!string.IsNullOrEmpty(cookies))
                req.Headers.TryAddWithoutValidation("Cookie", cookies);

            string chromeMajor = Shuka.Android.Platform.AppUserAgent.ChromeMajor;
            req.Headers.TryAddWithoutValidation("sec-ch-ua",
                $"\"Chromium\";v=\"{chromeMajor}\", \"Google Chrome\";v=\"{chromeMajor}\", \"Not?A_Brand\";v=\"99\"");
            req.Headers.TryAddWithoutValidation("sec-ch-ua-mobile", "?1");
            req.Headers.TryAddWithoutValidation("sec-ch-ua-platform", "\"Android\"");
            req.Headers.TryAddWithoutValidation("sec-fetch-dest", "image");
            req.Headers.TryAddWithoutValidation("sec-fetch-mode", "no-cors");
#endif

            using var resp = await _coverHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                string? mediaType = resp.Content.Headers.ContentType?.MediaType;
                bool isValidMediaType = string.IsNullOrEmpty(mediaType) ||
                    mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);

                if (isValidMediaType)
                {
                    var data = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
                    if (data != null && data.Length > 0 && !LooksLikeHtml(data))
                        return data;
                }
                shouldTryBypass = true;
            }
            else if ((int)resp.StatusCode is 403 or 503)
            {
                shouldTryBypass = true;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            shouldTryBypass = true;
        }

#if ANDROID
        if (shouldTryBypass)
        {
            return await Shuka.Android.Platform.WebViewCloudflareBypass.FetchBinarySharedAsync(
                coverUri.AbsoluteUri, referrerUrl, cancellationToken);
        }
#endif
        return null;
    }

    private static bool LooksLikeHtml(byte[] data)
    {
        int i = 0;
        while (i < data.Length && i < 32 && (data[i] == ' ' || data[i] == '\t' || data[i] == '\r' || data[i] == '\n'))
            i++;
        return i < data.Length && data[i] == '<';
    }

    public static byte[]? GetCachedBytes(string? coverUrl)
    {
        if (string.IsNullOrWhiteSpace(coverUrl))
            return null;

        lock (_coverImageLock)
        {
            if (_coverBytesCache.TryGetValue(coverUrl, out var bytes))
            {
                _coverCacheOrder.Remove(coverUrl);
                _coverCacheOrder.AddLast(coverUrl);
                return bytes;
            }
            return null;
        }
    }

    public static ImageSource? GetCachedImage(string? coverUrl)
    {
        var bytes = GetCachedBytes(coverUrl);
        return bytes != null ? ImageSource.FromStream(() => new MemoryStream(bytes)) : null;
    }

    /// <summary>
    /// Fast O(1) memory lookup returning a file-backed <see cref="ImageSource"/> for a previously
    /// cached browse thumbnail so Android Glide caches the decoded Bitmap by file path across recycles.
    /// </summary>
    public static ImageSource? GetCachedThumbnailImage(string? coverUrl)
    {
        if (string.IsNullOrWhiteSpace(coverUrl))
            return null;

        lock (_thumbnailLock)
        {
            if (_thumbnailFileCache.TryGetValue(coverUrl, out var entry))
            {
                _thumbnailCacheOrder.Remove(coverUrl);
                _thumbnailCacheOrder.AddLast(coverUrl);
                return entry.Source;
            }
            return null;
        }
    }

    private static string? TryGetCachedThumbnailPath(string? coverUrl)
    {
        if (string.IsNullOrWhiteSpace(coverUrl))
            return null;

        lock (_thumbnailLock)
        {
            if (_thumbnailFileCache.TryGetValue(coverUrl, out var entry))
            {
                _thumbnailCacheOrder.Remove(coverUrl);
                _thumbnailCacheOrder.AddLast(coverUrl);
                return entry.Path;
            }
            return null;
        }
    }

    private static string GetThumbnailCacheFilePath(string coverUrl)
    {
        var hash = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(coverUrl));
        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        string dir = Path.Combine(FileSystem.CacheDirectory, "browse_covers");
        if (!_thumbDirEnsured)
        {
            Directory.CreateDirectory(dir);
            _thumbDirEnsured = true;
        }
        return Path.Combine(dir, $"{hex}_{BrowseThumbMaxWidth}x{BrowseThumbMaxHeight}.jpg");
    }

    private static ImageSource RegisterThumbnailPath(string coverUrl, string path)
    {
        string? evictedPath = null;
        ImageSource source;
        lock (_thumbnailLock)
        {
            if (_thumbnailFileCache.TryGetValue(coverUrl, out var existing))
            {
                _thumbnailCacheOrder.Remove(coverUrl);
                _thumbnailCacheOrder.AddLast(coverUrl);
                if (string.Equals(existing.Path, path, StringComparison.Ordinal))
                    return existing.Source;
                source = ImageSource.FromFile(path);
                _thumbnailFileCache[coverUrl] = (path, source);
                return source;
            }

            while (_thumbnailCacheOrder.Count >= MaxCachedThumbnails)
            {
                var oldest = _thumbnailCacheOrder.First?.Value;
                if (oldest == null) break;
                _thumbnailCacheOrder.RemoveFirst();
                if (_thumbnailFileCache.Remove(oldest, out var oldEntry) &&
                    !string.Equals(oldEntry.Path, path, StringComparison.Ordinal))
                    evictedPath = oldEntry.Path;
            }

            source = ImageSource.FromFile(path);
            _thumbnailCacheOrder.AddLast(coverUrl);
            _thumbnailFileCache[coverUrl] = (path, source);
        }

        if (evictedPath != null)
        {
            try { if (File.Exists(evictedPath)) File.Delete(evictedPath); } catch { }
        }

        return source;
    }

    /// <summary>
    /// Fetches and downsamples a browse cover thumbnail (non-HD) on a worker thread, persists it
    /// to a bounded cache file for Glide bitmap reuse, and returns the cached <see cref="ImageSource"/>.
    /// </summary>
    public static async Task<ImageSource?> GetOrFetchThumbnailImageAsync(
        string coverUrl,
        string? referrerUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(coverUrl) || !Uri.TryCreate(coverUrl, UriKind.Absolute, out var coverUri))
            return null;

        var memHit = GetCachedThumbnailImage(coverUrl);
        if (memHit != null)
            return memHit;

        bool acquired = false;
        try
        {
            await _coverHttpSemaphore.WaitAsync(cancellationToken);
            acquired = true;

            if (cancellationToken.IsCancellationRequested)
                return null;

            memHit = GetCachedThumbnailImage(coverUrl);
            if (memHit != null)
                return memHit;

            string targetPath = GetThumbnailCacheFilePath(coverUrl);
            if (File.Exists(targetPath))
                return RegisterThumbnailPath(coverUrl, targetPath);

            byte[]? rawBytes = GetCachedBytes(coverUrl);
            if (rawBytes == null)
            {
                rawBytes = await FetchImageBytesWithBypassAsync(coverUri, referrerUrl, cancellationToken);
            }

            if (rawBytes == null || rawBytes.Length == 0 || cancellationToken.IsCancellationRequested)
                return null;

            var thumbBytes = TryDownsampleRasterBytes(rawBytes, BrowseThumbMaxWidth, BrowseThumbMaxHeight);
            if (thumbBytes == null || thumbBytes.Length == 0 || cancellationToken.IsCancellationRequested)
                return null;

            string tmpPath = targetPath + ".tmp";
            File.WriteAllBytes(tmpPath, thumbBytes);
            File.Move(tmpPath, targetPath, overwrite: true);

            return RegisterThumbnailPath(coverUrl, targetPath);
        }
        finally
        {
            if (acquired)
                _coverHttpSemaphore.Release();
        }
    }

    /// <summary>
    /// Downloads raw image bytes using the shared HttpClient and concurrency semaphore.
    /// </summary>
    public static async Task<byte[]?> FetchBytesAsync(
        Uri coverUri,
        string? referrerUrl = null,
        CancellationToken cancellationToken = default)
    {
        bool acquired = false;
        try
        {
            await _coverHttpSemaphore.WaitAsync(cancellationToken);
            acquired = true;

            if (cancellationToken.IsCancellationRequested) return null;

            return await FetchImageBytesWithBypassAsync(coverUri, referrerUrl, cancellationToken);
        }
        finally
        {
            if (acquired)
                _coverHttpSemaphore.Release();
        }
    }

    public static void CacheBytes(string coverUrl, byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(coverUrl) || bytes == null || bytes.Length == 0)
            return;

        lock (_coverImageLock)
        {
            if (_coverBytesCache.ContainsKey(coverUrl))
            {
                _coverCacheOrder.Remove(coverUrl);
                _coverCacheOrder.AddLast(coverUrl);
                _coverBytesCache[coverUrl] = bytes;
                return;
            }

            while (_coverCacheOrder.Count >= MaxCachedCovers)
            {
                var oldest = _coverCacheOrder.First?.Value;
                if (oldest != null)
                {
                    _coverCacheOrder.RemoveFirst();
                    _coverBytesCache.Remove(oldest);
                }
                else break;
            }

            _coverCacheOrder.AddLast(coverUrl);
            _coverBytesCache[coverUrl] = bytes;
        }
    }

#if ANDROID
    public static byte[]? TryDownsampleRasterBytes(byte[] rawBytes, int maxWidth = 260, int maxHeight = 380)
    {
        try
        {
            var options = new global::Android.Graphics.BitmapFactory.Options
            {
                InJustDecodeBounds = true
            };
            global::Android.Graphics.BitmapFactory.DecodeByteArray(rawBytes, 0, rawBytes.Length, options);

            int origWidth = options.OutWidth;
            int origHeight = options.OutHeight;
            if (origWidth <= 0 || origHeight <= 0)
                return null;

            if (origWidth <= maxWidth && origHeight <= maxHeight)
                return rawBytes;

            int inSampleSize = 1;
            while ((origWidth / (inSampleSize * 2)) >= maxWidth &&
                   (origHeight / (inSampleSize * 2)) >= maxHeight)
            {
                inSampleSize *= 2;
            }

            options.InJustDecodeBounds = false;
            options.InSampleSize = inSampleSize;
            options.InPreferredConfig = global::Android.Graphics.Bitmap.Config.Rgb565;

            using var decoded = global::Android.Graphics.BitmapFactory.DecodeByteArray(rawBytes, 0, rawBytes.Length, options);
            if (decoded == null) return null;

            // Power-of-2 inSampleSize leaves e.g. 500x700 images untouched at 260x380 or 350x500;
            // explicitly scale down to maxWidth/maxHeight so grid cards never decode/upload HD covers.
            global::Android.Graphics.Bitmap? scaled = null;
            var outputBmp = decoded;
            if (decoded.Width > maxWidth || decoded.Height > maxHeight)
            {
                float ratio = Math.Min((float)maxWidth / decoded.Width, (float)maxHeight / decoded.Height);
                int dstW = Math.Max(1, (int)Math.Round(decoded.Width * ratio));
                int dstH = Math.Max(1, (int)Math.Round(decoded.Height * ratio));
                if (dstW < decoded.Width || dstH < decoded.Height)
                {
                    scaled = global::Android.Graphics.Bitmap.CreateScaledBitmap(decoded, dstW, dstH, true);
                    if (scaled != null)
                        outputBmp = scaled;
                }
            }

            try
            {
                using var ms = new MemoryStream();
                outputBmp.Compress(global::Android.Graphics.Bitmap.CompressFormat.Jpeg!, 78, ms);
                return ms.ToArray();
            }
            finally
            {
                scaled?.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    public static byte[] DownsampleBytes(byte[] rawBytes, int maxWidth = 260, int maxHeight = 380)
        => TryDownsampleRasterBytes(rawBytes, maxWidth, maxHeight) ?? rawBytes;
#else
    public static byte[]? TryDownsampleRasterBytes(byte[] rawBytes, int maxWidth = 260, int maxHeight = 380) => rawBytes;
    public static byte[] DownsampleBytes(byte[] rawBytes, int maxWidth = 260, int maxHeight = 380) => rawBytes;
#endif

    public static void LoadCoverAsync(
        Image targetImg,
        string? coverUrl,
        string? referrerUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(coverUrl) || !Uri.TryCreate(coverUrl, UriKind.Absolute, out var coverUri))
            return;

        var cached = GetCachedImage(coverUrl);
        if (cached != null)
        {
            targetImg.Source = cached;
            return;
        }

        _ = Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                await _coverHttpSemaphore.WaitAsync(cancellationToken);
                acquired = true;

                if (cancellationToken.IsCancellationRequested) return;

                var alreadyCached = GetCachedImage(coverUrl);
                if (alreadyCached != null)
                {
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (cancellationToken.IsCancellationRequested) return;
                        targetImg.Source = alreadyCached;
                        ((IView)targetImg).InvalidateMeasure();
                    });
                    return;
                }

                var data = await FetchImageBytesWithBypassAsync(coverUri, referrerUrl, cancellationToken);
                if (data != null && data.Length > 0)
                {
                    var downsampled = DownsampleBytes(data);
                    CacheBytes(coverUrl, downsampled);
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        if (cancellationToken.IsCancellationRequested) return;
                        targetImg.Source = ImageSource.FromStream(() => new MemoryStream(downsampled));
                        ((IView)targetImg).InvalidateMeasure();
                    });
                }
            }
            catch (OperationCanceledException) { /* navigation or reset cancelled */ }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CoverImageCacheService] Failed to load cover: {ex.Message}");
            }
            finally
            {
                if (acquired)
                    _coverHttpSemaphore.Release();
            }
        }, cancellationToken);
    }

    public static async Task CopyImageToClipboardAsync(
        string imageUrl,
        string cacheFilePrefix,
        Func<string, Task> showToastAsync)
    {
        try
        {
            await showToastAsync("Downloading image…");

            if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var imageUri))
                throw new InvalidOperationException("Invalid image URL.");

            var bytes = GetCachedBytes(imageUrl)
                ?? await FetchBytesAsync(imageUri, null, CancellationToken.None)
                ?? throw new InvalidOperationException("Image download returned no data.");

            string ext = ".jpg";
            var lowerUrl = imageUrl.ToLowerInvariant();
            if (lowerUrl.Contains(".png", StringComparison.Ordinal)) ext = ".png";
            else if (lowerUrl.Contains(".gif", StringComparison.Ordinal)) ext = ".gif";
            else if (lowerUrl.Contains(".webp", StringComparison.Ordinal)) ext = ".webp";

            var cachePath = Path.Combine(FileSystem.CacheDirectory, $"{cacheFilePrefix}{ext}");
            await File.WriteAllBytesAsync(cachePath, bytes);

#if ANDROID
            var ctx = global::Android.App.Application.Context;
            var file = new Java.IO.File(cachePath);
            var uri = global::AndroidX.Core.Content.FileProvider.GetUriForFile(
                ctx, "com.seizue.shuka.fileprovider", file);

            var clip = global::Android.Content.ClipData.NewUri(
                ctx.ContentResolver, "Copied Image", uri);
            var clipboard = (global::Android.Content.ClipboardManager)
                ctx.GetSystemService(global::Android.Content.Context.ClipboardService)!;
            clipboard.PrimaryClip = clip;
#endif
            await showToastAsync("Image copied!");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CoverImageCacheService] CopyImageToClipboardAsync: {ex.Message}");
            try
            {
                await Clipboard.Default.SetTextAsync(imageUrl);
                await showToastAsync("Copied image URL (download failed)");
            }
            catch { /* ignore */ }
        }
    }
}
