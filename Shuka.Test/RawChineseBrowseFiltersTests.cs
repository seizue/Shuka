using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Test;

public class RawChineseBrowseFiltersTests
{
    [Fact]
    public void Sto9FilterState_CombinesSortCategoryStatusAndPagination()
    {
        var state = new Sto9FilterState();
        Assert.True(state.IsDefault);
        Assert.Equal("https://sto9.com/novels/hot", state.BuildUrl(1));
        Assert.Equal("https://sto9.com/novels/newhot_0_0_2.html", state.BuildUrl(2));

        state.Sort = "weekvisit";
        state.Category = "5";
        state.Status = "1";
        Assert.Equal(3, state.ActiveFilterCount);
        Assert.Equal("https://sto9.com/novels/weekvisit_5_1_3.html", state.BuildUrl(3));

        state.Reset();
        Assert.True(state.IsDefault);
    }

    [Fact]
    public void ShubaFilterState_CombinesRankingCategoryStatusAndPagination()
    {
        var state = new ShubaFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal("https://www.69shuba.com/novels/monthvisit_0_0_1.htm", state.BuildUrl(1));

        state.Sort = "allvote";
        state.Category = "11";
        state.Status = "1";
        Assert.Equal(3, state.ActiveFilterCount);
        Assert.Equal("https://www.69shuba.com/novels/allvote_11_1_2.htm", state.BuildUrl(2));

        state.Reset();
        Assert.True(state.IsDefault);
    }

    [Fact]
    public void IshukuFilterState_CombinesSortStatusMultiGenresAndQuery()
    {
        var state = new IshukuFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal("https://ishuku.net/api/books?sort=popularity&page=1", state.BuildUrl());

        state.Sort = "words";
        state.Status = "completed";
        state.Genres.Add("gl");
        state.Genres.Add("主攻文");

        Assert.Equal(4, state.ActiveFilterCount);
        string url = state.BuildUrl("test", 2);
        Assert.Contains("q=test", url);
        Assert.Contains("sort=words", url);
        Assert.Contains("status=completed", url);
        Assert.Contains("genre=gl", url);
        Assert.Contains("genre=%E4%B8%BB%E6%94%BB%E6%96%87", url);
        Assert.Contains("page=2", url);

        state.Reset();
        Assert.True(state.IsDefault);
    }

    [Fact]
    public void YamiboFilterState_CombinesFilterSortAndPagination()
    {
        var state = new YamiboFilterState();
        Assert.True(state.IsDefault);
        Assert.Equal("https://www.yamibo.com/novel/list", state.BuildUrl(1));
        Assert.Equal("https://www.yamibo.com/novel/list?page=2&per-page=50", state.BuildUrl(2));

        state.Filter = "finish";
        state.Sort = "-viewCount";
        Assert.Equal(2, state.ActiveFilterCount);
        Assert.Equal("https://www.yamibo.com/novel/list?q=finish&sort=-viewCount", state.BuildUrl(1));
        Assert.Equal("https://www.yamibo.com/novel/list?q=finish&sort=-viewCount&page=3&per-page=50", state.BuildUrl(3));

        state.Reset();
        Assert.True(state.IsDefault);
    }

    [Fact]
    public void SingleTargetRawAdapters_ExposeValidOptionCatalogsAndUrls()
    {
        Assert.Equal("https://www.52shuku.net/Tags/ZhuGongWen_BL/", ShukuBrowse.BuildUrlForKey("Tags/ZhuGongWen_BL", 1));
        Assert.Equal("https://www.52shuku.net/Tags/ZhuGongWen_BL/index_2.html", ShukuBrowse.BuildUrlForKey("Tags/ZhuGongWen_BL", 2));
        Assert.Equal("https://www.52shuku.net/tuijian/30day_DanMei_Top100.html", ShukuBrowse.BuildUrlForKey("tuijian/30day_DanMei_Top100", 1));

        Assert.Equal("https://www.shubaow.net/top/monthvisit/", ShubaowBrowse.BuildUrlForKey("top/monthvisit", 1));
        Assert.Equal("https://www.shubaow.net/list/2/3.html", ShubaowBrowse.BuildUrlForKey("list/2", 3));

        Assert.Equal("https://www.dmxs.org/", DmxsBrowse.BuildUrlForKey("hot", 2));
        Assert.Equal("https://www.dmxs.org/HighRating/index_2.html", DmxsBrowse.BuildUrlForKey("HighRating", 2));

        Assert.Equal("https://m.fushuw.org/lastdate/", new FushuwBrowse().GetRecentUrl(1));
        Assert.Equal("https://m.fushuw.org/lastdate/index_2.html", FushuwBrowse.BuildUrlForKey("lastdate", 2));
        Assert.Equal("https://m.fushuw.org/bzremenmonth/", FushuwBrowse.BuildUrlForKey("bzremenmonth", 1));
        Assert.Equal("https://m.fushuw.org/wucpxiang/index_2.html", FushuwBrowse.BuildUrlForKey("wucpxiang", 2));

        Assert.Equal("https://jpxs123.com/khjj/", JpxsBrowse.BuildUrlForKey("khjj", 1));
        Assert.Equal("https://jpxs123.com/khjj/index_2.html", JpxsBrowse.BuildUrlForKey("khjj", 2));

        Assert.Equal("https://www.quanben.io/c/danmei.html", QuanbenBrowse.BuildUrlForKey("danmei", 1));
        Assert.Equal("https://www.quanben.io/c/danmei_2.html", QuanbenBrowse.BuildUrlForKey("danmei", 2));
        Assert.Equal(18, QuanbenBrowse.PopularGenreOptions.Count + QuanbenBrowse.MoreGenreOptions.Count);

        Assert.Equal("https://czbooks.net/c/wangyou/3", CzBooksBrowse.BuildUrlForKey("wangyou", 3));
        Assert.Equal("https://www.xbanxia.cc/list/5_2.html", XbanxiaBrowse.BuildUrlForKey("5", 2));
        Assert.Equal("https://www.biquge.tw/sort/2.html", BiqugeTwBrowse.BuildUrlForKey("", 2));
        Assert.Equal("https://www.biquge.tw/sort/xuanhuan/2.html", BiqugeTwBrowse.BuildUrlForKey("xuanhuan", 2));

        var singleState = new SingleTargetFilterState("xiandaidushi");
        Assert.True(singleState.IsDefault);
        singleState.SelectedKey = "Tags/ZhuGongWen_BL";
        Assert.Equal(1, singleState.ActiveFilterCount);
        singleState.Reset();
        Assert.True(singleState.IsDefault);
    }
}
