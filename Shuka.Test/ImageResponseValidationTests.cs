using System.Text;
using Shuka.Core;

namespace Shuka.Test;

public class ImageResponseValidationTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("image/webp", true)]
    [InlineData("image/*", true)]
    [InlineData("application/octet-stream", true)]
    [InlineData("binary/octet-stream", true)]
    [InlineData("Binary/Octet-Stream; charset=binary", true)]
    [InlineData("text/html", false)]
    [InlineData("text/html; charset=utf-8", false)]
    [InlineData("application/json", false)]
    [InlineData("text/plain", false)]
    public void IsAcceptedImageMediaType_AcceptsBinaryOctetStreamAndImages_RejectsHtml(
        string? contentType, bool expected)
    {
        Assert.Equal(expected, ImageResponseValidation.IsAcceptedImageMediaType(contentType));
    }

    [Fact]
    public void LooksLikeHtml_DetectsHtmlChallengeAndAcceptsImageHeaders()
    {
        Assert.True(ImageResponseValidation.LooksLikeHtml([]));
        Assert.True(ImageResponseValidation.LooksLikeHtml(Encoding.UTF8.GetBytes("  \r\n<html><body>Checking...</body></html>")));

        // RIFF....WEBPVP8 (static.danmei.com cover header)
        byte[] webpHeader = "RIFF\x24\x00\x00\x00WEBPVP8 "u8.ToArray();
        Assert.False(ImageResponseValidation.LooksLikeHtml(webpHeader));

        // JPEG SOI
        byte[] jpegHeader = [0xFF, 0xD8, 0xFF, 0xE0];
        Assert.False(ImageResponseValidation.LooksLikeHtml(jpegHeader));
    }
}
