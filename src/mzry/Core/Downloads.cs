using Microsoft.Web.WebView2.Core;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;

namespace Mzry.Core;

public enum DlState { Active, Completed, Cancelled, Failed }

public sealed class DownloadItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void N([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

    public required string FilePath { get; init; }
    public string FileName => Path.GetFileName(FilePath);
    internal CoreWebView2DownloadOperation? Op { get; set; }

    private double _progress; public double Progress { get => _progress; set { _progress = value; N(); } }
    private string _detail = ""; public string Detail { get => _detail; set { _detail = value; N(); } }
    private DlState _state; public DlState State { get => _state; set { _state = value; N(); N(nameof(IsActive)); N(nameof(IsCompleted)); } }
    /// <summary>All bytes are in but Chromium still holds the file (SmartScreen / unverified download): the user
    /// has to keep or discard it in the browser's own download dialog.</summary>
    private bool _needsReview; public bool NeedsReview { get => _needsReview; set { _needsReview = value; N(); } }
    /// <summary>Opens the engine's download dialog for this file (set by the tab that started it).</summary>
    public Action? Review { get; set; }
    public bool IsActive => State == DlState.Active;
    public bool IsCompleted => State == DlState.Completed;
}

/// <summary>Session download list shared by all windows. Every download goes through the native Save dialog first.</summary>
public static class DownloadManager
{
    public static ObservableCollection<DownloadItem> Items { get; } = new();
    public static event Action<DownloadItem>? Started;
    public static event Action<DownloadItem>? Finished;

    public static bool AnyActive => Items.Any(i => i.IsActive);

    public static void Track(CoreWebView2DownloadOperation op, string path, Action? review = null)
    {
        var item = new DownloadItem { FilePath = path, Op = op, Review = review };
        System.Windows.Threading.DispatcherTimer? held = null;
        Items.Insert(0, item);
        long lastUi = 0;
        void Update(bool force)
        {
            var now = Environment.TickCount64;
            if (!force && now - lastUi < 60) return;
            lastUi = now;
            long total = (long)(op.TotalBytesToReceive ?? 0);
            long got = (long)op.BytesReceived;
            item.Progress = total > 0 ? Math.Clamp((double)got / total, 0, 1) : 0;
            item.Detail = total > 0 ? $"{Human(got)} / {Human(total)}" : Human(got);
            // Everything received but not finished: Chromium is holding it for a safety check. Give it a moment
            // (a normal finish follows within milliseconds), then ask the user.
            if (total > 0 && got >= total && op.State == CoreWebView2DownloadState.InProgress && held == null)
            {
                held = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                held.Tick += (_, _) =>
                {
                    held!.Stop();
                    if (item.IsActive && item.Op?.State == CoreWebView2DownloadState.InProgress) item.NeedsReview = true;
                };
                held.Start();
            }
        }
        op.BytesReceivedChanged += (_, _) => Update(false);
        op.StateChanged += (_, _) =>
        {
            switch (op.State)
            {
                case CoreWebView2DownloadState.Completed:
                    held?.Stop(); item.NeedsReview = false;
                    Update(true);
                    item.Progress = 1;
                    item.Detail = Human(new FileInfo(path).Exists ? new FileInfo(path).Length : (long)op.BytesReceived);
                    item.State = DlState.Completed;
                    item.Op = null;
                    Finished?.Invoke(item);
                    break;
                case CoreWebView2DownloadState.Interrupted:
                    held?.Stop(); item.NeedsReview = false;
                    item.State = op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled ? DlState.Cancelled : DlState.Failed;
                    item.Detail = item.State == DlState.Cancelled ? Loc.T("dl.cancelled") : Loc.T("dl.failed");
                    item.Op = null;
                    Finished?.Invoke(item);
                    break;
            }
        };
        Update(true);
        Started?.Invoke(item);
    }

    public static void Cancel(DownloadItem item)
    {
        try { item.Op?.Cancel(); } catch { }
    }

    /// <summary>Opens a finished file with its default app (an installer runs, a PDF opens, ...).</summary>
    public static void Open(DownloadItem item)
    {
        try { if (item.IsCompleted && File.Exists(item.FilePath)) Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true }); }
        catch { }
    }

    public static void ShowInExplorer(DownloadItem item)
    {
        try
        {
            if (File.Exists(item.FilePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\"") { UseShellExecute = true });
            else if (Directory.Exists(Path.GetDirectoryName(item.FilePath)))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path.GetDirectoryName(item.FilePath)}\"") { UseShellExecute = true });
        }
        catch { }
    }

    /// <summary>Deletes a completed file and removes its row (no ghost entries). Retries briefly if AV/indexer holds a lock.</summary>
    public static async Task Delete(DownloadItem item)
    {
        if (item.IsActive) return;
        for (int i = 0; i < 5; i++)
        {
            try
            {
                if (File.Exists(item.FilePath)) File.Delete(item.FilePath);
                break;
            }
            catch (IOException) { await Task.Delay(150); }
            catch (UnauthorizedAccessException) { break; }
        }
        Items.Remove(item);
    }

    /// <summary>On shutdown: stop in-flight downloads so no WebView2 work lingers.</summary>
    public static void CancelAll()
    {
        foreach (var i in Items.ToArray()) if (i.IsActive) Cancel(i);
    }

    public static string Human(long b)
    {
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        double v = b; int k = 0;
        while (v >= 1024 && k < u.Length - 1) { v /= 1024; k++; }
        return k == 0 ? $"{b} B" : v.ToString("0.#", Loc.I.Culture) + " " + u[k];
    }
}
