using System.Runtime.CompilerServices;

namespace Shuka.Android.Behaviors;

/// <summary>
/// Plays a directional slide-in animation on the page content when switching tabs.
/// The tab bar and header are NOT animated — only the content view slides.
///
/// The motion mirrors Mochy-Music's tab transition (Jetpack Compose):
///   enter = fadeIn(tween(250)) + slideInHorizontally { it / 2 }
/// i.e. the incoming page slides in from the side by roughly half the screen while it fades
/// up, over a gentle CubicOut settle. Shell only ever attaches the incoming page, so the
/// page slides in over the page background (the classic single-page slide).
///
/// Usage in OnAppearing:
///
///   protected override async void OnAppearing()
///   {
///       base.OnAppearing();
///       TabTransition.Prepare(BodyGrid, myTabIndex: N);
///       await TabTransition.SlideInAsync(BodyGrid);
///   }
///
/// Pass the specific content view (e.g. BodyGrid, BodyScrollView) — not the page itself.
/// </summary>
public static class TabTransition
{
    /// <summary>Shared slide duration so every tab switch (and matching motion) keeps the same cadence.</summary>
    public const uint SlideDurationMs = 250;

    private sealed class TransitionState
    {
        public int Generation;
        public bool ShouldAnimate;
    }

    private static readonly ConditionalWeakTable<View, TransitionState> _states = new();

    private static int _targetIndex = 0;

    /// <summary>
    /// Resets static transition tracking back to tab 0 (Home).
    /// </summary>
    public static void Reset()
    {
        _targetIndex = 0;
    }

    /// <summary>
    /// Updates the target index of the tab transition.
    /// Used to filter out intermediate tabs loaded sequentially by the renderer.
    /// </summary>
    public static void SetTargetIndex(int index)
    {
        _targetIndex = index;
    }

    /// <summary>
    /// Lateral travel for the slide — roughly half the screen width, matching Mochy's
    /// slideInHorizontally { it / 2 } so the motion reads the same on phones and tablets.
    /// </summary>
    private static double SlideDistance()
    {
        try
        {
            var info = DeviceDisplay.Current.MainDisplayInfo;
            double widthDp = info.Width / info.Density;
            return Math.Clamp(widthDp * 0.5, 220, 520);
        }
        catch
        {
            return 240;
        }
    }

    /// <summary>
    /// Call synchronously at the top of OnAppearing (no await).
    /// Captures the slide direction and applies initial layout properties synchronously
    /// on the UI thread to prevent any momentary split-second flashing.
    /// </summary>
    public static void Prepare(View contentView, int myTabIndex)
    {
        var state = _states.GetOrCreateValue(contentView);
        state.Generation++;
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

        if (from == to)
        {
            state.ShouldAnimate = false;
            contentView.Opacity = 1.0;
            contentView.TranslationX = 0;
            contentView.Scale = 1.0;
            return;
        }

        bool goingRight = to > from;
        state.ShouldAnimate = true;

        // Apply the starting state synchronously to prevent layout flashing. Slide from the
        // direction of travel and start faded out, so the page slides in as it fades up.
        contentView.Opacity      = 0;
        contentView.TranslationX = goingRight ? SlideDistance() : -SlideDistance();
        contentView.Scale        = 1.0;
    }

    /// <summary>
    /// Animates the view into place: a half-width horizontal slide paired with a fade at the
    /// same duration and easing, so it reads as one continuous glide (Mochy's tab transition).
    /// </summary>
    public static async Task SlideInAsync(View contentView)
    {
        if (!_states.TryGetValue(contentView, out var state) || !state.ShouldAnimate)
            return;

        int gen = state.Generation;
        state.ShouldAnimate = false;

        try
        {
            contentView.CancelAnimations();

            await Task.WhenAll(
                contentView.TranslateToAsync(0, 0, SlideDurationMs, Easing.CubicOut),
                contentView.FadeToAsync(1.0, SlideDurationMs, Easing.CubicOut)
            );
        }
        finally
        {
            // Only snap to the final resting state if no newer transition has superseded this one.
            if (state.Generation == gen)
            {
                contentView.Opacity = 1.0;
                contentView.TranslationX = 0;
                contentView.Scale = 1.0;
            }
        }
    }
}
