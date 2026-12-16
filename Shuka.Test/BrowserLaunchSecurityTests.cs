using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="BrowserLaunchSecurity"/> — the single source of truth for the Chromium
/// flags used by the Windows Playwright front end (audit items S1/S2: no sandbox disable, no
/// TLS-validation bypass).
/// </summary>
public class BrowserLaunchSecurityTests
{
    [Fact]
    public void DefaultArgs_ContainNoForbiddenFlag()
    {
        Assert.Null(BrowserLaunchSecurity.FindForbiddenArg(BrowserLaunchSecurity.DefaultArgs));
        Assert.True(BrowserLaunchSecurity.AreArgsSecure(BrowserLaunchSecurity.DefaultArgs));
    }

    [Theory]
    [InlineData("--no-sandbox")]
    [InlineData("--disable-setuid-sandbox")]
    [InlineData("--ignore-certificate-errors")]
    [InlineData("--allow-running-insecure-content")]
    [InlineData("--disable-web-security")]
    [InlineData("--disable-dev-shm-usage")]
    public void FindForbiddenArg_DetectsInsecureFlag(string flag)
    {
        var args = new[] { "--disable-blink-features=AutomationControlled", flag };

        Assert.Equal(flag, BrowserLaunchSecurity.FindForbiddenArg(args));
        Assert.False(BrowserLaunchSecurity.AreArgsSecure(args));
    }

    [Fact]
    public void FindForbiddenArg_IsCaseInsensitive()
    {
        // The offending argument is returned exactly as supplied.
        Assert.Equal("--NO-SANDBOX", BrowserLaunchSecurity.FindForbiddenArg(new[] { "--NO-SANDBOX" }));
    }

    [Fact]
    public void FindForbiddenArg_OnlySafeFlags_ReturnsNull()
    {
        Assert.Null(BrowserLaunchSecurity.FindForbiddenArg(
            new[] { "--disable-blink-features=AutomationControlled", "--lang=en-US" }));
    }

    [Fact]
    public void FindForbiddenArg_Null_ReturnsNull()
    {
        Assert.Null(BrowserLaunchSecurity.FindForbiddenArg(null));
    }

    [Fact]
    public void AreArgsSecure_Null_IsTrue()
    {
        Assert.True(BrowserLaunchSecurity.AreArgsSecure(null));
    }

    [Fact]
    public void IgnoreHttpsErrors_IsFalse()
    {
        Assert.False(BrowserLaunchSecurity.IgnoreHttpsErrors);
    }
}
