using System.Net;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Combinable filter state matching the filter bar on <c>https://noveldex.io/series</c>.
/// </summary>
public sealed class NoveldexFilterState
{
    public string Sort { get; set; } = "recently-updated";
    public string Status { get; set; } = "";
    public HashSet<string> Types { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Genres { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Tags { get; } = new(StringComparer.Ordinal);

    public bool IsDefault =>
        string.Equals(Sort, "recently-updated", StringComparison.Ordinal) &&
        string.IsNullOrEmpty(Status) &&
        Types.Count == 0 &&
        Genres.Count == 0 &&
        Tags.Count == 0;

    public int ActiveFilterCount
    {
        get
        {
            int count = Types.Count + Genres.Count + Tags.Count;
            if (!string.IsNullOrEmpty(Status)) count++;
            if (!string.Equals(Sort, "recently-updated", StringComparison.Ordinal)) count++;
            return count;
        }
    }

    public NoveldexFilterState Clone()
    {
        var copy = new NoveldexFilterState
        {
            Sort = Sort,
            Status = Status,
        };
        foreach (var t in Types) copy.Types.Add(t);
        foreach (var g in Genres) copy.Genres.Add(g);
        foreach (var t in Tags) copy.Tags.Add(t);
        return copy;
    }

    public void CopyFrom(NoveldexFilterState other)
    {
        Sort = other.Sort;
        Status = other.Status;
        Types.Clear();
        foreach (var t in other.Types) Types.Add(t);
        Genres.Clear();
        foreach (var g in other.Genres) Genres.Add(g);
        Tags.Clear();
        foreach (var t in other.Tags) Tags.Add(t);
    }

    public void Reset()
    {
        Sort = "recently-updated";
        Status = "";
        Types.Clear();
        Genres.Clear();
        Tags.Clear();
    }

    public string BuildUrl(string? query = null, int page = 1) =>
        NoveldexBrowse.BuildFilterUrl(this, query, page);
}

/// <summary>
/// Browse/discover support for noveldex.io — an English web-novel aggregator.
///
/// noveldex.io is a Next.js SPA. The listing pages are server-side rendered
/// so content is still in the raw HTML, with combinable query parameters:
///   Sort:   sort=recently-updated | popular | views | rating | trending | newest | longest
///   Status: status=Ongoing | Completed | Hiatus | Dropped
///   Type:   type=Light+Novel,Web+Novel,...
///   Genre:  genre=action,fantasy,...
///   Tag:    tag=transmigration,academy,...
///   Search: q={query}
/// </summary>
public class NoveldexBrowse : IBrowsableAdapter
{
    public string SiteName         => "noveldex.io";
    public string Description      => "English web novels · Korean & Japanese";
    public string IconGlyph        => "\uE894"; // language (globe) — matching other sources
    public bool   RequiresCfBypass => false;

    private const string AllTypes = "type=Light+Novel%2CWeb+Novel%2CPublished+Novel%2COriginal+Fiction%2COne+Shot%2CFanfiction%2CNovel";

    public static readonly IReadOnlyList<BrowseFilterOption> SortOptions =
    [
        new("recently-updated", "Recently Updated"),
        new("popular",          "Popular"),
        new("views",            "Most Viewed"),
        new("rating",           "Top Rated"),
        new("trending",         "Trending"),
        new("newest",           "Newest"),
        new("longest",          "Longest"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> StatusOptions =
    [
        new("",          "Any"),
        new("Ongoing",   "Ongoing"),
        new("Completed", "Completed"),
        new("Hiatus",    "Hiatus"),
        new("Dropped",   "Dropped"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> TypeOptions =
    [
        new("Light Novel",      "Light Novel"),
        new("Web Novel",        "Web Novel"),
        new("Published Novel",  "Published Novel"),
        new("Original Fiction", "Original Fiction"),
        new("One Shot",         "One Shot"),
        new("Fanfiction",       "Fanfiction"),
        new("Novel",            "Novel"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> GenreOptions =
    [
        new("action",                 "Action"),
        new("adult",                  "Adult"),
        new("adventure",              "Adventure"),
        new("campus",                 "Campus"),
        new("comedy",                 "Comedy"),
        new("contemporary",           "Contemporary"),
        new("contemporary-romance",   "Contemporary Romance"),
        new("dark-romance",           "Dark Romance"),
        new("drama",                  "Drama"),
        new("ecchi",                  "Ecchi"),
        new("erotica",                "Erotica"),
        new("fantasy",                "Fantasy"),
        new("gamelit",                "GameLit"),
        new("gender-bender",          "Gender Bender"),
        new("harem",                  "Harem"),
        new("historical",             "Historical"),
        new("historical-fantasy",     "Historical Fantasy"),
        new("horror",                 "Horror"),
        new("isekai",                 "Isekai"),
        new("josei",                  "Josei"),
        new("litrpg",                 "LitRPG"),
        new("martial-arts",           "Martial Arts"),
        new("mature",                 "Mature"),
        new("mecha",                  "Mecha"),
        new("medical",                "Medical"),
        new("melodrama",              "Melodrama"),
        new("military",               "Military"),
        new("military-drama",         "Military Drama"),
        new("mystery",                "Mystery"),
        new("omegaverse",             "Omegaverse"),
        new("political",              "Political"),
        new("psychological",          "Psychological"),
        new("psychological-drama",    "Psychological Drama"),
        new("psychological-thriller", "Psychological Thriller"),
        new("regression",             "Regression"),
        new("revenge",                "Revenge"),
        new("reverse-harem",          "Reverse Harem"),
        new("romance",                "Romance"),
        new("romance-fantasy",        "Romance Fantasy"),
        new("romantic-comedy",        "Romantic Comedy"),
        new("school-life",            "School Life"),
        new("sci-fi",                 "Sci-Fi"),
        new("seinen",                 "Seinen"),
        new("shoujo",                 "Shoujo"),
        new("shoujo-ai",              "Shoujo Ai"),
        new("shounen",                "Shounen"),
        new("shounen-ai",             "Shounen Ai"),
        new("slice-of-life",          "Slice of Life"),
        new("smut",                   "Smut"),
        new("sports",                 "Sports"),
        new("supernatural",           "Supernatural"),
        new("survival",               "Survival"),
        new("suspense",               "Suspense"),
        new("thriller",               "Thriller"),
        new("tragedy",                "Tragedy"),
        new("virtual-reality",        "Virtual Reality"),
        new("wuxia",                  "Wuxia"),
        new("xianxia",                "Xianxia"),
        new("xuanhuan",               "Xuanhuan"),
        new("yaoi",                   "Yaoi"),
        new("yuri",                   "Yuri"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> TagOptions =
    [
        new("modern-day",                       "Modern Day"),
        new("male-protagonist",                 "Male Protagonist"),
        new("overpowered-protagonist",          "Overpowered Protagonist"),
        new("fantasy",                          "Fantasy"),
        new("harem",                            "Harem"),
        new("obsessive-love",                   "Obsessive Love"),
        new("misunderstandings",                "Misunderstandings"),
        new("modern-fantasy",                   "Modern Fantasy"),
        new("character-growth",                 "Character Growth"),
        new("transmigration",                   "Transmigration"),
        new("academy",                          "Academy"),
        new("r-18",                             "R-18"),
        new("gender-bender",                    "Gender Bender"),
        new("magic",                            "Magic"),
        new("romance",                          "Romance"),
        new("reincarnation",                    "Reincarnation"),
        new("fantasy-world",                    "Fantasy World"),
        new("game-elements",                    "Game Elements"),
        new("web-novel",                        "Web Novel"),
        new("hunters",                          "Hunters"),
        new("korean-novel",                     "Korean Novel"),
        new("smut",                             "Smut"),
        new("female-protagonist",               "Female Protagonist"),
        new("possession",                       "Possession"),
        new("beautiful-female-lead",            "Beautiful Female Lead"),
        new("action",                           "Action"),
        new("slice-of-life",                    "Slice of Life"),
        new("survival",                         "Survival"),
        new("special-abilities",                "Special Abilities"),
        new("genius-protagonist",               "Genius Protagonist"),
        new("monsters",                         "Monsters"),
        new("weak-to-strong",                   "Weak to Strong"),
        new("light-novel",                      "Light Novel"),
        new("nobles",                           "Nobles"),
        new("comedy",                           "Comedy"),
        new("dungeons",                         "Dungeons"),
        new("yandere",                          "Yandere"),
        new("adult",                            "Adult"),
        new("adventure",                        "Adventure"),
        new("system",                           "System"),
        new("protagonist-strong-from-the-start","Protagonist Strong from the Start"),
        new("male-to-female",                   "Male to Female"),
        new("medieval",                         "Medieval"),
        new("possessive-characters",            "Possessive Characters"),
        new("aristocracy",                      "Aristocracy"),
        new("revenge",                          "Revenge"),
        new("dark-fantasy",                     "Dark Fantasy"),
        new("pure-love",                        "Pure Love"),
        new("clever-protagonist",               "Clever Protagonist"),
        new("regression",                       "Regression"),
        new("drama",                            "Drama"),
        new("hidden-abilities",                 "Hidden Abilities"),
        new("second-chance",                    "Second Chance"),
        new("secret-identity",                  "Secret Identity"),
        new("handsome-male-lead",               "Handsome Male Lead"),
        new("regret",                           "Regret"),
        new("dark",                             "Dark"),
        new("calm-protagonist",                 "Calm Protagonist"),
        new("martial-arts",                     "Martial Arts"),
        new("livestreaming",                    "Livestreaming"),
        new("adapted-to-manhwa",                "Adapted to Manhwa"),
        new("politics",                         "Politics"),
        new("sword-and-magic",                  "Sword And Magic"),
        new("demons",                           "Demons"),
        new("sword-wielder",                    "Sword Wielder"),
        new("heroes",                           "Heroes"),
        new("european-ambience",                "European Ambience"),
        new("corruption",                       "Corruption"),
        new("royalty",                          "Royalty"),
        new("mature",                           "Mature"),
        new("transported-into-a-game-world",    "Transported into a Game World"),
        new("apocalypse",                       "Apocalypse"),
        new("adventurers",                      "Adventurers"),
        new("isekai",                           "Isekai"),
        new("supernatural",                     "Supernatural"),
        new("alternate-world",                  "Alternate World"),
        new("level-system",                     "Level System"),
        new("tower-climbing",                   "Tower Climbing"),
        new("schemes-and-conspiracies",         "Schemes And Conspiracies"),
        new("devoted-love-interests",           "Devoted Love Interests"),
        new("netori",                           "Netori"),
        new("hard-working-protagonist",         "Hard-Working Protagonist"),
        new("yuri",                             "Yuri"),
        new("wars",                             "Wars"),
        new("past-trauma",                      "Past Trauma"),
        new("school-life",                      "School Life"),
        new("antihero-protagonist",             "Antihero Protagonist"),
        new("romance-fantasy",                  "Romance Fantasy"),
        new("angst",                            "Angst"),
        new("netorare",                         "Netorare"),
        new("awakening",                        "Awakening"),
        new("training",                         "Training"),
        new("acting",                           "Acting"),
        new("betrayal",                         "Betrayal"),
        new("business-management",              "Business Management"),
        new("childhood-friends",                "Childhood Friends"),
        new("strong-to-stronger",               "Strong to Stronger"),
        new("chat-rooms",                       "Chat Rooms"),
        new("slow-romance",                     "Slow Romance"),
        new("status-screen",                    "Status Screen"),
        new("incest",                           "Incest"),
        new("military",                         "Military"),
        new("mind-control",                     "Mind Control"),
        new("bdsm",                             "BDSM"),
        new("gate-to-another-world",            "Gate to Another World"),
        new("urban-fantasy",                    "Urban Fantasy"),
        new("fantasy-creatures",                "Fantasy Creatures"),
        new("gods",                             "Gods"),
        new("heartwarming",                     "Heartwarming"),
        new("kingdom-building",                 "Kingdom Building"),
        new("accelerated-growth",               "Accelerated Growth"),
        new("psychological",                    "Psychological"),
        new("demon-lord",                       "Demon Lord"),
        new("cunning-protagonist",              "Cunning Protagonist"),
        new("r-15",                             "R-15"),
        new("ruthless-protagonist",             "Ruthless Protagonist"),
        new("guilds",                           "Guilds"),
        new("dragons",                          "Dragons"),
        new("showbiz",                          "Showbiz"),
        new("tragic-past",                      "Tragic Past"),
        new("knights",                          "Knights"),
        new("ecchi",                            "Ecchi"),
        new("multiple-pov",                     "Multiple POV"),
        new("cheats",                           "Cheats"),
        new("kingdoms",                         "Kingdoms"),
        new("easy-going-life",                  "Easy Going Life"),
        new("past-plays-a-big-role",            "Past Plays a Big Role"),
        new("determined-protagonist",           "Determined Protagonist"),
        new("reincarnated-in-another-world",    "Reincarnated in Another World"),
        new("family",                           "Family"),
        new("humiliation",                      "Humiliation"),
        new("transported-to-another-world",     "Transported to Another World"),
        new("elves",                            "Elves"),
        new("cultivation",                      "Cultivation"),
        new("hypnotism",                        "Hypnotism"),
        new("depictions-of-cruelty",            "Depictions of Cruelty"),
        new("first-time-intercourse",           "First-time Intercourse"),
        new("modern-knowledge",                 "Modern Knowledge"),
        new("strong-love-interests",            "Strong Love Interests"),
        new("older-love-interests",             "Older Love Interests"),
        new("strategic-battles",                "Strategic Battles"),
        new("love-interest-falls-in-love-first","Love Interest Falls in Love First"),
        new("battle-academy",                   "Battle Academy"),
        new("wizards",                          "Wizards"),
        new("strategist",                       "Strategist"),
        new("cold-protagonist",                 "Cold Protagonist"),
        new("past-life",                        "Past Life"),
        new("romantic-comedy",                  "Romantic Comedy"),
        new("empires",                          "Empires"),
        new("rape",                             "Rape"),
    ];

    public IReadOnlyList<SourceFilter>? Filters => _filters;

    private static readonly SourceFilter[] _filters = BuildPresetFilters();

    private static SourceFilter[] BuildPresetFilters()
    {
        var list = new List<SourceFilter>
        {
            new("Recent",      page => BuildPresetUrl("recently-updated", null, null, page)),
            new("Popular",     page => BuildPresetUrl("popular",          null, null, page)),
            new("Most Viewed", page => BuildPresetUrl("views",            null, null, page)),
            new("Top Rated",   page => BuildPresetUrl("rating",           null, null, page)),
            new("Trending",    page => BuildPresetUrl("trending",         null, null, page)),
            new("Newest",      page => BuildPresetUrl("newest",           null, null, page)),
            new("Completed",   page => BuildPresetUrl("recently-updated", "Completed", null, page)),
            new("Ongoing",     page => BuildPresetUrl("recently-updated", "Ongoing",   null, page)),
        };

        foreach (var genre in GenreOptions)
        {
            string slug = genre.Value;
            list.Add(new SourceFilter(
                genre.Label,
                page => BuildPresetUrl("recently-updated", null, slug, page)));
        }

        return list.ToArray();
    }

    private static string BuildPresetUrl(string sort, string? status, string? genre, int page)
    {
        var state = new NoveldexFilterState
        {
            Sort = sort,
            Status = status ?? "",
        };
        if (!string.IsNullOrEmpty(genre))
            state.Genres.Add(genre);
        return BuildFilterUrl(state, query: null, page: page);
    }

    public static string BuildFilterUrl(NoveldexFilterState filter, string? query = null, int page = 1)
    {
        var parts = new List<string>
        {
            filter.Types.Count == 0
                ? AllTypes
                : $"type={Uri.EscapeDataString(string.Join(",", filter.Types.OrderBy(x => x, StringComparer.Ordinal)))}"
        };

        string safeSort = string.IsNullOrWhiteSpace(filter.Sort) ? "recently-updated" : filter.Sort.Trim();
        parts.Add($"sort={Uri.EscapeDataString(safeSort)}");

        if (!string.IsNullOrWhiteSpace(filter.Status))
            parts.Add($"status={Uri.EscapeDataString(filter.Status.Trim())}");

        if (filter.Genres.Count > 0)
            parts.Add($"genre={Uri.EscapeDataString(string.Join(",", filter.Genres.OrderBy(x => x, StringComparer.Ordinal)))}");

        if (filter.Tags.Count > 0)
            parts.Add($"tag={Uri.EscapeDataString(string.Join(",", filter.Tags.OrderBy(x => x, StringComparer.Ordinal)))}");

        if (!string.IsNullOrWhiteSpace(query))
            parts.Add($"q={Uri.EscapeDataString(query.Trim())}");

        if (page > 1)
            parts.Add($"page={page}");

        return $"https://noveldex.io/series?{string.Join("&", parts)}";
    }

    // The ?ref=browse param is stripped on normalisation so we don't include it.
    public string HomeUrl => $"https://noveldex.io/series?{AllTypes}&sort=recently-updated";

    public string GetRecentUrl(int page = 1) =>
        page <= 1
            ? $"https://noveldex.io/series?{AllTypes}&sort=recently-updated"
            : $"https://noveldex.io/series?{AllTypes}&sort=recently-updated&page={page}";

    public string GetPopularUrl(int page = 1) =>
        page <= 1
            ? $"https://noveldex.io/series?{AllTypes}&sort=popular"
            : $"https://noveldex.io/series?{AllTypes}&sort=popular&page={page}";

    public string GetSearchUrl(string query, int page = 1) =>
        page <= 1
            ? $"https://noveldex.io/series?{AllTypes}&q={Uri.EscapeDataString(query)}"
            : $"https://noveldex.io/series?{AllTypes}&q={Uri.EscapeDataString(query)}&page={page}";

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Detect if the site is blocking the request (Cloudflare/bot challenge page).
        // Use specific patterns that only appear on actual block pages, not valid listing HTML.
        bool isBlocked =
            html.Length < 300 ||
            html.Contains("Access Denied", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("JavaScript is required to view this page", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("suspicious activity", StringComparison.OrdinalIgnoreCase) ||
            // Specific CF challenge patterns (not just the word "challenge"):
            html.Contains("cf-challenge", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("cf_chl_", StringComparison.OrdinalIgnoreCase) ||
            // Cloudflare's interstitial is identified by its <title>, so match the tag form only.
            // The bare phrase also occurs in legitimate content — e.g. a novel titled
            // "Just a Moment, Like This... I'll Sleep" in the listing payload — which made every
            // browse page look "blocked" and render empty.
            html.Contains("<title>Just a moment", StringComparison.OrdinalIgnoreCase) ||
            html.Contains("checking your browser", StringComparison.OrdinalIgnoreCase) ||
            // Cloudflare ray ID is only present on error/block pages:
            (html.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase) &&
             html.Contains("Ray ID", StringComparison.OrdinalIgnoreCase));

        if (isBlocked)
        {
            // Return empty results to trigger WebView-only state in SourceBrowsePage
            return new ListingPage(novels, false, 1);
        }

        // Series card links: href="/series/{type}/{slug}?ref=browse"  or  "/series/{type}/{slug}"
        // Each card has the novel URL, title, and optionally rating + chapter links nearby.
        var linkPattern = new Regex(
            @"href=[""'](/series/([^/?""']+)/([a-z0-9-]+))(?:\?[^""']*)?[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        foreach (Match m in linkPattern.Matches(html))
        {
            string path     = m.Groups[1].Value;
            string category = m.Groups[2].Value;
            string slug     = m.Groups[3].Value;

            // Skip paths that are actually chapter URLs or non-series paths
            if (path.Contains("/chapter/") || string.Equals(category, "chapter", StringComparison.OrdinalIgnoreCase))
                continue;

            string url = "https://noveldex.io" + path;
            if (!seen.Add(slug)) continue;

            // Grab context around this link for metadata extraction (expanded window to catch <img> tags before <a>)
            int start  = Math.Max(0, m.Index - 1200);
            int end    = Math.Min(html.Length, m.Index + 1200);
            string ctx = html.Substring(start, end - start);

            // ── Title ─────────────────────────────────────────────────────────
            string title = "";
            // The card title is a second <a> with the same href and the text directly
            // inside (or inside a nested span).
            var titleM = Regex.Match(ctx,
                @"href=[""']/series/(?:[^/""']+/)*" + Regex.Escape(slug) + @"(?:\?[^""']*)?[""'][^>]*>\s*([^<]{2,150}?)\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (titleM.Success)
                title = WebUtility.HtmlDecode(titleM.Groups[1].Value.Trim());

            // Fallback: <h2> or <h3> near the link
            if (string.IsNullOrWhiteSpace(title))
            {
                var hM = Regex.Match(ctx,
                    @"<h[2-4][^>]*>\s*([^<]{2,150})\s*</h[2-4]>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (hM.Success) title = WebUtility.HtmlDecode(hM.Groups[1].Value.Trim());
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                // Last resort: humanise the slug
                title = System.Globalization.CultureInfo.CurrentCulture.TextInfo
                    .ToTitleCase(slug.Replace('-', ' '));
            }

            // ── Cover ─────────────────────────────────────────────────────────
            string? cover = null;

            // Strategy 1: Look for _next/image?url= in src, srcset, or data-src
            var nextImgM = Regex.Match(ctx,
                @"(?:src|srcset|data-src)=[""']?(?:https?://noveldex\.io)?/_next/image\?url=([^""'&\s>]+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (nextImgM.Success)
            {
                string rawUrl = WebUtility.UrlDecode(nextImgM.Groups[1].Value);
                if (rawUrl.StartsWith("//")) rawUrl = "https:" + rawUrl;
                else if (rawUrl.StartsWith("/")) rawUrl = "https://noveldex.io" + rawUrl;

                if (Uri.IsWellFormedUriString(rawUrl, UriKind.Absolute))
                {
                    cover = rawUrl;
                }
            }

            // Strategy 2: Look for media.noveldex.io in context
            if (cover == null)
            {
                var mediaM = Regex.Match(ctx,
                    @"(?:https?:)?//media\.noveldex\.io/[^""'&\s>]+",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (mediaM.Success)
                {
                    string mediaUrl = mediaM.Value;
                    if (mediaUrl.StartsWith("//")) mediaUrl = "https:" + mediaUrl;
                    cover = mediaUrl;
                }
            }

            // Strategy 3: General image URL in context
            if (cover == null)
            {
                var generalImgM = Regex.Match(ctx,
                    @"(?:src|srcset|data-src)=[""']?(https?://[^""'\s>]+\.(?:jpg|jpeg|png|webp))",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
                if (generalImgM.Success)
                {
                    cover = generalImgM.Groups[1].Value;
                }
            }

            // ── Chapter count ─────────────────────────────────────────────────
            // Card shows "Ch. NNN" labels in the recent-chapter links
            int? chapterCount = null;
            string? chapterText = null;
            var chM = Regex.Match(ctx, @"\bCh\.?\s*(\d+)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (chM.Success && int.TryParse(chM.Groups[1].Value, out int chNum) && chNum > 0)
            {
                chapterCount = chNum;
                chapterText  = $"{chNum} ch";
            }

            // ── Tags / Type ───────────────────────────────────────────────────
            string? tags = null;
            if (!string.IsNullOrWhiteSpace(category))
            {
                tags = System.Globalization.CultureInfo.CurrentCulture.TextInfo
                    .ToTitleCase(category.Replace('-', ' '));
            }

            novels.Add(new NovelEntry(title, null, url, cover, null, tags, chapterCount, chapterText));
        }

        int currentPage = 1;
        var mPage = Regex.Match(pageUrl, @"[?&]page=(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (mPage.Success && int.TryParse(mPage.Groups[1].Value, out int cp))
            currentPage = cp;

        // noveldex returns 24 novels per page. If 20 or more were parsed, there is likely a next page.
        bool hasNext = novels.Count >= 20;
        return new ListingPage(novels, hasNext, currentPage);
    }
}
