using Shuka.Core.Adapters;

namespace Shuka.Test;

/// <summary>
/// Tests for <see cref="JjwxcBrowse"/> and <see cref="JjwxcTagCatalog"/>.
/// </summary>
public class JjwxcBrowseTests
{
    private const string BookbaseHtml =
        "<html><body>" +
        "<table class=\"cytable\">" +
        "<tr><td class=\"sptd\">作者</td><td class=\"sptd\">作品</td><td class=\"sptd\">类型</td><td class=\"sptd\">进度</td><td class=\"sptd\">字数</td></tr>" +
        "<tr>" +
        "<td align=\"left\"><a href=\"oneauthor.php?authorid=1577672\">狐阳</a></td>" +
        "<td align=\"left\"><a class=\"track\" href=\"onebook.php?novelid=5271262\" title=\"简介：撩不死就往死里撩&#10;标签：穿越时空 相爱相杀 甜文 快穿 轻松\">专业剪红线[快穿]</a></td>" +
        "<td align=\"center\">原创-纯爱-近代现代-爱情-主攻</td>" +
        "<td align=\"center\"><font color=\"red\">完结</font></td>" +
        "<td align=\"right\">2707696</td>" +
        "</tr>" +
        "<tr>" +
        "<td align=\"left\"><a href=\"oneauthor.php?authorid=999\">路人作者</a></td>" +
        "<td align=\"left\"><a class=\"track\" href=\"onebook.php?novelid=123456\" title=\"简介：测试文案&#10;标签：强强 系统\">第二本测试</a></td>" +
        "<td align=\"center\">原创-纯爱-近代现代-爱情-主受</td>" +
        "<td align=\"center\">连载</td>" +
        "<td align=\"right\">5000</td>" +
        "</tr>" +
        "</table>" +
        "<div id=\"pageArea\"><a href=\"?page=2\">下一页</a>共 <font color=\"red\"> 61</font> 页, 当前为第 <font color=\"red\"> 1 </font>页</div>" +
        "</body></html>";

    [Fact]
    public void GetSearchUrl_UsesMainview3AndGbkEncodedKeywords()
    {
        var adapter = new JjwxcBrowse();
        string url = adapter.GetSearchUrl("快穿", page: 2);

        Assert.StartsWith("https://www.jjwxc.net/bookbase.php?", url);
        Assert.Contains("mainview3=3", url);
        Assert.Contains("searchkeywords=%BF%EC%B4%A9", url);
        Assert.Contains("page=2", url);
    }

    [Fact]
    public void ParseListing_ExtractsCoverUrl_EnglishTags_EnglishSummary_AndPagination()
    {
        var adapter = new JjwxcBrowse();
        var page = adapter.ParseListing(BookbaseHtml, adapter.GetSearchUrl("快穿", page: 1));

        Assert.Equal(2, page.Novels.Count);

        var first = page.Novels[0];
        Assert.Equal("专业剪红线[快穿]", first.Title);
        Assert.Equal("狐阳", first.Author);
        Assert.Equal("https://www.jjwxc.net/onebook.php?novelid=5271262", first.Url);
        Assert.Equal("https://i9-static.jjwxc.net/novelimage.php?novelid=5271262", first.CoverUrl);
        Assert.Equal("撩不死就往死里撩", first.Description);
        Assert.Contains("Original · BL · Modern · Romance · Seme (主攻)", first.Tags);
        Assert.Contains("Time Travel", first.Tags);
        Assert.Contains("Enemies to Lovers", first.Tags);
        Assert.Contains("Sweet", first.Tags);
        Assert.Contains("Quick Transmigration", first.Tags);
        Assert.Contains("Lighthearted", first.Tags);
        Assert.Equal("Completed · 2.7M chars", first.ChapterText);

        var second = page.Novels[1];
        Assert.Equal("https://i9-static.jjwxc.net/novelimage.php?novelid=123456", second.CoverUrl);
        Assert.Contains("Uke (主受)", second.Tags);
        Assert.Contains("Power Couple", second.Tags);
        Assert.Contains("System", second.Tags);
        Assert.Equal("Ongoing · 5k chars", second.ChapterText);

        Assert.True(page.HasNextPage);
        Assert.Equal(1, page.CurrentPage);
    }

    [Fact]
    public void ParseListing_LastPage_SetsHasNextPageFalse()
    {
        string lastPageHtml = BookbaseHtml
            .Replace("<a href=\"?page=2\">下一页</a>", "")
            .Replace("当前为第 <font color=\"red\"> 1 </font>页", "当前为第 <font color=\"red\"> 61 </font>页");

        var page = new JjwxcBrowse().ParseListing(lastPageHtml, "https://www.jjwxc.net/bookbase.php?page=61");

        Assert.False(page.HasNextPage);
        Assert.Equal(61, page.CurrentPage);
    }

    [Theory]
    [InlineData("专业剪红线[快穿]", "专业剪红线")]
    [InlineData("抢了男配就跑真刺激［快穿］", "抢了男配就跑真刺激")]
    [InlineData("《狩心游戏》", "狩心游戏")]
    [InlineData("[快穿]", "[快穿]")]
    public void ExtractMirrorSearchTitle_StripsBracketTags_WithFallback(string raw, string expected)
    {
        Assert.Equal(expected, JjwxcBrowse.ExtractMirrorSearchTitle(raw));
    }

    [Fact]
    public void JjwxcFilterState_DefaultsToZhugongAndCombinesCheckedGroups()
    {
        var state = new JjwxcFilterState();
        Assert.Contains("mainview3=3", state.PovKeys);

        state.PovKeys.Add("mainview5=5"); // also Switch
        state.OrientationKeys.Add("xx2=2");
        state.EraKeys.Add("sd1=1");
        state.TagIds.Add("125");
        state.TagIds.Add("19");
        state.MatchAllTags = true;
        state.FinishStatus = 2;
        state.SortType = 4;

        string url = state.BuildUrl("快穿", page: 2);
        Assert.Contains("mainview3=3", url);
        Assert.Contains("mainview5=5", url);
        Assert.Contains("xx2=2", url);
        Assert.Contains("sd1=1", url);
        Assert.Contains("bq=125,19", url);
        Assert.Contains("collectiontypes=ands", url);
        Assert.Contains("isfinish=2", url);
        Assert.Contains("sortType=4", url);
        Assert.Contains("searchkeywords=%BF%EC%B4%A9", url);
        Assert.Contains("page=2", url);
    }

    [Fact]
    public void ParseLiveTagsJsonP_ParsesTagsAndTranslatesToEnglish()
    {
        string jsonp = "shukaTagsCb([{\"tagid\":\"125\",\"tagname\":\"快穿\",\"hot\":\"1454622\"},{\"tagid\":\"19\",\"tagname\":\"强强\",\"hot\":4837339}])";
        var tags = JjwxcTagCatalog.ParseLiveTagsJsonP(jsonp);

        Assert.Equal(2, tags.Count);
        Assert.Equal("125", tags[0].Id);
        Assert.Equal("Quick Transmigration", tags[0].EnglishName);
        Assert.Equal("19", tags[1].Id);
        Assert.Equal("Power Couple", tags[1].EnglishName);
    }

    [Fact]
    public void JjwxcBrowse_IsRegisteredInDiscoverService_AndFiltersStayLockedToMainview3()
    {
        Assert.Contains(Shuka.Core.DiscoverService.Sources, s => s is JjwxcBrowse);

        var adapter = new JjwxcBrowse();
        Assert.NotNull(adapter.Filters);
        Assert.True(adapter.Filters!.Count >= 6);
        foreach (var filter in adapter.Filters)
        {
            string url = filter.UrlGenerator(1);
            Assert.Contains("mainview3=3", url);
        }
    }
}
