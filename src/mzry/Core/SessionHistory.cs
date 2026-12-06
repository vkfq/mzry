using System.Collections.ObjectModel;

namespace Mzry.Core;

public sealed class HistoryEntry
{
    public required string Url { get; init; }
    public string Title { get; set; } = "";
    public DateTime Time { get; init; } = DateTime.Now;
    public string Host => UrlHelper.DisplayHost(Url);
    public string TimeText => Time.ToString("HH:mm");
}

/// <summary>
/// Strictly in-memory, per-app-session history. It is never written to disk, so a crash or a
/// forced kill cannot resurrect it. Chromium's own on-disk history inside the WebView2 profile
/// is additionally wiped at startup (before any UI) and at shutdown — see App.
/// One store is shared by all normal windows; one separate store serves incognito windows and is
/// dropped when the last incognito window closes.
/// </summary>
public sealed class SessionHistory
{
    public static SessionHistory Normal { get; } = new();
    public static SessionHistory Incognito { get; } = new();

    public ObservableCollection<HistoryEntry> Entries { get; } = new();

    public void Record(string url, string title)
    {
        if (!UrlHelper.IsRecordable(url)) return;
        var last = Entries.Count > 0 ? Entries[0] : null;
        if (last != null && last.Url == url)
        {
            if (!string.IsNullOrWhiteSpace(title)) last.Title = title;
            return;
        }
        Entries.Insert(0, new HistoryEntry { Url = url, Title = title });
        if (Entries.Count > 5000) Entries.RemoveAt(Entries.Count - 1);
    }

    public void UpdateTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        foreach (var e in Entries)
        {
            if (e.Url == url) { e.Title = title; break; }
        }
    }

    public void Remove(HistoryEntry e) => Entries.Remove(e);
    public void Clear() => Entries.Clear();

    /// <summary>Suggestions come ONLY from pages visited during this session.</summary>
    public IEnumerable<HistoryEntry> Suggest(string query, int max = 6)
    {
        query = query.Trim();
        if (query.Length == 0) return Array.Empty<HistoryEntry>();
        var seen = new HashSet<string>();
        var starts = new List<HistoryEntry>();
        var contains = new List<HistoryEntry>();
        foreach (var e in Entries)
        {
            if (!seen.Add(e.Url)) continue;
            var bare = UrlHelper.StripScheme(e.Url);
            if (bare.StartsWith(query, StringComparison.OrdinalIgnoreCase) || bare.StartsWith("www." + query, StringComparison.OrdinalIgnoreCase))
                starts.Add(e);
            else if (e.Url.Contains(query, StringComparison.OrdinalIgnoreCase) || e.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                contains.Add(e);
        }
        return starts.Concat(contains).Take(max);
    }
}
