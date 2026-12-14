using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Verifies <see cref="SituuAdapter.ParseIndex"/> orders chapters numerically by the index
/// embedded in each chapter URL, so a source that lists chapters newest-first is not
/// downloaded in reverse.
/// </summary>
public class SituuAdapterTests
{
    [Fact]
    public void ParseIndex_SortsChaptersNumerically_WhenSourceListsNewestFirst()
    {
        const string bookId = "85_85861";
        string indexUrl = $"https://www.situu.cc/{bookId}/";

        // Source lists chapters newest-first: 3, 2, 1
        string html =
            "<html><body>" +
            "<div class=\"book-list\">" +
            $"<a href=\"/{bookId}/3.html\">Chapter Three</a>" +
            $"<a href=\"/{bookId}/2.html\">Chapter Two</a>" +
            $"<a href=\"/{bookId}/1.html\">Chapter One</a>" +
            "</div></body></html>";

        var info = new SituuAdapter().ParseIndex(html, indexUrl);

        Assert.Equal(3, info.ChapterUrls.Count);
        Assert.EndsWith($"/{bookId}/1.html", info.ChapterUrls[0].Url);
        Assert.EndsWith($"/{bookId}/2.html", info.ChapterUrls[1].Url);
        Assert.EndsWith($"/{bookId}/3.html", info.ChapterUrls[2].Url);
    }
}
