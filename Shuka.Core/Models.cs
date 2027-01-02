namespace Shuka.Core;

// Site adapter interface — implement this to add a new site
public interface ISiteAdapter
{
    string SiteName { get; }
    bool Matches(string url);
    string NormalizeUrl(string url);
    IndexInfo ParseIndex(string html, string indexUrl);
    List<string> ExtractChapterText(string html);
    bool RequiresCfBypass => false;
    /// <summary>
    /// When true, the download stops at the very first locked/empty chapter
    /// instead of waiting for 3 consecutive locked chapters.
    /// </summary>
    bool StopOnFirstLockedChapter => false;

    /// <summary>
    /// Optional endpoint that must be POSTed once to obtain an anonymous reader session before
    /// chapter content is served. ishuku.net answers the first chapter without a session but
    /// returns 401 (chapter_session_required) for the rest until the client POSTs
    /// <c>/api/reader/session</c>, which replies 204 with a <c>books_reader</c> cookie scoped
    /// <c>Path=/api/</c>. The fetcher establishes the session on the first 401 and retries.
    /// <see langword="null"/> (default) means no session handshake is needed.
    /// </summary>
    string? ReaderSessionUrl => null;

    /// <summary>
    /// Optional per-chapter delay applied between chapter fetches, independent of
    /// translation. Sources that rate-limit per request and answer with a bot-check
    /// when hammered (e.g. wtr-lab.com) return a positive value so downloads are paced
    /// even when Shuka's own translation (and its pacing) is skipped.
    /// </summary>
    int ChapterFetchDelayMs => 0;
    List<ChapterRef> ParseChapterList(string html, string listUrl) => [];

    /// <summary>
    /// Optional: return a chapter's raw body directly, bypassing the default GET of
    /// <see cref="ChapterRef.Url"/>. Return <see langword="null"/> to use the default GET.
    /// Adapters whose chapter text is only reachable through a JSON API (e.g. danmei.com)
    /// override this and return the raw JSON response for <see cref="ExtractChapterText"/>.
    /// </summary>
    Task<string?> FetchChapterBodyAsync(IBrowserFetcher fetcher, ChapterRef chapter,
        Action<string>? log, CancellationToken ct) => Task.FromResult<string?>(null);
}

// Parsed index result from an adapter
public record IndexInfo(string Title, string Author, List<ChapterRef> ChapterUrls, string? CoverUrl,
    string? CoverHintUrl = null, string? ChapterListUrl = null);

// A chapter reference (URL + optional display title)
public record ChapterRef(string Url, string Title);

// BookInfo — holds all metadata and chapter list for one novel
public record BookInfo(string IndexUrl, string Title, string Author,
    List<ChapterRef> ChapterUrls, int Total, int ChapterLimit,
    string? CoverUrl, ISiteAdapter Adapter)
{
    public string? TitleEn    { get; set; }
    public string? AuthorEn   { get; set; }
    /// <summary>1-based start chapter (1 = first). 0 means start from beginning.</summary>
    public int ChapterFrom    { get; set; } = 0;
}

// Progress event args for download/translate reporting
public class ProgressEventArgs : EventArgs
{
    public int Current  { get; init; }
    public int Total    { get; init; }
    public string Message { get; init; } = "";
}
