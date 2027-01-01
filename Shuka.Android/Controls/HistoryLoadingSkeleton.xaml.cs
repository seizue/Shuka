namespace Shuka.Android.Controls;

public partial class HistoryLoadingSkeleton : ContentView
{
    private volatile bool _isAnimating = false;
    private int _animGeneration;

    public HistoryLoadingSkeleton()
    {
        InitializeComponent();
        Loaded += OnSkeletonLoaded;
        Unloaded += OnSkeletonUnloaded;
    }

    private async void OnSkeletonLoaded(object? sender, EventArgs e)
    {
        if (Parent != null && IsVisible && !_isAnimating)
            await StartShimmerAnimation();
    }

    private void OnSkeletonUnloaded(object? sender, EventArgs e)
        => StopAnimation();

    protected override async void OnParentSet()
    {
        base.OnParentSet();

        if (Parent != null && IsLoaded && IsVisible && !_isAnimating)
        {
            await StartShimmerAnimation();
        }
        else if (Parent == null)
        {
            StopAnimation();
        }
    }

    private Task StartShimmerAnimation()
    {
        _isAnimating = true;
        int gen = Interlocked.Increment(ref _animGeneration);

        // Get all skeleton elements
        var skeletonElements = GetSkeletonElements(SkeletonContainer);

        // Start a continuous shimmer: every placeholder fades down and back up together,
        // so the whole skeleton pulses as one uniform sweep instead of each block drifting
        // in and out of phase with the others.
        _ = Task.Run(async () =>
        {
            while (_isAnimating && gen == Volatile.Read(ref _animGeneration))
            {
                bool shouldContinue = await AnimatePulseAsync(skeletonElements, 0.4, gen);
                if (!shouldContinue || !_isAnimating || gen != Volatile.Read(ref _animGeneration)) break;

                shouldContinue = await AnimatePulseAsync(skeletonElements, 1.0, gen);
                if (!shouldContinue || !_isAnimating || gen != Volatile.Read(ref _animGeneration)) break;

                await Task.Delay(600); // brief hold between sweeps
            }
        });

        return Task.CompletedTask;
    }

    /// <summary>
    /// Fades every live skeleton block to <paramref name="opacity"/> in lockstep and waits for
    /// the whole set to finish, keeping the pulse uniform. Returns false if detached or hidden.
    /// </summary>
    private async Task<bool> AnimatePulseAsync(List<Border> elements, double opacity, int gen)
    {
        try
        {
            return await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (!_isAnimating || gen != Volatile.Read(ref _animGeneration) || Parent == null || !IsVisible)
                    return false;

                var animations = new List<Task>(elements.Count);
                foreach (var element in elements)
                {
                    if (element.Parent != null)
                        animations.Add(element.FadeToAsync(opacity, 700, Easing.SinInOut));
                }

                if (animations.Count > 0)
                    await Task.WhenAll(animations);
                return _isAnimating && gen == Volatile.Read(ref _animGeneration) && Parent != null && IsVisible;
            });
        }
        catch
        {
            // Ignore animation failures (e.g. a block detached mid-sweep).
            return false;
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
        Interlocked.Increment(ref _animGeneration);
    }

    public async Task FadeOut()
    {
        StopAnimation();
        await this.FadeToAsync(0, 300, Easing.CubicIn);
        IsVisible = false;
    }
}
