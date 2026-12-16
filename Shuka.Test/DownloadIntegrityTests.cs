using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="DownloadIntegrity"/> — the SHA-256 verification applied to network
/// downloads (audit item S3: the local LLM GGUF must be verified before it is promoted into
/// place).
/// </summary>
public class DownloadIntegrityTests
{
    // SHA-256 of the ASCII string "abc".
    private const string AbcSha256 = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";

    private const string PinnedModelSha256 =
        "74A4DA8C9FDBCD15BD1F6D01D621410D31C6FC00986F5EB687824E7B93D7A9DB";

    [Fact]
    public async Task ComputeSha256Async_KnownContent_ReturnsUpperCaseHex()
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "abc");

            string hash = await DownloadIntegrity.ComputeSha256Async(path);

            Assert.Equal(AbcSha256, hash);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ComputeSha256Async_DifferentContent_ProducesDifferentHash()
    {
        string a = Path.GetTempFileName();
        string b = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(a, "abc");
            await File.WriteAllTextAsync(b, "abd");

            Assert.NotEqual(
                await DownloadIntegrity.ComputeSha256Async(a),
                await DownloadIntegrity.ComputeSha256Async(b));
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
        }
    }

    [Fact]
    public async Task MatchesSha256_TamperedContent_DoesNotMatchPinnedHash()
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "not the model payload");

            string actual = await DownloadIntegrity.ComputeSha256Async(path);

            Assert.False(DownloadIntegrity.MatchesSha256(actual, PinnedModelSha256));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MatchesSha256_SameHashDifferentCase_IsTrue()
    {
        Assert.True(DownloadIntegrity.MatchesSha256(
            PinnedModelSha256.ToLowerInvariant(), PinnedModelSha256));
    }

    [Fact]
    public void MatchesSha256_DifferentHash_IsFalse()
    {
        Assert.False(DownloadIntegrity.MatchesSha256(AbcSha256, PinnedModelSha256));
    }

    [Theory]
    [InlineData(null, PinnedModelSha256)]
    [InlineData(PinnedModelSha256, null)]
    [InlineData(null, null)]
    [InlineData("", PinnedModelSha256)]
    [InlineData(PinnedModelSha256, "")]
    public void MatchesSha256_MissingSide_NeverMatches(string? actual, string? expected)
    {
        Assert.False(DownloadIntegrity.MatchesSha256(actual, expected));
    }
}
