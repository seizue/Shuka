namespace Shuka.Core;

/// <summary>
/// Shared HTTP response validation for fetched cover images.
/// </summary>
internal static class ImageResponseValidation
{
    /// <summary>
    /// Returns <see langword="true"/> when an HTTP <c>Content-Type</c> header represents an image
    /// payload rather than an HTML challenge or error document. Accepts <c>image/*</c> as well as
    /// generic binary stream types (<c>application/octet-stream</c> and <c>binary/octet-stream</c>,
    /// used by object-storage CDNs such as <c>static.danmei.com</c> for WebP covers) and absent
    /// headers.
    /// </summary>
    public static bool IsAcceptedImageMediaType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return true;

        int semi = contentType.IndexOf(';');
        string mediaType = (semi >= 0 ? contentType[..semi] : contentType).Trim();
        if (mediaType.Length == 0)
            return true;

        return mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mediaType, "binary/octet-stream", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns <see langword="true"/> when the payload is empty or begins with ASCII whitespace
    /// followed by <c>&lt;</c>, which indicates an HTML error or Cloudflare challenge page rather
    /// than binary image bytes.
    /// </summary>
    public static bool LooksLikeHtml(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return true;

        int i = 0;
        while (i < data.Length && i < 32 &&
               data[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            i++;
        }

        return i < data.Length && data[i] == (byte)'<';
    }
}
