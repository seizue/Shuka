using System.Linq;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for 52shuku.net (52书库).
///
/// The site is a curated Chinese BL/danmei/romance novel library.
/// Search is disabled on the site ("search is close").
///
/// Recent (modern danmei):  https://www.52shuku.net/xiandaidushi/
///                          https://www.52shuku.net/xiandaidushi/index_{page}.html  (page 2+)
/// Popular (romance):       https://www.52shuku.net/yanqing/
///                          https://www.52shuku.net/yanqing/index_{page}.html       (page 2+)
///
/// Book URL format: https://www.52shuku.net/{category}/{folder}/bk{id}.html
/// No Cloudflare protection.
/// </summary>
public class ShukuBrowse : IBrowsableAdapter
{
    public string SiteName         => "52shuku.net";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => false;

    public string GetRecentUrl(int page = 1) =>
        page == 1
            ? "https://www.52shuku.net/xiandaidushi/"
            : $"https://www.52shuku.net/xiandaidushi/index_{page}.html";

    public string GetPopularUrl(int page = 1) =>
        page == 1
            ? "https://www.52shuku.net/yanqing/"
            : $"https://www.52shuku.net/yanqing/index_{page}.html";

    public string GetTop500Url(int page = 1) =>
        page == 1
            ? "https://www.52shuku.net/tuijian/gl_top.html"
            : $"https://www.52shuku.net/tuijian/gl_top_{page}.html";

    public static readonly IReadOnlyList<BrowseFilterOption> CategoryOptions =
    [
        new("xiandaidushi", "Modern Danmei (现代耽美)"),
        new("chuanyue",     "Transmigration Danmei (穿越耽美)"),
        new("jiakong",      "Ancient Danmei (古架耽美)"),
        new("gl",           "GL / Baihe (百合)"),
        new("bl",           "BL / Fanfic (综漫同人)"),
        new("yanqing",      "Romance (言情)"),
        new("nan",          "Male Lead (男频)"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> RankingOptions =
    [
        new("tuijian/gl_top",                "GL Top 500"),
        new("tuijian/30day_DanMei_Top100",   "BL Monthly Top 100"),
        new("tuijian/DanMei_top100",         "BL Yearly Top 100"),
        new("tuijian/30day_GL_Top100",       "GL Monthly Top 100"),
        new("tuijian/gl_top100",             "GL Yearly Top 100"),
        new("tuijian/30day_YanQing_Top100",  "Romance Monthly Top 100"),
        new("tuijian/yanqing_top100",        "Romance Yearly Top 100"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> BlTagOptions =
    [
        new("Tags/ZhuGongWen_BL",       "Seme (主攻文)"),
        new("Tags/ZhuShouWen_BL",       "Uke (主受文)"),
        new("Tags/HuGongWen_BL",        "Switch (互攻文)"),
        new("Tags/WuCp_BL",             "No CP (无CP)"),
        new("Tags/ABO_BL",              "ABO"),
        new("Tags/ShaoXiang_BL",        "Guideverse (哨向)"),
        new("Tags/KuaiChuanWen_BL",     "Quick Transmigration (快穿)"),
        new("Tags/ChuanShu_BL",         "Transmigrated into Book (穿书)"),
        new("Tags/WuXianLiu_BL",        "Infinite Flow (无限流)"),
        new("Tags/XiTongWen_BL",        "System (系统文)"),
        new("Tags/YuLeQuan_BL",         "Entertainment (娱乐圈)"),
        new("Tags/XiaoYuanWen_BL",      "Campus (校园文)"),
        new("Tags/ZhongTianWen_BL",     "Farming (种田文)"),
        new("Tags/XianXiaWen_BL",       "Xianxia (仙侠文)"),
        new("Tags/XingJiWen_BL",        "Interstellar (星际文)"),
        new("Tags/MoShiWen_BL",         "Apocalypse (末世文)"),
        new("Tags/ChongZuWen_BL",       "Zerg (虫族文)"),
        new("Tags/TianChongWen_BL",     "Sweet Romance (甜宠文)"),
        new("Tags/ShuangWen_BL",        "Power Fantasy (爽文)"),
        new("Tags/NveWen_BL",           "Angst (虐恋)"),
        new("Tags/PoJingChongYuan_BL",  "Broken Mirror Reunited (破镜重圆)"),
        new("Tags/HunHouWen_BL",        "Marriage First (先婚后爱)"),
        new("Tags/QiangQiangWen_BL",    "Strong x Strong (强强文)"),
    ];

    public static readonly IReadOnlyList<BrowseFilterOption> BgTagOptions =
    [
        new("Tags/XianYan_BG",          "Modern Romance (现言)"),
        new("Tags/GuYan_BG",            "Ancient Romance (古言)"),
        new("Tags/NianDai70_BG",        "1970s Era (七零年代)"),
        new("Tags/KuaiChuanWen_BG",     "Quick Transmigration (快穿)"),
        new("Tags/GongDouWen_BG",       "Palace Intrigue (宫斗)"),
        new("Tags/NvPeiWen_BG",         "Female Supporting (女配文)"),
        new("Tags/TianChongWen_BG",     "Sweet Romance (甜宠文)"),
        new("Tags/ShuangWen_BG",        "Power Fantasy (爽文)"),
        new("Tags/WuCp_BG",             "No CP (无CP)"),
    ];

    public static string BuildUrlForKey(string key, int page = 1)
    {
        if (page < 1) page = 1;
        string k = string.IsNullOrWhiteSpace(key) ? "xiandaidushi" : key.Trim().Trim('/');
        if (k.StartsWith("tuijian/", StringComparison.OrdinalIgnoreCase))
        {
            return page == 1
                ? $"https://www.52shuku.net/{k}.html"
                : $"https://www.52shuku.net/{k}_{page}.html";
        }

        return page == 1
            ? $"https://www.52shuku.net/{k}/"
            : $"https://www.52shuku.net/{k}/index_{page}.html";
    }

    public IReadOnlyList<SourceFilter>? Filters => new SourceFilter[]
    {
        new("Modern Danmei",        page => BuildUrlForKey("xiandaidushi", page)),
        new("Transmigration Danmei", page => BuildUrlForKey("chuanyue", page)),
        new("Ancient Danmei",       page => BuildUrlForKey("jiakong", page)),
        new("GL / Baihe",           page => BuildUrlForKey("gl", page)),
        new("BL / Fanfic",          page => BuildUrlForKey("bl", page)),
        new("Romance",              page => BuildUrlForKey("yanqing", page)),
        new("Top 500",              page => BuildUrlForKey("tuijian/gl_top", page)),
    };

    // Search is disabled on the site — fall back to recent listing but include query for local filtering
    public string GetSearchUrl(string query, int page = 1) =>
        GetRecentUrl(page) + "?q=" + Uri.EscapeDataString(query);

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Extract query from pageUrl if present, to filter results locally
        string? query = null;
        var queryMatch = Regex.Match(pageUrl, @"[?&]q=([^&]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (queryMatch.Success)
            query = Uri.UnescapeDataString(queryMatch.Groups[1].Value);

        // Each novel entry on 52shuku listing pages is structured as:
        //   <article class="excerpt">
        //     <header><h2><a href="https://www.52shuku.net/.../bk....html">Title_Author【status】 </a></h2></header>
        //     <span class="note">　　[GL] 《Title》作者：Author【status】　　简介：　　Synopsis text...</span>
        //     ...
        //   </article>

        var articlePattern = new Regex(
            @"<article[^>]*\bexcerpt\b[^>]*>([\s\S]*?)</article>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var linkPattern = new Regex(
            @"<a\s[^>]*href=[""'](https?://(?:www\.)?52shuku\.net/[^""']+\.html)[""'][^>]*>\s*([^<]{2,120}?)\s*</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        var notePattern = new Regex(
            @"<span[^>]*\bnote\b[^>]*>([\s\S]*?)</span>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        foreach (Match am in articlePattern.Matches(html))
        {
            string articleHtml = am.Groups[1].Value;

            // Find the book link in the h2 heading
            var lm = linkPattern.Match(articleHtml);
            if (!lm.Success) continue;

            string url = lm.Groups[1].Value.Trim();

            // Ignore non-novel aggregation / category / top list links and year recommendations (e.g. 2026年...小说推荐)
            if (url.Contains("/tuijian/") || url.Contains("_top") || url.Contains("/Top/") || url.EndsWith("/shuoming.html") || Regex.IsMatch(url, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                continue;

            // Heading text: "Title_Author【status】"
            string headingText = System.Net.WebUtility.HtmlDecode(
                Regex.Replace(lm.Groups[2].Value, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());

            // Skip year recommendation titles (e.g. "2026年综漫同人小说推荐", "2026年...")
            if (Regex.IsMatch(headingText, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) || headingText.Contains("小说推荐"))
                continue;

            if (!seen.Add(url)) continue;

            // Strip status suffix like 【完结】【完结+番外】
            string cleanHeading = Regex.Replace(headingText, @"[【\[][^】\]]*[】\]]", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
            cleanHeading = cleanHeading.TrimEnd('_').Trim();

            // Split on last underscore to separate title from author
            string title  = cleanHeading;
            string? author = null;
            int lastUnderscore = cleanHeading.LastIndexOf('_');
            if (lastUnderscore > 0)
            {
                title  = cleanHeading[..lastUnderscore].Trim();
                author = cleanHeading[(lastUnderscore + 1)..].Trim();
                if (string.IsNullOrWhiteSpace(author)) author = null;
            }

            if (string.IsNullOrWhiteSpace(title) || title.Length < 2 || Regex.IsMatch(title, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout)) continue;

            // Extract synopsis from <span class="note">
            // The note looks like: "　　[GL] 《Title》作者：Author【status】　　简介：　　actual synopsis..."
            // or:                  "　　[GL] 《Title》作者：Author　　文案：　　blurb..."
            string? desc = null;
            var nm = notePattern.Match(articleHtml);
            if (nm.Success)
            {
                string noteRaw = System.Net.WebUtility.HtmlDecode(
                    Regex.Replace(nm.Groups[1].Value, @"<[^>]+>", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());
                noteRaw = noteRaw.Replace("\u3000", " ").Trim();

                int tipsIdx = noteRaw.IndexOf("Tips", StringComparison.OrdinalIgnoreCase);
                if (tipsIdx > 0)
                    noteRaw = noteRaw[..tipsIdx].Trim();

                int tagIdx = noteRaw.IndexOf("所属专题", StringComparison.OrdinalIgnoreCase);
                if (tagIdx > 0)
                    noteRaw = noteRaw[..tagIdx].Trim();

                var synM = Regex.Match(noteRaw, @"(?:简介|文案)[：:]\s*(.+)", RegexOptions.Compiled | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);
                if (synM.Success)
                    desc = Regex.Replace(synM.Groups[1].Value, @"\s+", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
                else
                    desc = noteRaw.Length > 10 ? noteRaw : null;
            }

            var chMeta = ExtractChapterMeta((desc ?? "") + " " + headingText);
            novels.Add(new NovelEntry(title, author, url, null, desc, null, chMeta.count, chMeta.text));
        }

        // Support for Top 500 page entries: <h3>1、<a href="...">Title_Author【status】</a></h3>
        var h3Pattern = new Regex(
            @"<h3[^>]*>\s*(?:\d+[\u3001\.、])?\s*<a\s[^>]*href=[""'](https?://(?:www\.)?52shuku\.net/[^""']+\.html)[""'][^>]*>\s*([^<]{2,120}?)\s*</a>\s*</h3>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        foreach (Match hm in h3Pattern.Matches(html))
        {
            string url = hm.Groups[1].Value.Trim();
            if (url.Contains("/tuijian/") || url.Contains("_top") || url.Contains("/Top/") || Regex.IsMatch(url, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout)) continue;

            string headingText = System.Net.WebUtility.HtmlDecode(
                Regex.Replace(hm.Groups[2].Value, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());

            if (Regex.IsMatch(headingText, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) || headingText.Contains("小说推荐")) continue;
            if (!seen.Add(url)) continue;

            string cleanHeading = Regex.Replace(headingText, @"[【\[][^】\]]*[】\]]", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
            cleanHeading = cleanHeading.TrimEnd('_').Trim();

            string title = cleanHeading;
            string? author = null;
            int lastUnderscore = cleanHeading.LastIndexOf('_');
            if (lastUnderscore > 0)
            {
                title = cleanHeading[..lastUnderscore].Trim();
                author = cleanHeading[(lastUnderscore + 1)..].Trim();
                if (string.IsNullOrWhiteSpace(author)) author = null;
            }

            if (string.IsNullOrWhiteSpace(title) || title.Length < 2 || Regex.IsMatch(title, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout)) continue;

            string? desc = null;
            int blockStart = hm.Index + hm.Length;
            int blockEnd = Math.Min(html.Length, blockStart + 600);
            string block = html.Substring(blockStart, blockEnd - blockStart);
            var descM = Regex.Match(block, @"<p[^>]*>([\s\S]*?)</p>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (descM.Success)
            {
                string noteRaw = System.Net.WebUtility.HtmlDecode(
                    Regex.Replace(descM.Groups[1].Value, @"<[^>]+>", " ", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());
                noteRaw = noteRaw.Replace("\u3000", " ").Trim();
                var synM = Regex.Match(noteRaw, @"(?:简介|文案)[：:]\s*　*(.{10,600})", RegexOptions.Compiled | RegexOptions.Singleline, AdapterHelpers.RegexTimeout);
                desc = synM.Success ? synM.Groups[1].Value.Trim() : (noteRaw.Length > 10 ? noteRaw : null);
            }

            var chMeta = ExtractChapterMeta((desc ?? "") + " " + headingText);
            novels.Add(new NovelEntry(title, author, url, null, desc, null, chMeta.count, chMeta.text));
        }

        // Fallback: scan for any 52shuku book links with adjacent text
        if (novels.Count == 0)
        {
            var linkFallback = new Regex(
                @"href=[""'](https?://(?:www\.)?52shuku\.net/[^""']+/bk[^""']+\.html)[""'][^>]*>\s*([^<]{2,80})\s*</a>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            foreach (Match m in linkFallback.Matches(html))
            {
                string url = m.Groups[1].Value;
                if (url.Contains("/tuijian/") || Regex.IsMatch(url, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout)) continue;
                if (!seen.Add(url)) continue;
                string rawTitle = System.Net.WebUtility.HtmlDecode(m.Groups[2].Value.Trim());
                string title = Regex.Replace(rawTitle, @"[【\[][^】\]]*[】\]]", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
                if (title.Length < 2 || Regex.IsMatch(title, @"\d{4}年", RegexOptions.Compiled, AdapterHelpers.RegexTimeout) || title.Contains("小说推荐")) continue;
                novels.Add(new NovelEntry(title, null, url, null, null, null));
            }
        }

        // Apply local query filtering if present
        if (!string.IsNullOrEmpty(query))
        {
            novels = novels.Where(n =>
                (n.Title != null && n.Title.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                (n.Author != null && n.Author.Contains(query, StringComparison.OrdinalIgnoreCase))
            ).ToList();
        }

        // Pagination: pages use index_{page}.html
        bool hasNext = html.Contains("下一页") || html.Contains("next page", StringComparison.OrdinalIgnoreCase);
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl, @"index_(\d+)\.html$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }

    private static (int? count, string? text) ExtractChapterMeta(string window)
    {
        var cn = Regex.Match(window, @"(?:共|总)?\s*([0-9]{1,5})\s*章", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (cn.Success && int.TryParse(cn.Groups[1].Value, out int cnCount) && cnCount > 0)
            return (cnCount, $"{cnCount} ch");
        var en = Regex.Match(window, @"\b([0-9]{1,5})\s*chapters?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (en.Success && int.TryParse(en.Groups[1].Value, out int enCount) && enCount > 0)
            return (enCount, $"{enCount} ch");
        return (null, null);
    }
}
