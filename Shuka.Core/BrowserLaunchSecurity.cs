namespace Shuka.Core;

/// <summary>
/// Single source of truth for the Chromium launch switches used by the Windows Playwright
/// front end. Defining the allowed flags here (instead of inlining them at every launch site)
/// means a security-weakening switch such as <c>--no-sandbox</c> or
/// <c>--ignore-certificate-errors</c> can no longer be reintroduced unnoticed, and makes the
/// invariant unit-testable without a browser.
/// </summary>
public static class BrowserLaunchSecurity
{
    /// <summary>
    /// Switches that must never be passed to Chromium. They disable the renderer sandbox or
    /// turn off TLS certificate validation, exposing the user to drive-by attacks and
    /// man-in-the-middle content tampering.
    /// </summary>
    public static readonly IReadOnlyList<string> ForbiddenArgs =
    [
        "--no-sandbox",
        "--disable-setuid-sandbox",
        "--ignore-certificate-errors",
        "--allow-running-insecure-content",
        "--disable-web-security",
        "--disable-dev-shm-usage",
    ];

    /// <summary>Safe switches (anti-automation evasion only, no isolation impact).</summary>
    public static readonly IReadOnlyList<string> DefaultArgs =
    [
        "--disable-blink-features=AutomationControlled",
    ];

    /// <summary>TLS certificate errors must always be honored — never bypassed.</summary>
    public const bool IgnoreHttpsErrors = false;

    /// <summary>
    /// Returns the first forbidden switch found in <paramref name="args"/>, or <c>null</c> when
    /// none is present. Comparison is case-insensitive.
    /// </summary>
    public static string? FindForbiddenArg(IEnumerable<string>? args)
    {
        if (args is null) return null;

        var forbidden = new HashSet<string>(ForbiddenArgs, StringComparer.OrdinalIgnoreCase);
        foreach (string arg in args)
            if (forbidden.Contains(arg))
                return arg;

        return null;
    }

    /// <summary>True when <paramref name="args"/> contains no sandbox/TLS-weakening switch.</summary>
    public static bool AreArgsSecure(IEnumerable<string>? args) => FindForbiddenArg(args) is null;
}
