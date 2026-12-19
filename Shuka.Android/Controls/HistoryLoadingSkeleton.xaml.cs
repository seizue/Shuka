namespace Shuka.Android.Controls;

public partial class HistoryLoadingSkeleton : ContentView
{
    private bool _isAnimating = false;

    public HistoryLoadingSkeleton()
    {
        InitializeComponent();
    }

    protected override async void OnParentSet()
    {
        base.OnParentSet();
        
        if (Parent != null && !_isAnimating)
        {
            await StartShimmerAnimation();
        }
    }

    private Task StartShimmerAnimation()
    {
        _isAnimating = true;

        // Get all skeleton elements
        var skeletonElements = GetSkeletonElements(SkeletonContainer);

        // Start a continuous shimmer: every placeholder fades down and back up together,
        // so the whole skeleton pulses as one uniform sweep instead of each block drifting
        // in and out of phase with the others.
        _ = Task.Run(async () =>
        {
            while (_isAnimating && Parent != null)
            {
                await AnimatePulseAsync(skeletonElements, 0.4);
                if (!_isAnimating) break;
                await AnimatePulseAsync(skeletonElements, 1.0);

                if (!_isAnimating) break;
                await Task.Delay(600); // brief hold between sweeps
            }
        });

        return Task.CompletedTask;
    }

    /// <summary>
    /// Fades every live skeleton block to <paramref name="opacity"/> in lockstep and waits for
    /// the whole set to finish, keeping the pulse uniform.
    /// </summary>
    private static async Task AnimatePulseAsync(List<Border> elements, double opacity)
    {
        try
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var animations = new List<Task>(elements.Count);
                foreach (var element in elements)
                {
                    if (element.Parent != null)
                        animations.Add(element.FadeToAsync(opacity, 700, Easing.SinInOut));
                }

                if (animations.Count > 0)
                    await Task.WhenAll(animations);
            });
        }
        catch
        {
            // Ignore animation failures (e.g. a block detached mid-sweep).
        }
    }

    private static List<Border> GetSkeletonElements(Layout layout)
    {
        var elements = new List<Border>();
        
        foreach (var child in layout.Children)
        {
            if (child is Border border)
            {
                elements.Add(border);
            }
            else if (child is Layout childLayout)
            {
                elements.AddRange(GetSkeletonElements(childLayout));
            }
        }
        
        return elements;
    }

    public void StopAnimation()
    {
        _isAnimating = false;
    }

    public async Task FadeOut()
    {
        StopAnimation();
        await this.FadeToAsync(0, 300, Easing.CubicIn);
        IsVisible = false;
    }
}
