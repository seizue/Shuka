using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Proves that <see cref="TranslationState"/> instances are independent: the refactor moved the
/// previously process-wide static state of <see cref="Translator"/> onto this object so it can be
/// isolated (e.g. per test / per injected Translator) instead of always being shared.
/// </summary>
public class TranslationStateIsolationTests
{
    [Fact]
    public void TwoStates_DoNotShareGoogleRateLimitFlag()
    {
        var a = new TranslationState();
        var b = new TranslationState();

        a.MarkGoogleRateLimited();

        Assert.True(a.IsGoogleRateLimited);
        Assert.False(b.IsGoogleRateLimited);
    }

    [Fact]
    public void TwoStates_DoNotShareMyMemoryExhaustionFlag()
    {
        var a = new TranslationState();
        var b = new TranslationState();

        a.MarkMyMemoryExhausted();

        Assert.True(a.IsMyMemoryExhausted);
        Assert.False(b.IsMyMemoryExhausted);
    }

    [Fact]df
    public void GoogleCooldown_EscalatesWithEachConsecutiveFailure()
    {
        var state = new TranslationState();

        Assert.Equal(TimeSpan.FromMinutes(20), state.MarkGoogleRateLimited());
        Assert.Equal(TimeSpan.FromMinutes(40), state.MarkGoogleRateLimited());
        Assert.Equal(TimeSpan.FromMinutes(80), state.MarkGoogleRateLimited());
    }

    [Fact]
    public void GoogleCooldown_CapsAtCeiling()
    {
        var state = new TranslationState();

        for (int i = 0; i < 8; i++) state.MarkGoogleRateLimited();

        Assert.Equal(TranslationState.GoogleBackoffMax, state.MarkGoogleRateLimited());
    }

    [Fact]
    public void GoogleCooldown_ResetsToBaseAfterSuccess()
    {
        var state = new TranslationState();
        state.MarkGoogleRateLimited(); // 20 min
        state.MarkGoogleRateLimited(); // 40 min

        state.ClearGoogleRateLimit();

        Assert.False(state.IsGoogleRateLimited);
        Assert.Equal(TranslationState.GoogleBackoffBase, state.MarkGoogleRateLimited());
    }

    [Fact]
    public void TwoStates_DoNotShareYandexRateLimitFlag()
    {
        var a = new TranslationState();
        var b = new TranslationState();

        a.MarkYandexRateLimited();

        Assert.True(a.IsYandexRateLimited);
        Assert.False(b.IsYandexRateLimited);
    }

    [Fact]
    public void YandexBreaker_IsIndependentFromBingAndGoogle()
    {
        var state = new TranslationState();

        state.MarkYandexRateLimited();

        Assert.True(state.IsYandexRateLimited);
        Assert.False(state.IsBingRateLimited);
        Assert.False(state.IsGoogleRateLimited);
    }

    [Fact]
    public void YandexBreaker_ClearsOnSuccess()
    {
        var state = new TranslationState();
        state.MarkYandexRateLimited();
        Assert.True(state.IsYandexRateLimited);

        state.ClearYandexRateLimit();

        Assert.False(state.IsYandexRateLimited);
    }

    [Fact]
    public void YandexBreaker_ExpiredWindow_IsNotRateLimited()
    {
        var state = new TranslationState();

        // A cooldown whose window is already in the past must not keep the provider limited.
        state.MarkYandexRateLimited(TimeSpan.FromMilliseconds(-1));

        Assert.False(state.IsYandexRateLimited);
    }
}
