using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shuka;

/// <summary>
/// Persists the batch download queue and per-novel status so an interrupted
/// batch can be resumed: completed novels are skipped, pending/failed ones
/// are retried (their chapter-level checkpoints are handled separately by
/// CheckpointService).
/// State file: %TEMP%\ShukaCache\batch_state.json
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

    private sealed class BatchStateFile
    {
        [JsonPropertyName("startedAt")] public DateTime StartedAt { get; set; } = DateTime.Now;
        [JsonPropertyName("queue")]     public List<BatchNovel> Queue { get; set; } = new();
    }

    private static string StatePath =>
        Path.Combine(Path.GetTempPath(), "ShukaCache", "batch_state.json");

    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
    };

    public static List<BatchNovel> Load()
    {
        try
        {
            if (!File.Exists(StatePath)) return new();
            var state = JsonSerializer.Deserialize<BatchStateFile>(File.ReadAllText(StatePath));
            return state?.Queue ?? new();
        }
        catch
        {
            return new();
        }
    }

    public static void Save(IEnumerable<BatchNovel> queue)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(
                new BatchStateFile { Queue = queue.ToList() }, _json));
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
}
