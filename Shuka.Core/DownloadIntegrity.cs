using System.Security.Cryptography;

namespace Shuka.Core;

/// <summary>
/// Integrity verification for files fetched from the network (e.g. the local LLM GGUF model).
/// A download must be checked against a pinned SHA-256 before it is promoted into place so a
/// corrupted or tampered payload (for example via a MITM'd response) is never loaded by the
/// native runtime.
/// </summary>
public static class DownloadIntegrity
{
    /// <summary>Computes the upper-case hex SHA-256 digest of a file.</summary>
    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// Compares two hex-encoded SHA-256 digests. Returns <c>false</c> when either side is
    /// missing, so an absent expected hash never counts as a match.
    /// </summary>
    public static bool MatchesSha256(string? actualHex, string? expectedHex) =>
        !string.IsNullOrEmpty(actualHex) &&
        !string.IsNullOrEmpty(expectedHex) &&
        string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase);
}
