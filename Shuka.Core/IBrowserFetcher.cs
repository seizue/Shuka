namespace Shuka.Core;

/// <summary>
/// Platform-agnostic web page fetcher (Android: <see cref="HttpFetcher"/>; Windows: PlaywrightFetcher).
/// </summary>
public interface IBrowserFetcher
{
    Task<string> FetchAsync(string url, Action<string>? log = null,
        CancellationToken ct = default, bool forceBypass = false);
}

/// <summary>
/// Optional capability for fetchers that can send a raw POST body (for example a JSON API call).
/// Implemented by both platform fetchers; adapters whose chapter text is only reachable through a
/// JSON API (e.g. danmei.com) probe for it with <c>is IPostFetcher</c> so plain-HTTP test fakes
/// that only implement <see cref="IBrowserFetcher"/> keep compiling.
/// </summary>
public interface IPostFetcher
{
    /// <summary>
    /// Sends an HTTP POST with the given request <paramref name="body"/> and
    /// <paramref name="contentType"/> and returns the response body decoded as UTF-8.
    /// </summary>
    Task<string> FetchPostAsync(string url, string body, string contentType,
        Action<string>? log = null, CancellationToken ct = default);
}

/// <summary>
/// Optional capability for fetchers that can retrieve raw binary content through the same browser
/// session used for Cloudflare-protected pages. Some cover CDNs (e.g. image.xbanxia.cc) reject a
/// plain <see cref="System.Net.Http.HttpClient"/> with 403 even with the correct Referer, but
/// answer normally when the request shares the browser's Cloudflare clearance cookies — so the
/// cover must be fetched from inside the bypassed browser context.
/// Callers probe for it with <c>is IBinaryFetcher</c> so plain-HTTP test fakes that only
/// implement <see cref="IBrowserFetcher"/> keep compiling.
/// </summary>
public interface IBinaryFetcher
{
    /// <summary>
    /// Fetches <paramref name="url"/> and returns the raw response bytes, or <c>null</c> when the
    /// request fails or the content is not retrievable. <paramref name="referer"/> is sent as the
    /// Referer header when supplied (CDN hotlink checks).
    /// </summary>
    Task<byte[]?> FetchBinaryAsync(string url, string? referer = null,
        Action<string>? log = null, CancellationToken ct = default);
}
