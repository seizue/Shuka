namespace Shuka.Core;

/// <summary>
/// Validates URLs before they are rendered as terminal hyperlinks. Only absolute http/https
/// URLs are accepted, so an attacker-influenced value (for example a release
/// <c>html_url</c> from the update check) cannot smuggle a dangerous scheme such as
/// <c>javascript:</c> or <c>file:</c> into the emitted link markup.
/// </summary>
public static class LinkSafety
{
    /// <summary>True when <paramref name="url"/> is an absolute http or https URL.</summary>
    public static bool IsSafeLinkTarget(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>
    /// Truncates a URL for display, prefixing an ellipsis when it is shortened. Safe for tiny
    /// limits: a <paramref name="maxLength"/> of 3 or less (too small to hold the ellipsis plus
    /// any content) returns the URL unchanged instead of throwing on a negative slice.
    /// </summary>
    public static string TruncateForDisplay(string? url, int maxLength)
    {
        url ??= "";
        if (maxLength <= 3 || url.Length <= maxLength) return url;
        return "..." + url[^(maxLength - 3)..];
    }
}
