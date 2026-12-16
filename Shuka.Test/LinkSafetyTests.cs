using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="LinkSafety"/> — the scheme allow-list applied before a URL is rendered
/// as a terminal hyperlink (audit item S4: an attacker-influenced release URL must not be able
/// to inject a dangerous scheme into the link markup).
/// </summary>
public class LinkSafetyTests
{
    [Theory]
    [InlineData("https://github.com/seizue/Shuka/releases/tag/v1.1.18")]
    [InlineData("http://example.com/path?q=1#frag")]
    public void IsSafeLinkTarget_HttpOrHttps_IsTrue(string url)
    {
        Assert.True(LinkSafety.IsSafeLinkTarget(url));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ftp://example.com/file")]
    [InlineData("/relative/path")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsSafeLinkTarget_DangerousOrRelative_IsFalse(string? url)
    {
        Assert.False(LinkSafety.IsSafeLinkTarget(url));
    }

    // ── TruncateForDisplay ──────────────────────────────────────────────────

    [Fact]
    public void TruncateForDisplay_ShorterThanMax_Unchanged()
    {
        Assert.Equal("https://a.co", LinkSafety.TruncateForDisplay("https://a.co", 50));
    }

    [Fact]
    public void TruncateForDisplay_LongerThanMax_KeepsTailWithEllipsis()
    {
        // maxLength 6: "..." (3) + the last 3 characters.
        Assert.Equal("...789", LinkSafety.TruncateForDisplay("0123456789", 6));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(-1)]
    public void TruncateForDisplay_TinyMax_ReturnsUrlWithoutThrowing(int maxLength)
    {
        // B3: "url[^(maxLength - 3)..]" with a negative index used to throw
        // ArgumentOutOfRangeException; a limit too small for "...<content>" must be a no-op.
        const string url = "https://example.com/very/long/path";
        Assert.Equal(url, LinkSafety.TruncateForDisplay(url, maxLength));
    }

    [Fact]
    public void TruncateForDisplay_Null_ReturnsEmpty()
    {
        Assert.Equal("", LinkSafety.TruncateForDisplay(null, 10));
    }
}
