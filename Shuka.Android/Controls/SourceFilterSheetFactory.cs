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
