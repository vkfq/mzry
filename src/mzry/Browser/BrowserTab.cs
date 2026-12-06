using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Mzry.Core;
using Mzry.Core.AdBlock;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mzry.Browser;

/// <summary>
/// One tab = one WebView2 controller. The tab owns its controller lifetime and disposes it on close,
/// so no orphaned msedgewebview2 renderers survive a closed tab.
/// The host (window) is reached only through the small IBrowserHost interface, which keeps the
/// page/network layer independent of the chrome UI (and leaves room for future extension hooks).
/// </summary>
public sealed class BrowserTab : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void N([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

    private static string? _injectJs;
    private static string InjectJs => _injectJs ??= ReadInject();

    private readonly IBrowserHost _host;
    public WebView2 View { get; }
    public bool Incognito { get; }
    public bool IsClosed { get; private set; }
    private Task? _init;
    private string? _pendingMainUrl;

    private string _title = "";
    public string Title { get => _title; private set { if (_title != value) { _title = value; N(); N(nameof(DisplayTitle)); } } }
    public string DisplayTitle => !string.IsNullOrWhiteSpace(_title) ? _title : UrlHelper.IsBlank(_url) ? Loc.T("newtab") : UrlHelper.DisplayHost(_url);

    private string _url = "";
    public string Url { get => _url; private set { if (_url != value) { _url = value; N(); N(nameof(Host)); N(nameof(DisplayTitle)); } } }
    public string Host => UrlHelper.IsBlank(_url) ? "" : UrlHelper.DisplayHost(_url);

    private ImageSource? _favicon;
    public ImageSource? Favicon { get => _favicon; private set { _favicon = value; N(); } }

    private bool _loading;
    public bool IsLoading { get => _loading; private set { if (_loading != value) { _loading = value; N(); } } }

    /// <summary>Tab that opened this one in the background (for Chrome-style insertion order).</summary>
    public BrowserTab? OpenerTag { get; set; }

    public bool IsSecure => _url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    public CoreWebView2? Core => View.CoreWebView2;

    public BrowserTab(IBrowserHost host, bool incognito)
    {
        _host = host;
        Incognito = incognito;
        View = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 7, 8, 11),
            Visibility = Visibility.Collapsed,
            Focusable = true,
        };
    }

    /// <summary>Creates the controller. Pass a URL to navigate, or null when the tab adopts a window.open() request.</summary>
    public Task InitializeAsync(CoreWebView2Environment env, string? url)
    {
        return _init ??= InitCore(env, url);
    }

    /// <summary>
    /// Modern sites read the browser's name from User-Agent Client Hints (navigator.userAgentData and the
    /// Sec-CH-UA headers), not only from the UA string, and WebView2 reports "Microsoft Edge" there too.
    /// Report the plain Chromium brands instead, matching the cleaned UA string.
    /// </summary>
    private static async Task OverrideClientHints(CoreWebView2 core, CoreWebView2Environment env, string ua)
    {
        try
        {
            string full = env.BrowserVersionString.Split(' ')[0];
            string major = full.Split('.')[0];
            object Brand(string b, string v) => new { brand = b, version = v };
            var p = new
            {
                userAgent = ua,
                userAgentMetadata = new
                {
                    brands = new[] { Brand("Chromium", major), Brand("Not.A/Brand", "99") },
                    fullVersionList = new[] { Brand("Chromium", full), Brand("Not.A/Brand", "99.0.0.0") },
                    platform = "Windows",
                    platformVersion = "10.0.0",
                    architecture = "x86",
                    bitness = "64",
                    model = "",
                    mobile = false,
                },
            };
            await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", System.Text.Json.JsonSerializer.Serialize(p));
        }
        catch { /* falls back to the cleaned UA string alone */ }
    }

    private async Task InitCore(CoreWebView2Environment env, string? url)
    {
        var opts = env.CreateCoreWebView2ControllerOptions();
        opts.IsInPrivateModeEnabled = Incognito;
        await View.EnsureCoreWebView2Async(env, opts);
        if (IsClosed) return;
        var core = View.CoreWebView2!;

        var s = core.Settings;
        s.AreDevToolsEnabled = false;            // no Inspect element
        s.AreDefaultContextMenusEnabled = true;   // required for ContextMenuRequested; we always replace the menu
        s.IsPasswordAutosaveEnabled = false;      // no password manager
        s.IsGeneralAutofillEnabled = false;
        s.IsStatusBarEnabled = false; // no hover-URL bubble in the corner
        // User's choice: no download-time SmartScreen hold. With mzry's own download panel, Chromium kept unsigned
        // files (any new installer) at 100% forever, waiting for a "Keep" button only Edge's UI has. Downloaded files
        // still carry the Mark of the Web, so Windows SmartScreen checks them when opened, and Defender scans them.
        s.IsReputationCheckingRequired = false;
        // WebView2's user agent ends in "Edg/<version>", so sites (WhatsApp Web's "linked devices", for example) call
        // mzry "Microsoft Edge". Dropping that token leaves the plain Chromium UA, so sites see Chrome, which is what
        // mzry's engine actually is. (Sites only know a fixed list of browser names, so "mzry" itself can't appear.)
        s.UserAgent = System.Text.RegularExpressions.Regex.Replace(s.UserAgent ?? "", @"\s+Edg/[\d.]+", "");
        await OverrideClientHints(core, env, s.UserAgent);
        if (IsClosed) return;
        s.AreHostObjectsAllowed = false;
        s.IsBuiltInErrorPageEnabled = true;

        await core.AddScriptToExecuteOnDocumentCreatedAsync(InjectJs);

        core.NavigationStarting += (_, e) =>
        {
            _pendingMainUrl = e.Uri;
            IsLoading = true;
        };
        core.NavigationCompleted += (_, e) =>
        {
            IsLoading = false;
            Url = core.Source;
            History.UpdateTitle(core.Source, core.DocumentTitle);
        };
        core.SourceChanged += (_, _) =>
        {
            Url = core.Source;
            History.Record(core.Source, core.DocumentTitle);
            _host.OnTabUrlChanged(this);
        };
        core.HistoryChanged += (_, _) => _host.OnTabUrlChanged(this);
        core.DocumentTitleChanged += (_, _) =>
        {
            Title = core.DocumentTitle;
            History.UpdateTitle(core.Source, core.DocumentTitle);
        };
        core.FaviconChanged += async (_, _) => await LoadFavicon();
        core.NewWindowRequested += OnNewWindowRequested;
        core.WindowCloseRequested += (_, _) => _host.CloseTab(this);
        core.PermissionRequested += OnPermissionRequested;
        core.ContextMenuRequested += OnContextMenuRequested;
        core.ContainsFullScreenElementChanged += (_, _) => _host.OnPageFullScreen(this, core.ContainsFullScreenElement);
        core.DownloadStarting += OnDownloadStarting;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, e) =>
        {
            if (BenchMonitor.Active) BenchMonitor.Mark($"process_failed kind={e.ProcessFailedKind} reason={e.Reason} exit={e.ExitCode}");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited && !IsClosed)
                try { core.Reload(); } catch { }
        };

        // Native ad & tracker blocking at the network layer (all frames, workers included).
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += OnWebResourceRequested;

        if (url != null) Navigate(url);
    }

    private SessionHistory History => Incognito ? SessionHistory.Incognito : SessionHistory.Normal;

    public void Navigate(string url)
    {
        if (Core == null) return;
        Url = url;
        try { Core.Navigate(url); }
        catch (ArgumentException) { Core.Navigate(UrlHelper.Resolve(url)); }
    }

    public void GoBack() { if (Core?.CanGoBack == true) Core.GoBack(); }
    public void GoForward() { if (Core?.CanGoForward == true) Core.GoForward(); }

    public void SetActive(bool active)
    {
        View.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (Core != null)
        {
            try { Core.MemoryUsageTargetLevel = active ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low; }
            catch { }
        }
    }

    private async Task LoadFavicon()
    {
        if (Core == null) return;
        try
        {
            using var stream = await Core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (stream == null || stream.Length == 0) { Favicon = null; return; }
            var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            ms.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 32;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            Favicon = bmp;
        }
        catch { Favicon = null; }
    }

    // ---------------------------------------------------------------- page events

    private async void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // target=_blank, window.open(), and any other pop-up → a real mzry tab. Handing the new tab's CoreWebView2
        // back as NewWindow keeps window.opener intact, so OAuth / payment pop-up flows keep working.
        var deferral = e.GetDeferral();
        try
        {
            var tab = _host.CreateTab(null, activate: true, opener: this);
            await tab.InitializeAsync(_host.Environment, null);
            if (tab.Core != null) { e.NewWindow = tab.Core; tab.Url = e.Uri; }
            e.Handled = true;
        }
        catch { e.Handled = false; }
        finally { deferral.Complete(); }
    }

    private static void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        switch (e.PermissionKind)
        {
            case CoreWebView2PermissionKind.Camera:
            case CoreWebView2PermissionKind.Geolocation:
            case CoreWebView2PermissionKind.Notifications:
                e.State = CoreWebView2PermissionState.Deny;
                e.Handled = true;
                break;
        }
    }

    private async void OnContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var t = e.ContextMenuTarget;
        CoreWebView2ContextMenuItem? Find(string name) => FindIn(e.MenuItems, name);
        var actions = new List<(string label, string icon, Action run)>();
        bool isImage = t.Kind == CoreWebView2ContextMenuTargetKind.Image || Find("saveImageAs") != null;
        var deferral = e.GetDeferral();
        e.Handled = true; // never show Chromium's default menu (no Inspect, no back/forward/reload)
        int? chosen = null;

        if (isImage)
        {
            string? src = t.HasSourceUri ? t.SourceUri : await ImageUrlAt(e.Location);
            if (!string.IsNullOrEmpty(src))
                actions.Add((Loc.T("ctx.openimage"), UI.Icons.Image, () => _host.CreateTab(src, activate: false, opener: null)));
            var save = Find("saveImageAs");
            if (save != null) actions.Add((Loc.T("ctx.saveimage"), UI.Icons.Save, () =>
            {
                chosen = save.CommandId;
                // Chromium shows the native Save dialog itself for this command; remember it so the
                // resulting DownloadStarting is not prompted a second time.
                _nativeSaveSrc = src; _nativeSaveAt = Environment.TickCount64;
            }));
        }
        var copy = (t.HasSelection ? Find("copy") : null) ?? (isImage ? Find("copyImage") : null) ?? (t.HasLinkUri ? Find("copyLinkLocation") : null);
        if (copy != null) actions.Add((Loc.T("ctx.copy"), UI.Icons.Copy, () => chosen = copy.CommandId));

        if (actions.Count == 0 || IsClosed) { deferral.Complete(); return; }
        _host.ShowContextMenu(actions, onClosed: () =>
        {
            try { if (chosen is int id) e.SelectedCommandId = id; } catch { }
            deferral.Complete();
        });
    }

    /// <summary>WebView2 omits SourceUri for images wrapped in links; resolve the image under the pointer instead.</summary>
    private async Task<string?> ImageUrlAt(System.Drawing.Point p)
    {
        if (Core == null) return null;
        try
        {
            var js = $@"(() => {{ const pick = (x, y) => {{ let el = document.elementFromPoint(x, y);
                for (let i = 0; el && i < 4; i++, el = el.parentElement) {{ if (el.tagName === 'IMG') return el.currentSrc || el.src; }}
                return null; }};
              const d = window.devicePixelRatio || 1; return pick({p.X} / d, {p.Y} / d) || pick({p.X}, {p.Y}); }})()";
            var json = await Core.ExecuteScriptAsync(js);
            var url = JsonSerializer.Deserialize<string?>(json);
            return url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "data" or "blob" ? url : null;
        }
        catch { return null; }
    }

    private static IEnumerable<CoreWebView2ContextMenuItem> Flatten(IEnumerable<CoreWebView2ContextMenuItem> items)
    {
        foreach (var i in items)
        {
            yield return i;
            if (i.Kind == CoreWebView2ContextMenuItemKind.Submenu)
                foreach (var c in Flatten(i.Children)) yield return c;
        }
    }

    private static CoreWebView2ContextMenuItem? FindIn(IEnumerable<CoreWebView2ContextMenuItem> items, string name) =>
        Flatten(items).FirstOrDefault(i => i.Name == name);

    private string? _nativeSaveSrc;
    private long _nativeSaveAt = long.MinValue / 2;

    private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var uri = e.DownloadOperation.Uri;
        if (Environment.TickCount64 - _nativeSaveAt < 10 * 60_000 && (_nativeSaveSrc == null || _nativeSaveSrc == uri))
        {
            // Path already chosen by the user in the native "Save image as" dialog.
            _nativeSaveAt = long.MinValue / 2; _nativeSaveSrc = null;
            e.Handled = true;
            DownloadManager.Track(e.DownloadOperation, e.ResultFilePath);
            return;
        }
        // Always ask with the native Windows Save dialog; never drop files silently into Downloads.
        var deferral = e.GetDeferral();
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var suggested = e.ResultFilePath;
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    FileName = Path.GetFileName(suggested),
                    InitialDirectory = Path.GetDirectoryName(suggested),
                    Filter = BuildFilter(suggested),
                    OverwritePrompt = true,
                    AddExtension = true,
                };
                if (dlg.ShowDialog(_host.OwnerWindow) == true)
                {
                    e.ResultFilePath = dlg.FileName;
                    e.Handled = true; // hide Edge's download flyout; mzry shows its own panel
                    DownloadManager.Track(e.DownloadOperation, dlg.FileName);
                }
                else
                {
                    e.Cancel = true;
                    e.Handled = true;
                }
            }
            catch { e.Cancel = true; }
            finally { deferral.Complete(); }
        });
    }

    private static string BuildFilter(string path)
    {
        var ext = Path.GetExtension(path);
        var all = Loc.I.Language == Loc.En ? "All files" : "Todos os arquivos";
        return string.IsNullOrEmpty(ext) ? $"{all}|*.*" : $"{ext.TrimStart('.').ToUpperInvariant()} (*{ext})|*{ext}|{all}|*.*";
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("t", out var t)) return;
            switch (t.GetString())
            {
                case "open":
                    var url = root.GetProperty("url").GetString();
                    if (url != null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "file" or "ftp")
                        _host.CreateTab(u.AbsoluteUri, activate: false, opener: null);
                    break;
                case "back": GoBack(); break;
                case "forward": GoForward(); break;
            }
        }
        catch { }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var engine = FilterListService.Engine;
        if (engine.RuleCount == 0) return;
        var uri = e.Request.Uri;
        ResType type;
        switch (e.ResourceContext)
        {
            case CoreWebView2WebResourceContext.Document:
                if (uri == _pendingMainUrl) return; // never block the top-level page itself
                type = ResType.Subdocument; break;
            case CoreWebView2WebResourceContext.Stylesheet: type = ResType.Stylesheet; break;
            case CoreWebView2WebResourceContext.Image: type = ResType.Image; break;
            case CoreWebView2WebResourceContext.Media: type = ResType.Media; break;
            case CoreWebView2WebResourceContext.Font: type = ResType.Font; break;
            case CoreWebView2WebResourceContext.Script: type = ResType.Script; break;
            case CoreWebView2WebResourceContext.XmlHttpRequest:
            case CoreWebView2WebResourceContext.Fetch:
            case CoreWebView2WebResourceContext.EventSource: type = ResType.Xhr; break;
            case CoreWebView2WebResourceContext.Websocket: type = ResType.WebSocket; break;
            case CoreWebView2WebResourceContext.Ping:
            case CoreWebView2WebResourceContext.CspViolationReport: type = ResType.Ping; break;
            default: type = ResType.Other; break;
        }
        var page = _pendingMainUrl ?? _url;
        var req = FilterEngine.MakeRequest(uri, page, type);
        if (req is not { } r) return;
        if (engine.ShouldBlock(r))
            e.Response = _host.Environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Type: text/plain");
    }

    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        try
        {
            if (Core != null)
            {
                Core.WebResourceRequested -= OnWebResourceRequested;
                Core.NewWindowRequested -= OnNewWindowRequested;
            }
        }
        catch { }
        try { View.Dispose(); } catch { }
    }

    private static string ReadInject()
    {
        using var s = typeof(BrowserTab).Assembly.GetManifestResourceStream("inject.js")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}

public interface IBrowserHost
{
    CoreWebView2Environment Environment { get; }
    Window OwnerWindow { get; }
    BrowserTab CreateTab(string? url, bool activate, BrowserTab? opener);
    void CloseTab(BrowserTab tab);
    void OnTabUrlChanged(BrowserTab tab);
    void ShowContextMenu(IReadOnlyList<(string label, string icon, Action run)> actions, Action onClosed);
    /// <summary>A page asked for (or left) element full screen, e.g. a video player's full-screen button.</summary>
    void OnPageFullScreen(BrowserTab tab, bool on);
}
