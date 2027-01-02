namespace Shuka.Core;

/// <summary>
/// Cooperative pause for work that cannot make progress while the app is in the background.
///
/// The motivating case is Android's hidden WebView: the OS throttles JavaScript and stops
/// rendering for a WebView whose window isn't visible, so wtr-lab.com's client-side
/// <c>?service=web</c> translation (and its Turnstile check) never completes while Shuka is
/// backgrounded. Rather than letting the fetch time out and fail — which turns the chapter into
/// a "could not be downloaded" placeholder — callers wait here until the app is visible again
/// and then continue, so the download resumes and finishes unattended.
///
/// The wait is expressed against an <c>isForeground</c> probe so this stays
/// platform-independent and unit-testable.
/// </summary>
public static class BackgroundPauseGate
{
    /// <summary>
    /// Returns immediately when <paramref name="isForeground"/> is already true; otherwise
    /// waits until it becomes true. While waiting, <paramref name="onPauseChanged"/> is
    /// invoked once with <c>true</c> and, once the app returns (or the wait is cancelled), once
    /// with <c>false</c>, so callers can reflect the paused state in a notification.
    /// </summary>
    /// <exception cref="OperationCanceledException">Thrown if <paramref name="ct"/> is cancelled.</exception>
    public static async Task WaitUntilForegroundAsync(
        Func<bool> isForeground,
        Action<bool>? onPauseChanged = null,
        CancellationToken ct = default,
        int pollMs = 500)
    {
        if (isForeground())
            return;

        bool paused = false;
        try
        {
            while (!isForeground())
            {
                ct.ThrowIfCancellationRequested();
                if (!paused)
                {
                    paused = true;
                    onPauseChanged?.Invoke(true);
                }
                await Task.Delay(pollMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            if (paused)
                onPauseChanged?.Invoke(false);
        }
    }
}
