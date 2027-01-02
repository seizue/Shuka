using System.Runtime.CompilerServices;

namespace Shuka.Android.Behaviors;

/// <summary>
/// Fades the page content in when switching tabs.
/// The tab bar and header are NOT animated — only the content view fades.
///
/// Shell only ever attaches the incoming page, so the page fades in over the page background.
///
/// Usage in OnAppearing:
///
///   protected override async void OnAppearing()
///   {
///       base.OnAppearing();
///       TabTransition.Prepare(BodyGrid, myTabIndex: N);
///       await TabTransition.FadeInAsync(BodyGrid);
///   }
///
/// Pass the specific content view (e.g. BodyGrid, BodyScrollView) — not the page itself.
/// </summary>
public static class TabTransition
{
    /// <summary>Shared transition duration so every tab switch keeps the same cadence.</summary>
    public const uint SlideDurationMs = 140;

    private sealed class TransitionState
    {
        public int Generation;
        public bool ShouldAnimate;
        public TaskCompletionSource? ActiveTcs;
        public Action? CancelPendingStart;
    }

    private static readonly ConditionalWeakTable<View, TransitionState> _states = new();

    private static int _targetIndex = 0;
    private static bool _hasPendingSlide = false;
    private static int _activeAnimations = 0;

    /// <summary>True while any tab fade-in transition is currently running.</summary>
    public static bool IsAnimating => Volatile.Read(ref _activeAnimations) > 0;

    /// <summary>Waits until any active tab fade-in completes (or up to <paramref name="maxWaitMs"/>).</summary>
    public static async Task WaitForIdleAsync(int maxWaitMs = 450)
    {
        if (!IsAnimating)
            return;

        int elapsed = 0;
        while (IsAnimating && elapsed < maxWaitMs)
        {
            await Task.Delay(16);
            elapsed += 16;
        }
    }

    /// <summary>
    /// Resets static transition tracking back to tab 0 (Home).
    /// </summary>
    public static void Reset()
    {
        _targetIndex = 0;
        _hasPendingSlide = false;
    }

    /// <summary>
    /// Updates the target index of the tab transition and marks a tab switch as pending.
    /// Used to filter out intermediate tabs and avoid re-animating when popping a subpage.
    /// </summary>
    public static void SetTargetIndex(int index)
    {
        _targetIndex = index;
        _hasPendingSlide = true;
    }

    /// <summary>
    /// Hides the outgoing tab's content view when navigating away to another tab so
    /// returning to it later never flashes opaque before <see cref="Prepare"/> runs.
    /// Leaves the view untouched when pushing a subpage or backgrounding the app.
    /// </summary>
    public static void PrepareForTabLeave(int myTabIndex, View contentView)
    {
        if (!_hasPendingSlide || _targetIndex == myTabIndex)
            return;

        var state = _states.GetOrCreateValue(contentView);
        state.Generation++;
        state.ShouldAnimate = false;
        state.ActiveTcs?.TrySetResult();
        state.ActiveTcs = null;
        CancelPlatformAnimator(contentView, state);
        contentView.CancelAnimations();
        contentView.Opacity = 0;
    }

    private static void CancelPlatformAnimator(View contentView, TransitionState? state = null)
    {
        if (state != null)
        {
            var cancelPending = state.CancelPendingStart;
            state.CancelPendingStart = null;
            try { cancelPending?.Invoke(); } catch { }
        }
#if ANDROID
        if (contentView.Handler?.PlatformView is global::Android.Views.View pv)
        {
            try { pv.Animate()?.SetListener(null)?.Cancel(); } catch { }
        }
#endif
    }

    /// <summary>
    /// Call synchronously at the top of OnAppearing (no await).
    /// Applies the initial (transparent) state synchronously on the UI thread to prevent any
    /// momentary split-second flashing.
    /// </summary>
    public static void Prepare(View contentView, int myTabIndex)
    {
        var state = _states.GetOrCreateValue(contentView);
        state.Generation++;
        state.ActiveTcs?.TrySetResult();
        state.ActiveTcs = null;
        CancelPlatformAnimator(contentView, state);
        contentView.CancelAnimations();

        // If Shell's actual visible CurrentPage is already this tab, never leave it hidden
        // even if static _targetIndex fell out of sync (e.g. process reuse / non-shell nav).
        var currentPageName = Shell.Current?.CurrentPage?.GetType().Name;
        int currentRouteIndex = currentPageName != null
            ? Array.IndexOf(AppShell.TabRoutes, currentPageName)
            : -1;
        if (currentRouteIndex >= 0 && currentRouteIndex == myTabIndex && _targetIndex != myTabIndex)
        {
            _targetIndex = myTabIndex;
        }

        // If myTabIndex is not the target index, we shouldn't animate it at all.
        // It is an intermediate tab being loaded sequentially by the renderer under the hood.
        if (myTabIndex != _targetIndex)
        {
            state.ShouldAnimate = false;
            contentView.Opacity = 0;
            contentView.TranslationX = 0;
            contentView.Scale = 1.0;
            return;
        }

        int from = AppShell.LastTabIndex;
        int to   = myTabIndex;
        bool shouldSlide = _hasPendingSlide && from != to;
        _hasPendingSlide = false;

        if (!shouldSlide)
        {
            state.ShouldAnimate = false;
            contentView.Opacity = 1.0;
            contentView.TranslationX = 0;
            contentView.Scale = 1.0;
            return;
        }

        state.ShouldAnimate = true;

        // Apply the starting state synchronously to prevent layout flashing: hidden, then faded up.
        contentView.Opacity      = 0;
        contentView.TranslationX = 0;
        contentView.Scale        = 1.0;
    }

    /// <summary>
    /// Fades the view into place from transparent to opaque over <see cref="SlideDurationMs"/>.
    /// </summary>
    public static async Task FadeInAsync(View contentView)
    {
        if (!_states.TryGetValue(contentView, out var state) || !state.ShouldAnimate)
            return;

        int gen = state.Generation;
        state.ShouldAnimate = false;

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        state.ActiveTcs = tcs;

        Interlocked.Increment(ref _activeAnimations);
        try
        {
#if ANDROID
            if (contentView.Handler?.PlatformView is global::Android.Views.View pv)
            {
                void StartNativeFade()
                {
                    state.CancelPendingStart = null;
                    if (state.Generation != gen)
                    {
                        tcs.TrySetResult();
                        return;
                    }

                    try
                    {
                        pv.Animate()?.SetListener(null)?.Cancel();
                        pv.Alpha = 0f;

                        var anim = pv.Animate();
                        if (anim == null)
                        {
                            tcs.TrySetResult();
                            return;
                        }

                        anim.Alpha(1f)
                            .SetDuration(SlideDurationMs)
                            .SetInterpolator(new global::Android.Views.Animations.DecelerateInterpolator(1.5f))
                            .WithLayer()
                            .WithEndAction(new Java.Lang.Runnable(() =>
                            {
                                if (state.Generation == gen)
                                {
                                    contentView.Opacity = 1.0;
                                    contentView.TranslationX = 0;
                                    contentView.Scale = 1.0;
                                }
                                tcs.TrySetResult();
                            }))
                            .Start();
                    }
                    catch
                    {
                        tcs.TrySetResult();
                    }
                }

                // Wait until the Android view is attached and has completed its initial
                // Measure/Layout pass before starting the animator clock. Starting via Post()
                // before layout on a first tab visit causes the duration to expire while the
                // UI thread inflates/measures the page, producing a visible snap/bump.
                ScheduleSlideAfterLayout(pv, state, gen, StartNativeFade);

                // Safety net in case the view is detached before WithEndAction fires.
                var completed = await Task.WhenAny(tcs.Task, Task.Delay((int)SlideDurationMs + 450));
                if (completed != tcs.Task)
                    tcs.TrySetResult();
                return;
            }
#endif
            await Task.Yield();
            if (state.Generation != gen)
                return;

            contentView.CancelAnimations();
            contentView.Opacity = 0;

            await contentView.FadeToAsync(1.0, SlideDurationMs, Easing.CubicOut);
        }
        finally
        {
            Interlocked.Decrement(ref _activeAnimations);

            var cancelPending = state.CancelPendingStart;
            state.CancelPendingStart = null;
            try { cancelPending?.Invoke(); } catch { }

            if (ReferenceEquals(state.ActiveTcs, tcs))
                state.ActiveTcs = null;

            // Only snap to the final resting state if no newer transition has superseded this one.
            if (state.Generation == gen)
            {
                contentView.Opacity = 1.0;
                contentView.TranslationX = 0;
                contentView.Scale = 1.0;
            }
        }
    }

#if ANDROID
    private static void ScheduleSlideAfterLayout(
        global::Android.Views.View pv,
        TransitionState state,
        int gen,
        Action startSlide)
    {
        if (pv.IsAttachedToWindow && pv.Width > 0 && pv.Height > 0 && !pv.IsLayoutRequested)
        {
            pv.PostOnAnimation(new Java.Lang.Runnable(startSlide));
            return;
        }

        void HookPreDraw()
        {
            if (state.Generation != gen)
                return;

            var vto = pv.ViewTreeObserver;
            if (vto is not { IsAlive: true })
            {
                pv.PostOnAnimation(new Java.Lang.Runnable(startSlide));
                return;
            }

            OneShotPreDrawListener? listener = null;
            listener = new OneShotPreDrawListener(pv, () =>
            {
                if (state.Generation != gen)
                    return false;
                if (pv.Width <= 0 || pv.Height <= 0)
                    return false;

                startSlide();
                return true;
            });

            state.CancelPendingStart = () =>
            {
                try
                {
                    if (pv.ViewTreeObserver is { IsAlive: true } curVto)
                        curVto.RemoveOnPreDrawListener(listener);
                }
                catch { }
            };

            vto.AddOnPreDrawListener(listener);
            pv.Invalidate();
        }

        if (pv.IsAttachedToWindow)
        {
            HookPreDraw();
            return;
        }

        OneShotAttachListener? attachListener = null;
        attachListener = new OneShotAttachListener(() =>
        {
            pv.RemoveOnAttachStateChangeListener(attachListener);
            state.CancelPendingStart = null;
            HookPreDraw();
        });

        state.CancelPendingStart = () =>
        {
            try { pv.RemoveOnAttachStateChangeListener(attachListener); } catch { }
        };

        pv.AddOnAttachStateChangeListener(attachListener);
    }

    private sealed class OneShotPreDrawListener : Java.Lang.Object, global::Android.Views.ViewTreeObserver.IOnPreDrawListener
    {
        private readonly global::Android.Views.View _pv;
        private readonly Func<bool> _onReady;
        private bool _fired;

        public OneShotPreDrawListener(global::Android.Views.View pv, Func<bool> onReady)
        {
            _pv = pv;
            _onReady = onReady;
        }

        public bool OnPreDraw()
        {
            if (_fired) return true;
            if (_onReady())
            {
                _fired = true;
                try
                {
                    if (_pv.ViewTreeObserver is { IsAlive: true } vto)
                        vto.RemoveOnPreDrawListener(this);
                }
                catch { }
            }
            return true;
        }
    }

    private sealed class OneShotAttachListener : Java.Lang.Object, global::Android.Views.View.IOnAttachStateChangeListener
    {
        private readonly Action _onAttached;

        public OneShotAttachListener(Action onAttached) => _onAttached = onAttached;

        public void OnViewAttachedToWindow(global::Android.Views.View? v) => _onAttached();

        public void OnViewDetachedFromWindow(global::Android.Views.View? v) { }
    }
#endif
}
