namespace Shuka.Android.Services;

/// <summary>
/// Shared bounded LRU cache + Android bitmap downsampling + HTTP fetcher for novel covers,
/// plus image-to-clipboard download helper.
/// </summary>
public static class CoverImageCacheService
{
    private const int MaxCachedCovers = 150;
    private static readonly Dictionary<string, byte[]> _coverBytesCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> _coverCacheOrder = new();
    private static readonly object _coverImageLock = new();
    private static readonly SemaphoreSlim _coverHttpSemaphore = new(3, 3);

    private static readonly HttpClient _coverHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(15),
        DefaultRequestHeaders =
        {
            { "User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36" },
            { "Accept", "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8" }
        }
    };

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

            using var req = new HttpRequestMessage(HttpMethod.Get, coverUri);
            if (!string.IsNullOrWhiteSpace(referrerUrl))
            {
                try { req.Headers.Referrer = new Uri(referrerUrl); } catch { }
            }

            using var resp = await _coverHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (!resp.IsSuccessStatusCode) return null;

            var data = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
            return data != null && data.Length > 0 ? data : null;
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
    public static byte[] DownsampleBytes(byte[] rawBytes, int maxWidth = 260, int maxHeight = 380)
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
                return rawBytes;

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

            using var bmp = global::Android.Graphics.BitmapFactory.DecodeByteArray(rawBytes, 0, rawBytes.Length, options);
            if (bmp == null) return rawBytes;

            using var ms = new MemoryStream();
            bmp.Compress(global::Android.Graphics.Bitmap.CompressFormat.Jpeg!, 80, ms);
            return ms.ToArray();
        }
        catch
        {
            return rawBytes;
        }
    }
#else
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

                using var req = new HttpRequestMessage(HttpMethod.Get, coverUri);
                if (!string.IsNullOrWhiteSpace(referrerUrl))
                {
                    try { req.Headers.Referrer = new Uri(referrerUrl); } catch { }
                }

                using var resp = await _coverHttp.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    var data = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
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

            using var httpClient = new HttpClient();
            httpClient.Timeout = TimeSpan.FromSeconds(20);
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Linux; Android 10) AppleWebKit/537.36 Chrome/120 Mobile Safari/537.36");

            var bytes = await httpClient.GetByteArrayAsync(imageUrl);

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
