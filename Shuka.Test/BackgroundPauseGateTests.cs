using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="BackgroundPauseGate"/>: the cooperative pause that stops a hidden-WebView
/// fetch (wtr-lab) from failing while the app is backgrounded, and resumes it automatically on
/// return. The wait is driven by an injected foreground probe so it is deterministic here.
/// </summary>
public class BackgroundPauseGateTests
{
    [Fact]
    public async Task AlreadyForeground_ReturnsImmediatelyWithoutPausing()
    {
        bool pauseChanged = false;

        await BackgroundPauseGate.WaitUntilForegroundAsync(
            () => true,
            _ => pauseChanged = true,
            CancellationToken.None,
            pollMs: 5);

        Assert.False(pauseChanged);
    }

    [Fact]
    public async Task BackgroundedThenForeground_PausesOnceThenResumes()
    {
        int foreground = 0; // 0 = background, 1 = foreground
        var states = new List<bool>();

        var wait = BackgroundPauseGate.WaitUntilForegroundAsync(
            () => Volatile.Read(ref foreground) == 1,
            paused => { lock (states) states.Add(paused); },
            CancellationToken.None,
            pollMs: 10);

        // Still backgrounded: the gate must not have completed.
        await Task.Delay(60);
        Assert.False(wait.IsCompleted);
        lock (states) Assert.Equal(new[] { true }, states);

        // Return to the foreground: the gate completes and clears the paused state.
        Volatile.Write(ref foreground, 1);
        await wait.WaitAsync(TimeSpan.FromSeconds(5));

        lock (states) Assert.Equal(new[] { true, false }, states);
    }

    [Fact]
    public async Task CancelledWhileBackgrounded_ThrowsAndClearsPausedState()
    {
        var states = new List<bool>();
        using var cts = new CancellationTokenSource();

        var wait = BackgroundPauseGate.WaitUntilForegroundAsync(
            () => false,
            paused => { lock (states) states.Add(paused); },
            cts.Token,
            pollMs: 10);

        await Task.Delay(60);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        lock (states) Assert.Equal(new[] { true, false }, states);
    }
}
