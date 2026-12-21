namespace Shuka.Android.Controls;

/// <summary>
/// Custom pill-style tab bar. A single instance is inflated into the DecorView by
/// MainActivity so it stays above all pages. All instances share ActiveIndex via a
/// static so they stay in sync.
///
/// The active-tab highlight is a single capsule (<c>ActivePill</c>) that slides between
/// the four columns when the tab changes — matching Mochy-Music's bottom bar motion —
/// instead of each tab flashing its own background.
/// </summary>
public partial class CustomTabBar : Grid
{
    /// <summary>Duration of the highlight slide, kept in step with the page slide.</summary>
    private const uint SlideMs = global::Shuka.Android.Behaviors.TabTransition.SlideDurationMs;

    /// <summary>Tint opacity of the bar when a frosted backdrop sits behind it.</summary>
    private const float FrostedBarOpacity = 0.6f;

    /// <summary>Tint opacity of the bar when there is no backdrop blur (pre-Android 12).</summary>
    private const float SolidBarOpacity = 0.99f;

    /// <summary>Opacity of the theme-coloured rim drawn around the bar.</summary>
    private const float RimOpacity = 0.85f;

    /// <summary>
    /// True when MainActivity renders a real backdrop blur behind the bar (Android 12+).
    /// The bar then tints lighter so the glass effect reads; otherwise it stays near-solid.
    /// </summary>
    public static bool BackdropBlurAvailable { get; set; }

    public static int ActiveIndex { get; private set; } = 0;
    private static readonly List<WeakReference<CustomTabBar>> _all = [];

    private PillLayoutListener? _layoutListener;
    private global::Android.Views.View? _attachedPlatformView;
    private Color? _lastBarBgColor;
    private Color? _lastBarStrokeColor;
    private bool _lastBackdropBlur;

    public CustomTabBar()
    {
        InitializeComponent();
        _all.Add(new WeakReference<CustomTabBar>(this));
        Unloaded += (_, _) => _all.RemoveAll(r => !r.TryGetTarget(out _));
        SizeChanged += (_, _) => UpdateIndicator(animate: false);
        ApplyColors();
    }

    // ── Static helpers ────────────────────────────────────────────────────────

    public static void SetActive(int index)
    {
        bool changed = index != ActiveIndex;
        ActiveIndex = index;
        foreach (var wr in _all.ToList())
            if (wr.TryGetTarget(out var bar))
                bar.ApplyColors(animate: changed);
    }

    public static void RefreshAll()
    {
        foreach (var wr in _all.ToList())
            if (wr.TryGetTarget(out var bar))
                MainThread.BeginInvokeOnMainThread(() => bar.ApplyColors());
    }

    // ── Instance ──────────────────────────────────────────────────────────────

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.OldHandler != null && _attachedPlatformView != null && _layoutListener != null)
        {
            _attachedPlatformView.RemoveOnLayoutChangeListener(_layoutListener);
            _attachedPlatformView = null;
        }
        base.OnHandlerChanging(args);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        // This control is hosted directly in the Android DecorView (not inside a MAUI
        // layout tree), so MAUI's own SizeChanged can be unreliable. Watch the native
        // view's layout instead to (re)position the capsule once its width is known.
        if (Handler?.PlatformView is global::Android.Views.View pv)
        {
            if (_attachedPlatformView != pv)
            {
                if (_attachedPlatformView != null && _layoutListener != null)
                    _attachedPlatformView.RemoveOnLayoutChangeListener(_layoutListener);

                _layoutListener ??= new PillLayoutListener(this);
                pv.AddOnLayoutChangeListener(_layoutListener);
                _attachedPlatformView = pv;
            }
        }

        ApplyColors();
        UpdateIndicator(animate: false);
    }

    private void ApplyColors(bool animate = false)
    {
        var res = Application.Current?.Resources;
        if (res == null) return;

        Color accent   = res.TryGetValue("AccentLight",      out var a)  ? (Color)a  : Colors.White;
        Color accentBg = res.TryGetValue("AccentContainer",  out var ab) ? (Color)ab : Colors.Transparent;
        Color muted    = res.TryGetValue("NavBarUnselected", out var m)  ? (Color)m  : Colors.Gray;
        Color bg       = res.TryGetValue("NavBar",           out var nb) ? (Color)nb : Colors.Black;
        Color stroke   = res.TryGetValue("Stroke",           out var st) ? (Color)st : Colors.Transparent;

        // Solid theme tint. Where MainActivity renders a frosted backdrop behind the bar
        // the tint is lighter so the blur shows through; otherwise it stays near-solid.
        // Only allocate new brushes when the theme or backdrop mode actually changed.
        if (_lastBackdropBlur != BackdropBlurAvailable || _lastBarBgColor != bg)
        {
            _lastBackdropBlur = BackdropBlurAvailable;
            _lastBarBgColor = bg;
            float opacity = BackdropBlurAvailable ? FrostedBarOpacity : SolidBarOpacity;
            BarBg.Background = new SolidColorBrush(bg.WithAlpha(opacity));
        }

        // Theme-aware rim so the floating bar reads as a distinct surface on every theme.
        if (_lastBarStrokeColor != stroke)
        {
            _lastBarStrokeColor = stroke;
            BarBg.Stroke = new SolidColorBrush(stroke.WithAlpha(RimOpacity));
            BarBg.StrokeThickness = 1;
        }

        if (ActivePill.BackgroundColor != accentBg)
            ActivePill.BackgroundColor = accentBg;

        // The bar is icon-only; the highlight is the sliding capsule.
        SetTab(IconHome,      0, accent, muted);
        SetTab(IconDownloads, 1, accent, muted);
        SetTab(IconHistory,   2, accent, muted);
        SetTab(IconSettings,  3, accent, muted);

        UpdateIndicator(animate);
    }

    private static void SetTab(Label icon, int tabIndex, Color accent, Color muted)
    {
        bool active = tabIndex == ActiveIndex;
        icon.TextColor = active ? accent : muted;
    }

    /// <summary>
    /// Moves the highlight capsule to the centre of the active column. The capsule lives in
    /// the icon row, so its vertical position is already correct — only X animates.
    /// </summary>
    private void UpdateIndicator(bool animate)
    {
        // Measure the visible (inset) bar interior, not the outer grid, so the capsule
        // centres within the floating pill rather than the full screen width.
        double widthDip = BarInner.Width;

        // Fall back to BarInner's native platform view width (px) when MAUI hasn't sized
        // it — this control lives outside the page layout tree.
        if (widthDip <= 0 &&
            BarInner.Handler?.PlatformView is global::Android.Views.View pv && pv.Width > 0)
        {
            float density = (float)DeviceDisplay.Current.MainDisplayInfo.Density;
            if (density <= 0) density = 1f;
            widthDip = pv.Width / density;
        }

        if (widthDip <= 0) return;

        // The icons are laid out inside BarInner's horizontal padding, so measure that
        // interior — otherwise the capsule drifts off the icon toward the outer columns.
        double usable = widthDip - BarInner.Padding.HorizontalThickness;
        if (usable <= 0) return;

        double colWidth = usable / 4.0;

        // Size the capsule to the icon with a comfortable, even gap each side so it stays
        // clear of the bar's rounded ends (this is what read as "uneven" before).
        double pillW = Math.Clamp(colWidth - 12, 54, 96);
        if (Math.Abs(ActivePill.WidthRequest - pillW) > 0.5)
            ActivePill.WidthRequest = pillW;

        // BarInner centres each icon in its column; place the capsule on the same centre.
        double targetX = ActiveIndex * colWidth + (colWidth - pillW) / 2.0;

        if (animate)
        {
            ActivePill.CancelAnimations();
            _ = ActivePill.TranslateToAsync(targetX, 0, SlideMs, Easing.SinOut);
        }
        else
        {
            ActivePill.CancelAnimations();
            ActivePill.TranslationX = targetX;
            ActivePill.TranslationY = 0;
        }
    }

    /// <summary>Repositions the capsule when the native bar's size (thus its column width) changes.</summary>
    private sealed class PillLayoutListener : Java.Lang.Object, global::Android.Views.View.IOnLayoutChangeListener
    {
        private readonly CustomTabBar _bar;
        public PillLayoutListener(CustomTabBar bar) => _bar = bar;

        public void OnLayoutChange(global::Android.Views.View? v,
            int left, int top, int right, int bottom,
            int oldLeft, int oldTop, int oldRight, int oldBottom)
        {
            if (right - left != oldRight - oldLeft)
                _bar.UpdateIndicator(animate: false);
        }
    }

    // ── Taps ──────────────────────────────────────────────────────────────────

    private void OnHomeTapped(object sender, TappedEventArgs e)
        => NavigateTo("//MainPage", 0);

    private void OnDownloadsTapped(object sender, TappedEventArgs e)
        => NavigateTo("//DownloadsPage", 1);

    private void OnHistoryTapped(object sender, TappedEventArgs e)
        => NavigateTo("//HistoryPage", 2);

    private void OnSettingsTapped(object sender, TappedEventArgs e)
        => NavigateTo("//SettingsPage", 3);

    private static bool _isNavigating;

    private static void NavigateTo(string route, int index)
    {
        if (ActiveIndex == index || _isNavigating) return;
        _isNavigating = true;
        int prevIndex = ActiveIndex;

        // Post out of the TapGestureRecognizer ACTION_UP dispatch so SetActive + GoToAsync
        // execute in a clean UI turn, matching MainActivity.NavigateToTab's swipe path.
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                SetActive(index);
                // animate: false — suppress Shell's native fragment transition so it
                // doesn't bounce/slide the header independently of our custom TabTransition
                // animation that runs in each page's OnAppearing.
                await Shell.Current.GoToAsync(route, animate: false);
            }
            catch
            {
                SetActive(prevIndex);
            }
            finally
            {
                await Task.Delay((int)SlideMs);
                _isNavigating = false;
            }
        });
    }
}
