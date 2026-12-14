namespace Shuka.Core;

/// <summary>
/// Opt-in diagnostics for best-effort code paths that deliberately swallow exceptions
/// (adapter parse fallbacks, checkpoint cleanup). Swallowing is correct there — a failed
/// parse falls through to another strategy, a failed cleanup is harmless — but it also
/// means real adapter breakage is invisible in the field.
///
/// Attach <see cref="Sink"/> and set <see cref="Verbose"/> (or set the SHUKA_DEBUG
/// environment variable to "1") to route a one-line summary of each swallowed exception
/// to the app's log. Off by default, so normal runs pay nothing but a bool check.
/// </summary>
public static class ShukaDiagnostics
{
    /// <summary>Forward swallowed exceptions to <see cref="Sink"/>. Defaults to true when
    /// the SHUKA_DEBUG environment variable is "1".</summary>
    public static bool Verbose { get; set; } =
        Environment.GetEnvironmentVariable("SHUKA_DEBUG") == "1";

    /// <summary>Receives one "<c>context: ExceptionType: message</c>" line per swallowed
    /// exception, but only while <see cref="Verbose"/> is true.</summary>
    public static Action<string>? Sink { get; set; }

    /// <summary>Records a deliberately swallowed exception. No-op unless <see cref="Verbose"/>.</summary>
    public static void Swallowed(string context, Exception ex)
    {
        if (!Verbose) return;
        Sink?.Invoke($"[{context}] {ex.GetType().Name}: {ex.Message}");
    }
}
