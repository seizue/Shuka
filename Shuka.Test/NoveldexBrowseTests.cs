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

    [Fact]
    public void BrowseFilters_And_FilterState_BuildMultiGroupUrls()
    {
        var browse = new NoveldexBrowse();
        Assert.NotNull(browse.Filters);
        Assert.Contains(browse.Filters!, f => f.Name == "Popular" && f.UrlGenerator(1).Contains("sort=popular"));
        Assert.Contains(browse.Filters!, f => f.Name == "Fantasy" && f.UrlGenerator(1).Contains("genre=fantasy"));
        Assert.Equal(61, NoveldexBrowse.GenreOptions.Count);
        Assert.Equal(150, NoveldexBrowse.TagOptions.Count);

        var state = new NoveldexFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal(0, state.ActiveFilterCount);

        state.Sort = "views";
        state.Status = "Completed";
        state.Types.Add("Web Novel");
        state.Types.Add("Light Novel");
        state.Genres.Add("fantasy");
        state.Genres.Add("action");
        state.Tags.Add("transmigration");

        Assert.False(state.IsDefault);
        Assert.Equal(7, state.ActiveFilterCount);

        string url = state.BuildUrl("hero", 2);
        Assert.StartsWith("https://noveldex.io/series?", url);
        Assert.Contains("type=Light%20Novel%2CWeb%20Novel", url);
        Assert.Contains("sort=views", url);
        Assert.Contains("status=Completed", url);
        Assert.Contains("genre=action%2Cfantasy", url);
        Assert.Contains("tag=transmigration", url);
        Assert.Contains("q=hero", url);
        Assert.Contains("page=2", url);

        state.Reset();
        Assert.True(state.IsDefault);
        Assert.Equal(browse.GetRecentUrl(1), state.BuildUrl());
        Assert.Contains("sort=popular", browse.GetPopularUrl(1));
    }
}
