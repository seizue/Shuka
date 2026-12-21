namespace Shuka.Android.Controls;

public partial class LoadingOverlay : ContentView
{
    private volatile bool _isAnimating = false;
    private int _animGeneration;

    public LoadingOverlay()
    {
        InitializeComponent();
    }

    public async Task ShowAsync(string title = "Loading...", string subtitle = "Please wait")
    {
        LoadingTitle.Text = title;
        LoadingSubtitle.Text = subtitle;
        
        // Start with overlay hidden
        Opacity = 0;
        Scale = 0.8;
        IsVisible = true;
        
        // Animate in
        await Task.WhenAll(
            this.FadeToAsync(1.0, 300, Easing.CubicOut),
            this.ScaleToAsync(1.0, 300, Easing.CubicOut)
        );
        
        // Start loading icon animation
        StartLoadingAnimation();
    }

    public async Task HideAsync()
    {
        StopLoadingAnimation();
        
        // Animate out
        await Task.WhenAll(
            this.FadeToAsync(0, 250, Easing.CubicIn),
            this.ScaleToAsync(0.9, 250, Easing.CubicIn)
        );
        
        IsVisible = false;
    }

    protected override void OnParentSet()
    {
        base.OnParentSet();
        if (Parent == null)
            StopLoadingAnimation();
    }

    private void StartLoadingAnimation()
    {
        _isAnimating = true;
        int gen = Interlocked.Increment(ref _animGeneration);

        _ = Task.Run(async () =>
        {
            while (_isAnimating && gen == Volatile.Read(ref _animGeneration))
            {
                bool shouldContinue = await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    if (!_isAnimating || gen != Volatile.Read(ref _animGeneration) || Parent == null || !IsVisible)
                        return false;

                    if (LoadingIcon.Parent == null)
                        return false;

                    await LoadingIcon.RotateToAsync(360, 1000, Easing.Linear);
                    LoadingIcon.Rotation = 0;
                    return _isAnimating && gen == Volatile.Read(ref _animGeneration) && Parent != null && IsVisible;
                });

                if (!shouldContinue)
                    break;
            }
        });
    }

    private void StopLoadingAnimation()
    {
        _isAnimating = false;
        Interlocked.Increment(ref _animGeneration);
    }

    public void UpdateProgress(string title, string subtitle = "")
    {
        LoadingTitle.Text = title;
        if (!string.IsNullOrEmpty(subtitle))
            LoadingSubtitle.Text = subtitle;
    }
}