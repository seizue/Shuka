using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shuka.Core.Adapters;

/// <summary>
/// Site adapter for arcis.fun — a translated English web-novel site.
///
/// Accepted index URL formats:
///   https://arcis.fun/novel.html?id={novelId}   (novel page → book index)
///   https://arcis.fun/read.html?id={chapterId}  (chapter page → resolves its novel)
///
/// The site's HTML is a static shell: every page fetches its data client-side from a
/// Sanity.io headless CMS via GROQ queries. <see cref="NormalizeUrl"/> therefore rewrites
/// the page URL into the equivalent Sanity API query URL so the normal GET pipeline fetches
/// the JSON that <see cref="ParseIndex"/>/<see cref="ExtractChapterText"/> parse. Content is
/// already in English — <see cref="BookService.ShouldTranslate"/> skips translation.
/// </summary>
public class ArcisAdapter : ISiteAdapter
{
    public const string ProjectId  = "501rn5d3";
    public const string Dataset    = "production";
    public const string ApiVersion = "2021-10-21";

    private const string SiteHost = "https://arcis.fun";

    public string SiteName                => "arcis.fun";
    public bool   RequiresCfBypass        => false;  // plain JSON REST API — no Cloudflare, no JS
    public bool   StopOnFirstLockedChapter => false;

    public bool Matches(string url) => IsArcisUrl(url);

    /// <summary>arcis.fun content is already in English — downloads should skip translation.</summary>
    public static bool IsArcisUrl(string url) =>
        !string.IsNullOrWhiteSpace(url) &&
        (url.Contains("arcis.fun", StringComparison.OrdinalIgnoreCase) ||
         url.Contains($"{ProjectId}.api.sanity.io", StringComparison.OrdinalIgnoreCase));

    private static string ApiBase =>
        $"https://{ProjectId}.api.sanity.io/v{ApiVersion}/data/query/{Dataset}";

    // Novel + its chapter list, used as the book index. Shape: {title, author, genre, coverImage, chapters[]}.
    private const string NovelQuery =
        "*[_type == \"novel\" && _id == $id][0]" +
        "{\"title\":title,\"author\":author,\"genre\":genre,\"coverImage\":coverImage," +
        "\"chapters\":*[_type == \"chapter\" && novel._ref == ^._id]|order(chapterNumber asc){_id,title,chapterNumber}}";

    // Same projection, but starts from a chapter so read.html?id={chapterId} resolves its novel.
    private const string ChapterToNovelQuery =
        "*[_type == \"chapter\" && _id == $id][0].novel->" +
        "{\"title\":title,\"author\":author,\"genre\":genre,\"coverImage\":coverImage," +
        "\"chapters\":*[_type == \"chapter\" && novel._ref == ^._id]|order(chapterNumber asc){_id,title,chapterNumber}}";

    // A single chapter's body.
    private const string ChapterContentQuery =
        "*[_type == \"chapter\" && _id == $id][0]{title,chapterNumber,content}";

    /// <summary>Id query parameter on the site's HTML pages, e.g. novel.html?id={uuid}.</summary>
    private static readonly Regex IdParamRe = new(
        @"[?&]id=([^&#]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout);

    /// <summary>
    /// Builds a Sanity query URL. String parameter values are JSON-quoted as GROQ requires
    /// (e.g. <c>$id="3abcc237-…"</c>); the leading <c>$</c> of the parameter name is left literal.
    /// </summary>
    internal static string BuildQueryUrl(string query, params (string Name, string Value)[] parameters)
    {
        var sb = new StringBuilder(ApiBase);
        sb.Append("?query=").Append(Uri.EscapeDataString(query));
        foreach (var (name, value) in parameters)
            sb.Append('&').Append(name).Append('=').Append(Uri.EscapeDataString(JsonSerializer.Serialize(value)));
        return sb.ToString();
    }

    public string NormalizeUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return url;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;

        // Already a Sanity API URL produced by this adapter — leave untouched.
        if (url.Contains(".api.sanity.io", StringComparison.OrdinalIgnoreCase)) return url;

        var idM = IdParamRe.Match(url);
        if (!idM.Success) return url;
        string id = Uri.UnescapeDataString(idM.Groups[1].Value).Trim();
        if (string.IsNullOrEmpty(id)) return url;

        if (Regex.IsMatch(url, @"/read(?:\.html)?(?:\?|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            return BuildQueryUrl(ChapterToNovelQuery, ("$id", id));
        if (Regex.IsMatch(url, @"/novel(?:\.html)?(?:\?|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase, AdapterHelpers.RegexTimeout))
            return BuildQueryUrl(NovelQuery, ("$id", id));

        return url;
    }

    public IndexInfo ParseIndex(string html, string indexUrl)
    {
        if (!TryParseJson(html, out var root) ||
            !root.TryGetProperty("result", out var novel) || novel.ValueKind != JsonValueKind.Object)
            return new IndexInfo("Unknown", "Unknown", [], null);

        string title  = GetString(novel, "title", "Unknown");
        if (string.IsNullOrWhiteSpace(title)) title = "Unknown";
        string author = GetString(novel, "author", "Unknown");
        if (string.IsNullOrWhiteSpace(author)) author = "Unknown";
        string? cover = BuildCoverUrl(novel);

        var chapters = new List<ChapterRef>();
        if (novel.TryGetProperty("chapters", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var chapter in list.EnumerateArray())
            {
                if (chapter.ValueKind != JsonValueKind.Object) continue;
                string id = GetString(chapter, "_id", "");
                if (string.IsNullOrEmpty(id)) continue;

                int num = chapter.TryGetProperty("chapterNumber", out var n) &&
                          n.ValueKind == JsonValueKind.Number &&
                          n.TryGetInt32(out int ni)
                    ? ni
                    : chapters.Count + 1;
                string name = GetString(chapter, "title", "");
                string display = string.IsNullOrWhiteSpace(name) ? $"Chapter {num}" : $"Chapter {num}: {name}";

                chapters.Add(new ChapterRef(BuildQueryUrl(ChapterContentQuery, ("$id", id)), display));
            }
        }

        return new IndexInfo(title, author, chapters, cover);
    }

    public List<string> ExtractChapterText(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];
        if (!TryParseJson(html, out var root) ||
            !root.TryGetProperty("result", out var chapter) || chapter.ValueKind != JsonValueKind.Object)
            return [];

        string content = GetString(chapter, "content", "");
        if (string.IsNullOrWhiteSpace(content)) return [];

        return content
            .Replace("\r\n", "\n").Replace('\r', '\n')
            .Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
    }

    /// <summary>
    /// Expands a Sanity image reference (<c>image-{hash}-{w}x{h}-{ext}</c>) into its CDN URL,
    /// mirroring the site's <c>sanity-client.js</c> urlFor helper.
    /// </summary>
    internal static string? BuildCoverUrl(JsonElement novel)
    {
        if (!novel.TryGetProperty("coverImage", out var cover) || cover.ValueKind != JsonValueKind.Object) return null;
        if (!cover.TryGetProperty("asset", out var asset) || asset.ValueKind != JsonValueKind.Object) return null;

        string reference = GetString(asset, "_ref", "");
        if (string.IsNullOrWhiteSpace(reference)) return null;

        var parts = reference.Split('-');
        if (parts.Length < 4) return null;
        string extension  = parts[^1];
        string dimensions = parts[^2];
        string hash       = string.Join('-', parts[1..^2]);
        if (string.IsNullOrWhiteSpace(hash)) return null;

        return $"https://cdn.sanity.io/images/{ProjectId}/{Dataset}/{hash}-{dimensions}.{extension}?auto=format&q=75";
    }

    /// <summary>Novel page URL for a Sanity document id.</summary>
    internal static string NovelPageUrl(string id) => $"{SiteHost}/novel.html?id={id}";

    internal static string GetString(JsonElement obj, string name, string fallback) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? fallback
            : fallback;

    internal static bool TryParseJson(string json, out JsonElement root)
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
}
