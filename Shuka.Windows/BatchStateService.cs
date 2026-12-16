using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Shuka.Core;

namespace Shuka;

/// <summary>
/// Persists the batch download queue and per-novel status so an interrupted
/// batch can be resumed: completed novels are skipped, pending/failed ones
/// are retried (their chapter-level checkpoints are handled separately by
/// CheckpointService). Also handles importing/exporting batch queue files.
/// State file: %LocalAppData%\Shuka\batch_state.json
/// </summary>
internal static class BatchStateService
{
    public enum NovelStatus
    {
        Pending,
        Completed,
        Failed,
    }

    public sealed class BatchNovel
    {
        [JsonPropertyName("url")]          public string Url          { get; set; } = "";
        [JsonPropertyName("cover")]        public string? Cover       { get; set; }
        [JsonPropertyName("title")]        public string? Title       { get; set; }
        [JsonPropertyName("chapterFrom")]  public int ChapterFrom     { get; set; } = 0;
        [JsonPropertyName("chapterLimit")] public int ChapterLimit    { get; set; } = 0;
        [JsonPropertyName("status")]       public NovelStatus Status  { get; set; } = NovelStatus.Pending;
    }

    public sealed record BatchImportResult(
        List<BatchNovel> Novels,
        List<string> Warnings,
        string? Error = null);

    private sealed class BatchStateFile
    {
        [JsonPropertyName("startedAt")] public DateTime StartedAt { get; set; } = DateTime.Now;
        [JsonPropertyName("queue")]     public List<BatchNovel> Queue { get; set; } = new();
    }

    private static string AppDataDir => ShukaPaths.AppDataDir;

    public static string DefaultJsonQueuePath => Path.Combine(AppDataDir, "batch-queue.json");

    private static string StatePath => Path.Combine(AppDataDir, "batch_state.json");

    /// <summary>Legacy (pre-%LocalAppData%) batch state location in the OS temp dir.</summary>
    private static string LegacyStatePath =>
        Path.Combine(Path.GetTempPath(), "ShukaCache", "batch_state.json");

    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions _importJson = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    public static List<BatchNovel> Load()
    {
        try
        {
            MigrateLegacyStateFile();
            if (!File.Exists(StatePath)) return new();
            var state = JsonSerializer.Deserialize<BatchStateFile>(File.ReadAllText(StatePath));
            return state?.Queue ?? new();
        }
        catch
        {
            return new();
        }
    }

    /// <summary>Moves a batch state file written by older versions out of the OS temp dir.</summary>
    private static void MigrateLegacyStateFile()
    {
        try
        {
            if (File.Exists(StatePath) || !File.Exists(LegacyStatePath)) return;
            Directory.CreateDirectory(AppDataDir);
            File.Move(LegacyStatePath, StatePath);
        }
        catch { /* migration is best-effort */ }
    }

    public static void Save(IEnumerable<BatchNovel> queue)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            string json = JsonSerializer.Serialize(new BatchStateFile { Queue = queue.ToList() }, _json);
            // Atomic replace: write to a sibling temp file and move it over the state file
            // so a crash mid-write cannot corrupt the resumable batch queue.
            string tmp = StatePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, StatePath, overwrite: true);
        }
        catch { /* state persistence is best-effort */ }
    }

    public static void Clear()
    {
        try { if (File.Exists(StatePath)) File.Delete(StatePath); }
        catch { }
    }

    /// <summary>True when a saved batch exists that still has unfinished novels.</summary>
    public static bool HasResumableBatch(List<BatchNovel>? state = null)
    {
        var q = state ?? Load();
        return q.Count > 0 && q.Any(n => n.Status != NovelStatus.Completed);
    }

    public static void SetStatus(IList<BatchNovel> queue, BatchNovel entry, NovelStatus status, string? title = null)
    {
        entry.Status = status;
        if (!string.IsNullOrWhiteSpace(title)) entry.Title = title;
        Save(queue);
    }

    public static void SetStatus(IList<BatchNovel> queue, string url, NovelStatus status, string? title = null)
    {
        var entry = queue.FirstOrDefault(n =>
            string.Equals(n.Url, url, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;
        SetStatus(queue, entry, status, title);
    }

    /// <summary>
    /// Overwrites the default JSON batch queue file with a fresh inbuilt template and returns its path.
    /// </summary>
    public static string ResetDefaultTemplateFile()
    {
        string path = DefaultJsonQueuePath;
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(path, BuildDefaultJsonTemplate(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>
    /// Ensures the inbuilt default JSON batch queue template file exists
    /// without overwriting non-empty user queues, and returns its path.
    /// </summary>
    public static string EnsureDefaultTemplateFile()
    {
        string path = DefaultJsonQueuePath;

        bool needsTemplate = !File.Exists(path);
        if (!needsTemplate)
        {
            try
            {
                string existing = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(existing))
                {
                    needsTemplate = true;
                }
                else if ((existing.Contains("\"_help\"", StringComparison.Ordinal) ||
                          existing.Contains("\"_examples\"", StringComparison.Ordinal)) &&
                         !existing.Contains("SHUKA BATCH QUEUE", StringComparison.Ordinal))
                {
                    var parsed = ImportJsonContent(existing);
                    if (parsed.Error == null && parsed.Novels.Count == 0)
                        needsTemplate = true;
                }
            }
            catch { needsTemplate = false; }
        }

        return needsTemplate ? ResetDefaultTemplateFile() : path;
    }

    /// <summary>Returns a short summary of a default batch queue file for menu display.</summary>
    public static string GetQueueFileSummary(string path)
    {
        if (!File.Exists(path))
            return "not created";

        var result = ImportFromFile(path);
        if (result.Error != null)
            return "unreadable";

        return result.Novels.Count == 0
            ? "empty"
            : $"{result.Novels.Count} novel(s)";
    }

    private static string BuildDefaultJsonTemplate() =>
        """
        {
          // =========================================================================
          //  SHUKA BATCH QUEUE
          // =========================================================================
          //  How to add novels:
          //    1. Pick one of the samples at the bottom.
          //    2. Copy everything from { to } and paste it inside "queue": [   ]
          //    3. Replace the "url" link with your novel's link.
          //    4. If adding more than one novel, put a comma , between each { ... }
          //    5. Save this file (Ctrl+S), then go back to Shuka and import it!
          //
          //  What each field means:
          //    "url"          -> Novel link (required)
          //    "chapterFrom"  -> Starting chapter number (0 = start from chapter 1)
          //    "chapterLimit" -> How many chapters to download (0 = all chapters)
          //    "cover"        -> Custom cover image link, or null to auto-detect
          // =========================================================================

          "queue": [

            // ---> PASTE YOUR NOVELS BELOW THIS LINE <---



            // ---> PASTE YOUR NOVELS ABOVE THIS LINE <---
          ],

          // =========================================================================
          //  SAMPLES (Copy from { to } and paste inside "queue" above)
          // =========================================================================
          "_examples": [

            // -----------------------------------------------------------------------
            //  Sample 1: Download the WHOLE novel (auto cover)
            // -----------------------------------------------------------------------
            {
              "url": "https://www.69shuba.com/book/90488.htm",
              "chapterFrom": 0,
              "chapterLimit": 0,
              "cover": null
            },

            // -----------------------------------------------------------------------
            //  Sample 2: Download only the FIRST 50 chapters
            // -----------------------------------------------------------------------
            {
              "url": "https://www.52shuku.net/bl/09_b/bkd7d.html",
              "chapterFrom": 0,
              "chapterLimit": 50,
              "cover": null
            },

            // -----------------------------------------------------------------------
            //  Sample 3: Download a specific range (ch 100 to 200) + custom cover
            //            (starts at chapter 100, downloads 101 chapters total)
            // -----------------------------------------------------------------------
            {
              "url": "https://czbooks.net/n/clgajm",
              "chapterFrom": 100,
              "chapterLimit": 101,
              "cover": "https://example.com/cover.jpg"
            },

            // -----------------------------------------------------------------------
            //  Sample 4: Download from chapter 243 to the END of the novel
            // -----------------------------------------------------------------------
            {
              "url": "https://www.quanben.io/n/aoshidanshen/list.html",
              "chapterFrom": 243,
              "chapterLimit": 0,
              "cover": null
            }

          ]
        }
        """;

    /// <summary>Trims whitespace and surrounding quotes from a user-entered file path.</summary>
    public static string NormalizeFilePath(string rawPath)
    {
        string trimmed = rawPath.Trim();
        if (trimmed.Length >= 2 &&
            ((trimmed.StartsWith('"') && trimmed.EndsWith('"')) ||
             (trimmed.StartsWith('\'') && trimmed.EndsWith('\''))))
        {
            trimmed = trimmed[1..^1].Trim();
        }
        return trimmed;
    }

    /// <summary>Formats a chapter range into a token parseable by <see cref="ChapterRange.TryParseChapterRange"/>.</summary>
    public static string FormatChapterToken(int chapterFrom, int chapterLimit)
    {
        if (chapterFrom > 0 && chapterLimit > 0)
            return $"{chapterFrom}-{chapterFrom + chapterLimit - 1}";
        if (chapterFrom > 0)
            return $"{chapterFrom}-end";
        if (chapterLimit > 0)
            return chapterLimit.ToString();
        return "0";
    }

    /// <summary>Formats a queued novel as a CLI-compatible <c>--batch</c> text line.</summary>
    public static string FormatBatchLine(BatchNovel novel)
    {
        // Quote tokens that contain whitespace so a cover URL with spaces survives the
        // whitespace-based re-split at import time.
        string url = BatchQueueText.QuoteIfNeeded(novel.Url.Trim());
        bool hasRange = novel.ChapterFrom > 0 || novel.ChapterLimit > 0;
        bool hasCover = !string.IsNullOrWhiteSpace(novel.Cover);

        if (hasRange)
        {
            string range = FormatChapterToken(novel.ChapterFrom, novel.ChapterLimit);
            return hasCover
                ? $"{url} {range} {BatchQueueText.QuoteIfNeeded(novel.Cover!.Trim())}"
                : $"{url} {range}";
        }

        return hasCover
            ? $"{url} 0 {BatchQueueText.QuoteIfNeeded(novel.Cover!.Trim())}"
            : url;
    }

    /// <summary>
    /// Imports novels from a <c>--batch</c> text file or JSON queue file.
    /// </summary>
    public static BatchImportResult ImportFromFile(string rawPath)
    {
        string path = NormalizeFilePath(rawPath);
        if (string.IsNullOrWhiteSpace(path))
            return new([], [], "No file path provided.");

        if (!File.Exists(path))
            return new([], [], $"File not found: {path}");

        string content;
        try
        {
            content = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            return new([], [], ex.Message);
        }

        char first = JsonText.FirstSignificantChar(content);
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            first == '{' ||
            first == '[')
        {
            return ImportJsonContent(content);
        }

        return ImportTextLines(content.Split(["\r\n", "\n"], StringSplitOptions.None));
    }

    /// <summary>
    /// Exports the batch queue to a <c>--batch</c> text file (or JSON when ending in <c>.json</c>).
    /// </summary>
    public static string ExportToFile(string rawPath, IEnumerable<BatchNovel> queue)
    {
        string path = Path.GetFullPath(NormalizeFilePath(rawPath));
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var list = queue.ToList();
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(new BatchStateFile { StartedAt = DateTime.Now, Queue = list }, _json),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return path;
        }

        var lines = new List<string>
        {
            $"# Shuka batch queue (exported {DateTime.Now:yyyy-MM-dd HH:mm:ss})",
            "# Format: <url> [chapters: 0 | N | from-to] [cover_url]",
            "",
        };
        lines.AddRange(list.Select(FormatBatchLine));

        File.WriteAllLines(path, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    private static BatchImportResult ImportJsonContent(string content)
    {
        var novels = new List<BatchNovel>();
        var warnings = new List<string>();

        try
        {
            // Skip leading // and /* */ comments before deciding array vs object: a file that
            // begins with a comment must still be detected as an array (System.Text.Json itself
            // skips comments, but the quick probe below would otherwise misclassify it).
            List<BatchNovel>? rawEntries = JsonText.FirstSignificantChar(content) == '['
                ? JsonSerializer.Deserialize<List<BatchNovel>>(content, _importJson)
                : JsonSerializer.Deserialize<BatchStateFile>(content, _importJson)?.Queue;

            if (rawEntries == null)
                return new(novels, warnings);

            for (int i = 0; i < rawEntries.Count; i++)
            {
                var entry = rawEntries[i];
                string url = entry.Url?.Trim() ?? "";
                if (!IsHttpUrl(url))
                {
                    warnings.Add($"Entry #{i + 1} — invalid URL '{url}'");
                    continue;
                }

                novels.Add(new BatchNovel
                {
                    Url          = url,
                    Cover        = string.IsNullOrWhiteSpace(entry.Cover) ? null : entry.Cover.Trim(),
                    Title        = string.IsNullOrWhiteSpace(entry.Title) ? null : entry.Title.Trim(),
                    ChapterFrom  = Math.Max(0, entry.ChapterFrom),
                    ChapterLimit = Math.Max(0, entry.ChapterLimit),
                    Status       = NovelStatus.Pending,
                });
            }
        }
        catch (JsonException ex)
        {
            return new([], [], $"Invalid JSON batch file: {ex.Message}");
        }

        return new(novels, warnings);
    }

    private static BatchImportResult ImportTextLines(IEnumerable<string> rawLines)
    {
        var novels = new List<BatchNovel>();
        var warnings = new List<string>();

        foreach (string raw in rawLines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            // Quote-aware split so a quoted cover URL with spaces stays a single token.
            var parts = BatchQueueText.Tokenize(line);
            if (parts.Count == 0)
                continue;
            string url = parts[0];
            if (!IsHttpUrl(url))
            {
                warnings.Add($"{line} — invalid URL '{url}'");
                continue;
            }

            int chapterFrom = 0;
            int chapterLimit = 0;
            string? coverUrl = null;

            if (parts.Count >= 2)
            {
                if (ChapterRange.TryParseChapterRange(parts[1], out int from, out int limit))
                {
                    chapterFrom = from;
                    chapterLimit = limit;
                    if (parts.Count >= 3 && !string.IsNullOrWhiteSpace(parts[2]))
                        coverUrl = parts[2];
                }
                else if (parts[1].StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    coverUrl = parts[1];
                }
                else
                {
                    warnings.Add($"{line} — invalid chapter range '{parts[1]}' (use e.g. 0, 50, or 100-200)");
                    continue;
                }
            }

            novels.Add(new BatchNovel
            {
                Url          = url,
                Cover        = coverUrl,
                ChapterFrom  = chapterFrom,
                ChapterLimit = chapterLimit,
                Status       = NovelStatus.Pending,
            });
        }

        return new(novels, warnings);
    }

    private static bool IsHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
