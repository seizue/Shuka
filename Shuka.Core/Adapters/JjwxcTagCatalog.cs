using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

public sealed record JjwxcFilterOption(string Key, string Value, string Label);

public sealed record JjwxcTagItem(string Id, string ChineseName, string EnglishName, long Hot = 0);

/// <summary>
/// Grouped filter state for <c>https://www.jjwxc.net/bookbase.php</c>.
/// Defaults to <c>mainview3=3</c> (Seme / 主攻) and <c>sortType=2</c> (Top Score).
/// </summary>
public sealed class JjwxcFilterState
{
    public HashSet<string> PovKeys { get; } = new(StringComparer.Ordinal) { "mainview3=3" };
    public HashSet<string> OrientationKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> EraKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> OriginKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> GenreKeys { get; } = new(StringComparer.Ordinal);
    public HashSet<string> TagIds { get; } = new(StringComparer.Ordinal);
    public bool MatchAllTags { get; set; } = true;
    public int FinishStatus { get; set; } = 0; // 0=Any, 1=Ongoing, 2=Completed
    public int SortType { get; set; } = 2;     // 2=Top Score, 4=Collections, 1=Recent, 3=Newest, 10=Completed Top, 5=Word Count

    public JjwxcFilterState Clone()
    {
        var copy = new JjwxcFilterState
        {
            MatchAllTags = MatchAllTags,
            FinishStatus = FinishStatus,
            SortType = SortType,
        };
        copy.PovKeys.Clear();
        foreach (var k in PovKeys) copy.PovKeys.Add(k);
        foreach (var k in OrientationKeys) copy.OrientationKeys.Add(k);
        foreach (var k in EraKeys) copy.EraKeys.Add(k);
        foreach (var k in OriginKeys) copy.OriginKeys.Add(k);
        foreach (var k in GenreKeys) copy.GenreKeys.Add(k);
        foreach (var k in TagIds) copy.TagIds.Add(k);
        return copy;
    }

    public void ResetToZhugongDefault()
    {
        PovKeys.Clear();
        PovKeys.Add("mainview3=3");
        OrientationKeys.Clear();
        EraKeys.Clear();
        OriginKeys.Clear();
        GenreKeys.Clear();
        TagIds.Clear();
        MatchAllTags = true;
        FinishStatus = 0;
        SortType = 2;
    }

    public void ClearAll()
    {
        PovKeys.Clear();
        OrientationKeys.Clear();
        EraKeys.Clear();
        OriginKeys.Clear();
        GenreKeys.Clear();
        TagIds.Clear();
        MatchAllTags = true;
        FinishStatus = 0;
        SortType = 2;
    }

    public string BuildUrl(string? query = null, int page = 1)
    {
        int safePage = Math.Max(1, page);
        string trimmed = query?.Trim() ?? "";
        string encodedKw = string.IsNullOrEmpty(trimmed)
            ? ""
            : AdapterHelpers.EncodeGbkFormValue(trimmed);

        var parts = new List<string>
        {
            "fw0=0",
            "fbsj=0",
            "fg0=0",
        };

        AppendGroup(parts, OriginKeys, "yc0=0");
        AppendGroup(parts, OrientationKeys, "xx0=0");
        AppendGroup(parts, PovKeys, "mainview0=0");
        AppendGroup(parts, EraKeys, "sd0=0");
        AppendGroup(parts, GenreKeys, "lx0=0");

        parts.Add($"sortType={SortType}");
        parts.Add($"collectiontypes={(MatchAllTags ? "ands" : "ors")}");
        if (TagIds.Count > 0)
            parts.Add($"bq={string.Join(",", TagIds.OrderBy(id => id, StringComparer.Ordinal))}");
        parts.Add($"isfinish={FinishStatus}");
        parts.Add($"searchkeywords={encodedKw}");
        parts.Add($"page={safePage}");

        return $"https://www.jjwxc.net/bookbase.php?{string.Join("&", parts)}";
    }

    private static void AppendGroup(List<string> parts, HashSet<string> keys, string fallback)
    {
        if (keys.Count == 0)
        {
            parts.Add(fallback);
            return;
        }
        foreach (string kv in keys.OrderBy(x => x, StringComparer.Ordinal))
            parts.Add(kv);
    }
}

/// <summary>
/// Grouped filter definitions and Chinese → English tag translations for JJWXC.
/// </summary>
public static class JjwxcTagCatalog
{
    public const string LiveTagsEndpoint = "https://www.jjwxc.net/lib/getattrib.php?jsonpcallback=shukaTagsCb";

    public static readonly IReadOnlyList<JjwxcFilterOption> PovOptions =
    [
        new("mainview3=3",   "3",  "Seme (主攻)"),
        new("mainview4=4",   "4",  "Uke (主受)"),
        new("mainview5=5",   "5",  "Switch (互攻)"),
        new("mainview1=1",   "1",  "Male Lead"),
        new("mainview2=2",   "2",  "Female Lead"),
        new("mainview12=12", "12", "Dual POV"),
        new("mainview13=13", "13", "Multi POV"),
    ];

    public static readonly IReadOnlyList<JjwxcFilterOption> OrientationOptions =
    [
        new("xx2=2", "2", "Pure Love (BL)"),
        new("xx1=1", "1", "Romance (BG)"),
        new("xx3=3", "3", "Yuri (GL)"),
        new("xx5=5", "5", "No CP"),
        new("xx6=6", "6", "Multi"),
    ];

    public static readonly IReadOnlyList<JjwxcFilterOption> EraOptions =
    [
        new("sd1=1", "1", "Modern"),
        new("sd2=2", "2", "Ancient"),
        new("sd4=4", "4", "Historical"),
        new("sd5=5", "5", "Future / Sci-Fi"),
    ];

    public static readonly IReadOnlyList<JjwxcFilterOption> OriginOptions =
    [
        new("yc1=1", "1", "Original"),
        new("yc2=2", "2", "Fanfic / Derivative"),
    ];

    public static readonly IReadOnlyList<JjwxcFilterOption> GenreOptions =
    [
        new("lx1=1",   "1",  "Romance"),
        new("lx3=3",   "3",  "Fantasy"),
        new("lx4=4",   "4",  "Xianxia"),
        new("lx2=2",   "2",  "Wuxia"),
        new("lx7=7",   "7",  "Sci-Fi"),
        new("lx5=5",   "5",  "Game"),
        new("lx10=10", "10", "Suspense"),
        new("lx9=9",   "9",  "Horror"),
        new("lx16=16", "16", "Drama"),
        new("lx6=6",   "6",  "Legend"),
        new("lx17=17", "17", "Light Novel"),
        new("lx8=8",   "8",  "Fairy Tale"),
        new("lx18=18", "18", "Eastern Fanfic"),
        new("lx19=19", "19", "Western Fanfic"),
        new("lx20=20", "20", "Classic Fanfic"),
        new("lx21=21", "21", "Other Fanfic"),
    ];

    public static readonly IReadOnlyList<(int Value, string Label)> StatusOptions =
    [
        (0, "Any Status"),
        (1, "Ongoing"),
        (2, "Completed"),
    ];

    public static readonly IReadOnlyList<(int Value, string Label)> SortOptions =
    [
        (2,  "Top Score"),
        (4,  "Most Bookmarked"),
        (1,  "Recently Updated"),
        (3,  "Newest"),
        (10, "Completed Top"),
        (5,  "Word Count"),
    ];

    private static readonly Dictionary<string, string> CategoryMap = new(StringComparer.Ordinal)
    {
        ["原创"] = "Original",
        ["衍生"] = "Fanfic",
        ["纯爱"] = "BL",
        ["言情"] = "BG",
        ["百合"] = "GL",
        ["无CP"] = "No CP",
        ["多元"] = "Multi",
        ["近代现代"] = "Modern",
        ["古色古香"] = "Ancient",
        ["架空历史"] = "Historical",
        ["幻想未来"] = "Future",
        ["爱情"] = "Romance",
        ["武侠"] = "Wuxia",
        ["奇幻"] = "Fantasy",
        ["仙侠"] = "Xianxia",
        ["游戏"] = "Game",
        ["传奇"] = "Legend",
        ["科幻"] = "Sci-Fi",
        ["童话"] = "Fairy Tale",
        ["惊悚"] = "Horror",
        ["悬疑"] = "Suspense",
        ["剧情"] = "Drama",
        ["轻小说"] = "Light Novel",
        ["古典衍生"] = "Classic Fanfic",
        ["东方衍生"] = "Eastern Fanfic",
        ["西方衍生"] = "Western Fanfic",
        ["其他衍生"] = "Other Fanfic",
        ["主攻"] = "Seme (主攻)",
        ["主受"] = "Uke (主受)",
        ["互攻"] = "Switch",
        ["男主"] = "Male Lead",
        ["女主"] = "Female Lead",
        ["双视角"] = "Dual POV",
        ["多视角"] = "Multi POV",
        ["不明"] = "Unknown POV",
        ["其他"] = "Other",
        ["完结"] = "Completed",
        ["连载"] = "Ongoing",
    };

    private static readonly Dictionary<string, string> TagTranslations = new(StringComparer.Ordinal)
    {
        ["情有独钟"] = "Devoted Love",
        ["甜文"] = "Sweet",
        ["爽文"] = "Power Fantasy",
        ["穿越时空"] = "Time Travel",
        ["天作之合"] = "Soulmates",
        ["强强"] = "Power Couple",
        ["天之骄子"] = "Prodigy",
        ["都市"] = "Urban",
        ["豪门世家"] = "Wealthy Family",
        ["系统"] = "System",
        ["日常"] = "Slice of Life",
        ["穿书"] = "Book Transmigration",
        ["成长"] = "Growth",
        ["宫廷侯爵"] = "Palace & Nobility",
        ["破镜重圆"] = "Second Chance",
        ["种田文"] = "Farming / Cozy",
        ["仙侠修真"] = "Cultivation",
        ["升级流"] = "Leveling Up",
        ["重生"] = "Rebirth",
        ["先婚后爱"] = "Marriage First",
        ["业界精英"] = "Industry Elite",
        ["校园"] = "Campus",
        ["年代文"] = "Period Drama",
        ["灵异神怪"] = "Supernatural",
        ["幻想空间"] = "Fantasy World",
        ["娱乐圈"] = "Entertainment",
        ["快穿"] = "Quick Transmigration",
        ["万人迷"] = "Heartthrob",
        ["基建"] = "Kingdom Building",
        ["沙雕"] = "Comedy / Goofy",
        ["HE"] = "HE",
        ["救赎"] = "Redemption",
        ["年下"] = "Younger Seme",
        ["励志"] = "Inspirational",
        ["ABO"] = "ABO",
        ["狗血"] = "Melodrama",
        ["生子"] = "Mpreg",
        ["欢喜冤家"] = "Bickering Lovers",
        ["无限流"] = "Unlimited Flow",
        ["追爱火葬场"] = "Groveling / Regret",
        ["相爱相杀"] = "Enemies to Lovers",
        ["美食"] = "Gourmet",
        ["正剧"] = "Serious Drama",
        ["综漫"] = "Anime Crossover",
        ["异能"] = "Superpowers",
        ["群像"] = "Ensemble Cast",
        ["轻松"] = "Lighthearted",
        ["治愈"] = "Healing",
        ["现代架空"] = "Alternate Modern",
        ["暗恋"] = "Secret Crush",
        ["朝堂"] = "Imperial Court",
        ["咒回"] = "JJK Fanfic",
        ["团宠"] = "Group Darling",
        ["逆袭"] = "Comeback",
        ["末世"] = "Apocalypse",
        ["美强惨"] = "Beauty Strong Tragic",
        ["高岭之花"] = "Aloof Beauty",
        ["萌宠"] = "Cute Pets",
        ["悬疑推理"] = "Mystery",
        ["直播"] = "Livestream",
        ["星际"] = "Interstellar",
        ["因缘邂逅"] = "Fated Meeting",
        ["打脸"] = "Face-Slapping",
        ["日久生情"] = "Slow Burn",
        ["英美衍生"] = "Western Fandom",
        ["经营"] = "Business Sim",
        ["近水楼台"] = "Close Proximity",
        ["少年漫"] = "Shonen Fanfic",
        ["青梅竹马"] = "Childhood Friends",
        ["马甲文"] = "Secret Identity",
        ["历史衍生"] = "Historical Fanfic",
        ["超级英雄"] = "Superhero",
        ["西方罗曼"] = "Western Romance",
        ["电竞"] = "E-Sports",
        ["未来架空"] = "Alternate Future",
        ["体育竞技"] = "Sports",
        ["市井生活"] = "Town Life",
        ["囤货"] = "Hoarding",
        ["文野"] = "BSD Fanfic",
        ["钓系"] = "Flirty / Charmer",
        ["虫族"] = "Zerg",
        ["柯南"] = "Conan Fanfic",
        ["全息"] = "VRMMO",
        ["西幻"] = "Western Fantasy",
        ["游戏网游"] = "Online Gaming",
        ["港风"] = "HK Retro",
        ["玄学"] = "Metaphysics",
        ["女强"] = "Strong Female Lead",
        ["单元文"] = "Episodic",
        ["东方玄幻"] = "Eastern Fantasy",
        ["开挂"] = "OP Cheat",
        ["女配"] = "Supporting Female",
        ["阴差阳错"] = "Twist of Fate",
        ["花季雨季"] = "Youth",
        ["边缘恋歌"] = "Taboo Romance",
        ["求生"] = "Survival",
        ["脑洞"] = "Creative Concept",
        ["迪化流"] = "Overthinking Comedy",
        ["御姐"] = "Mature Woman",
        ["婚恋"] = "Marriage",
        ["复仇虐渣"] = "Revenge",
        ["宅斗"] = "Household Intrigue",
        ["论坛体"] = "Forum Style",
        ["前世今生"] = "Past Lives",
        ["火影"] = "Naruto Fanfic",
        ["白月光"] = "First Love / Moonlight",
        ["权谋"] = "Political Intrigue",
        ["第四天灾"] = "Fourth Calamity",
        ["爆笑"] = "Hilarious",
        ["恋爱合约"] = "Contract Love",
        ["忠犬"] = "Loyal Puppy",
        ["科幻"] = "Sci-Fi",
        ["位面"] = "Multiverse",
        ["乙女向"] = "Otome",
        ["惊悚"] = "Thriller",
        ["布衣生活"] = "Commoner Life",
        ["女扮男装"] = "Crossdressing",
        ["日韩泰"] = "Asian Fandom",
        ["异世大陆"] = "Isekai",
        ["科举"] = "Imperial Exam",
        ["田园"] = "Pastoral",
        ["萌娃"] = "Cute Kid",
        ["都市异闻"] = "Urban Legends",
        ["江湖"] = "Jianghu",
        ["机甲"] = "Mecha",
        ["足球"] = "Football",
        ["网王"] = "Prince of Tennis",
        ["排球少年"] = "Haikyuu Fanfic",
        ["随身空间"] = "Pocket Dimension",
        ["哨向"] = "Sentinel / Guide",
        ["龙傲天"] = "OP Protagonist",
        ["家教"] = "Reborn Fanfic",
        ["魔幻"] = "Magic",
        ["失忆"] = "Amnesia",
        ["海贼王"] = "One Piece Fanfic",
        ["古代幻想"] = "Ancient Fantasy",
        ["制服情缘"] = "Uniform Romance",
        ["热血"] = "Hot-Blooded",
        ["腹黑"] = "Scheming",
        ["克苏鲁"] = "Lovecraftian",
        ["咸鱼"] = "Slacker / Laid-back",
        ["综艺"] = "Variety Show",
        ["三教九流"] = "Underworld / Margins",
        ["废土"] = "Wasteland",
        ["转生"] = "Reincarnation",
        ["汉穿"] = "Han Dynasty",
        ["剧透"] = "Spoilers / Foresight",
        ["乔装改扮"] = "Disguise",
        ["反套路"] = "Subverted Tropes",
        ["时代奇缘"] = "Modern Supernatural",
        ["炮灰"] = "Cannon Fodder",
        ["抽奖抽卡"] = "Gacha / Lottery",
        ["灵魂转换"] = "Body Swap",
        ["现实"] = "Realistic",
        ["师徒"] = "Master & Disciple",
        ["平步青云"] = "Meteor Rise",
        ["吐槽"] = "Snark / Banter",
        ["异闻传说"] = "Strange Tales",
        ["宫斗"] = "Harem Intrigue",
        ["虐文"] = "Angst",
        ["规则怪谈"] = "Rule Horror",
        ["赛博朋克"] = "Cyberpunk",
        ["燃"] = "Hype",
        ["萌"] = "Moe / Cute",
        ["神豪流"] = "Billionaire Cheat",
        ["模拟器"] = "Simulator",
        ["古穿今"] = "Ancient to Modern",
        ["真假少爷"] = "Swapped Heirs (M)",
        ["神话传说"] = "Mythology",
        ["猎人"] = "HxH Fanfic",
        ["民国"] = "Republic Era",
        ["清穿"] = "Qing Dynasty",
        ["学霸"] = "Top Student",
        ["灵气复苏"] = "Spirit Revival",
        ["天选之子"] = "Chosen One",
        ["高智商"] = "High IQ",
        ["赶山赶海"] = "Foraging / Coastal",
        ["创业"] = "Startup",
        ["性别转换"] = "Genderbend",
        ["开荒"] = "Pioneering",
        ["公路文"] = "Road Trip",
        ["真假千金"] = "Swapped Heirs (F)",
        ["职场"] = "Workplace",
        ["群穿"] = "Group Isekai",
        ["弹幕"] = "Bullet Comments",
        ["史诗奇幻"] = "Epic Fantasy",
        ["总裁"] = "CEO",
        ["毒舌"] = "Sharp-Tongued",
        ["女尊"] = "Matriarchy",
        ["时尚圈"] = "Fashion",
        ["读档流"] = "Save / Load",
        ["男配"] = "Supporting Male",
        ["召唤流"] = "Summoner",
        ["傲娇"] = "Tsundere",
        ["读心术"] = "Mind Reading",
        ["极品亲戚"] = "Toxic Relatives",
        ["对照组"] = "Foil Character",
        ["大冒险"] = "Adventure",
        ["乡村"] = "Countryside",
        ["国风幻想"] = "Chinese Fantasy",
        ["漫穿"] = "Manga Isekai",
        ["替身"] = "Body Double / Stand-in",
        ["烧脑"] = "Mind-Bending",
        ["多重人格"] = "Split Personality",
        ["冰山"] = "Iceberg / Stoic",
        ["预知"] = "Precognition",
        ["商战"] = "Corporate War",
        ["洪荒"] = "Primordial Myth",
        ["签到流"] = "Daily Check-In",
        ["魔王勇者"] = "Demon Lord & Hero",
        ["BE"] = "BE",
        ["中二"] = "Chuunibyou",
        ["天降"] = "Fated Arrival",
        ["奇谭"] = "Folklore",
        ["中世纪"] = "Medieval",
        ["亡灵异族"] = "Undead & Races",
        ["蒸汽朋克"] = "Steampunk",
        ["吃货"] = "Foodie",
        ["血族"] = "Vampires",
        ["暖男"] = "Warm Guy",
        ["网红"] = "Influencer",
        ["盲盒"] = "Mystery Box",
        ["交换人生"] = "Life Swap",
        ["恶役"] = "Villainess / Villain",
        ["锦鲤"] = "Lucky Koi",
        ["御兽"] = "Beast Taming",
        ["红包群"] = "Red Packet Chat",
        ["悲剧"] = "Tragedy",
        ["亚人"] = "Demi-Human",
        ["网配"] = "Voice Acting",
    };

    /// <summary>
    /// Built-in top JJWXC tags (with official tag IDs) available immediately before
    /// live <c>getattrib.php</c> tags finish loading.
    /// </summary>
    public static readonly IReadOnlyList<JjwxcTagItem> BuiltInTags =
    [
        new("125", "快穿", "Quick Transmigration"),
        new("19",  "强强", "Power Couple"),
        new("122", "系统", "System"),
        new("124", "甜文", "Sweet"),
        new("137", "爽文", "Power Fantasy"),
        new("39",  "情有独钟", "Devoted Love"),
        new("60",  "穿越时空", "Time Travel"),
        new("134", "穿书", "Book Transmigration"),
        new("75",  "重生", "Rebirth"),
        new("83",  "无限流", "Unlimited Flow"),
        new("259", "ABO", "ABO"),
        new("135", "星际", "Interstellar"),
        new("260", "虫族", "Zerg"),
        new("64",  "娱乐圈", "Entertainment"),
        new("185", "校园", "Campus"),
        new("33",  "豪门世家", "Wealthy Family"),
        new("32",  "宫廷侯爵", "Palace & Nobility"),
        new("68",  "仙侠修真", "Cultivation"),
        new("66",  "种田文", "Farming / Cozy"),
        new("268", "日常", "Slice of Life"),
        new("237", "基建", "Kingdom Building"),
        new("139", "升级流", "Leveling Up"),
        new("47",  "破镜重圆", "Second Chance"),
        new("103", "相爱相杀", "Enemies to Lovers"),
        new("315", "先婚后爱", "Marriage First"),
        new("21",  "年下", "Younger Seme"),
        new("295", "万人迷", "Heartthrob"),
        new("291", "美强惨", "Beauty Strong Tragic"),
        new("266", "沙雕", "Comedy / Goofy"),
        new("262", "轻松", "Lighthearted"),
        new("265", "治愈", "Healing"),
        new("81",  "末世", "Apocalypse"),
        new("72",  "异能", "Superpowers"),
        new("128", "悬疑推理", "Mystery"),
        new("142", "直播", "Livestream"),
        new("243", "马甲文", "Secret Identity"),
        new("328", "电竞", "E-Sports"),
        new("97",  "机甲", "Mecha"),
        new("369", "哨向", "Sentinel / Guide"),
        new("178", "朝堂", "Imperial Court"),
        new("173", "年代文", "Period Drama"),
        new("26",  "灵异神怪", "Supernatural"),
        new("276", "全息", "VRMMO"),
        new("321", "追爱火葬场", "Groveling / Regret"),
        new("138", "打脸", "Face-Slapping"),
        new("332", "日久生情", "Slow Burn"),
        new("314", "暗恋", "Secret Crush"),
        new("356", "群像", "Ensemble Cast"),
        new("287", "团宠", "Group Darling"),
        new("184", "逆袭", "Comeback"),
        new("206", "玄学", "Metaphysics"),
        new("180", "经营", "Business Sim"),
        new("326", "权谋", "Political Intrigue"),
        new("285", "第四天灾", "Fourth Calamity"),
        new("370", "迪化流", "Overthinking Comedy"),
        new("263", "正剧", "Serious Drama"),
        new("99",  "美食", "Gourmet"),
        new("318", "HE", "HE"),
    ];

    public static string TranslateTag(string rawTag)
    {
        if (string.IsNullOrWhiteSpace(rawTag))
            return "";

        string trimmed = rawTag.Trim();
        if (TagTranslations.TryGetValue(trimmed, out var en))
            return en;
        if (CategoryMap.TryGetValue(trimmed, out var catEn))
            return catEn;
        return trimmed;
    }

    public static string? TranslateStatus(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus))
            return null;
        string trimmed = rawStatus.Trim();
        return CategoryMap.TryGetValue(trimmed, out var en) ? en : trimmed;
    }

    public static string? TranslateGenre(string? rawGenre)
    {
        if (string.IsNullOrWhiteSpace(rawGenre))
            return null;

        var parts = rawGenre.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return null;

        var translated = new List<string>(parts.Length);
        foreach (string part in parts)
        {
            if (CategoryMap.TryGetValue(part, out var en))
                translated.Add(en);
            else if (TagTranslations.TryGetValue(part, out var tagEn))
                translated.Add(tagEn);
            else
                translated.Add(part);
        }

        return string.Join(" · ", translated);
    }

    public static string? TranslateTags(string? rawTags)
    {
        if (string.IsNullOrWhiteSpace(rawTags))
            return null;

        var tokens = Regex.Split(rawTags.Trim(), @"[\s,，·]+")
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(TranslateTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return tokens.Count == 0 ? null : string.Join(" · ", tokens);
    }

    /// <summary>
    /// Parses the JSONP response returned by <see cref="LiveTagsEndpoint"/> using <see cref="JsonDocument"/>
    /// and returns tags with English labels sorted by popularity.
    /// </summary>
    public static List<JjwxcTagItem> ParseLiveTagsJsonP(string jsonp)
    {
        var items = new List<JjwxcTagItem>();
        if (string.IsNullOrWhiteSpace(jsonp))
            return items;

        int open = jsonp.IndexOf('(');
        int close = jsonp.LastIndexOf(')');
        if (open < 0 || close <= open)
            return items;

        string json = jsonp[(open + 1)..close].Trim();
        if (string.IsNullOrEmpty(json))
            return items;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return items;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) continue;

            string? id = el.TryGetProperty("tagid", out var idProp) ? idProp.GetString()?.Trim() : null;
            string? cn = el.TryGetProperty("tagname", out var nameProp) ? nameProp.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(cn))
                continue;
            if (!seen.Add(id))
                continue;

            long hot = 0;
            if (el.TryGetProperty("hot", out var hotProp))
            {
                if (hotProp.ValueKind == JsonValueKind.Number)
                    hotProp.TryGetInt64(out hot);
                else if (hotProp.ValueKind == JsonValueKind.String)
                    long.TryParse(hotProp.GetString(), out hot);
            }

            string en = TranslateTag(cn);
            items.Add(new JjwxcTagItem(id, cn, en, hot));
        }

        return items;
    }
}
