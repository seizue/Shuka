using System.Text.RegularExpressions;

namespace Shuka.Android.Platform;

/// <summary>
/// The single User-Agent the app presents to novel sites, shared by every WebView (the
/// Cloudflare bypass and the in-app browser) and by the cookie-first HTTP fast path.
///
/// Why it is shared: Cloudflare binds a cf_clearance cookie to the exact User-Agent that
/// solved the challenge, so the WebView and the HTTP fast path must send byte-for-byte the
/// same string. A mismatch makes CF reject the clearance and re-issue a challenge on the next
/// navigation — the "verification appears again a minute later" symptom.
///
/// Why it is not hardcoded: one fixed "SM-G973F / Chrome 130" string sent by every install is
/// a static fingerprint CF is tuned to challenge. The running device's real WebView UA varies
/// per device and looks genuine, so we use it — cleaned of the embedded-webview markers
/// ("; wv)" and "Version/4.0 ") that Cloudflare treats as high risk, while keeping the real
/// device model, Android version and Chrome version.
/// </summary>
public static class AppUserAgent
{
    // Only used when the runtime UA can't be read (e.g. a non-Android build or an unexpected failure).
    private const string Fallback =
        "Mozilla/5.0 (Linux; Android 10; SM-G973F) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36";

    private static string? _cached;

    /// <summary>The User-Agent to send — identical across all WebViews and HTTP requests.</summary>
    public static string Value => _cached ??= Resolve();

    /// <summary>
    /// Chrome major version parsed from <see cref="Value"/>, so the sec-ch-ua client-hint
    /// headers stay consistent with the UA instead of contradicting it (a UA/CH version
    /// mismatch is itself a bot signal).
    /// </summary>
    public static string ChromeMajor
    {
        get
        {
            var m = Regex.Match(Value, @"Chrome/(\d+)");
            return m.Success ? m.Groups[1].Value : "130";
        }
    }

    private static string Resolve()
    {
#if ANDROID
        try
        {
            string? raw = global::Android.Webkit.WebSettings.GetDefaultUserAgent(
                global::Android.App.Application.Context);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string cleaned = raw.Replace("; wv)", ")").Replace("Version/4.0 ", string.Empty);
                if (!string.IsNullOrWhiteSpace(cleaned))
                    return cleaned;
            }
        }
        catch { }
#endif
        return Fallback;
    }
}
