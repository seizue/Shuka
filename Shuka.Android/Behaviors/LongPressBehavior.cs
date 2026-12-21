namespace Shuka.Android.Behaviors;

/// <summary>
/// Handle returned by <see cref="LongPressExtensions.AttachLongPress"/> so tap gestures
/// on the same view can suppress their tap action when a long-press just fired.
/// </summary>
public sealed class LongPressHandle
{
    private bool _triggered;
    private Action? _cancel;

    internal void MarkTriggered() => _triggered = true;
    internal void Reset() => _triggered = false;
    internal void AttachCancel(Action cancel) => _cancel = cancel;

    /// <summary>Cancels any pending long-press timer.</summary>
    public void Cancel() => _cancel?.Invoke();

    /// <summary>
    /// Returns <see langword="true"/> once if a long-press occurred during the current touch,
    /// and resets the flag so subsequent taps behave normally.
    /// </summary>
    public bool ConsumeLongPress()
    {
        if (!_triggered) return false;
        _triggered = false;
        return true;
    }
}

/// <summary>
/// Reusable MAUI behavior and attachment helper for 600ms pointer long-press
/// with movement cancellation and Android light haptic feedback.
/// </summary>
public class LongPressBehavior : Behavior<View>
{
    public static readonly BindableProperty CommandProperty =
        BindableProperty.Create(nameof(Command), typeof(System.Windows.Input.ICommand), typeof(LongPressBehavior));

    public static readonly BindableProperty CommandParameterProperty =
        BindableProperty.Create(nameof(CommandParameter), typeof(object), typeof(LongPressBehavior));

    public static readonly BindableProperty DelayMsProperty =
        BindableProperty.Create(nameof(DelayMs), typeof(int), typeof(LongPressBehavior), 600);

    public static readonly BindableProperty MoveThresholdProperty =
        BindableProperty.Create(nameof(MoveThreshold), typeof(double), typeof(LongPressBehavior), 8.0);

    public static readonly BindableProperty EnableHapticProperty =
        BindableProperty.Create(nameof(EnableHaptic), typeof(bool), typeof(LongPressBehavior), true);

    public System.Windows.Input.ICommand? Command
    {
        get => (System.Windows.Input.ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public object? CommandParameter
    {
        get => GetValue(CommandParameterProperty);
        set => SetValue(CommandParameterProperty, value);
    }

    public int DelayMs
    {
        get => (int)GetValue(DelayMsProperty);
        set => SetValue(DelayMsProperty, value);
    }

    public double MoveThreshold
    {
        get => (double)GetValue(MoveThresholdProperty);
        set => SetValue(MoveThresholdProperty, value);
    }

    public bool EnableHaptic
    {
        get => (bool)GetValue(EnableHapticProperty);
        set => SetValue(EnableHapticProperty, value);
    }

    public event EventHandler? LongPressed;

    private PointerGestureRecognizer? _pointerGesture;
    private Action? _cancelPending;

    public LongPressHandle Handle { get; } = new();

    protected override void OnAttachedTo(View bindable)
    {
        base.OnAttachedTo(bindable);
        (_pointerGesture, _cancelPending) = BuildRecognizer(
            bindable,
            Handle,
            () => DelayMs,
            () => MoveThreshold,
            () => EnableHaptic,
            () =>
            {
                LongPressed?.Invoke(bindable, EventArgs.Empty);
                if (Command?.CanExecute(CommandParameter) == true)
                    Command.Execute(CommandParameter);
            });
        bindable.GestureRecognizers.Add(_pointerGesture);
    }

    protected override void OnDetachingFrom(View bindable)
    {
        _cancelPending?.Invoke();
        _cancelPending = null;
        if (_pointerGesture != null)
        {
            bindable.GestureRecognizers.Remove(_pointerGesture);
            _pointerGesture = null;
        }
        base.OnDetachingFrom(bindable);
    }

    internal static (PointerGestureRecognizer Recognizer, Action Cancel) BuildRecognizer(
        View target,
        LongPressHandle handle,
        Func<int> delayMs,
        Func<double> moveThreshold,
        Func<bool> enableHaptic,
        Action onTriggered)
    {
        CancellationTokenSource? lpCts = null;
        Point pressStartPoint = Point.Zero;
        var pointerGesture = new PointerGestureRecognizer();

        void CancelLongPress()
        {
            var cts = Interlocked.Exchange(ref lpCts, null);
            if (cts == null) return;
            try
            {
                if (!cts.IsCancellationRequested)
                    cts.Cancel();
                cts.Dispose();
            }
            catch { }
        }

        pointerGesture.PointerPressed += async (_, e) =>
        {
            try
            {
                CancelLongPress();
                handle.Reset();
                pressStartPoint = e.GetPosition(target) ?? Point.Zero;

                var cts = new CancellationTokenSource();
                lpCts = cts;

                try
                {
                    await Task.Delay(delayMs(), cts.Token);
                    if (Interlocked.CompareExchange(ref lpCts, null, cts) != cts)
                        return;

                    handle.MarkTriggered();

                    if (enableHaptic())
                        TriggerLightHaptic();

                    MainThread.BeginInvokeOnMainThread(onTriggered);
                }
                catch (OperationCanceledException) { }
                finally
                {
                    Interlocked.CompareExchange(ref lpCts, null, cts);
                    try { cts.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[LongPressBehavior] PointerPressed: {ex.Message}");
            }
        };

        pointerGesture.PointerMoved += (_, e) =>
        {
            double threshold = moveThreshold();
            if (threshold <= 0) return;

            var cur = e.GetPosition(target);
            if (cur.HasValue)
            {
                double dx = Math.Abs(cur.Value.X - pressStartPoint.X);
                double dy = Math.Abs(cur.Value.Y - pressStartPoint.Y);
                if (dx > threshold || dy > threshold)
                    CancelLongPress();
            }
            else
            {
                CancelLongPress();
            }
        };

        pointerGesture.PointerExited += (_, _) => CancelLongPress();
        pointerGesture.PointerReleased += (_, _) => CancelLongPress();

        return (pointerGesture, CancelLongPress);
    }

    /// <summary>
    /// Fires a short (50 ms) Android haptic pulse where supported.
    /// </summary>
    public static void TriggerLightHaptic()
    {
#if ANDROID
#pragma warning disable CA1416
        try
        {
            if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.S)
            {
                var vm = global::Android.App.Application.Context
                    .GetSystemService(global::Android.Content.Context.VibratorManagerService) as global::Android.OS.VibratorManager;
                var vib = vm?.DefaultVibrator;
                if (vib?.HasVibrator == true)
                    vib.Vibrate(global::Android.OS.VibrationEffect.CreateOneShot(50, global::Android.OS.VibrationEffect.DefaultAmplitude));
            }
            else if (global::Android.OS.Build.VERSION.SdkInt >= global::Android.OS.BuildVersionCodes.O)
            {
#pragma warning disable CA1422
                var vib = global::Android.App.Application.Context
                    .GetSystemService(global::Android.Content.Context.VibratorService) as global::Android.OS.Vibrator;
#pragma warning restore CA1422
                if (vib?.HasVibrator == true)
                    vib.Vibrate(global::Android.OS.VibrationEffect.CreateOneShot(50, global::Android.OS.VibrationEffect.DefaultAmplitude));
            }
        }
        catch { /* ignore */ }
#pragma warning restore CA1416
#endif
    }
}

public static class LongPressExtensions
{
    /// <summary>
    /// Attaches a pointer long-press recognizer (with movement cancellation and optional haptic feedback)
    /// to <paramref name="target"/> and returns a handle to suppress subsequent tap events when triggered.
    /// </summary>
    public static LongPressHandle AttachLongPress(
        this View target,
        Action onLongPress,
        int delayMs = 600,
        double moveThreshold = 8.0,
        bool vibrate = true)
    {
        var handle = new LongPressHandle();
        var (recognizer, cancel) = LongPressBehavior.BuildRecognizer(
            target,
            handle,
            () => delayMs,
            () => moveThreshold,
            () => vibrate,
            onLongPress);
        handle.AttachCancel(cancel);
        target.GestureRecognizers.Add(recognizer);
        return handle;
    }
}
