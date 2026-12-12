using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="Translator.BuildChunks"/>. A chapter that arrives as one giant line
/// (e.g. markup collapsed with no paragraph breaks) must still be split, otherwise a single
/// chunk of arbitrary size is sent to the provider and blows its payload limit.
/// </summary>
public class TranslatorChunkingTests
{
    [Fact]
    public void BuildChunks_SingleLineLongerThanLimit_IsSplitUnderLimit()
    {
        var chunks = Translator.BuildChunks(new string('中', 25), chunkSize: 10);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, c => Assert.True(c.Length <= 10,
            $"chunk of length {c.Length} exceeds the 10-char limit"));
    }

    [Fact]
    public void BuildChunks_SingleLineLongerThanLimit_PreservesEveryCharacter()
    {
        string text = new string('中', 25);

        var chunks = Translator.BuildChunks(text, chunkSize: 10);

        Assert.Equal(text, string.Concat(chunks));
    }

    [Fact]
    public void BuildChunks_NormalText_StillPacksWholeLines()
    {
        // Regression guard: ordinary multi-line text keeps packing on line boundaries.
        var chunks = Translator.BuildChunks("aaa\nbbb\nccc", chunkSize: 7);

        Assert.Equal(new[] { "aaa\nbbb", "ccc" }, chunks);
    }
}
