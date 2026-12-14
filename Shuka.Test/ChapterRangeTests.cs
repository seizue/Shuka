using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="ChapterRange"/> — the parsing and formatting of the chapter-range
/// argument used by the CLI, batch queue and TUI input validation.
/// </summary>
public class ChapterRangeTests
{
    // ── TryParseChapterRange ────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    public void TryParse_EmptyOrZero_MeansWholeBook(string? input)
    {
        Assert.True(ChapterRange.TryParseChapterRange(input, out int from, out int limit));
        Assert.Equal(0, from);
        Assert.Equal(0, limit);
    }

    [Theory]
    [InlineData("50", 50)]
    [InlineData("1", 1)]
    [InlineData("  100  ", 100)]
    [InlineData("99999", 99999)]
    public void TryParse_BareNumber_IsAFirstNCount(string input, int expectedLimit)
    {
        Assert.True(ChapterRange.TryParseChapterRange(input, out int from, out int limit));
        Assert.Equal(0, from);
        Assert.Equal(expectedLimit, limit);
    }

    [Theory]
    [InlineData("243-244", 243, 2)]
    [InlineData("243-243", 243, 1)]
    [InlineData("1-1", 1, 1)]
    [InlineData("12 - 15", 12, 4)]
    [InlineData("  5-6  ", 5, 2)]
    public void TryParse_ExplicitRange_ProducesFromAndCount(string input, int expectedFrom, int expectedLimit)
    {
        Assert.True(ChapterRange.TryParseChapterRange(input, out int from, out int limit));
        Assert.Equal(expectedFrom, from);
        Assert.Equal(expectedLimit, limit);
    }

    [Theory]
    [InlineData("243-end")]
    [InlineData("243-END")]
    [InlineData("243 - End")]
    public void TryParse_OpenEndedRange_LeavesLimitAtZero(string input)
    {
        Assert.True(ChapterRange.TryParseChapterRange(input, out int from, out int limit));
        Assert.Equal(243, from);
        Assert.Equal(0, limit);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("-")]
    [InlineData("50-10")]      // end before start
    [InlineData("0-5")]        // start below chapter 1
    [InlineData("10-abc")]
    [InlineData("10-end-extra")]
    [InlineData("1-2-3")]
    [InlineData("--")]
    public void TryParse_InvalidInput_ReturnsFalseAndZeros(string input)
    {
        Assert.False(ChapterRange.TryParseChapterRange(input, out int from, out int limit));
        Assert.Equal(0, from);
        Assert.Equal(0, limit);
    }

    [Fact]
    public void TryParse_InvalidInput_DoesNotLeakPreviousOutputs()
    {
        // out parameters must be zeroed even when parsing fails after partial work.
        Assert.False(ChapterRange.TryParseChapterRange("bad-input", out int from, out int limit));
        Assert.Equal(0, from);
        Assert.Equal(0, limit);
    }

    // ── FormatChapterRange ──────────────────────────────────────────────────

    [Theory]
    [InlineData(0, 0, "all")]
    [InlineData(0, 50, "1-50")]
    [InlineData(243, 0, "243-end")]
    [InlineData(243, 2, "243-244")]
    [InlineData(1, 1, "1-1")]
    [InlineData(10, 1, "10-10")]
    public void Format_DescribesTheRange(int from, int limit, string expected)
    {
        Assert.Equal(expected, ChapterRange.FormatChapterRange(from, limit));
    }

    [Theory]
    [InlineData(-5, 0, "all")]
    [InlineData(-5, 10, "1-10")]
    [InlineData(5, -1, "5-end")]
    public void Format_NegativeValues_FallBackToTheOtherBound(int from, int limit, string expected)
    {
        Assert.Equal(expected, ChapterRange.FormatChapterRange(from, limit));
    }

    // ── Round trips ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("243-244")]
    [InlineData("1-50")]
    [InlineData("243-end")]
    [InlineData("7")]
    public void FormatThenParse_RoundTripsThroughFormatChapterRange(string token)
    {
        Assert.True(ChapterRange.TryParseChapterRange(token, out int from, out int limit));

        // "7" normalizes to "1-7", so the invariant is that the formatted form is stable.
        string formatted = ChapterRange.FormatChapterRange(from, limit);
        Assert.True(ChapterRange.TryParseChapterRange(formatted, out int from2, out int limit2));
        Assert.Equal(formatted, ChapterRange.FormatChapterRange(from2, limit2));
    }

    [Fact]
    public void FormatThenParse_EmptyTokenIsAll()
    {
        Assert.True(ChapterRange.TryParseChapterRange("", out int from, out int limit));
        Assert.Equal("all", ChapterRange.FormatChapterRange(from, limit));
    }
}
