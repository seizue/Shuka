using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Shuka.Android.Services;

public enum DownloadStatus
{
    Pending,
    Downloading,
    Paused,
    Resuming,
    Failed,
    Completed,
    Cancelled,
    WaitingForCF
}

/// <summary>
/// Represents a single novel download job.
/// </summary>
public class DownloadItem : INotifyPropertyChanged
{
    private string _statusText  = "Queued";
    private double _progress    = 0;
    private DownloadStatus _status = DownloadStatus.Pending;
    private string? _epubPath;
    private string _logText = "";
    private bool _logDirty;
    private readonly System.Text.StringBuilder _logSb = new();
    private readonly object _logLock = new();
    private long _lastLogNotifyTicks;
    private int _queuePosition;

    public Guid   Id         { get; set; } = Guid.NewGuid();
    public string Url        { get; set; } = "";
    public string CoverUrl   { get; set; } = "";
    public int    Chapters   { get; set; }
    /// <summary>1-based start chapter. 0 = from the beginning.</summary>
    public int    ChapterFrom { get; set; } = 0;
    public bool   Translate   { get; set; } = true;
    public bool   ForceRebuild { get; set; } = false;
    /// <summary>Number of times this item has entered WaitingForCF state. Caps at 3 before marking Failed.</summary>
    public int    CfRetryCount { get; set; } = 0;
    /// <summary>When true, the next run opens the Cloudflare verification overlay immediately instead of failing silently to a notification.</summary>
    [JsonIgnore]
    public bool   ForceInteractiveCf { get; set; } = false;
    /// <summary>Exact URL that last triggered Cloudflare verification so interactive resume verifies it directly.</summary>
    [JsonIgnore]
    public string? LastCfChallengeUrl { get; set; }
    public DateTime EnqueuedAt { get; set; } = DateTime.UtcNow;

    // Resolved after GatherBookInfo
    public string Title  { get; set; } = "Loading...";
    public string Author { get; set; } = "";
    public string OriginalTitle { get; set; } = "";
    public string OriginalAuthor { get; set; } = "";
    /// <summary>Actual chapter count resolved after GatherBookInfo completes.</summary>
    public int    TotalChapters { get; set; } = 0;

    private int _untranslatedCount;
    public int UntranslatedCount
    {
        get => _untranslatedCount;
        set
        {
            _untranslatedCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFailedChapters));
            OnPropertyChanged(nameof(StatusColor));
            OnPropertyChanged(nameof(StatusIcon));
        }
    }

    [JsonIgnore]
    public bool HasFailedChapters => _untranslatedCount > 0;

    public List<int> FailedChapters { get; set; } = new();

    /// <summary>
    /// True when this item's chapters are translated. Failed chapters are then "untranslated";
    /// for English-only sources (wtr-lab, noveldex, …) a failed chapter is a download miss instead,
    /// so the retry UI is worded as a re-download rather than a re-translation.
    /// </summary>
    [JsonIgnore]
    public bool Translates => Translate;

    /// <summary>Action label (confirm title/button) for recovering failed chapters, worded for this item's mode.</summary>
    [JsonIgnore]
    public string RetryActionLabel => Translate ? "Translate Again" : "Retry Failed Chapters";

    /// <summary>Short pill label for the "recover failed chapters" action.</summary>
    [JsonIgnore]
    public string RetryActionPill => _untranslatedCount > 0
        ? $"{(Translate ? "Translate" : "Retry")} {_untranslatedCount} Failed Chapter{(_untranslatedCount > 1 ? "s" : "")}"
        : RetryActionLabel;

    /// <summary>Human description of the failed chapters used in confirm dialogs.</summary>
    [JsonIgnore]
    public string FailedChaptersSummary => Translate
        ? $"{_untranslatedCount} untranslated chapter(s)"
        : $"{_untranslatedCount} chapter(s) that failed to download";

    /// <summary>Noun for the failed-chapter count used in status/progress text.</summary>
    [JsonIgnore]
    public string FailedChaptersNoun => Translate ? "untranslated" : "failed to download";

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(); }
    }

    public double Progress
    {
        get => _progress;
        set { _progress = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProgressPct)); }
    }

    [JsonIgnore]
    public string ProgressPct => $"{(int)(_progress * 100)}%";

    public DownloadStatus Status
    {
        get => _status;
        set
        {
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsDone));
            OnPropertyChanged(nameof(IsFailed));
            OnPropertyChanged(nameof(IsCancelled));
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(StatusColor));
            OnPropertyChanged(nameof(StatusIcon));
        }
    }

    public string? EpubPath
    {
        get => _epubPath;
        set { _epubPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasEpub)); }
    }

    /// <summary>
    /// The accumulated log for the open log sheet. Runtime diagnostics only, so it is
    /// not persisted (it can reach tens of KB per item and would bloat downloads.json).
    /// Materialized lazily from <see cref="_logSb"/>: see <see cref="AppendLog"/>.
    /// </summary>
    [JsonIgnore]
    public string LogText
    {
        get
        {
            lock (_logLock)
            {
                if (_logDirty)
                {
                    _logText = _logSb.ToString();
                    _logDirty = false;
                }
                return _logText;
            }
        }
        set
        {
            lock (_logLock)
            {
                _logText = value ?? "";
                _logSb.Clear();
                if (!string.IsNullOrEmpty(value)) _logSb.Append(value);
                _logDirty = false;
            }
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Appends a log line efficiently on background threads without allocating large strings or spamming the UI thread.
    /// </summary>
    public void AppendLog(string msg)
    {
        lock (_logLock)
        {
            _logSb.AppendLine(msg);
            if (_logSb.Length > 80_000)
            {
                _logSb.Remove(0, 20_000);
            }
            // Defer the (up-to-80 KB) string materialization to LogText's getter. Building it
            // here on every line allocated large objects and triggered Gen2 GCs that made the
            // whole app — including source browsing — stutter during batch downloads.
            _logDirty = true;
        }

        long now = System.Environment.TickCount64;
        long last = Interlocked.Read(ref _lastLogNotifyTicks);
        // Atomically claim the throttle slot so concurrent download threads don't race
        if (now - last >= 500 && Interlocked.CompareExchange(ref _lastLogNotifyTicks, now, last) == last)
        {
            // Notify on the UI thread — LogText is bound to the open log sheet
            MainThread.BeginInvokeOnMainThread(() => OnPropertyChanged(nameof(LogText)));
        }
    }

    [JsonIgnore]
    public int QueuePosition
    {
        get => _queuePosition;
        set { _queuePosition = value; OnPropertyChanged(); }
    }

    [JsonIgnore]
    public bool IsRunning   => Status == DownloadStatus.Downloading || Status == DownloadStatus.Pending || Status == DownloadStatus.Resuming;
    [JsonIgnore]
    public bool IsDone      => Status == DownloadStatus.Completed;
    [JsonIgnore]
    public bool IsFailed    => Status == DownloadStatus.Failed;
    [JsonIgnore]
    public bool IsCancelled => Status == DownloadStatus.Cancelled;
    [JsonIgnore]
    public bool IsFinished  => Status is DownloadStatus.Completed or DownloadStatus.Cancelled or DownloadStatus.Failed;
    [JsonIgnore]
    public bool HasEpub     => Status == DownloadStatus.Completed && !string.IsNullOrEmpty(EpubPath);

    [JsonIgnore]
    public Color StatusColor => (Status == DownloadStatus.Completed && HasFailedChapters)
        ? Color.FromArgb("#FF9F0A")
        : Status switch
    {
        DownloadStatus.Completed => Color.FromArgb("#30D158"),
        DownloadStatus.Failed    => Color.FromArgb("#FF453A"),
        DownloadStatus.Cancelled => Color.FromArgb("#FFD60A"),
        DownloadStatus.Downloading => Color.FromArgb("#8B5E5F"),
        DownloadStatus.Resuming => Color.FromArgb("#FF9500"),
        DownloadStatus.Paused => Color.FromArgb("#8E8E93"),
        DownloadStatus.WaitingForCF => Color.FromArgb("#FF9F0A"),
        _                        => Color.FromArgb("#636366") // Pending
    };

    [JsonIgnore]
    public string StatusIcon => (Status == DownloadStatus.Completed && HasFailedChapters)
        ? "\uE002" // warning icon
        : Status switch
    {
        DownloadStatus.Completed => "\uE876", // check
        DownloadStatus.Failed    => "\uE5CD", // close
        DownloadStatus.Cancelled => "\uE5C9", // cancel
        DownloadStatus.Downloading => "\uE2C4", // downloading
        DownloadStatus.Resuming => "\uE8BA", // restore/resume
        DownloadStatus.Paused => "\uE034", // pause
        DownloadStatus.WaitingForCF => "\uE002", // warning bell
        _                        => "\uE8B6"  // schedule (Pending)
    };

    private CancellationTokenSource _cts = new();

    [JsonIgnore]
    public CancellationTokenSource Cts
    {
        get => Volatile.Read(ref _cts);
        set
        {
            var next = value ?? new CancellationTokenSource();
            var prev = Interlocked.Exchange(ref _cts, next);
            if (prev != null && !ReferenceEquals(prev, next))
            {
                try { prev.Cancel(); } catch { }
                try { prev.Dispose(); } catch { }
            }
        }
    }

    public CancellationTokenSource ResetCts()
    {
        var next = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _cts, next);
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
        return next;
    }

    public void CancelAndDisposeCts()
    {
        var prev = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
        if (prev != null)
        {
            try { prev.Cancel(); } catch { }
            try { prev.Dispose(); } catch { }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        var handler = PropertyChanged;
        if (handler == null) return;

        var args = new PropertyChangedEventArgs(name);
        // Setters may run on download worker threads; marshal so bound UI (CollectionView, labels,
        // the open log sheet) is always updated on the main thread even when a caller forgets to wrap.
        if (MainThread.IsMainThread)
            handler.Invoke(this, args);
        else
            MainThread.BeginInvokeOnMainThread(() => handler.Invoke(this, args));
    }
}
