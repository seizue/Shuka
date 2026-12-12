using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Verifies <see cref="AdapterHelpers.ExtractMetaContent"/>, the shared meta-tag extractor
/// that replaced the copy-pasted og:image / og:title regex pairs across the site adapters.
/// </summary>
public class AdapterHelpersTests
{
    [Theory]
    [InlineData(@"<meta property=""og:image"" content=""https://cdn.example/cover.jpg"">")]
    [InlineData(@"<meta content=""https://cdn.example/cover.jpg"" property=""og:image"">")]
    [InlineData(@"<meta property='og:image' content='https://cdn.example/cover.jpg'>")]
    public void ExtractMetaContent_FindsBothAttributeOrders(string html)
    {
        Assert.Equal("https://cdn.example/cover.jpg",
            AdapterHelpers.ExtractMetaContent(html, "og:image"));
    }

    [Fact]
    public void ExtractMetaContent_TrimsSurroundingWhitespace()
    {
        Assert.Equal("My Book",
            AdapterHelpers.ExtractMetaContent(
                @"<meta property=""og:title"" content=""  My Book  "">", "og:title"));
    }

    [Fact]
    public void ExtractMetaContent_ReturnsNullWhenAbsent()
    {
        Assert.Null(AdapterHelpers.ExtractMetaContent(
            @"<html><head><title>T</title></head></html>", "og:image"));
    }

    [Fact]
    public void ExtractMetaContent_DoesNotMatchOtherProperties()
    {
        string html = @"<meta property=""og:title"" content=""Title"">" +
                      @"<meta property=""og:description"" content=""Desc"">";
        Assert.Null(AdapterHelpers.ExtractMetaContent(html, "og:image"));
        Assert.Equal("Title", AdapterHelpers.ExtractMetaContent(html, "og:title"));
    }
}
