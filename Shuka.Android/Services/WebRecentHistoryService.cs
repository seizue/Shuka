using System.Text.Json;

namespace Shuka.Android.Services;

public sealed class WebVisitEntry
{
    public string Url { get; init; } = "";
    public string Source { get; init; } = "";
    public string? Title { get; init; }
    public DateTime VisitedAt { get; init; } = DateTime.Now;
}

/// <summary>
/// Persists recent WebView navigation entries to <c>web_recent_history.json</c>
/// across both <c>ShukaQuestPage</c> and <c>WebBrowsePage</c>.
/// </summary>
public sealed class WebRecentHistoryService
{
    private const int MaxEntries = 120;
    private readonly object _lock = new();
    private List<WebVisitEntry> _visits = new();

    // Serializes disk writes so rapid navigation can't overlap File writes to the same file.
    private static readonly SemaphoreSlim _saveLock = new(1, 1);

    private static string WebHistoryFile =>
        Path.Combine(FileSystem.AppDataDirectory, "web_recent_history.json");

    public static WebRecentHistoryService Instance { get; } = new();

    private WebRecentHistoryService()
    {
        _visits = LoadFromDisk();
    }

    public IReadOnlyList<WebVisitEntry> GetRecentVisits(int maxCount = MaxEntries)
    {
        lock (_lock)
            return _visits.Take(maxCount).ToList();
    }

    public void Reload()
    {
        var loaded = LoadFromDisk();
        lock (_lock)
            _visits = loaded;
    }

    public void AddVisit(string? url, string? title)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return;

        string source = WebBrowserSiteHelper.DetectSite(url) ?? uri.Host;
        List<WebVisitEntry> snapshot;

        lock (_lock)
        {
            var latest = _visits.FirstOrDefault();
            if (latest != null && latest.Url.Equals(url, StringComparison.OrdinalIgnoreCase))
                return;

            _visits.Insert(0, new WebVisitEntry
            {
                Url = url,
                Source = source,
                Title = string.IsNullOrWhiteSpace(title)
                    ? WebBrowserSiteHelper.GetReadableTabTitle(url)
                    : title.Trim(),
                VisitedAt = DateTime.Now
            });

            if (_visits.Count > MaxEntries)
                _visits = _visits.Take(MaxEntries).ToList();

            snapshot = _visits.ToList();
        }

        _ = SaveToDiskAsync(snapshot);
    }

    public async Task ClearAsync()
    {
        lock (_lock)
            _visits.Clear();

        await SaveToDiskAsync(new List<WebVisitEntry>());
    }

    private static List<WebVisitEntry> LoadFromDisk()
    {
        try
        {
            if (!File.Exists(WebHistoryFile))
                return new List<WebVisitEntry>();

            var json = File.ReadAllText(WebHistoryFile);
            var list = JsonSerializer.Deserialize<List<WebVisitEntry>>(json);
            return list?.OrderByDescending(v => v.VisitedAt).Take(MaxEntries).ToList()
                ?? new List<WebVisitEntry>();
        }
        catch
        {
            return new List<WebVisitEntry>();
        }
    }

    private static async Task SaveToDiskAsync(List<WebVisitEntry> snapshot)
    {
        await _saveLock.WaitAsync();
        try
        {
            var json = JsonSerializer.Serialize(snapshot.Take(MaxEntries).ToList());
            // Atomic write: stage to a sibling .tmp file and move it into place so an
            // interrupted write can't leave a torn/corrupt history file.
            string tmpPath = WebHistoryFile + ".tmp";
            await File.WriteAllTextAsync(tmpPath, json);
            File.Move(tmpPath, WebHistoryFile, overwrite: true);
        }
        catch
        {
            // ignore write failures for non-critical history persistence
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
