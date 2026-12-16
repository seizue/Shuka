using Shuka.Core;

namespace Shuka.Test;

/// <summary>
/// Covers <see cref="JsonText.FirstSignificantChar"/> — the probe used to decide whether a JSON
/// batch file is an array or an object (B4). It must skip leading whitespace and JavaScript-style
/// comments, otherwise a file that begins with a comment is misclassified.
/// </summary>
public class JsonTextTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t\r\n")]
    public void FirstSignificantChar_Empty_ReturnsNul(string? text)
    {
        Assert.Equal('\0', JsonText.FirstSignificantChar(text));
    }

    [Theory]
    [InlineData("[1, 2]", '[')]
    [InlineData("  [1, 2]", '[')]
    [InlineData("{ \"queue\": [] }", '{')]
    [InlineData("  \n\t{ }", '{')]
    public void FirstSignificantChar_WhitespaceOnly_SkipsToFirstToken(string text, char expected)
    {
        Assert.Equal(expected, JsonText.FirstSignificantChar(text));
    }

    [Fact]
    public void FirstSignificantChar_LeadingLineComment_ReturnsArray()
    {
        // B4: the batch template starts with "// ..." comments; the array must still be detected.
        Assert.Equal('[', JsonText.FirstSignificantChar("// a note\n[ { } ]"));
    }

    [Fact]
    public void FirstSignificantChar_LeadingLineComment_ReturnsObject()
    {
        Assert.Equal('{', JsonText.FirstSignificantChar("// a note\n{ \"queue\": [] }"));
    }

    [Fact]
    public void FirstSignificantChar_LeadingBlockComment_ReturnsArray()
    {
        Assert.Equal('[', JsonText.FirstSignificantChar("/* a\nmulti-line\nnote */ [ { } ]"));
    }

    [Fact]
    public void FirstSignificantChar_MultipleLeadingComments_Skipped()
    {
        Assert.Equal('[', JsonText.FirstSignificantChar("// one\n/* two */\n// three\n[]"));
    }

    [Theory]
    [InlineData("// only a comment")]
    [InlineData("/* only a block comment */")]
    [InlineData("/* unterminated block comment")]
    public void FirstSignificantChar_OnlyComments_ReturnsNul(string text)
    {
        Assert.Equal('\0', JsonText.FirstSignificantChar(text));
    }

    [Fact]
    public void FirstSignificantChar_CommentThenRealChar_ReturnsRealChar()
    {
        Assert.Equal('x', JsonText.FirstSignificantChar("// note\n  x"));
    }
}
