using System.Collections.ObjectModel;
using System.Text.Json;

namespace Shuka.Android.Services;

/// <summary>
/// Manages bookmarked novels for quick access.
/// Bookmarks are persisted to a JSON file in AppDataDirectory and organized by source site.
/// </summary>
public class BookmarkService
{
    private const string LegacyPrefKeyBookmarks = "bookmarks_json";
    private const string PrefKeyDefaultTags = "bookmark_default_tags_json";
    private const string BookmarksFileName = "bookmarks.json";

    private static readonly string[] InitialDefaultTags =
        { "Downloaded", "Reading", "Completed", "Favorite", "To Read" };

    public static readonly BookmarkService Instance = new();

    private static string BookmarksFilePath =>
        Path.Combine(FileSystem.AppDataDirectory, BookmarksFileName);

    private readonly object _saveLock = new();
    private readonly object _defaultTagsLock = new();
    private List<string> _defaultTags = new();
    private long _mutationVersion;
    private readonly TaskCompletionSource _loadedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _savedVersion;

    public long MutationVersion => Interlocked.Read(ref _mutationVersion);

    /// <summary>Awaitable task that completes once initial bookmarks have been loaded from disk.</summary>
    public Task LoadedTask => _loadedTcs.Task;

    public ObservableCollection<BookmarkItem> Bookmarks { get; } = new();

    /// <summary>
    /// Event fired when bookmarks are added, removed, or modified.
    /// </summary>
    public event EventHandler? BookmarksChanged;

    private BookmarkService()
    {
        LoadDefaultTags();
        _ = LoadBookmarksAsync();
    }

    /// <summary>
    /// Adds a bookmark for a novel.
    /// </summary>
    public void AddBookmark(string url, string title, string author, string siteName, int chapterCount = 0, string? coverUrl = null)
    {
        string normalizedUrl = NormalizeUrlKey(url);
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            // Check if already bookmarked
            var existing = Bookmarks.FirstOrDefault(b =>
                string.Equals(NormalizeUrlKey(b.Url), normalizedUrl, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(b.SiteName, siteName, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
                return;

            var bookmark = new BookmarkItem
            {
                Url = url,
                Title = title,
                Author = author,
                SiteName = siteName,
                ChapterCount = chapterCount,
                CoverUrl = coverUrl,
                BookmarkedAt = DateTime.Now,
                Tags = new List<string>()
            };

            Bookmarks.Insert(0, bookmark);
            (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot == null)
            return;

        SaveBookmarks(snapshot, version);
        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Updates the chapter count for an existing bookmark.
    /// No-op when the URL is not bookmarked or <paramref name="chapterCount"/> is not positive.
    /// </summary>
    public void UpdateBookmarkChapterCount(string url, int chapterCount)
    {
        if (chapterCount <= 0) return;
        string normalized = NormalizeUrlKey(url);
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            var bookmark = Bookmarks.FirstOrDefault(b =>
                string.Equals(NormalizeUrlKey(b.Url), normalized, StringComparison.OrdinalIgnoreCase));
            if (bookmark == null) return;

            bookmark.ChapterCount = chapterCount;
            (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot != null)
            SaveBookmarks(snapshot, version);
    }

    /// <summary>
    /// Updates an existing bookmark's tags.
    /// </summary>
    public void UpdateBookmarkTags(string url, List<string> tags)
    {
        string normalizedUrl = NormalizeUrlKey(url);
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            var bookmark = Bookmarks.FirstOrDefault(b =>
                string.Equals(NormalizeUrlKey(b.Url), normalizedUrl, StringComparison.OrdinalIgnoreCase));

            if (bookmark == null)
                return;

            bookmark.Tags = tags != null ? new List<string>(tags) : new List<string>();
            (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot == null)
            return;

        SaveBookmarks(snapshot, version);
        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Adds a tag to a bookmark.
    /// </summary>
    public void AddTag(string url, string tag)
        => AddTagToBookmarks(new[] { url }, tag);

    /// <summary>
    /// Removes a tag from a bookmark.
    /// </summary>
    public void RemoveTag(string url, string tag)
        => RemoveTagFromBookmarks(new[] { url }, tag);

    /// <summary>
    /// Adds a tag to all matching bookmarks in a single batched save.
    /// </summary>
    public void AddTagToBookmarks(IEnumerable<string> urls, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        UpdateTagsForBookmarks(urls, bookmark =>
        {
            bookmark.Tags ??= new List<string>();
            if (bookmark.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                return false;

            bookmark.Tags.Add(tag);
            return true;
        });
    }

    /// <summary>
    /// Removes a tag from all matching bookmarks in a single batched save.
    /// </summary>
    public void RemoveTagFromBookmarks(IEnumerable<string> urls, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        UpdateTagsForBookmarks(urls, bookmark =>
        {
            if (bookmark.Tags == null || bookmark.Tags.Count == 0)
                return false;

            return bookmark.Tags.RemoveAll(t =>
                string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)) > 0;
        });
    }

    /// <summary>
    /// Clears all tags from all matching bookmarks in a single batched save.
    /// </summary>
    public void ClearTagsForBookmarks(IEnumerable<string> urls)
    {
        UpdateTagsForBookmarks(urls, bookmark =>
        {
            if (bookmark.Tags == null || bookmark.Tags.Count == 0)
                return false;

            bookmark.Tags.Clear();
            return true;
        });
    }

    /// <summary>
    /// Returns the persisted list of default tags shown in the tag manager.
    /// </summary>
    public List<string> GetDefaultTags()
    {
        lock (_defaultTagsLock)
            return new List<string>(_defaultTags);
    }

    /// <summary>
    /// Returns all persisted tags plus any custom tags already present on bookmarks.
    /// </summary>
    public List<string> GetAllTags()
    {
        var tags = GetDefaultTags();
        var seen = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);

        var bookmarkTags = RunOnMainThread(() => Bookmarks
            .Where(b => b.Tags != null)
            .SelectMany(b => b.Tags)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .ToList());

        foreach (var tag in bookmarkTags)
        {
            if (seen.Add(tag))
                tags.Add(tag);
        }

        return tags;
    }

    /// <summary>
    /// Persists a tag in the tag manager catalog if not already present.
    /// </summary>
    public void AddTagDefinition(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        string trimmed = tag.Trim();
        lock (_defaultTagsLock)
        {
            if (_defaultTags.Any(t => string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)))
                return;

            _defaultTags.Add(trimmed);
            SaveDefaultTagsLocked();
        }
    }

    /// <summary>
    /// Renames a tag in the persisted default tag list (if present) and across all bookmarks.
    /// </summary>
    public void RenameTag(string oldTag, string newTag)
    {
        if (string.IsNullOrWhiteSpace(oldTag) || string.IsNullOrWhiteSpace(newTag))
            return;

        string oldTrimmed = oldTag.Trim();
        string newTrimmed = newTag.Trim();
        if (string.Equals(oldTrimmed, newTrimmed, StringComparison.Ordinal))
            return;

        lock (_defaultTagsLock)
        {
            int idx = _defaultTags.FindIndex(t =>
                string.Equals(t, oldTrimmed, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                bool targetExists = _defaultTags.Where((_, i) => i != idx)
                    .Any(t => string.Equals(t, newTrimmed, StringComparison.OrdinalIgnoreCase));
                if (targetExists)
                    _defaultTags.RemoveAt(idx);
                else
                    _defaultTags[idx] = newTrimmed;
                SaveDefaultTagsLocked();
            }
            else if (!_defaultTags.Any(t => string.Equals(t, newTrimmed, StringComparison.OrdinalIgnoreCase)))
            {
                _defaultTags.Add(newTrimmed);
                SaveDefaultTagsLocked();
            }
        }

        UpdateMatchingBookmarks(_ => true, bookmark =>
        {
            if (bookmark.Tags == null || bookmark.Tags.Count == 0)
                return false;

            bool changed = false;
            var updated = new List<string>(bookmark.Tags.Count);
            foreach (var existing in bookmark.Tags)
            {
                string candidate = string.Equals(existing, oldTrimmed, StringComparison.OrdinalIgnoreCase)
                    ? newTrimmed
                    : existing;
                if (!string.Equals(candidate, existing, StringComparison.Ordinal))
                    changed = true;

                if (!updated.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    updated.Add(candidate);
                else if (string.Equals(existing, oldTrimmed, StringComparison.OrdinalIgnoreCase))
                    changed = true;
            }

            if (changed)
                bookmark.Tags = updated;
            return changed;
        });
    }

    /// <summary>
    /// Deletes a tag from the persisted default tag list and removes it from all bookmarks.
    /// </summary>
    public void DeleteTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        string trimmed = tag.Trim();

        lock (_defaultTagsLock)
        {
            if (_defaultTags.RemoveAll(t =>
                    string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                SaveDefaultTagsLocked();
            }
        }

        UpdateMatchingBookmarks(_ => true, bookmark =>
        {
            if (bookmark.Tags == null || bookmark.Tags.Count == 0)
                return false;

            return bookmark.Tags.RemoveAll(t =>
                string.Equals(t, trimmed, StringComparison.OrdinalIgnoreCase)) > 0;
        });
    }

    private void LoadDefaultTags()
    {
        lock (_defaultTagsLock)
        {
            try
            {
                if (Preferences.Default.ContainsKey(PrefKeyDefaultTags))
                {
                    string json = Preferences.Default.Get(PrefKeyDefaultTags, "[]");
                    var loaded = JsonSerializer.Deserialize<List<string>>(json);
                    _defaultTags = loaded != null
                        ? loaded.Where(t => !string.IsNullOrWhiteSpace(t))
                            .Select(t => t.Trim())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList()
                        : new List<string>();
                    return;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BookmarkService] Error loading default tags: {ex.Message}");
            }

            _defaultTags = new List<string>(InitialDefaultTags);
        }
    }

    private void SaveDefaultTagsLocked()
    {
        try
        {
            Preferences.Default.Set(PrefKeyDefaultTags, JsonSerializer.Serialize(_defaultTags));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarkService] Error saving default tags: {ex.Message}");
        }
    }

    private void UpdateTagsForBookmarks(IEnumerable<string> urls, Func<BookmarkItem, bool> mutator)
    {
        if (urls == null)
            return;

        var normalizedTargets = new HashSet<string>(
            urls.Select(NormalizeUrlKey).Where(k => !string.IsNullOrEmpty(k)),
            StringComparer.OrdinalIgnoreCase);

        if (normalizedTargets.Count == 0)
            return;

        UpdateMatchingBookmarks(
            bookmark => normalizedTargets.Contains(NormalizeUrlKey(bookmark.Url)),
            mutator);
    }

    private void UpdateMatchingBookmarks(Func<BookmarkItem, bool> predicate, Func<BookmarkItem, bool> mutator)
    {
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            bool changed = false;
            foreach (var bookmark in Bookmarks)
            {
                if (predicate(bookmark) && mutator(bookmark))
                    changed = true;
            }

            if (changed)
                (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot == null)
            return;

        SaveBookmarks(snapshot, version);
        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Removes a bookmark by URL.
    /// </summary>
    public void RemoveBookmark(string url)
    {
        string normalizedUrl = NormalizeUrlKey(url);
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            var bookmark = Bookmarks.FirstOrDefault(b =>
                string.Equals(NormalizeUrlKey(b.Url), normalizedUrl, StringComparison.OrdinalIgnoreCase));

            if (bookmark == null)
                return;

            Bookmarks.Remove(bookmark);
            (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot == null)
            return;

        SaveBookmarks(snapshot, version);
        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Removes multiple bookmarks by URL in a single batched save.
    /// </summary>
    public void RemoveBookmarks(IEnumerable<string> urls)
    {
        if (urls == null)
            return;

        var normalizedTargets = new HashSet<string>(
            urls.Select(NormalizeUrlKey).Where(k => !string.IsNullOrEmpty(k)),
            StringComparer.OrdinalIgnoreCase);

        if (normalizedTargets.Count == 0)
            return;

        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            bool changed = false;
            for (int i = Bookmarks.Count - 1; i >= 0; i--)
            {
                if (normalizedTargets.Contains(NormalizeUrlKey(Bookmarks[i].Url)))
                {
                    Bookmarks.RemoveAt(i);
                    changed = true;
                }
            }

            if (changed)
                (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot == null)
            return;

        SaveBookmarks(snapshot, version);
        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Checks if a URL is bookmarked.
    /// </summary>
    public bool IsBookmarked(string url, string? siteName = null)
    {
        string normalizedUrl = NormalizeUrlKey(url);
        return RunOnMainThread(() => Bookmarks.Any(b =>
            string.Equals(NormalizeUrlKey(b.Url), normalizedUrl, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(siteName) ||
             string.Equals(b.SiteName, siteName, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>
    /// Gets all bookmarks for a specific site.
    /// </summary>
    public List<BookmarkItem> GetBookmarksForSite(string siteName)
    {
        return RunOnMainThread(() => Bookmarks
            .Where(b => string.Equals(b.SiteName, siteName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.BookmarkedAt)
            .ToList());
    }

    /// <summary>
    /// Gets the count of bookmarks for a specific site.
    /// </summary>
    public int GetBookmarkCountForSite(string siteName)
    {
        return RunOnMainThread(() => Bookmarks.Count(b =>
            string.Equals(b.SiteName, siteName, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Clears all bookmarks.
    /// </summary>
    public void ClearAll()
    {
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            Bookmarks.Clear();
            (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot != null)
            SaveBookmarks(snapshot, version);

        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Restores a single bookmark from a backup.
    /// If <paramref name="replace"/> is true and a bookmark with the same URL already exists,
    /// the existing entry is removed before inserting the restored one.
    /// If <paramref name="replace"/> is false, the existing entry is left untouched (no-op).
    /// </summary>
    public void RestoreBookmark(BookmarkItem item, bool replace)
    {
        if (item == null)
            return;

        string normalizedUrl = NormalizeUrlKey(item.Url);
        long version = 0;
        List<BookmarkItem>? snapshot = null;

        RunOnMainThread(() =>
        {
            var existing = Bookmarks.FirstOrDefault(b =>
                string.Equals(NormalizeUrlKey(b.Url), normalizedUrl, StringComparison.OrdinalIgnoreCase));

            if (existing != null)
            {
                if (!replace)
                    return; // Keep existing — do nothing

                // Replace: remove old entry
                Bookmarks.Remove(existing);
            }

            // Ensure restore date and tags are initialized
            if (item.BookmarkedAt == default)
                item.BookmarkedAt = DateTime.Now;
            item.Tags ??= new List<string>();

            Bookmarks.Insert(0, item);
            (snapshot, version) = CaptureSnapshotLockedVersion();
        });

        if (snapshot == null)
            return;

        SaveBookmarks(snapshot, version);
        RaiseBookmarksChanged();
    }

    /// <summary>
    /// Returns a snapshot of all bookmarks suitable for JSON export.
    /// </summary>
    public List<BookmarkItem> GetExportSnapshot()
        => RunOnMainThread(CreateSnapshot);

    private async Task LoadBookmarksAsync()
    {
        try
        {
            var (items, migratedFromPreferences) = await Task.Run(() =>
            {
                string filePath = BookmarksFilePath;
                bool migrated = false;
                string? json = null;

                if (File.Exists(filePath))
                {
                    json = File.ReadAllText(filePath);
                }
                else
                {
                    string legacyJson = Preferences.Default.Get(LegacyPrefKeyBookmarks, "");
                    if (!string.IsNullOrWhiteSpace(legacyJson))
                    {
                        json = legacyJson;
                        migrated = true;
                    }
                }

                if (string.IsNullOrWhiteSpace(json))
                    return ((List<BookmarkItem>?)null, migrated);

                return (JsonSerializer.Deserialize<List<BookmarkItem>>(json), migrated);
            });

            if (items != null && items.Count > 0)
            {
                bool addedAny = false;
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    var existingKeys = new HashSet<string>(
                        Bookmarks.Select(b => NormalizeUrlKey(b.Url)),
                        StringComparer.OrdinalIgnoreCase);

                    foreach (var item in items)
                    {
                        if (item == null) continue;
                        string key = NormalizeUrlKey(item.Url);
                        if (!existingKeys.Add(key)) continue;

                        item.Tags ??= new List<string>();
                        Bookmarks.Add(item);
                        addedAny = true;
                    }

                    if (addedAny)
                        Interlocked.Increment(ref _mutationVersion);
                });

                if (addedAny)
                    RaiseBookmarksChanged();
            }

            if (migratedFromPreferences)
            {
                long version = 0;
                List<BookmarkItem>? snapshot = null;
                await MainThread.InvokeOnMainThreadAsync(() => (snapshot, version) = CaptureSnapshotLockedVersion());
                if (snapshot != null && await Task.Run(() => SaveBookmarks(snapshot, version)))
                    Preferences.Default.Remove(LegacyPrefKeyBookmarks);
            }
            else if (Preferences.Default.ContainsKey(LegacyPrefKeyBookmarks))
            {
                Preferences.Default.Remove(LegacyPrefKeyBookmarks);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[BookmarkService] Error loading bookmarks: {ex.Message}");
        }
        finally
        {
            _loadedTcs.TrySetResult();
        }
    }

    private (List<BookmarkItem> Snapshot, long Version) CaptureSnapshotLockedVersion()
    {
        // Always called on the main thread alongside collection/item mutations.
        long version = Interlocked.Increment(ref _mutationVersion);
        return (CreateSnapshot(), version);
    }

    private List<BookmarkItem> CreateSnapshot()
    {
        return Bookmarks.Select(b => new BookmarkItem
        {
            Url = b.Url,
            Title = b.Title,
            Author = b.Author,
            SiteName = b.SiteName,
            BookmarkedAt = b.BookmarkedAt,
            ChapterCount = b.ChapterCount,
            Tags = b.Tags != null ? new List<string>(b.Tags) : new List<string>(),
            CoverUrl = b.CoverUrl
        }).ToList();
    }

    private bool SaveBookmarks(List<BookmarkItem> snapshot, long version)
    {
        lock (_saveLock)
        {
            if (version <= _savedVersion)
                return true;

            try
            {
                string path = BookmarksFilePath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string json = JsonSerializer.Serialize(snapshot);
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, path, overwrite: true);
                _savedVersion = version;
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[BookmarkService] Error saving bookmarks: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>Raises <see cref="BookmarksChanged"/> on the main thread so subscribers can
    /// update UI-bound state directly (matches how the collection mutations are marshaled).</summary>
    private void RaiseBookmarksChanged()
        => RunOnMainThread(() => BookmarksChanged?.Invoke(this, EventArgs.Empty));

    private static void RunOnMainThread(Action action)
    {
        if (MainThread.IsMainThread)
            action();
        else
            MainThread.InvokeOnMainThreadAsync(action).GetAwaiter().GetResult();
    }

    private static T RunOnMainThread<T>(Func<T> func)
    {
        if (MainThread.IsMainThread)
            return func();
        return MainThread.InvokeOnMainThreadAsync(func).GetAwaiter().GetResult();
    }

    private static string NormalizeUrlKey(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";

        string trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return trimmed.TrimEnd('/').ToLowerInvariant();

        string host = uri.Host.ToLowerInvariant();
        string path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/').ToLowerInvariant();
        return $"{host}{path}";
    }
}

/// <summary>
/// Represents a bookmarked novel.
/// </summary>
public class BookmarkItem
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string SiteName { get; set; } = "";
    public DateTime BookmarkedAt { get; set; }
    public int ChapterCount { get; set; } = 0;
    public List<string> Tags { get; set; } = new();
    public string? CoverUrl { get; set; }
}
