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
}
