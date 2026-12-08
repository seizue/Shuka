namespace Shuka.Android.Services;

public sealed class BrowserTab
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime LastTouchedAt { get; set; } = DateTime.Now;
}

/// <summary>
/// Manages open in-browser tabs for <see cref="Controls.WebBrowserView"/>.
/// </summary>
public sealed class WebBrowserTabManager
{
    private readonly List<BrowserTab> _tabs = new();
    private Guid _activeTabId;

    public IReadOnlyList<BrowserTab> Tabs => _tabs;
    public Guid ActiveTabId => _activeTabId;
    public int Count => _tabs.Count;

    public BrowserTab AddTab(string initialUrl, bool switchToTab)
    {
        var tab = new BrowserTab
        {
            Url = initialUrl,
            Title = WebBrowserSiteHelper.GetReadableTabTitle(initialUrl),
            LastTouchedAt = DateTime.Now
        };
        _tabs.Add(tab);
        if (switchToTab)
            _activeTabId = tab.Id;
        return tab;
    }

    public BrowserTab? SwitchToTab(Guid tabId)
    {
        var tab = _tabs.FirstOrDefault(t => t.Id == tabId);
        if (tab == null) return null;

        _activeTabId = tabId;
        tab.LastTouchedAt = DateTime.Now;
        return tab;
    }

    public bool CloseTab(Guid tabId, out BrowserTab? newActiveTab)
    {
        newActiveTab = null;
        if (_tabs.Count <= 1)
            return false;

        var target = _tabs.FirstOrDefault(t => t.Id == tabId);
        if (target == null)
            return false;

        bool wasActive = target.Id == _activeTabId;
        _tabs.Remove(target);

        if (wasActive)
        {
            var fallback = _tabs.OrderByDescending(t => t.LastTouchedAt).First();
            _activeTabId = fallback.Id;
            newActiveTab = fallback;
        }

        return true;
    }

    public void CloseOtherTabs()
    {
        var current = _tabs.FirstOrDefault(t => t.Id == _activeTabId);
        if (current == null)
            return;

        _tabs.Clear();
        _tabs.Add(current);
        current.LastTouchedAt = DateTime.Now;
    }

    public void UpdateActiveTab(string? url, string? title)
    {
        var active = _tabs.FirstOrDefault(t => t.Id == _activeTabId);
        if (active == null)
            return;

        if (!string.IsNullOrWhiteSpace(url))
            active.Url = url!;
        if (!string.IsNullOrWhiteSpace(title))
            active.Title = title!;
        else if (string.IsNullOrWhiteSpace(active.Title))
            active.Title = WebBrowserSiteHelper.GetReadableTabTitle(active.Url);
        active.LastTouchedAt = DateTime.Now;
    }

    public IReadOnlyList<BrowserTab> GetOrderedTabs()
        => _tabs
            .OrderByDescending(t => t.Id == _activeTabId)
            .ThenByDescending(t => t.LastTouchedAt)
            .ToList();

    public static string BuildTabLabel(BrowserTab tab)
    {
        var title = string.IsNullOrWhiteSpace(tab.Title)
            ? WebBrowserSiteHelper.GetReadableTabTitle(tab.Url)
            : tab.Title.Trim();
        return title.Length > 32 ? title[..32] + "..." : title;
    }
}
