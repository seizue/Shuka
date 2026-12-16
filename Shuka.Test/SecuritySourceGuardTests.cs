namespace Shuka.Test;

/// <summary>
/// Source-level regression guards for the Shuka.Windows security fixes (audit items S1–S5).
/// The Windows TUI drives a real Chromium browser and a live Spectre console, so its own
/// behaviour cannot be exercised from this test project. These tests instead assert that the
/// vulnerable patterns which were removed do not re-appear in the source, and that the hardened
/// <c>Shuka.Core</c> helpers are actually wired in.
/// </summary>
public class SecuritySourceGuardTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(RepoRoot, relativePath));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Shuka.slnx")))
            dir = dir.Parent;

        if (dir is null)
            throw new InvalidOperationException("Could not locate the repository root (Shuka.slnx).");

        return dir.FullName;
    }

    // ── S1 / S2: no sandbox disable, no TLS-validation bypass ────────────────

    [Theory]
    [InlineData("Shuka.Windows/PlaywrightFetcher.cs")]
    [InlineData("Shuka.Windows/PlaywrightTranslator.cs")]
    public void Playwright_layers_never_disable_sandbox_or_tls(string relativePath)
    {
        string src = Read(relativePath);

        Assert.DoesNotContain("--no-sandbox", src);
        Assert.DoesNotContain("--disable-setuid-sandbox", src);
        Assert.DoesNotContain("--ignore-certificate-errors", src);
        Assert.DoesNotContain("--disable-dev-shm-usage", src);
        Assert.DoesNotContain("IgnoreHTTPSErrors", src);

        // The hardened, allow-listed flags must be used instead of inline switches.
        Assert.Contains("BrowserLaunchSecurity.DefaultArgs", src);
    }

    // ── S3: model download is hash-verified before it is promoted ────────────

    [Fact]
    public void Local_model_download_verifies_hash_before_promoting()
    {
        string src = Read("Shuka.Windows/LocalLlamaTranslator.cs");

        Assert.Contains("DownloadIntegrity.ComputeSha256Async", src);

        int verify = src.IndexOf("DownloadIntegrity.MatchesSha256", StringComparison.Ordinal);
        int move   = src.IndexOf("File.Move(tmp, ModelPath)", StringComparison.Ordinal);

        Assert.True(verify >= 0, "DownloadIntegrity.MatchesSha256 must be used to verify the model.");
        Assert.True(move >= 0, "The verified model must be promoted with File.Move(tmp, ModelPath).");
        Assert.True(verify < move, "Hash verification must run before File.Move(tmp, ModelPath).");
    }

    // ── S4: update links go through the escaping / scheme-gating helper ──────

    [Fact]
    public void Update_links_are_rendered_through_the_safe_helper()
    {
        string tui          = Read("Shuka.Windows/Screens/TuiUi.cs");
        string settings     = Read("Shuka.Windows/Screens/SettingsScreens.cs");

        Assert.Contains("LinkSafety.IsSafeLinkTarget", tui);
        Assert.Contains("BuildHyperlink", settings);

        // The raw, attacker-influenced URL must not be interpolated straight into markup.
        Assert.DoesNotContain("[link={update.ReleasePageUrl}]", tui);
        Assert.DoesNotContain("[link={update.ReleasePageUrl}]", settings);
    }

    // ── S5: files are checked before being handed to the shell ───────────────

    [Fact]
    public void Tui_refuses_to_open_executables()
    {
        string src = Read("Shuka.Windows/Screens/TuiUi.cs");

        Assert.Contains("PathOpenSafety.IsSafeToOpen", src);
    }
}
