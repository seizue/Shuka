using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Regression tests for <see cref="NoveldexBrowse.ParseListing"/>. The block-page
/// detection must not trip on legitimate listing content that merely happens to
/// contain a phrase used by the Cloudflare interstitial.
/// </summary>
public class NoveldexBrowseTests
{
    [Fact]
    public void ParseListing_LegitPageContainingJustAMomentPhrase_IsNotTreatedAsBlocked()
    {
        // The site's listing payload includes a novel titled "Just a Moment, Like This...".
        // A naive `html.Contains("just a moment")` check flagged this as a Cloudflare
        // block and returned an empty page, so the Android browse list rendered empty.
        const string html =
            "<html><head><title>Browse Series | NovelDex</title></head><body>" +
            "<div id=\"__next_f\">\"title\":\"Just a Moment, Like This... I'll Sleep\"," +
            "\"number\":170,\"isLocked\":false</div>" +
            "<div class=\"grid\">" +
            "<a href=\"/series/novel/just-a-moment-like-this?ref=browse\">" +
            "Just a Moment, Like This... I'll Sleep</a>" +
            "<a href=\"/series/novel/why-are-you-like-this-manager?ref=browse\">" +
            "Why Are You Like This, Manager?</a>" +
            "<a href=\"/series/novel/while-you-were-sleeping?ref=browse\">" +
            "While You Were Sleeping</a>" +
            "</div></body></html>";

        var page = new NoveldexBrowse().ParseListing(html, "https://noveldex.io/series");

        Assert.NotEmpty(page.Novels);
        Assert.Contains(page.Novels, n => n.Url.Contains("just-a-moment-like-this"));
    }

    [Fact]
    public void ParseListing_RealCloudflareInterstitial_ReturnsEmpty()
    {
        const string html =
            "<html><head><title>Just a moment...</title></head><body></body></html>";

        var page = new NoveldexBrowse().ParseListing(html, "https://noveldex.io/series");

        Assert.Empty(page.Novels);
    }
}
