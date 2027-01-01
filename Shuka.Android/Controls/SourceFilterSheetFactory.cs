using Shuka.Android.Pages;
using Shuka.Core;
using Shuka.Core.Adapters;

namespace Shuka.Android.Controls;

/// <summary>
/// Builds source-specific <see cref="ISourceFilterSheetController"/> instances for sources that
/// support combinable filter groups and top-bar filter pills.
/// </summary>
internal static class SourceFilterSheetFactory
{
    public static ISourceFilterSheetController? TryCreate(
        SourceBrowsePage page,
        IBrowsableAdapter source,
        Func<Task> onFilterChangedAsync)
    {
        return source switch
        {
            MtlNovelBrowse => CreateMtlNovelController(page, onFilterChangedAsync),
            WtrLabBrowse => CreateWtrLabController(page, onFilterChangedAsync),
            MtlverseBrowse => CreateMtlverseController(page, onFilterChangedAsync),
            NoveldexBrowse => CreateNoveldexController(page, onFilterChangedAsync),
            Sto9Browse => CreateSto9Controller(page, onFilterChangedAsync),
            ShubaBrowse => CreateShubaController(page, onFilterChangedAsync),
            IshukuBrowse => CreateIshukuController(page, onFilterChangedAsync),
            YamiboBrowse => CreateYamiboController(page, onFilterChangedAsync),
            ShukuBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "52shuku Filters",
                defaultKey: "xiandaidushi",
                popularKey: "yanqing",
                recentLabel: "Recent",
                popularLabel: "Popular",
                extraPresetLabel: "Top 500",
                extraPresetKey: "tuijian/gl_top",
                buildUrl: ShukuBrowse.BuildUrlForKey,
                groups:
                [
                    ("category", "Categories", true, false, ShukuBrowse.CategoryOptions),
                    ("ranking", "Rankings", false, false, ShukuBrowse.RankingOptions),
                    ("bl_tags", "BL Tags", true, true, ShukuBrowse.BlTagOptions),
                    ("bg_tags", "Romance / BG Tags", false, true, ShukuBrowse.BgTagOptions),
                ],
                onFilterChangedAsync),
            ShubaowBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "Shubaow Filters",
                defaultKey: "top/postdate",
                popularKey: "top/monthvisit",
                recentLabel: "Recent",
                popularLabel: "Popular",
                extraPresetLabel: null,
                extraPresetKey: null,
                buildUrl: ShubaowBrowse.BuildUrlForKey,
                groups:
                [
                    ("ranking", "Rankings", true, false, ShubaowBrowse.RankingOptions),
                    ("category", "Categories", true, false, ShubaowBrowse.CategoryOptions),
                ],
                onFilterChangedAsync),
            DmxsBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "DMXS Filters",
                defaultKey: "news_last",
                popularKey: "hot",
                recentLabel: "Recent",
                popularLabel: "Popular",
                extraPresetLabel: "High Rating",
                extraPresetKey: "HighRating",
                buildUrl: DmxsBrowse.BuildUrlForKey,
                groups:
                [
                    ("browse", "Browse & Rankings", false, false, DmxsBrowse.BrowseOptions),
                    ("category", "Categories", true, false, DmxsBrowse.CategoryOptions),
                ],
                onFilterChangedAsync),
            FushuwBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "Fushuw Filters",
                defaultKey: "lastdate",
                popularKey: "bzremenmonth",
                recentLabel: "Recent",
                popularLabel: "Popular",
                extraPresetLabel: null,
                extraPresetKey: null,
                buildUrl: FushuwBrowse.BuildUrlForKey,
                groups:
                [
                    ("ranking", "Rankings", true, false, FushuwBrowse.RankingOptions),
                    ("category", "Categories", true, false, FushuwBrowse.CategoryOptions),
                ],
                onFilterChangedAsync),
            JpxsBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "JPXS Filters",
                defaultKey: "book",
                popularKey: "dsxs",
                recentLabel: "Recent",
                popularLabel: "Urban",
                extraPresetLabel: null,
                extraPresetKey: null,
                buildUrl: JpxsBrowse.BuildUrlForKey,
                groups:
                [
                    ("browse", "Browse", false, false, JpxsBrowse.BrowseOptions),
                    ("category", "Categories", true, false, JpxsBrowse.CategoryOptions),
                ],
                onFilterChangedAsync),
            QuanbenBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "Quanben Filters",
                defaultKey: "xuanhuan",
                popularKey: "dushi",
                recentLabel: "Recent",
                popularLabel: "Popular",
                extraPresetLabel: null,
                extraPresetKey: null,
                buildUrl: QuanbenBrowse.BuildUrlForKey,
                groups:
                [
                    ("popular_genres", "Popular Genres", true, false, QuanbenBrowse.PopularGenreOptions),
                    ("more_genres", "More Genres", true, true, QuanbenBrowse.MoreGenreOptions),
                ],
                onFilterChangedAsync),
            CzBooksBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "CZBooks Filters",
                defaultKey: "all",
                popularKey: "favorite",
                recentLabel: "Popular",
                popularLabel: "Bookmarked",
                extraPresetLabel: "Completed",
                extraPresetKey: "finish",
                buildUrl: CzBooksBrowse.BuildUrlForKey,
                groups:
                [
                    ("ranking", "Rankings & Lists", true, false, CzBooksBrowse.RankingOptions),
                    ("genre", "Genres & Demographics", true, true, CzBooksBrowse.GenreOptions),
                ],
                onFilterChangedAsync),
            XbanxiaBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "Xbanxia Filters",
                defaultKey: "1",
                popularKey: "2",
                recentLabel: "BL / Fanfic",
                popularLabel: "Male Lead",
                extraPresetLabel: null,
                extraPresetKey: null,
                buildUrl: XbanxiaBrowse.BuildUrlForKey,
                groups:
                [
                    ("category", "Categories", true, false, XbanxiaBrowse.CategoryOptions),
                ],
                onFilterChangedAsync),
            BiqugeTwBrowse => CreateSingleTargetController(
                page,
                sheetTitle: "Biquge.tw Filters",
                defaultKey: "",
                popularKey: "xuanhuan",
                recentLabel: "All",
                popularLabel: "Fantasy",
                extraPresetLabel: null,
                extraPresetKey: null,
                buildUrl: BiqugeTwBrowse.BuildUrlForKey,
                groups:
                [
                    ("category", "Categories", true, false, BiqugeTwBrowse.CategoryOptions),
                ],
                onFilterChangedAsync),
            _ => null,
        };
    }

    private static ISourceFilterSheetController CreateMtlNovelController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        static IReadOnlyList<BrowseFilterOption> ConvertOptions(IReadOnlyList<MtlNovelFilterOption> items)
            => items.Select(i => new BrowseFilterOption(i.Value, i.Label)).ToArray();

        var orderByOpts = ConvertOptions(MtlNovelBrowse.OrderByOptions);
        var orderOpts = ConvertOptions(MtlNovelBrowse.OrderOptions);
        var statusOpts = ConvertOptions(MtlNovelBrowse.StatusOptions);
        var genreOpts = ConvertOptions(MtlNovelBrowse.GenreOptions);

        return new GroupedFilterSheetController<MtlNovelFilterState>(
            page,
            sheetTitle: "MTL-Novel Filters",
            initialState: new MtlNovelFilterState(),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                string sort = GroupedFilterSheetController<MtlNovelFilterState>.LookupLabel(orderByOpts, s.OrderBy, "Date");
                string dir = string.Equals(s.Order, "asc", StringComparison.Ordinal) ? "Asc" : "Desc";
                string status = GroupedFilterSheetController<MtlNovelFilterState>.LookupLabel(statusOpts, s.Status, "All");
                string genre = GroupedFilterSheetController<MtlNovelFilterState>.LookupLabel(genreOpts, s.Genre, "All");
                return $"{sort} ({dir}) · {status} · {genre}";
            },
            buildUrl: (s, _, p) => s.BuildUrl(p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "orderby",
                    Title = "Order By",
                    Options = orderByOpts,
                    DefaultSingleValue = "date",
                    GetSingleValue = () => s.OrderBy,
                    SetSingleValue = v => s.OrderBy = v,
                },
                new FilterGroupSpec
                {
                    Key = "order",
                    Title = "Order",
                    Options = orderOpts,
                    DefaultSingleValue = "desc",
                    GetSingleValue = () => s.Order,
                    SetSingleValue = v => s.Order = v,
                },
                new FilterGroupSpec
                {
                    Key = "status",
                    Title = "Status",
                    Options = statusOpts,
                    DefaultSingleValue = "all",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Status,
                    SetSingleValue = v => s.Status = v,
                },
                new FilterGroupSpec
                {
                    Key = "genre",
                    Title = "Genres",
                    Options = genreOpts,
                    DefaultSingleValue = "",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Genre,
                    SetSingleValue = v => s.Genre = v,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Recent",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Popular",
                    () => !s.IsDailyRank &&
                          string.Equals(s.OrderBy, "view", StringComparison.Ordinal) &&
                          string.Equals(s.Order, "desc", StringComparison.Ordinal) &&
                          string.Equals(s.Status, "all", StringComparison.Ordinal) &&
                          string.IsNullOrEmpty(s.Genre),
                    () => { s.Reset(); s.OrderBy = "view"; }),
                new TopBarPresetSpec(
                    "Daily Rank",
                    () => s.IsDailyRank,
                    () => { s.Reset(); s.IsDailyRank = true; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "status",
                    () => !s.IsDailyRank && !string.Equals(s.Status, "all", StringComparison.Ordinal)
                        ? $"Status: {GroupedFilterSheetController<MtlNovelFilterState>.LookupLabel(statusOpts, s.Status, "All")}"
                        : "Status",
                    () => !s.IsDailyRank && !string.Equals(s.Status, "all", StringComparison.Ordinal)),
                new TopBarGroupPillSpec(
                    "genre",
                    () => !s.IsDailyRank && !string.IsNullOrEmpty(s.Genre)
                        ? $"Genre: {GroupedFilterSheetController<MtlNovelFilterState>.LookupLabel(genreOpts, s.Genre, "All")}"
                        : "Genre",
                    () => !s.IsDailyRank && !string.IsNullOrEmpty(s.Genre)),
                new TopBarGroupPillSpec(
                    "orderby",
                    () =>
                    {
                        string lbl = GroupedFilterSheetController<MtlNovelFilterState>.LookupLabel(orderByOpts, s.OrderBy, "Date");
                        string arrow = string.Equals(s.Order, "asc", StringComparison.Ordinal) ? "↑" : "↓";
                        return $"Sort: {lbl} {arrow}";
                    },
                    () => !s.IsDailyRank &&
                          (!string.Equals(s.OrderBy, "date", StringComparison.Ordinal) ||
                           !string.Equals(s.Order, "desc", StringComparison.Ordinal)),
                    FocusKeys: ["orderby", "order"]),
            ],
            onApplyAsync: onApplyAsync,
            prepareDraftForOpen: s => s.IsDailyRank = false,
            prepareDraftForApply: s => s.IsDailyRank = false);
    }

    private static ISourceFilterSheetController CreateWtrLabController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<WtrLabFilterState>(
            page,
            sheetTitle: "WTR-Lab Filters",
            initialState: new WtrLabFilterState(),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                string sort = GroupedFilterSheetController<WtrLabFilterState>.LookupLabel(WtrLabBrowse.OrderByOptions, s.OrderBy, "Addition Date");
                string dir = string.Equals(s.Order, "asc", StringComparison.Ordinal) ? "Asc" : "Desc";
                string status = GroupedFilterSheetController<WtrLabFilterState>.LookupLabel(WtrLabBrowse.StatusOptions, s.Status, "All");
                string genre = GroupedFilterSheetController<WtrLabFilterState>.LookupLabel(WtrLabBrowse.GenreOptions, s.Genre, "All");
                return $"{sort} ({dir}) · {status} · {genre}";
            },
            buildUrl: (s, _, p) => s.BuildUrl(p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "orderby",
                    Title = "Order By",
                    Options = WtrLabBrowse.OrderByOptions,
                    DefaultSingleValue = "date",
                    GetSingleValue = () => s.OrderBy,
                    SetSingleValue = v => s.OrderBy = v,
                },
                new FilterGroupSpec
                {
                    Key = "order",
                    Title = "Order",
                    Options = WtrLabBrowse.OrderOptions,
                    DefaultSingleValue = "desc",
                    GetSingleValue = () => s.Order,
                    SetSingleValue = v => s.Order = v,
                },
                new FilterGroupSpec
                {
                    Key = "status",
                    Title = "Status",
                    Options = WtrLabBrowse.StatusOptions,
                    DefaultSingleValue = "all",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Status,
                    SetSingleValue = v => s.Status = v,
                },
                new FilterGroupSpec
                {
                    Key = "genre",
                    Title = "Genres",
                    Options = WtrLabBrowse.GenreOptions,
                    DefaultSingleValue = "",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Genre,
                    SetSingleValue = v => s.Genre = v,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "All",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Popular",
                    () => s.IsAllTimeRanking,
                    () => { s.Reset(); s.IsAllTimeRanking = true; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "status",
                    () => !s.IsAllTimeRanking && !string.Equals(s.Status, "all", StringComparison.Ordinal)
                        ? $"Status: {GroupedFilterSheetController<WtrLabFilterState>.LookupLabel(WtrLabBrowse.StatusOptions, s.Status, "All")}"
                        : "Status",
                    () => !s.IsAllTimeRanking && !string.Equals(s.Status, "all", StringComparison.Ordinal)),
                new TopBarGroupPillSpec(
                    "genre",
                    () => !s.IsAllTimeRanking && !string.IsNullOrEmpty(s.Genre)
                        ? $"Genre: {GroupedFilterSheetController<WtrLabFilterState>.LookupLabel(WtrLabBrowse.GenreOptions, s.Genre, "All")}"
                        : "Genre",
                    () => !s.IsAllTimeRanking && !string.IsNullOrEmpty(s.Genre)),
                new TopBarGroupPillSpec(
                    "orderby",
                    () =>
                    {
                        string lbl = GroupedFilterSheetController<WtrLabFilterState>.LookupLabel(WtrLabBrowse.OrderByOptions, s.OrderBy, "Addition Date");
                        string arrow = string.Equals(s.Order, "asc", StringComparison.Ordinal) ? "↑" : "↓";
                        return $"Sort: {lbl} {arrow}";
                    },
                    () => !s.IsAllTimeRanking &&
                          (!string.Equals(s.OrderBy, "date", StringComparison.Ordinal) ||
                           !string.Equals(s.Order, "desc", StringComparison.Ordinal)),
                    FocusKeys: ["orderby", "order"]),
            ],
            onApplyAsync: onApplyAsync,
            prepareDraftForOpen: s => s.IsAllTimeRanking = false,
            prepareDraftForApply: s => s.IsAllTimeRanking = false);
    }

    private static ISourceFilterSheetController CreateMtlverseController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<MtlverseFilterState>(
            page,
            sheetTitle: "MTLverse Filters",
            initialState: new MtlverseFilterState(),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                string scope = !string.IsNullOrEmpty(s.Fandom)
                    ? $"Fandom: {GroupedFilterSheetController<MtlverseFilterState>.LookupLabel(MtlverseBrowse.FandomOptions, s.Fandom, "All")}"
                    : GroupedFilterSheetController<MtlverseFilterState>.LookupLabel(MtlverseBrowse.CollectionOptions, s.Collection, "All");
                string sort = GroupedFilterSheetController<MtlverseFilterState>.LookupLabel(MtlverseBrowse.OrderByOptions, s.OrderBy, "Updated");
                string dir = string.Equals(s.Order, "asc", StringComparison.Ordinal) ? "Asc" : "Desc";
                return $"{scope} · {sort} ({dir})";
            },
            buildUrl: (s, _, p) => s.BuildUrl(p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "collection",
                    Title = "Genre / Category",
                    Options = MtlverseBrowse.CollectionOptions,
                    DefaultSingleValue = "",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Collection,
                    SetSingleValue = v =>
                    {
                        s.Collection = v;
                        if (!string.IsNullOrEmpty(v))
                            s.Fandom = "";
                    },
                },
                new FilterGroupSpec
                {
                    Key = "fandom",
                    Title = "Fandom",
                    Options = MtlverseBrowse.FandomOptions,
                    DefaultSingleValue = "",
                    GetSingleValue = () => s.Fandom,
                    SetSingleValue = v =>
                    {
                        s.Fandom = v;
                        if (!string.IsNullOrEmpty(v))
                            s.Collection = "";
                    },
                },
                new FilterGroupSpec
                {
                    Key = "orderby",
                    Title = "Order By",
                    Options = MtlverseBrowse.OrderByOptions,
                    DefaultSingleValue = "modified",
                    GetSingleValue = () => s.OrderBy,
                    SetSingleValue = v => s.OrderBy = v,
                },
                new FilterGroupSpec
                {
                    Key = "order",
                    Title = "Order",
                    Options = MtlverseBrowse.OrderOptions,
                    DefaultSingleValue = "desc",
                    GetSingleValue = () => s.Order,
                    SetSingleValue = v => s.Order = v,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Recent",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Popular",
                    () => string.IsNullOrEmpty(s.Collection) &&
                          string.IsNullOrEmpty(s.Fandom) &&
                          string.Equals(s.OrderBy, "comment_count", StringComparison.Ordinal) &&
                          string.Equals(s.Order, "desc", StringComparison.Ordinal),
                    () => { s.Reset(); s.OrderBy = "comment_count"; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "collection",
                    () => !string.IsNullOrEmpty(s.Collection)
                        ? $"Genre: {GroupedFilterSheetController<MtlverseFilterState>.LookupLabel(MtlverseBrowse.CollectionOptions, s.Collection, "All")}"
                        : "Genre",
                    () => !string.IsNullOrEmpty(s.Collection)),
                new TopBarGroupPillSpec(
                    "fandom",
                    () => !string.IsNullOrEmpty(s.Fandom)
                        ? $"Fandom: {GroupedFilterSheetController<MtlverseFilterState>.LookupLabel(MtlverseBrowse.FandomOptions, s.Fandom, "All")}"
                        : "Fandom",
                    () => !string.IsNullOrEmpty(s.Fandom)),
                new TopBarGroupPillSpec(
                    "orderby",
                    () =>
                    {
                        string lbl = GroupedFilterSheetController<MtlverseFilterState>.LookupLabel(MtlverseBrowse.OrderByOptions, s.OrderBy, "Updated");
                        string arrow = string.Equals(s.Order, "asc", StringComparison.Ordinal) ? "↑" : "↓";
                        return $"Sort: {lbl} {arrow}";
                    },
                    () => !string.Equals(s.OrderBy, "modified", StringComparison.Ordinal) ||
                          !string.Equals(s.Order, "desc", StringComparison.Ordinal),
                    FocusKeys: ["orderby", "order"]),
            ],
            onApplyAsync: onApplyAsync);
    }

    private static ISourceFilterSheetController CreateNoveldexController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<NoveldexFilterState>(
            page,
            sheetTitle: "NovelDex Filters",
            initialState: new NoveldexFilterState(),
            supportsSearchWithFilters: true,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                int total = s.ActiveFilterCount;
                return total == 0
                    ? "No filters selected (all novels)"
                    : $"{total} filter{(total == 1 ? "" : "s")} selected";
            },
            buildUrl: (s, q, p) => s.BuildUrl(q, p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "sort",
                    Title = "Sort By",
                    Options = NoveldexBrowse.SortOptions,
                    DefaultSingleValue = "recently-updated",
                    GetSingleValue = () => s.Sort,
                    SetSingleValue = v => s.Sort = v,
                },
                new FilterGroupSpec
                {
                    Key = "status",
                    Title = "Status",
                    Options = NoveldexBrowse.StatusOptions,
                    DefaultSingleValue = "",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Status,
                    SetSingleValue = v => s.Status = v,
                },
                new FilterGroupSpec
                {
                    Key = "type",
                    Title = "Types",
                    IsMultiSelect = true,
                    Options = NoveldexBrowse.TypeOptions,
                    GetMultiSet = () => s.Types,
                },
                new FilterGroupSpec
                {
                    Key = "genre",
                    Title = "Genres",
                    IsMultiSelect = true,
                    Searchable = true,
                    DefaultExpanded = true,
                    Options = NoveldexBrowse.GenreOptions,
                    GetMultiSet = () => s.Genres,
                },
                new FilterGroupSpec
                {
                    Key = "tag",
                    Title = "Tags",
                    IsMultiSelect = true,
                    Searchable = true,
                    Options = NoveldexBrowse.TagOptions,
                    GetMultiSet = () => s.Tags,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Recent",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Popular",
                    () => string.Equals(s.Sort, "popular", StringComparison.Ordinal) &&
                          string.IsNullOrEmpty(s.Status) &&
                          s.Types.Count == 0 &&
                          s.Genres.Count == 0 &&
                          s.Tags.Count == 0,
                    () => { s.Reset(); s.Sort = "popular"; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "genre",
                    () => FormatMultiSummary("Genres", s.Genres, NoveldexBrowse.GenreOptions),
                    () => s.Genres.Count > 0),
                new TopBarGroupPillSpec(
                    "tag",
                    () => FormatMultiSummary("Tags", s.Tags, NoveldexBrowse.TagOptions),
                    () => s.Tags.Count > 0),
                new TopBarGroupPillSpec(
                    "status",
                    () => !string.IsNullOrEmpty(s.Status) ? $"Status: {s.Status}" : "Status",
                    () => !string.IsNullOrEmpty(s.Status)),
                new TopBarGroupPillSpec(
                    "type",
                    () => FormatMultiSummary("Types", s.Types, NoveldexBrowse.TypeOptions),
                    () => s.Types.Count > 0),
                new TopBarGroupPillSpec(
                    "sort",
                    () => $"Sort: {GroupedFilterSheetController<NoveldexFilterState>.LookupLabel(NoveldexBrowse.SortOptions, s.Sort, "Recently Updated")}",
                    () => !string.Equals(s.Sort, "recently-updated", StringComparison.Ordinal)),
            ],
            onApplyAsync: onApplyAsync);
    }

    private static ISourceFilterSheetController CreateSto9Controller(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<Sto9FilterState>(
            page,
            sheetTitle: "Sto9 Filters",
            initialState: new Sto9FilterState(),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                string sort = GroupedFilterSheetController<Sto9FilterState>.LookupLabel(Sto9Browse.SortOptions, s.Sort, "Hot & New");
                string status = GroupedFilterSheetController<Sto9FilterState>.LookupLabel(Sto9Browse.StatusOptions, s.Status, "All");
                string cat = GroupedFilterSheetController<Sto9FilterState>.LookupLabel(Sto9Browse.CategoryOptions, s.Category, "All");
                return $"{sort} · {status} · {cat}";
            },
            buildUrl: (s, _, p) => s.BuildUrl(p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "sort",
                    Title = "Sort / Ranking",
                    Options = Sto9Browse.SortOptions,
                    DefaultSingleValue = "newhot",
                    GetSingleValue = () => s.Sort,
                    SetSingleValue = v => s.Sort = v,
                },
                new FilterGroupSpec
                {
                    Key = "status",
                    Title = "Status",
                    Options = Sto9Browse.StatusOptions,
                    DefaultSingleValue = "0",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Status,
                    SetSingleValue = v => s.Status = v,
                },
                new FilterGroupSpec
                {
                    Key = "category",
                    Title = "Categories",
                    Options = Sto9Browse.CategoryOptions,
                    DefaultSingleValue = "0",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Category,
                    SetSingleValue = v => s.Category = v,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Hot & New",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Popular",
                    () => string.Equals(s.Sort, "weekvisit", StringComparison.Ordinal) &&
                          string.Equals(s.Category, "0", StringComparison.Ordinal) &&
                          string.Equals(s.Status, "0", StringComparison.Ordinal),
                    () => { s.Reset(); s.Sort = "weekvisit"; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "category",
                    () => !string.Equals(s.Category, "0", StringComparison.Ordinal)
                        ? $"Category: {GroupedFilterSheetController<Sto9FilterState>.LookupLabel(Sto9Browse.CategoryOptions, s.Category, "All")}"
                        : "Category",
                    () => !string.Equals(s.Category, "0", StringComparison.Ordinal)),
                new TopBarGroupPillSpec(
                    "status",
                    () => !string.Equals(s.Status, "0", StringComparison.Ordinal) ? "Status: Completed" : "Status",
                    () => !string.Equals(s.Status, "0", StringComparison.Ordinal)),
                new TopBarGroupPillSpec(
                    "sort",
                    () => $"Sort: {GroupedFilterSheetController<Sto9FilterState>.LookupLabel(Sto9Browse.SortOptions, s.Sort, "Hot & New")}",
                    () => !string.Equals(s.Sort, "newhot", StringComparison.Ordinal)),
            ],
            onApplyAsync: onApplyAsync);
    }

    private static ISourceFilterSheetController CreateShubaController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<ShubaFilterState>(
            page,
            sheetTitle: "69shuba Filters",
            initialState: new ShubaFilterState(),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                string sort = GroupedFilterSheetController<ShubaFilterState>.LookupLabel(ShubaBrowse.SortOptions, s.Sort, "Monthly Views");
                string status = GroupedFilterSheetController<ShubaFilterState>.LookupLabel(ShubaBrowse.StatusOptions, s.Status, "All");
                string cat = GroupedFilterSheetController<ShubaFilterState>.LookupLabel(ShubaBrowse.CategoryOptions, s.Category, "All");
                return $"{sort} · {status} · {cat}";
            },
            buildUrl: (s, _, p) => s.BuildUrl(p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "sort",
                    Title = "Ranking / Sort",
                    Options = ShubaBrowse.SortOptions,
                    DefaultSingleValue = "monthvisit",
                    GetSingleValue = () => s.Sort,
                    SetSingleValue = v => s.Sort = v,
                },
                new FilterGroupSpec
                {
                    Key = "status",
                    Title = "Status",
                    Options = ShubaBrowse.StatusOptions,
                    DefaultSingleValue = "0",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Status,
                    SetSingleValue = v => s.Status = v,
                },
                new FilterGroupSpec
                {
                    Key = "category",
                    Title = "Categories",
                    Options = ShubaBrowse.CategoryOptions,
                    DefaultSingleValue = "0",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Category,
                    SetSingleValue = v => s.Category = v,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Popular",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Recent",
                    () => string.Equals(s.Sort, "lastupdate", StringComparison.Ordinal) &&
                          string.Equals(s.Category, "0", StringComparison.Ordinal) &&
                          string.Equals(s.Status, "0", StringComparison.Ordinal),
                    () => { s.Reset(); s.Sort = "lastupdate"; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "category",
                    () => !string.Equals(s.Category, "0", StringComparison.Ordinal)
                        ? $"Category: {GroupedFilterSheetController<ShubaFilterState>.LookupLabel(ShubaBrowse.CategoryOptions, s.Category, "All")}"
                        : "Category",
                    () => !string.Equals(s.Category, "0", StringComparison.Ordinal)),
                new TopBarGroupPillSpec(
                    "status",
                    () => !string.Equals(s.Status, "0", StringComparison.Ordinal) ? "Status: Completed" : "Status",
                    () => !string.Equals(s.Status, "0", StringComparison.Ordinal)),
                new TopBarGroupPillSpec(
                    "sort",
                    () => $"Sort: {GroupedFilterSheetController<ShubaFilterState>.LookupLabel(ShubaBrowse.SortOptions, s.Sort, "Monthly Views")}",
                    () => !string.Equals(s.Sort, "monthvisit", StringComparison.Ordinal)),
            ],
            onApplyAsync: onApplyAsync);
    }

    private static ISourceFilterSheetController CreateIshukuController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<IshukuFilterState>(
            page,
            sheetTitle: "Ishuku Filters",
            initialState: new IshukuFilterState(),
            supportsSearchWithFilters: true,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                int total = s.ActiveFilterCount;
                return total == 0
                    ? "Popular · All genres & tags"
                    : $"{total} filter{(total == 1 ? "" : "s")} selected";
            },
            buildUrl: (s, q, p) => s.BuildUrl(q, p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "sort",
                    Title = "Sort By",
                    Options = IshukuBrowse.SortOptions,
                    DefaultSingleValue = "popularity",
                    GetSingleValue = () => s.Sort,
                    SetSingleValue = v => s.Sort = v,
                },
                new FilterGroupSpec
                {
                    Key = "status",
                    Title = "Status",
                    Options = IshukuBrowse.StatusOptions,
                    DefaultSingleValue = "",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Status,
                    SetSingleValue = v => s.Status = v,
                },
                new FilterGroupSpec
                {
                    Key = "genre",
                    Title = "Genres & Tags",
                    IsMultiSelect = true,
                    Searchable = true,
                    DefaultExpanded = true,
                    Options = IshukuBrowse.GenreOptions,
                    GetMultiSet = () => s.Genres,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Popular",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Recent",
                    () => string.Equals(s.Sort, "updated", StringComparison.Ordinal) &&
                          string.IsNullOrEmpty(s.Status) &&
                          s.Genres.Count == 0,
                    () => { s.Reset(); s.Sort = "updated"; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "genre",
                    () => FormatMultiSummary("Genres & Tags", s.Genres, IshukuBrowse.GenreOptions),
                    () => s.Genres.Count > 0),
                new TopBarGroupPillSpec(
                    "status",
                    () => !string.IsNullOrEmpty(s.Status)
                        ? $"Status: {GroupedFilterSheetController<IshukuFilterState>.LookupLabel(IshukuBrowse.StatusOptions, s.Status, "Any")}"
                        : "Status",
                    () => !string.IsNullOrEmpty(s.Status)),
                new TopBarGroupPillSpec(
                    "sort",
                    () => $"Sort: {GroupedFilterSheetController<IshukuFilterState>.LookupLabel(IshukuBrowse.SortOptions, s.Sort, "Popular")}",
                    () => !string.Equals(s.Sort, "popularity", StringComparison.Ordinal)),
            ],
            onApplyAsync: onApplyAsync);
    }

    private static ISourceFilterSheetController CreateYamiboController(
        SourceBrowsePage page,
        Func<Task> onApplyAsync)
    {
        return new GroupedFilterSheetController<YamiboFilterState>(
            page,
            sheetTitle: "Yamibo Filters",
            initialState: new YamiboFilterState(),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
            {
                string filter = GroupedFilterSheetController<YamiboFilterState>.LookupLabel(YamiboBrowse.FilterOptions, s.Filter, "All Works");
                string sort = GroupedFilterSheetController<YamiboFilterState>.LookupLabel(YamiboBrowse.SortOptions, s.Sort, "Recently Updated");
                return $"{filter} · {sort}";
            },
            buildUrl: (s, _, p) => s.BuildUrl(p),
            buildGroupSpecs: s =>
            [
                new FilterGroupSpec
                {
                    Key = "filter",
                    Title = "Work Type / Status",
                    Options = YamiboBrowse.FilterOptions,
                    DefaultSingleValue = "",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Filter,
                    SetSingleValue = v => s.Filter = v,
                },
                new FilterGroupSpec
                {
                    Key = "sort",
                    Title = "Sort By",
                    Options = YamiboBrowse.SortOptions,
                    DefaultSingleValue = "-updated_at",
                    DefaultExpanded = true,
                    GetSingleValue = () => s.Sort,
                    SetSingleValue = v => s.Sort = v,
                },
            ],
            buildPresets: s =>
            [
                new TopBarPresetSpec(
                    "Recent",
                    () => s.IsDefault,
                    () => s.Reset()),
                new TopBarPresetSpec(
                    "Popular",
                    () => string.IsNullOrEmpty(s.Filter) &&
                          string.Equals(s.Sort, "-viewCount", StringComparison.Ordinal),
                    () => { s.Reset(); s.Sort = "-viewCount"; }),
            ],
            buildGroupPills: s =>
            [
                new TopBarGroupPillSpec(
                    "filter",
                    () => !string.IsNullOrEmpty(s.Filter)
                        ? GroupedFilterSheetController<YamiboFilterState>.LookupLabel(YamiboBrowse.FilterOptions, s.Filter, "All Works")
                        : "Type & Status",
                    () => !string.IsNullOrEmpty(s.Filter)),
                new TopBarGroupPillSpec(
                    "sort",
                    () => $"Sort: {GroupedFilterSheetController<YamiboFilterState>.LookupLabel(YamiboBrowse.SortOptions, s.Sort, "Recently Updated")}",
                    () => !string.Equals(s.Sort, "-updated_at", StringComparison.Ordinal)),
            ],
            onApplyAsync: onApplyAsync);
    }

    private static ISourceFilterSheetController CreateSingleTargetController(
        SourceBrowsePage page,
        string sheetTitle,
        string defaultKey,
        string popularKey,
        string recentLabel,
        string popularLabel,
        string? extraPresetLabel,
        string? extraPresetKey,
        Func<string, int, string> buildUrl,
        IReadOnlyList<(string Key, string Title, bool DefaultExpanded, bool Searchable, IReadOnlyList<BrowseFilterOption> Options)> groups,
        Func<Task> onApplyAsync)
    {
        var allOptions = groups.SelectMany(g => g.Options).ToArray();

        return new GroupedFilterSheetController<SingleTargetFilterState>(
            page,
            sheetTitle: sheetTitle,
            initialState: new SingleTargetFilterState(defaultKey),
            supportsSearchWithFilters: false,
            cloneState: s => s.Clone(),
            copyState: (src, dst) => dst.CopyFrom(src),
            resetState: s => s.Reset(),
            countActive: s => s.ActiveFilterCount,
            formatDraftSubtitle: s =>
                $"Selected: {GroupedFilterSheetController<SingleTargetFilterState>.LookupLabel(allOptions, s.SelectedKey, recentLabel)}",
            buildUrl: (s, _, p) => buildUrl(s.SelectedKey, p),
            buildGroupSpecs: s => groups.Select(g => new FilterGroupSpec
            {
                Key = g.Key,
                Title = g.Title,
                Options = g.Options,
                DefaultSingleValue = defaultKey,
                DefaultExpanded = g.DefaultExpanded,
                Searchable = g.Searchable,
                GetSingleValue = () => s.SelectedKey,
                SetSingleValue = v => s.SelectedKey = v,
            }).ToArray(),
            buildPresets: s =>
            {
                var presets = new List<TopBarPresetSpec>
                {
                    new(
                        recentLabel,
                        () => string.Equals(s.SelectedKey, defaultKey, StringComparison.Ordinal),
                        () => s.SelectedKey = defaultKey),
                    new(
                        popularLabel,
                        () => string.Equals(s.SelectedKey, popularKey, StringComparison.Ordinal),
                        () => s.SelectedKey = popularKey),
                };

                if (!string.IsNullOrEmpty(extraPresetLabel) && !string.IsNullOrEmpty(extraPresetKey))
                {
                    string capturedKey = extraPresetKey;
                    presets.Add(new TopBarPresetSpec(
                        extraPresetLabel,
                        () => string.Equals(s.SelectedKey, capturedKey, StringComparison.Ordinal),
                        () => s.SelectedKey = capturedKey));
                }

                return presets;
            },
            buildGroupPills: s => groups.Select(g =>
            {
                var captured = g;
                return new TopBarGroupPillSpec(
                    captured.Key,
                    () =>
                    {
                        var match = captured.Options.FirstOrDefault(o =>
                            string.Equals(o.Value, s.SelectedKey, StringComparison.Ordinal));
                        return match != null && !string.Equals(match.Value, defaultKey, StringComparison.Ordinal)
                            ? $"{captured.Title}: {match.Label}"
                            : captured.Title;
                    },
                    () => captured.Options.Any(o =>
                        string.Equals(o.Value, s.SelectedKey, StringComparison.Ordinal) &&
                        !string.Equals(o.Value, defaultKey, StringComparison.Ordinal)));
            }).ToArray(),
            onApplyAsync: onApplyAsync);
    }

    private static string FormatMultiSummary(
        string name,
        HashSet<string> selected,
        IReadOnlyList<BrowseFilterOption> options)
    {
        if (selected.Count == 0) return name;
        if (selected.Count == 1)
        {
            string first = selected.First();
            return $"{name}: {GroupedFilterSheetController<object>.LookupLabel(options, first, first)}";
        }
        return $"{name} ({selected.Count})";
    }
}
