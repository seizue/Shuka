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
}
