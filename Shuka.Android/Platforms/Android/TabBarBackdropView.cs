using Android.Content;
using Android.Graphics;
using Android.Views;

namespace Shuka.Android.Platforms;

/// <summary>
/// Real frosted-glass backdrop for the floating tab bar. It is inserted between the
/// page content and the bar, samples the pixels the content renders directly behind
/// the bar's rounded area and paints them back blurred. The translucent bar on top
/// then reads as glass over whatever scrolls underneath it.
///
/// Uses the GPU <see cref="RenderEffect"/> blur, which needs Android 12 (API 31+);
/// on older devices the view is simply not created and the bar keeps its plain tint.
/// </summary>
internal sealed class TabBarBackdropView : global::Android.Views.View
{
    private readonly float _blurRadiusPx;
    private readonly float _cornerPx;
    private readonly int[] _selfLoc = new int[2];
    private readonly int[] _srcLoc = new int[2];

    private RenderNode? _node;
    private RenderEffect? _blurEffect;
    private bool _isCapturing;
    private ViewTreeObserver? _observer;
    private PreDrawListener? _preDraw;
    private IReadOnlyList<global::Android.Views.View> _sources = [];

    public TabBarBackdropView(Context context, float blurRadiusDip, float cornerRadiusDip)
        : base(context)
    {
        float density = context.Resources?.DisplayMetrics?.Density ?? 1f;
        if (density <= 0) density = 1f;
        _blurRadiusPx = blurRadiusDip * density;
        _cornerPx = cornerRadiusDip * density;

        Clickable = false;
        Focusable = false;
        ClipToOutline = true;
        OutlineProvider = new RoundedOutlineProvider(_cornerPx);
    }

    /// <summary>The page-content views whose pixels are sampled behind the bar.</summary>
    public void SetSources(IReadOnlyList<global::Android.Views.View> sources) => _sources = sources;

    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        _observer = ViewTreeObserver;
        if (_observer is { IsAlive: true })
        {
            _preDraw = new PreDrawListener(this);
            _observer.AddOnPreDrawListener(_preDraw);
        }
    }

    protected override void OnDetachedFromWindow()
    {
        if (_observer is { IsAlive: true } && _preDraw != null)
            _observer.RemoveOnPreDrawListener(_preDraw);
        _observer = null;
        _preDraw = null;
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            _node?.DiscardDisplayList();
        }
        _node = null;
        _blurEffect?.Dispose();
        _blurEffect = null;
        _sources = [];
        base.OnDetachedFromWindow();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            _node?.DiscardDisplayList();
        }
        _node = null; // rebuilt at the next capture
        InvalidateOutline();
    }

    /// <summary>
    /// Records the content behind the bar into the blur node. Called from the window's
    /// pre-draw pass, so the node is always fresh by the time we draw in the same frame
    /// (no extra invalidation, so the bar costs nothing while the page is idle).
    /// </summary>
    private void Capture()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return;
        if (_isCapturing) return;

        int w = Width, h = Height;
        if (w <= 0 || h <= 0 || _sources.Count == 0) return;
        if (Visibility != ViewStates.Visible || Alpha <= 0f) return;

        if (_node == null)
        {
            _blurEffect ??= RenderEffect.CreateBlurEffect(
                _blurRadiusPx, _blurRadiusPx, Shader.TileMode.Clamp!);

            _node = new RenderNode("shuka-tabbar-backdrop");
            _node.SetPosition(0, 0, w, h);
            _node.SetRenderEffect(_blurEffect);
        }

        _isCapturing = true;
        RecordingCanvas? canvas = null;
        try
        {
            canvas = _node.BeginRecording();
            if (canvas == null) return;

            canvas.Save();
            canvas.ClipRect(0f, 0f, w, h);

            // Shift each source by the delta between its window origin and ours, so the pixels
            // that sit directly behind the bar land at (0, 0) in our local space. Using window
            // coordinates keeps this correct regardless of where the sources sit in the parent
            // (or how they are scrolled).
            GetLocationInWindow(_selfLoc);
            foreach (var src in _sources)
            {
                if (ReferenceEquals(src, this)) continue;
                if (src.Visibility != ViewStates.Visible || src.Alpha <= 0f) continue;
                if (src.Width <= 0 || src.Height <= 0) continue;

                src.GetLocationInWindow(_srcLoc);
                int save = canvas.Save();
                canvas.Translate(_srcLoc[0] - _selfLoc[0], _srcLoc[1] - _selfLoc[1]);
                src.Draw(canvas);
                canvas.RestoreToCount(save);
            }

            canvas.Restore();
        }
        finally
        {
            if (canvas != null)
                _node.EndRecording();
            _isCapturing = false;
        }
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return;
        if (_node == null) return;
        canvas.DrawRenderNode(_node);
    }

    private sealed class RoundedOutlineProvider : ViewOutlineProvider
    {
        private readonly float _radius;
        public RoundedOutlineProvider(float radius) => _radius = radius;

        public override void GetOutline(global::Android.Views.View? view, Outline? outline)
        {
            if (view == null || outline == null) return;
            outline.SetRoundRect(0, 0, view.Width, view.Height, _radius);
        }
    }

    private sealed class PreDrawListener : Java.Lang.Object, ViewTreeObserver.IOnPreDrawListener
    {
        private readonly TabBarBackdropView _view;
        public PreDrawListener(TabBarBackdropView view) => _view = view;

        public bool OnPreDraw()
        {
            _view.Capture();
            return true;
        }
    }
}
