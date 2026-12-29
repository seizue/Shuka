namespace Shuka.Android.Services;

/// <summary>
/// A persisted record of a completed download.
/// Stored in {AppDataDirectory}/history.json.
/// </summary>
public class HistoryEntry
{
    public Guid     Id             { get; init; } = Guid.NewGuid();
    public string   Title          { get; set; }  = "";
    public string   Author         { get; set; }  = "";
    public string   Url            { get; init; } = "";
    public string?  EpubPath       { get; set; }
    public string?  CoverLocalPath { get; set; }  // cached local image path
    public string?  CoverUrl       { get; set; }  // original remote URL (or user-replaced URL)
    public int      ChapterCount   { get; set; }
    public int      ChapterFrom    { get; set; }
    public int      ChapterLimit   { get; set; }
    public bool     Translate      { get; set; } = true;
    public DateTime CompletedAt    { get; set; }  = DateTime.Now;
    public int      ReadProgress   { get; set; }  // 0..100 (%)
    public int      LastReadChapter { get; set; } // optional chapter number (0 when unset)
    public List<string> Tags       { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFileAvailable { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCoverAvailable { get; set; }
}
