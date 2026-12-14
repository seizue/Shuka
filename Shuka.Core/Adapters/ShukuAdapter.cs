using System.Net;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

// 52shuku.net adapter
public class ShukuAdapter : ISiteAdapter
{
    public string SiteName => "52shuku.net";

    public bool Matches(string url) =>
        url.Contains("52shuku.net", StringComparison.OrdinalIgnoreCase);

    public string NormalizeUrl(string url)
    {
        // Strip chapter suffix: bkd7d_2.html -> bkd7d.html
        // Anchored to the real book-file shape (host + category/folder path + bk{id}.html) so
        // listing/category pages such as .../index_2.html are left intact.
        url = Regex.Replace(url, @"^(https?://(?:www\.)?52shuku\.net/(?:[^/?#]+/)*bk[^/?#]+)_\d+\.html$", "$1.html",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (url.StartsWith("http://")) url = "https://" + url[7..];
        if (!url.StartsWith("http")) url = "https://" + url;
        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string title = Regex.Match(html, @"<h1[^>]*>([\s\S]*?)</h1>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value;
        title = Regex.Replace(title, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        title = Regex.Replace(title, @"\s*\(\d+\)\s*$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
        if (string.IsNullOrWhiteSpace(title))
            title = Regex.Match(indexUrl, @"/([^/]+)\.html$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Groups[1].Value;

        string author = "Unknown";
        var am = Regex.Match(html, @"作者[：:]\s*([^\s【\n】<&]+)", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        if (am.Success) author = am.Groups[1].Value.Trim();

        string baseUrl = Regex.Replace(indexUrl, @"\.html$", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        var chapterUrls = Regex.Matches(html, @"href=[""']?([^""'\s>]+)[""']?", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout)
            .Select(m => m.Groups[1].Value)
            .Select(h => h.StartsWith("http") ? h : new Uri(new Uri(indexUrl), h).ToString())
            .Where(u => u.StartsWith(baseUrl + "_") && u.EndsWith(".html"))
            .Distinct()
            .OrderBy(u => { var m = Regex.Match(u, @"_(\d+)\.html$", RegexOptions.Compiled, AdapterHelpers.RegexTimeout); return m.Success ? int.Parse(m.Groups[1].Value) : 0; })
            .Select((u, i) => new ChapterRef(u, $"Page {i + 1}"))
            .ToList();

        string? cover = AdapterHelpers.ExtractMetaContent(html, "og:image");

        return new IndexInfo(title, author, chapterUrls, cover);
    }

    public List<string> ExtractChapterText(string html)
    {
        html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        html = Regex.Replace(html, @"<style[\s\S]*?</style>",   "", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // Body text lives in <article class="article-content">; paging + “bookmark 52shuku” promo are inside
        // the same article after <div class="pagination2">. Prev/next *novel* links sit outside </article>.
        string fragment = TryExtractShukuArticleBody(html) ?? html;

        var result = new List<string>();
        foreach (Match m in Regex.Matches(fragment, @"<p(?:\s[^>]*)?>([\s\S]*?)</p>", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
        {
            string inner = m.Groups[1].Value;
            inner = Regex.Replace(inner, @"<br\s*/?>", "\n", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            inner = Regex.Replace(inner, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            inner = WebUtility.HtmlDecode(inner);
            inner = Regex.Replace(inner, @"\u3000{2,}", "\n", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);

            foreach (string rawLine in inner.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.Replace("\u3000", " ").Trim();
                if (line.Length == 0 || IsShukuNoiseLine(line))
                    continue;
                if (Regex.IsMatch(line, @"[\u4e00-\u9fff\u3400-\u4dbf\uf900-\ufaff]", RegexOptions.Compiled, AdapterHelpers.RegexTimeout))
                    result.Add(line);
            }
        }

        return result;
    }

    /// <summary>
    /// Returns inner HTML of the reader article, truncated before the chapter pager and site promo block.
    /// </summary>
    private static string? TryExtractShukuArticleBody(string html)
    {
        var article = Regex.Match(html,
            @"<article[^>]*\barticle-content\b[^>]*>([\s\S]*?)</article>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!article.Success)
            return null;

        string inner = article.Groups[1].Value;

        var cutPager = Regex.Match(inner,
            @"([\s\S]*?)<div[^>]+class\s*=\s*[""'][^""']*\bpagination2\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (cutPager.Success)
            return EnsureTrailingClosingP(cutPager.Groups[1].Value);

        // Older/alternate templates: promo block after <hr>
        var cutPromo = Regex.Match(inner,
            @"([\s\S]*?)<hr\s*/?>\s*(?:<p[^>]*>)?\s*哦豁",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (cutPromo.Success)
            return EnsureTrailingClosingP(cutPromo.Groups[1].Value);

        return inner;
    }

    private static string EnsureTrailingClosingP(string text) =>
        text.TrimEnd().EndsWith("</p>", StringComparison.OrdinalIgnoreCase) ? text : text + "</p>";

    private static bool IsShukuNoiseLine(string t)
    {
        if (Regex.IsMatch(t,
                @"(^|\s)(目录|上一页|下一页|尾页)(\s|$)|52书库不错|收藏网址\s*https?://www\.52shuku\.net|传送门：|排行榜单|更多精彩小说推荐|专题推荐|本站内容来源互联网|版权&反馈|关于我们",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            return true;

        if (Regex.IsMatch(t,
                @"上一篇：|下一篇：|Table\s+of\s+contents|Previous\s+page|Next\s+page|Last\s+page|bookmark\s+the\s+URL|Portal:|Leaderboard|More\s+wonderful\s+novel|Special\s+Recommendation",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            return true;

        if (Regex.IsMatch(t, @"^\s*Top\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            return true;

        return false;
    }
}
