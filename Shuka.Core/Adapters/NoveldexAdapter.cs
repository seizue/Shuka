using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Site adapter for noveldex.io — an English web-novel aggregator.
///
/// Novel index URL : https://noveldex.io/series/novel/{slug}
/// Chapter URL     : https://noveldex.io/series/novel/{slug}/chapter/{num}
///
/// The site is a Next.js SPA; pages are server-side rendered so the raw HTML
/// still contains the content, but it must be loaded through the WebView to get
/// the full rendered DOM.  No Cloudflare protection, but JS is required.
/// Content is already in English — no translation needed.
/// </summary>
public class NoveldexAdapter : ISiteAdapter
{
    public string SiteName => "noveldex.io";
    public bool RequiresCfBypass => false;  // Next.js SPA with SSR — chapter RSC payload is decrypted via native C# XOR; direct HttpClient works without CF.
    public bool StopOnFirstLockedChapter => true;  // Noveldex paywall is contiguous — once locked, all following are locked too.

    public bool Matches(string url) => IsNoveldexUrl(url);

    /// <summary>noveldex.io content is already in English — downloads should skip translation.</summary>
    public static bool IsNoveldexUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) &&
        url.Contains("noveldex.io", StringComparison.OrdinalIgnoreCase);

    /// <summary>Default site-wide og:image — not a novel cover.</summary>
    public static bool IsSiteDefaultOgImage(string url) =>
        url.Contains("uploads/settings/ogImage", StringComparison.OrdinalIgnoreCase);

    /// <summary>Decode /_next/image proxy URLs and normalise relative paths.</summary>
    public static string? NormalizeCoverUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        url = url.Trim();

        if (url.Contains("/_next/image", StringComparison.OrdinalIgnoreCase) &&
            url.Contains("url=", StringComparison.OrdinalIgnoreCase))
        {
            var m = Regex.Match(url, @"[?&]url=([^&]+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (m.Success)
            {
                string inner = Uri.UnescapeDataString(m.Groups[1].Value);
                if (inner.Contains('?')) inner = inner[..inner.IndexOf('?')];
                if (!string.IsNullOrWhiteSpace(inner)) url = inner;
            }
        }

        if (url.StartsWith("//")) url = "https:" + url;
        else if (url.StartsWith('/')) url = "https://noveldex.io" + url;

        return url;
    }

    /// <summary>Referer required by media.noveldex.io CDN hotlink checks.</summary>
    public static string? GetCoverReferer(string url) =>
        IsNoveldexUrl(url) || url.Contains("media.noveldex.io", StringComparison.OrdinalIgnoreCase)
            ? "https://noveldex.io/"
            : null;

    // JSON property names to probe inside the __NEXT_DATA__ payload.  Parsed
    // structurally with JsonDocument rather than regex-scraped out of nested JSON.
    private static readonly string[] CountPropertyNames =
        { "totalChapters", "chapterCount", "total_chapters", "chaptersCount" };

    private static readonly string[] GlobalLastChapterPropertyNames =
        { "globalLastChapter", "lastChapterNumber", "lastChapter", "lastChapterIndex" };

    private static readonly string[] ChapterNumberPropertyNames =
        { "chapterNumber", "chapter_number", "number" };

    /// <summary>Canonical chapter URL: https://noveldex.io/series/{type}/{slug}/chapter/{num}</summary>
    private static readonly Regex ChapterUrlRe = new(
        @"^(?<index>https?://(?:www\.)?noveldex\.io/series/[^/?#]+/[^/?#]+)/chapter/\d+/?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        AdapterHelpers.RegexTimeout);

    /// <summary>Strips any query string or fragment (e.g. ?ref=browse) from a URL.</summary>
    private static readonly Regex QueryFragmentRe = new(
        @"[?#].*$",
        RegexOptions.Compiled,
        AdapterHelpers.RegexTimeout);

    public string NormalizeUrl(string url)
    {
        if (!url.StartsWith("http")) url = "https://" + url;

        // Strip ?ref=... or any other query/fragment suffixes first
        url = QueryFragmentRe.Replace(url, "");

        // If pasted a chapter URL, redirect to the series index
        // e.g. /series/novel/{slug}/chapter/{num}  →  /series/novel/{slug}
        var chapterM = ChapterUrlRe.Match(url);
        if (chapterM.Success) return chapterM.Groups["index"].Value;

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        string slug = Regex.Match(indexUrl,
            @"/series/(?:[^/]+/)*([^/?#]+)/?$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Groups[1].Value;

        // Strip the noscript block first — it contains a duplicate "JavaScript Required" h1
        // that would shadow the real title if matched first.
        string cleanHtml = Regex.Replace(html, @"<noscript[\s\S]*?</noscript>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<script[\s\S]*?</script>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>",  "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // ── Title ────────────────────────────────────────────────────────────
        // Rendered as <h1 ...>Title</h1> on the series page
        string title = "";
        var h1 = Regex.Match(cleanHtml, @"<h1[^>]*>\s*([^<]+?)\s*</h1>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (h1.Success) title = WebUtility.HtmlDecode(h1.Groups[1].Value.Trim());

        if (string.IsNullOrWhiteSpace(title))
        {
            // og:title fallback
            var ogTitle = AdapterHelpers.ExtractMetaContent(html, "og:title");
            if (ogTitle != null) title = WebUtility.HtmlDecode(ogTitle);
        }

        if (string.IsNullOrWhiteSpace(title))
            title = slug.Replace('-', ' ');

        // ── Author / Translation group ────────────────────────────────────────
        // noveldex.io shows the translation team name, not the original author.
        // We capture it as the "author" since it's the most available metadata.
        string author = "Unknown";
        // <a href="/team/...">Team Name</a>
        var teamM = Regex.Match(cleanHtml,
            @"<a[^>]+href=""/team/[^""]+""[^>]*>\s*([^<]+?)\s*</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (teamM.Success)
            author = WebUtility.HtmlDecode(teamM.Groups[1].Value.Trim());

        // ── Chapter list ──────────────────────────────────────────────────────
        // Read total count from __NEXT_DATA__ JSON or page headers/links, and synthesise all URLs 1..N.
        int totalChapters = 0;

        // Strategy 1: parse the __NEXT_DATA__ payload structurally with JsonDocument
        // instead of regex-scraping numeric fields out of nested JSON.
        string? nextDataJson = ExtractNextDataJson(html);
        JsonElement nextDataRoot = default;
        bool hasNextData = nextDataJson != null && TryParseJson(nextDataJson, out nextDataRoot);
        if (hasNextData)
        {
            if (TryFindFirstInt(nextDataRoot, CountPropertyNames, out int jsonCount) && jsonCount > 0)
                totalChapters = jsonCount;

            // globalLastChapter is a reliable field that contains the true total even
            // when the chapter list is paginated (the page only renders 100 at a time).
            if (TryFindFirstInt(nextDataRoot, GlobalLastChapterPropertyNames, out int globalLast) && globalLast > totalChapters)
                totalChapters = globalLast;

            // Also check for highest chapter number in JSON
            if (TryFindMaxInt(nextDataRoot, ChapterNumberPropertyNames, out int maxNumber) && maxNumber > totalChapters)
                totalChapters = maxNumber;
        }

        // Strategy 1b: globalLastChapter in full HTML (React Flight / RSC payload).
        // This field is injected by noveldex.io even when __NEXT_DATA__ is absent.
        // It always reflects the real total chapter count regardless of pagination.
        {
            var globalM = Regex.Match(html, @"globalLastChapter[^:]{0,10}:\s*(\d+)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (globalM.Success && int.TryParse(globalM.Groups[1].Value, out int globalLast) && globalLast > totalChapters)
                totalChapters = globalLast;
        }

        // Strategy 2: Find max chapter number from any /chapter/(\d+) links in HTML
        foreach (Match m in Regex.Matches(html, @"/chapter/(\d+)",
                     RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
        {
            if (int.TryParse(m.Groups[1].Value, out int c) && c > totalChapters)
                totalChapters = c;
        }

        // Strategy 3: Explicit "Chapters (N)", "Total Chapters: N", or "N Chapters" in HTML
        if (totalChapters == 0)
        {
            foreach (Match m in Regex.Matches(cleanHtml, @"(\d+)\s*Chapters?|Chapters?\s*\(?\s*(\d+)\s*\)?",
                         RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            {
                string numStr = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (int.TryParse(numStr, out int c) && c > totalChapters)
                    totalChapters = c;
            }
        }

        // Scrape chapter titles from the visible links
        var chapterTitles = new Dictionary<int, string>();
        var titlePattern = new Regex(
            @"href=[""']/series/(?:[^/""']+/)*" + Regex.Escape(slug) +
            @"/chapter/(\d+)[""'][^>]*>\s*([^<]{2,200}?)\s*</a>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        foreach (Match m in titlePattern.Matches(html))
        {
            if (!int.TryParse(m.Groups[1].Value, out int num)) continue;
            if (chapterTitles.ContainsKey(num)) continue;
            string ct = WebUtility.HtmlDecode(m.Groups[2].Value.Trim());
            ct = Regex.Replace(ct, @"^Chapter\s+\d+\s+Chapter\s+\d+\s*[-–—]\s*", "",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            ct = Regex.Replace(ct, @"^Chapter\s+\d+\s*[-–—]\s*", "",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout).Trim();
            if (!string.IsNullOrWhiteSpace(ct))
                chapterTitles[num] = ct;
        }

        // Ensure totalChapters is at least as large as the highest scraped chapter index
        int maxScraped = chapterTitles.Count > 0 ? chapterTitles.Keys.Max() : 0;
        totalChapters = Math.Max(totalChapters, maxScraped);

        // Build the full chapter list: synthesise URLs for all 1..totalChapters
        string baseChapterUrl = indexUrl.TrimEnd('/') + "/chapter/";
        var chapters = Enumerable.Range(1, totalChapters)
            .Select(n =>
            {
                string chTitle = chapterTitles.TryGetValue(n, out string? t) && !string.IsNullOrWhiteSpace(t)
                    ? t
                    : $"Chapter {n}";
                return new ChapterRef(baseChapterUrl + n, chTitle);
            })
            .ToList();

        // ── Cover ─────────────────────────────────────────────────────────────
        string? cover = null;

        // Priority 0: og:image injected by WebView bypass with the real CDN URL
        var injectedOg = Regex.Match(html,
            @"<meta[^>]+data-shuka-injected=[""']1[""'][^>]+content=[""']([^""']+)[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (!injectedOg.Success)
            injectedOg = Regex.Match(html,
                @"<meta[^>]+content=[""']([^""']+)[""'][^>]+data-shuka-injected=[""']1[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        if (injectedOg.Success)
            cover = NormalizeCoverUrl(injectedOg.Groups[1].Value.Trim());

        // Priority 1: Direct CDN URLs with "cover" in the path
        if (cover == null)
        {
            var coverImg = Regex.Match(html,
                @"(?:src|content)=[""'](https://media\.noveldex\.io/[^""']*cover[^""']*)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (coverImg.Success) cover = NormalizeCoverUrl(coverImg.Groups[1].Value.Trim());
        }

        // Priority 2: Next.js /_next/image proxy — prefer decoded URLs containing "cover"
        if (cover == null)
        {
            foreach (Match nextImg in Regex.Matches(html,
                         @"src=[""']((?:https://noveldex\.io)?/_next/image\?url=([^""']+?)(?:&amp;|&)[^""']*)[""']",
                         RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            {
                string decoded = Uri.UnescapeDataString(nextImg.Groups[2].Value.Trim());
                if (decoded.Contains('?')) decoded = decoded[..decoded.IndexOf('?')];
                if (decoded.Contains("cover", StringComparison.OrdinalIgnoreCase) && decoded.StartsWith("http"))
                {
                    cover = decoded;
                    break;
                }
            }
        }

        // Priority 3: Any /_next/image proxy pointing at media.noveldex.io
        if (cover == null)
        {
            var nextImg = Regex.Match(html,
                @"src=[""']((?:https://noveldex\.io)?/_next/image\?url=([^""'&]+)[^""']*)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (!nextImg.Success)
                nextImg = Regex.Match(html,
                    @"src=[""']((?:https://noveldex\.io)?/_next/image\?url=([^""']+?)(?:&amp;|&)[^""']*)[""']",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (nextImg.Success)
            {
                string rawParam = nextImg.Groups[2].Value.Trim();
                string decoded  = Uri.UnescapeDataString(rawParam);
                if (decoded.Contains('?')) decoded = decoded[..decoded.IndexOf('?')];
                if (decoded.StartsWith("http"))
                    cover = decoded;
                else if (nextImg.Groups[1].Value.StartsWith("http"))
                    cover = NormalizeCoverUrl(nextImg.Groups[1].Value);
            }
        }

        // Priority 4: __NEXT_DATA__ JSON — prefer CDN URLs with "cover" in the path.
        // Parsed structurally with JsonDocument instead of regex over nested JSON.
        if (cover == null && hasNextData)
        {
            cover = TryFindString(nextDataRoot, static v =>
                        v.StartsWith("https://media.noveldex.io/", StringComparison.OrdinalIgnoreCase) &&
                        v.Contains("cover", StringComparison.OrdinalIgnoreCase))
                    ?? TryFindString(nextDataRoot, static v =>
                        v.StartsWith("https://media.noveldex.io/", StringComparison.OrdinalIgnoreCase));
        }

        // Priority 5: og:image meta tag (skip the site-wide default logo)
        if (cover == null)
        {
            string? og = AdapterHelpers.ExtractMetaContent(html, "og:image");
            if (og != null && !IsSiteDefaultOgImage(og))
                cover = NormalizeCoverUrl(og);
        }

        // Priority 6: Any CDN series image that explicitly contains "cover"
        if (cover == null)
        {
            var mediaImg = Regex.Match(html,
                @"src=[""'](https://media\.noveldex\.io/series/[^""']*cover[^""']*)[""']",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (mediaImg.Success) cover = mediaImg.Groups[1].Value.Trim();
        }

        cover = NormalizeCoverUrl(cover);

        return new IndexInfo(title, author, chapters, cover);
    }

    /// <summary>
    /// Checks if the page HTML or visible body text indicates a paywalled/locked chapter on noveldex.io.
    /// </summary>
    public static bool IsNoveldexPaywalled(string htmlOrText)
    {
        if (string.IsNullOrWhiteSpace(htmlOrText)) return false;

        if (htmlOrText.Contains("Unlock to continue reading", StringComparison.OrdinalIgnoreCase) ||
            htmlOrText.Contains("coinsSign in to Unlock",     StringComparison.OrdinalIgnoreCase) ||
            htmlOrText.Contains("Sign in to Unlock",          StringComparison.OrdinalIgnoreCase) ||
            htmlOrText.Contains("Unlock Chapter",             StringComparison.OrdinalIgnoreCase) ||
            htmlOrText.Contains("Unlock this chapter",        StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Proximity check: "unlock" and "coins" within 40 chars of each other
        if (Regex.IsMatch(htmlOrText, @"\bunlock\b.{1,40}\bcoins?\b",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(htmlOrText, @"\bcoins?\b.{1,40}\bunlock\b",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
        {
            return true;
        }

        return false;
    }

    public List<string> ExtractChapterText(string html)
    {
        var result = new List<string>();

        // ── Paywall / locked-chapter detection ─────────────────────────────────
        // noveldex.io locked chapters show "Unlock to continue reading - N coins"
        // instead of actual content. Return empty so the caller skips this chapter
        // rather than saving coin-paywall boilerplate as chapter text.
        if (IsNoveldexPaywalled(html)) return result; // empty - chapter is paywalled
        // Priority 0: Native C# XOR decryption from RSC Flight payload
        // Extracts the 100% complete chapter text (all paragraphs to the very last sentence)
        // without depending on browser hydration/scrolling or IPC truncation.
        var decrypted = TryDecryptXorPayload(html);
        if (decrypted.Count > 0) return decrypted;

        // If content was extracted directly into #shuka-extracted by Playwright/WebView,
        // extract only those paragraphs to avoid any site navigation, header, or footer.
        int shukaIdx = html.IndexOf("id=\"shuka-extracted\"", StringComparison.OrdinalIgnoreCase);
        if (shukaIdx < 0)
            shukaIdx = html.IndexOf("id='shuka-extracted'", StringComparison.OrdinalIgnoreCase);

        if (shukaIdx >= 0)
        {
            int closeDiv = html.IndexOf("</div>", shukaIdx, StringComparison.OrdinalIgnoreCase);
            string block = closeDiv > shukaIdx ? html[shukaIdx..closeDiv] : html[shukaIdx..];
            foreach (Match pm in Regex.Matches(block, @"<p[^>]*>([\s\S]+?)</p>",
                         RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            {
                string text = System.Net.WebUtility.HtmlDecode(Regex.Replace(pm.Groups[1].Value, @"<[^>]+>", "",
                    RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());
                if (text.Length >= 3 && !IsBoilerplateOrFooter(text))
                    result.Add(text);
            }
            if (result.Count > 0) return result;
        }

        // Clean out header, footer, navigation, and sidebar containers so site boilerplate
        // (e.g. RSS Feed, Privacy Policy, Terms of Service, About Us, Copyright, Comments)
        // is never matched as story paragraphs.
        string cleanHtml = html;
        cleanHtml = Regex.Replace(cleanHtml, @"<header[\s\S]*?</header>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<footer[\s\S]*?</footer>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<nav[\s\S]*?</nav>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<aside[\s\S]*?</aside>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<noscript[\s\S]*?</noscript>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        // ── Strategy 1: Paragraph (<p>) tags from rendered DOM ─────────────────
        foreach (Match pm in Regex.Matches(cleanHtml, @"<p[^>]*>([\s\S]+?)</p>",
                     RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
        {
            string raw = pm.Groups[1].Value;
            if (raw.Contains("<img", StringComparison.OrdinalIgnoreCase)) continue;
            string text = Regex.Replace(raw, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim();
            text = System.Net.WebUtility.HtmlDecode(text);
            if (text.Length >= 10 && !IsBoilerplateOrFooter(text))
                result.Add(text);
        }
        if (result.Count > 0) return result;

        // ── Strategy 2: __NEXT_DATA__ JSON (reliable, present before hydration) ──
        string? chapterNextData = ExtractNextDataJson(cleanHtml);
        if (chapterNextData != null)
        {
            var fromJson = ExtractFromNextData(chapterNextData);
            if (fromJson.Count > 0) return fromJson;
        }

        // ── Strategy 3: hydrated DOM fallback ─────────────────────────────────
        if (cleanHtml.Contains("JavaScript is required to view this content",
                StringComparison.OrdinalIgnoreCase) &&
            !cleanHtml.Contains("</p>", StringComparison.OrdinalIgnoreCase))
        {
            return new List<string>();
        }

        cleanHtml = Regex.Replace(cleanHtml, @"<script[\s\S]*?</script>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        cleanHtml = Regex.Replace(cleanHtml, @"<style[\s\S]*?</style>", "",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

        string? content = null;
        foreach (string pattern in new[]
        {
            @"<div[^>]+class=[""'][^""']*\bprose\b[^""']*[""'][^>]*>([\s\S]+?)</div>\s*</div>",
            @"<article[^>]*>([\s\S]+?)</article>",
            @"<div[^>]+class=[""'][^""']*\bchapter(?:-content|-body)?\b[^""']*[""'][^>]*>([\s\S]+?)</div>\s*</div>",
            @"<div[^>]+class=[""'][^""']*\bcontent\b[^""']*[""'][^>]*>([\s\S]+?)</div>\s*</div>",
            @"<div[^>]+id=[""']content[""'][^>]*>([\s\S]+?)</div>",
        })
        {
            var m = Regex.Match(cleanHtml, pattern,
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (m.Success && m.Groups[1].Value.Length > 200)
            {
                content = m.Groups[1].Value;
                break;
            }
        }

        content ??= cleanHtml;
        content = Regex.Replace(content, @"<br\s*/?>", "\n",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<p[^>]*>", "\n",
            RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
        content = Regex.Replace(content, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
        content = System.Net.WebUtility.HtmlDecode(content);

        var lines = new List<string>();
        foreach (string line in content.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length < 3 || IsBoilerplateOrFooter(trimmed)) continue;
            if (Regex.IsMatch(trimmed, @"^(?:prev(?:ious)?|next|←|→|\d+\s*/\s*\d+)$",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
                continue;
            lines.Add(trimmed);
        }
        return lines;
    }

    private static bool IsBoilerplateOrFooter(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;

        if (Regex.IsMatch(text, @"^(?:JavaScript|Cookies|Privacy|Terms|Copyright|Unlock|Sign in|Please enable|Toggle Menu)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^(?:Home|Series|Collections|Community|Library|Coins Shop|Novels|Comics|Search series)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^(?:First chapter|Last chapter|Next chapter|Previous chapter)$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"(?:NovelDex\s*[-–—]\s*Your Ultimate Destination For the Best Web Novels)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^(?:Made by Vine|Vine)$",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"(?:RSS Feed|Privacy Policy|Terms of Service|Content Takedown Policy|Refund Policy|About Us)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"(?:All Rights Reserved|CULTURAL COMMUNICATION|Join the conversation|Sign in to leave a comment)",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^\d{1,3}(?:,\d{3})*\s+words",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^\d{1,3}(?:,\d{3})*\s+views",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^Report\s+Issue",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^Like\s+\d+",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"^\d+[\s\d,]*words[\s\d,]*views",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"words.*views.*Report Issue",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            Regex.IsMatch(text, @"Report Issue.*First chapter",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout) ||
            text.Contains("permanent access", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Unlocking grants",  StringComparison.OrdinalIgnoreCase) ||
            text.Contains("requestAnimationFrame", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static List<string> ExtractFromNextData(string json)
    {
        var result = new List<string>();

        // Walk the JSON structurally (JsonDocument) and pick the longest string value
        // that looks like chapter content, instead of regex-scraping string literals
        // out of nested JSON.
        if (!TryParseJson(json, out JsonElement root)) return result;

        string best = "";
        foreach (string val in EnumerateStrings(root))
        {
            // Only strings longer than 200 chars, and prefer values that contain
            // multiple sentence-like chunks.
            if (val.Length > 200 && val.Length > best.Length &&
                (val.Contains("<p") || val.Contains('\n') || val.Split('\n').Length > 3))
            {
                best = val;
            }
        }

        if (string.IsNullOrWhiteSpace(best)) return result;

        // best may be HTML or plain text with \n separators
        if (best.Contains("<p"))
        {
            // Strip HTML and split on <p>/<br>
            best = Regex.Replace(best, @"<br\s*/?>", "\n",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            best = Regex.Replace(best, @"<p[^>]*>", "\n",
                RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            best = Regex.Replace(best, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            best = System.Net.WebUtility.HtmlDecode(best);
        }

        foreach (string line in best.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (trimmed.Length < 10) continue;
            if (Regex.IsMatch(trimmed, @"^(?:prev(?:ious)?|next|←|→|\d+\s*/\s*\d+)$",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
                continue;
            result.Add(trimmed);
        }

        return result;
    }

    /// <summary>
    /// Decrypts chapter text directly from the RSC Flight payload or HTML using
    /// Noveldex client-side XOR decryption algorithm.
    /// This gives 100% full, unabridged chapter content without any browser DOM truncations.
    /// </summary>
    private static List<string> TryDecryptXorPayload(string html)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(html)) return result;

        try
        {
            // 1. Locate xorEncryption configuration JSON
            const string searchKey = "xorEncryption";
            int idx = html.IndexOf(searchKey, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return result;

            int openBrace = html.IndexOf('{', idx);
            if (openBrace < 0) return result;
            int closeBrace = html.IndexOf('}', openBrace);
            if (closeBrace < 0) return result;

            string rawJson = html.Substring(openBrace, closeBrace - openBrace + 1).Replace("\\\"", "\"");
            using var doc = System.Text.Json.JsonDocument.Parse(rawJson);
            var root = doc.RootElement;

            if (!root.TryGetProperty("encryptedBase64", out var encProp) ||
                !root.TryGetProperty("partialKeyHint", out var hintProp) ||
                !root.TryGetProperty("timestamp", out var timeProp) ||
                !root.TryGetProperty("clientNonce", out var nonceProp))
            {
                return result;
            }

            string slotRef = encProp.GetString() ?? "";
            string slot = slotRef.TrimStart('$');
            string hint = hintProp.GetString() ?? "";
            long timestamp = timeProp.GetInt64();
            string nonce = nonceProp.GetString() ?? "";

            if (string.IsNullOrEmpty(slot) || string.IsNullOrEmpty(hint)) return result;

            // 2. Find the encrypted binary in RSC flight slot: `<slot>:T<hex_length>,<base64>`
            string marker = slot + ":T";
            int slotIdx = html.IndexOf(marker, StringComparison.Ordinal);
            if (slotIdx < 0) return result;

            int commaIdx = html.IndexOf(',', slotIdx);
            if (commaIdx < 0) return result;

            string hexLen = html.Substring(slotIdx + marker.Length, commaIdx - (slotIdx + marker.Length));
            if (!int.TryParse(hexLen, System.Globalization.NumberStyles.HexNumber, null, out int len) || len <= 0)
                return result;

            if (commaIdx + 1 + len > html.Length) return result;
            string base64Str = html.Substring(commaIdx + 1, len);

            // 3. Key derivation (FNV-1a based):
            string seed = $"{hint}|{timestamp}|{nonce}";
            byte[] key = new byte[32];
            uint h = 0x811c9dc5;
            for (int i = 0; i < seed.Length; i++)
            {
                h ^= seed[i];
                h = unchecked(h * 0x1000193);
            }
            for (int i = 0; i < 32; i++)
            {
                h ^= unchecked((uint)i * 0x9e3779b9);
                h = unchecked(h * 0x1000193);
                key[i] = unchecked((byte)(0xff & h));
            }

            // 4. XOR decryption
            byte[] ciphertext = Convert.FromBase64String(base64Str);
            byte[] plaintext = new byte[ciphertext.Length];
            for (int i = 0; i < ciphertext.Length; i++)
            {
                plaintext[i] = unchecked((byte)(ciphertext[i] ^ key[i % 32]));
            }

            string decryptedHtml = System.Text.Encoding.UTF8.GetString(plaintext);
            if (string.IsNullOrWhiteSpace(decryptedHtml)) return result;

            // 5. Parse paragraphs from decrypted HTML
            foreach (Match pm in Regex.Matches(decryptedHtml, @"<p[^>]*>([\s\S]+?)</p>",
                         RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            {
                string text = System.Net.WebUtility.HtmlDecode(Regex.Replace(pm.Groups[1].Value, @"<[^>]+>", "",
                    RegexOptions.Compiled, AdapterHelpers.RegexTimeout).Trim());
                if (text.Length >= 3 && !IsBoilerplateOrFooter(text))
                {
                    result.Add(text);
                }
            }
        }
        catch (Exception ex)
        {
            // If XOR decryption encounters any unexpected structure, safely return empty
            // to allow DOM/fallback strategies to proceed.
            ShukaDiagnostics.Swallowed("Noveldex.Decrypt", ex);
        }

        return result;
    }

    // ── Structural JSON helpers ──────────────────────────────────────────────
    // The __NEXT_DATA__ payload is a deeply nested object.  Walking it with
    // JsonDocument avoids the fragile/expensive lazy-quantifier regex that used
    // to scrape large string literals out of the raw JSON text.

    /// <summary>Extracts the raw JSON body of the &lt;script id="__NEXT_DATA__"&gt; tag, if present.</summary>
    private static string? ExtractNextDataJson(string html)
    {
        if (string.IsNullOrEmpty(html)) return null;

        int marker = html.IndexOf("id=\"__NEXT_DATA__\"", StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
            marker = html.IndexOf("id='__NEXT_DATA__'", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return null;

        int open = html.IndexOf('>', marker);
        if (open < 0) return null;

        int close = html.IndexOf("</script>", open, StringComparison.OrdinalIgnoreCase);
        if (close < 0) return null;

        return html.Substring(open + 1, close - open - 1).Trim();
    }

    /// <summary>Parses JSON into a detached <see cref="JsonElement"/> that outlives the owning document.</summary>
    private static bool TryParseJson(string json, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Depth-first enumeration of every non-empty string value in the JSON tree.</summary>
    private static IEnumerable<string> EnumerateStrings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty prop in element.EnumerateObject())
                    foreach (string s in EnumerateStrings(prop.Value))
                        yield return s;
                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                    foreach (string s in EnumerateStrings(item))
                        yield return s;
                break;

            case JsonValueKind.String:
                string? v = element.GetString();
                if (!string.IsNullOrEmpty(v)) yield return v;
                break;
        }
    }

    /// <summary>Returns the first string value (depth-first) that satisfies <paramref name="predicate"/>.</summary>
    private static string? TryFindString(JsonElement root, Func<string, bool> predicate)
    {
        foreach (string s in EnumerateStrings(root))
        {
            if (predicate(s)) return s;
        }
        return null;
    }

    /// <summary>Returns the first integer value stored under any of <paramref name="propertyNames"/>.</summary>
    private static bool TryFindFirstInt(JsonElement element, string[] propertyNames, out int value)
    {
        value = 0;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty prop in element.EnumerateObject())
                {
                    if (Array.IndexOf(propertyNames, prop.Name) >= 0 &&
                        prop.Value.ValueKind == JsonValueKind.Number &&
                        prop.Value.TryGetInt32(out int n))
                    {
                        value = n;
                        return true;
                    }
                    if (TryFindFirstInt(prop.Value, propertyNames, out value)) return true;
                }
                break;

            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    if (TryFindFirstInt(item, propertyNames, out value)) return true;
                }
                break;
        }

        return false;
    }

    /// <summary>Returns the largest integer value stored under any of <paramref name="propertyNames"/>.</summary>
    private static bool TryFindMaxInt(JsonElement element, string[] propertyNames, out int value)
    {
        int max = int.MinValue;
        bool found = false;
        Walk(element);
        value = found ? max : 0;
        return found;

        void Walk(JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty prop in el.EnumerateObject())
                    {
                        if (Array.IndexOf(propertyNames, prop.Name) >= 0 &&
                            prop.Value.ValueKind == JsonValueKind.Number &&
                            prop.Value.TryGetInt32(out int n))
                        {
                            if (!found || n > max) max = n;
                            found = true;
                        }
                        Walk(prop.Value);
                    }
                    break;

                case JsonValueKind.Array:
                    foreach (JsonElement item in el.EnumerateArray()) Walk(item);
                    break;
            }
        }
    }
}