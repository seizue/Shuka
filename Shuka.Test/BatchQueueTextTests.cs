using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="BatchQueueText"/> — quoting/parsing of the whitespace-separated batch queue
/// lines (B5). A cover (or URL) that contains a space must round-trip through export + import.
/// </summary>
public class BatchQueueTextTests
{
    [Theory]
    [InlineData("https://example.com/a.jpg", "https://example.com/a.jpg")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void QuoteIfNeeded_NoWhitespace_Unchanged(string? value, string expected)
    {
        Assert.Equal(expected, BatchQueueText.QuoteIfNeeded(value));
    }

    [Fact]
    public void QuoteIfNeeded_WithWhitespace_WrappedInQuotes()
    {
        Assert.Equal("\"https://example.com/a b.jpg\"",
            BatchQueueText.QuoteIfNeeded("https://example.com/a b.jpg"));
    }

    [Fact]
    public void Tokenize_PlainLine_SplitsOnWhitespace()
    {
        Assert.Equal(new[] { "a", "b", "c" }, BatchQueueText.Tokenize("a b c"));
    }

    [Fact]
    public void Tokenize_ExtraWhitespace_ProducesNoEmptyTokens()
    {
        Assert.Equal(new[] { "a", "b" }, BatchQueueText.Tokenize("  a\t\t b  "));
    }

    [Fact]
    public void Tokenize_QuotedToken_KeepsInnerSpaces()
    {
        Assert.Equal(new[] { "url", "b c", "d" }, BatchQueueText.Tokenize("url \"b c\" d"));
    }

    [Fact]
    public void Tokenize_EmptyLine_ReturnsNoTokens()
    {
        Assert.Empty(BatchQueueText.Tokenize("   "));
    }

    [Fact]
    public void QuoteThenTokenize_RoundTripsValueWithSpace()
    {
        // B5: an exported cover URL with a space must survive the whitespace re-split at import.
        const string cover = "https://example.com/covers/my book.jpg";

        var tokens = BatchQueueText.Tokenize($"https://a.co 0 {BatchQueueText.QuoteIfNeeded(cover)}");

        Assert.Equal(new[] { "https://a.co", "0", cover }, tokens);
    }
}
