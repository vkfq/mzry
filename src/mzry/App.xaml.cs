using System.Windows.Controls;
﻿using Microsoft.Web.WebView2.Core;
using Mzry.Core;
using Mzry.Core.AdBlock;
using Mzry.UI;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Mzry;

public partial class App : Application
{
    public static CoreWebView2Environment? Env { get; private set; }
    public static new readonly List<MainWindow> Windows = new();
    public static MainWindow? LastActive { get; set; }

    private static Mutex? _single;
    private static string PipeName => "mzry-" + Environment.UserName;
    private static readonly string? BenchLog = Environment.GetEnvironmentVariable("MZRY_BENCH_LOG");
    private bool _shuttingDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // No hover tooltips anywhere in the shell.
        ToolTipService.IsEnabledProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(false));
        var args = e.Args.Where(a => !a.StartsWith("--")).ToList();
        bool incognito = e.Args.Contains("--incognito");

        // One mzry process per user: later launches hand their arguments to the running instance.
        FrameLog.Start();
        _single = new Mutex(true, "Local\\mzry-single-" + Environment.UserName, out bool first);
        if (!first)
        {
            ForwardToRunningInstance(e.Args);
            Shutdown();
            return;
        }

        if (!string.IsNullOrEmpty(BenchLog)) BenchMonitor.Start(BenchLog);

        // 1) Core services + purge any session state a crash/kill may have left behind (before any UI).
        AppData.Init();
        PurgeChromiumHistoryFiles();
        Loc.I.SetLanguage(Settings.Language);
        Sounds.Enabled = Settings.Sounds;
        Sounds.Init();

        // WebView2 Evergreen runtime check.
        try { _ = CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            if (MessageBox.Show(Loc.T("runtime.missing"), "mzry", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });
            Shutdown();
            return;
        }

        // 2) Start WebView2 environment creation and filter loading in parallel with the first frame.
        var envTask = CoreWebView2Environment.CreateAsync(null, AppData.ProfileDir, new CoreWebView2EnvironmentOptions
        {
            Language = Loc.I.Language,
            AreBrowserExtensionsEnabled = false,
            // Inner scrollers get overlay scrollbars too (the page itself uses inject.js's floating thumb).
            AdditionalBrowserArguments = "--enable-features=OverlayScrollbar --disable-features=msOverlayScrollbarWinStyle,FluentOverlayScrollbar,FluentScrollbar",
        });
        FilterListService.StartAtLaunch();
        StartPipeServer();

        // 3) The window shows the mzry mark while real initialization completes (no fake delays).
        var win = NewWindow(incognito, args, deferReady: true);
        try
        {
            Env = await envTask;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "mzry", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        // 4) Ready for input.
        win.OnEnvironmentReady();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        Bench($"startup_ms={(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds:0}");
    }

    public static MainWindow NewWindow(bool incognito, IEnumerable<string>? urls, bool deferReady = false)
    {
        var w = new MainWindow(incognito, urls);
        Windows.Add(w);
        LastActive = w;
        if (Windows.Count > 1 && Windows[^2] is { } prev && prev.WindowState == WindowState.Normal)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = prev.Left + 28; w.Top = prev.Top + 28; w.Width = prev.Width; w.Height = prev.Height;
        }
        w.Show();
        if (!deferReady && Env != null) w.OnEnvironmentReady();
        return w;
    }

    public static bool IsLastNormalWindow(MainWindow w) => !Windows.Any(x => x != w && !x.Incognito);

    public static void WindowClosed(MainWindow w)
    {
        Windows.Remove(w);
        if (LastActive == w) LastActive = Windows.LastOrDefault();
        if (w.Incognito && !Windows.Any(x => x.Incognito))
        {
            // Last incognito window gone: its controllers are disposed, so WebView2 drops the InPrivate
            // profile's cookies/cache/storage; drop the incognito session list too.
            SessionHistory.Incognito.Clear();
        }
        if (Windows.Count == 0) ((App)Current).ShutdownSequence();
    }

    /// <summary>Clears all normal-profile website data (cookies, cache, storage, site settings) on explicit user request.</summary>
    public static async Task ClearWebsiteData()
    {
        if (Env == null) return;
        var owner = Windows.FirstOrDefault(w => !w.Incognito) ?? LastActive;
        var live = Windows.Where(w => !w.Incognito).SelectMany(w => w.TabList).Select(t => t.Core).FirstOrDefault(c => c != null);
        if (live != null) { await live.Profile.ClearBrowsingDataAsync(); return; }
        if (owner == null) return;
        var ctl = await Env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).Handle);
        try { ctl.IsVisible = false; await ctl.CoreWebView2.Profile.ClearBrowsingDataAsync(); }
        finally { ctl.Close(); }
    }

    private async void ShutdownSequence()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        DownloadManager.CancelAll();
        SessionHistory.Normal.Clear();
        SessionHistory.Incognito.Clear();
        // Wait (bounded) for the WebView2 browser process to exit so no msedgewebview2 lingers and its
        // history files are unlocked, then wipe them. Persistent site data (cookies, cache, storage) stays.
        if (Env != null)
        {
            var exited = new TaskCompletionSource();
            Env.BrowserProcessExited += (_, _) => exited.TrySetResult();
            await Task.WhenAny(exited.Task, Task.Delay(3000));
        }
        PurgeChromiumHistoryFiles();
        AppData.Close();
        Shutdown();
    }

    /// <summary>
    /// Deletes Chromium's on-disk browsing-history artefacts inside the WebView2 profile. Run at startup
    /// (before any UI, covering crashes/forced kills) and after shutdown. Cookies, cache, local storage and
    /// site permissions are separate files and are left untouched.
    /// </summary>
    private static void PurgeChromiumHistoryFiles()
    {
        string[] names =
        {
            "History", "History-journal", "Visited Links", "Top Sites", "Top Sites-journal", "Shortcuts", "Shortcuts-journal",
            "Network Action Predictor", "Network Action Predictor-journal", "Favicons", "Favicons-journal", "History Provider Cache",
            "Media History", "Media History-journal", "Current Session", "Current Tabs", "Last Session", "Last Tabs",
        };
        try
        {
            var root = Path.Combine(AppData.ProfileDir, "EBWebView");
            if (!Directory.Exists(root)) return;
            foreach (var profile in Directory.EnumerateDirectories(root))
            {
                if (!File.Exists(Path.Combine(profile, "Preferences"))) continue;
                foreach (var n in names)
                {
                    var p = Path.Combine(profile, n);
                    try { if (File.Exists(p)) File.Delete(p); } catch { }
                }
                try { var s = Path.Combine(profile, "Sessions"); if (Directory.Exists(s)) Directory.Delete(s, true); } catch { }
            }
        }
        catch { }
    }

    // ------------------------------------------------------------- single instance

    private static void ForwardToRunningInstance(string[] args)
    {
        try
        {
            using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            c.Connect(2000);
            using var w = new StreamWriter(c);
            w.Write(string.Join("\n", args.Length == 0 ? new[] { "--new-window" } : args));
        }
        catch { }
    }

    private void StartPipeServer()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var s = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                    s.WaitForConnection();
                    using var r = new StreamReader(s);
                    var parts = r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_shuttingDown) return;
                        var flush = parts.FirstOrDefault(p => p.StartsWith("--bench-flush="));
                        if (flush != null) { BenchMonitor.Flush(flush["--bench-flush=".Length..]); return; }
                        var urls = parts.Where(p => !p.StartsWith("--")).ToList();
                        var w = NewWindow(parts.Contains("--incognito"), urls);
                        w.Activate();
                    });
                }
                catch { Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "mzry-ipc" };
        t.Start();
    }

    private static void Bench(string line)
    {
        if (string.IsNullOrEmpty(BenchLog)) return;
        try { File.AppendAllText(BenchLog, line + Environment.NewLine); } catch { }
    }
}
