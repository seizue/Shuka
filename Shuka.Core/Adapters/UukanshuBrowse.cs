using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Browse/discover support for uukanshu.cc (UU看書).
///
/// Recent (newest added):   https://uukanshu.cc/top/postdate_1.html
///                          https://uukanshu.cc/top/postdate_{page}.html
///
/// Popular (complete novels): https://uukanshu.cc/quanben/
///                            https://uukanshu.cc/quanben/{page}.html
///
/// Both listing formats use the same HTML structure:
///   <h4><a href="/book/{id}/">Title</a></h4>
///   作者：AuthorName
///   簡介：Description
///
/// Covers are not in the listing HTML. Constructed from the CDN formula:
///   https://image.uukanshu.cc/{floor(bookId/1000)}/{bookId}/{bookId}s.jpg
///
/// Pagination: *1/NNN* ... [>>] link present when a next page exists.
/// </summary>
public class UukanshuBrowse : IBrowsableAdapter
{
    public string SiteName         => "uukanshu.cc";
    public string Description      => "Chinese novels";
    public string IconGlyph        => "\uE894"; // language (globe)
    public bool   RequiresCfBypass => true; // Cloudflare fronts the site — fetch via the browser bypass

    public string GetRecentUrl(int page = 1) =>
        $"https://uukanshu.cc/top/postdate_{page}.html";

    public string GetPopularUrl(int page = 1) =>
        page == 1
            ? "https://uukanshu.cc/quanben/"
            : $"https://uukanshu.cc/quanben/{page}.html";

    public string GetSearchUrl(string query, int page = 1) =>
        $"https://uukanshu.cc/modules/article/search.php?searchkey={Uri.EscapeDataString(query)}";

    public ListingPage ParseListing(string html, string pageUrl)
    {
        var novels = new List<NovelEntry>();
        var seen   = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Both /top/postdate_N.html and /quanben/ use the same entry format:
        //   <h4><a href="https://uukanshu.cc/book/{bookId}/">Title</a></h4>
        //   作者：AuthorName
        //   簡介：Description (optional)

        // Find all book links
        var linkPattern = new Regex(
            @"href=[""'](?:https?://(?:www\.)?uukanshu\.cc)?/book/(\d+)/?[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);

        // Exclude pagination / chapter links — only process the first occurrence of each bookId
        foreach (Match m in linkPattern.Matches(html))
        {
            string bookId = m.Groups[1].Value;
            if (bookId.Length < 1) continue;
            if (!seen.Add(bookId)) continue;

            // Window of HTML around this link to extract metadata
            int start  = Math.Max(0, m.Index - 50);
            int length = Math.Min(html.Length - start, 1200);
            string window = html.Substring(start, length);

            // ── Title ─────────────────────────────────────────────────────────
            // <h4><a href="/book/{bookId}/">Title</a></h4>
            var titleM = Regex.Match(window,
                @"<h[34][^>]*>(?:<a[^>]+>)?\s*([^<]{2,120}?)\s*(?:</a>)?</h[34]>",
                RegexOptions.Compiled | RegexOptions.IgnoreCase,
                AdapterHelpers.RegexTimeout);
            if (!titleM.Success)
            {
                // Fallback: link text
                titleM = Regex.Match(window,
                    @"/book/" + Regex.Escape(bookId) + @"/?[""'][^>]*>\s*([^<]{2,100}?)\s*</a>",
                    RegexOptions.Compiled | RegexOptions.IgnoreCase,
                    AdapterHelpers.RegexTimeout);
            }

            if (!titleM.Success) continue;
            string title = System.Net.WebUtility.HtmlDecode(titleM.Groups[1].Value.Trim());
            if (string.IsNullOrWhiteSpace(title)) continue;

            // ── Author ────────────────────────────────────────────────────────
            string? author = null;
            var authM = Regex.Match(window, @"作者[：:\s]*([^\s<,，\n]{1,30})", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
            if (authM.Success) author = authM.Groups[1].Value.Trim();

            // ── Description ───────────────────────────────────────────────────
            string? desc = null;
            var descM = Regex.Match(window, @"簡介[：:\s]*([^\n]{20,500})", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);
            if (descM.Success)
            {
                // Strip any HTML tags that may be inside the description (e.g. <span class="noshow">)
                string raw = descM.Groups[1].Value;
                raw = Regex.Replace(raw, @"<[^>]+>", "", RegexOptions.Compiled, AdapterHelpers.RegexTimeout);
                desc = System.Net.WebUtility.HtmlDecode(raw).Trim();
                if (string.IsNullOrWhiteSpace(desc)) desc = null;
            }

            // ── Cover ─────────────────────────────────────────────────────────
            // Listing pages contain no <img> tags.
            // CDN formula: image.uukanshu.cc/{floor(bookId/1000)}/{bookId}/{bookId}s.jpg
            string? cover = null;
            if (int.TryParse(bookId, out int bid))
            {
                int prefix = bid / 1000;
                cover = $"https://image.uukanshu.cc/{prefix}/{bookId}/{bookId}s.jpg";
            }

            novels.Add(new NovelEntry(
                title, author,
                $"https://uukanshu.cc/book/{bookId}/",
                cover, desc, null));
        }

        // ── Pagination ────────────────────────────────────────────────────────
        // Both listing formats show *1/NNN* pagination and a >> link to the last page.
        // The next-page link contains the next page number URL.
        // Strategy 1: check for a link to page N+1 explicitly in the HTML.
        // Strategy 2: fallback — if we got a full page of results (30), assume more exist.
        bool hasNext = false;

        // Extract current page number from URL first
        int currentPage = 1;
        var pageM = Regex.Match(pageUrl,
            @"(?:postdate_|quanben[/_])(\d+)(?:\.html)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout);
        if (pageM.Success) int.TryParse(pageM.Groups[1].Value, out currentPage);

        int nextPage = currentPage + 1;

        // Check if a link to the next page number exists in the HTML
        if (Regex.IsMatch(html,
            $@"postdate_{nextPage}\.html|quanben[/_]{nextPage}(?:\.html)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase,
            AdapterHelpers.RegexTimeout))
        {
            hasNext = true;
        }
        // Fallback: full page of 30 entries implies there are more
        else if (novels.Count >= 30)
        {
            hasNext = true;
        }

        return new ListingPage(novels, hasNext && novels.Count > 0, currentPage);
    }
}
