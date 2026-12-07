namespace Shuka.Core;

/// <summary>
/// Platform-agnostic web page fetcher (Android: <see cref="HttpFetcher"/>; Windows: PlaywrightFetcher).
/// </summary>
public interface IBrowserFetcher
{
    Task<string> FetchAsync(string url, Action<string>? log = null,
        CancellationToken ct = default, bool forceBypass = false);
}
