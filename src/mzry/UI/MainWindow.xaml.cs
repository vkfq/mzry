using Microsoft.Web.WebView2.Core;
using Mzry.Browser;
using Mzry.Core;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Mzry.UI;

public partial class MainWindow : Window, IBrowserHost, IBackdropSource
{
    public bool Incognito { get; }
    private readonly List<BrowserTab> _tabs = new();
    private BrowserTab? _active;
    private readonly Stack<(string url, int index)> _closed = new();
    private bool _ready, _editingAddress, _closingDone;
    private readonly List<string> _initialUrls;

    private SearchPopup? _search;
    private ContextMenuWindow? _ctx;
    private DownloadsPanel? _downloads;
    private HistoryPanel? _history;
    private SettingsPanel? _settings;

    public CoreWebView2Environment Environment => App.Env!;
    public Window OwnerWindow => this;
    public SessionHistory History => Incognito ? SessionHistory.Incognito : SessionHistory.Normal;
    public IReadOnlyList<BrowserTab> TabList => _tabs;

    public MainWindow(bool incognito, IEnumerable<string>? urls)
    {
        Incognito = incognito;
        _initialUrls = urls?.ToList() ?? new();
        InitializeComponent();

        MarkHost.Content = Icons.Mark(20);
        // "+" lives inside the tab strip so it always sits right after the last tab.
        ((System.Windows.Controls.Panel)NewTabButton.Parent).Children.Remove(NewTabButton);
        Tabs.SetTrailing(NewTabButton);
        EmptyState.Submitted += url => CreateTab(url, activate: true, opener: null);
        if (incognito)
        {
            IncognitoBadge.Visibility = Visibility.Visible;
            Frame.BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x5E, 0x6A, 0xD2));
        }

        Tabs.Activated += t => Activate(t, focusPage: false);
        Tabs.Released += t => { if (t == _active && !_editingAddress) t.View.Focus(); };
        Tabs.CloseRequested += (t, _) => CloseTab(t);
        Tabs.Moved += (t, i) => { _tabs.Remove(t); _tabs.Insert(Math.Clamp(i, 0, _tabs.Count), t); };

        PreviewKeyDown += (_, e) => { if (HandleShortcut(e)) e.Handled = true; };
        MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { _active?.GoBack(); e.Handled = true; }
            else if (e.ChangedButton == MouseButton.XButton2) { _active?.GoForward(); e.Handled = true; }
        };
        StateChanged += (_, _) => OnStateChanged();
        LocationChanged += (_, _) => OnMovedOrResized();
        SizeChanged += (_, _) => { FitMaximized(); OnMovedOrResized(); UpdateAddressWidth(true); };
        Activated += (_, _) => App.LastActive = this;

        DownloadManager.Started += OnDownloadStarted;
        DownloadManager.Finished += OnDownloadFinished;
        Loc.I.LanguageChanged += () => { foreach (var t in _tabs) { } UpdateAddressBar(); };
        OnStateChanged();
        Loaded += (_, _) =>
        {
            UpdateAddressBar(); UpdateAddressWidth(true);
            Kit2.After(1500, () => Dispatcher.BeginInvoke(WarmPanels, System.Windows.Threading.DispatcherPriority.ApplicationIdle));
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (HwndSource)PresentationSource.FromVisual(this)!;
        src.AddHook(WndProc);
        Native.UseDarkFrame(src.Handle);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_GETMINMAXINFO) { Native.ApplyWorkArea(hwnd, lParam, wholeMonitor: _fullScreen); handled = false; }
        return IntPtr.Zero;
    }

    /// <summary>Called once the shared WebView2 environment exists (real initialization, no artificial delay).</summary>
    public void OnEnvironmentReady()
    {
        _ready = true;
        if (_initialUrls.Count > 0)
        {
            foreach (var u in _initialUrls) CreateTab(UrlHelper.Resolve(u), activate: _active == null, opener: null);
        }
        else Dispatcher.BeginInvoke(EmptyState.FocusSearch, System.Windows.Threading.DispatcherPriority.Input);
    }

    // ================================================================= shortcuts

    public bool HandleShortcut(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0, alt = (mods & ModifierKeys.Alt) != 0;
        if (key == Key.F11 && !ctrl && !alt && !shift) { SetFullScreen(!_fullScreen); return true; }
        if (!ctrl || alt) return false;
        switch (key)
        {
            case Key.T when shift: RestoreClosed(); return true;
            case Key.T: ShowSearch(); return true;
            case Key.W when !shift: CloseActive(); return true;
            case Key.Tab: Cycle(shift ? -1 : 1); return true;
            case Key.N when shift: App.NewWindow(incognito: true, null); return true;
            case Key.H when !shift: ToggleHistory(); return true;
            case Key.I when !shift: ToggleSettings(); return true;
        }
        return false;
    }

    // ================================================================= tabs

    public BrowserTab CreateTab(string? url, bool activate, BrowserTab? opener)
    {
        var tab = new BrowserTab(this, Incognito);
        int index = opener != null || !activate ? (_active != null ? _tabs.IndexOf(_active) + 1 : _tabs.Count) : _tabs.Count;
        if (!activate && _active != null)
        {
            // Background tabs opened from the same page queue up after each other, Chrome-style.
            while (index < _tabs.Count && _tabs[index].OpenerTag == _active) index++;
            tab.OpenerTag = _active;
        }
        _tabs.Insert(index, tab);
        WebHost.Children.Add(tab.View);
        RoundPageCorners(tab.View);
        Tabs.Add(tab, index);
        tab.PropertyChanged += OnTabPropertyChanged;
        if (activate || _active == null) Activate(tab);
        if (url != null) _ = InitTab(tab, url);
        return tab;
    }

    private async Task InitTab(BrowserTab tab, string url)
    {
        try { await tab.InitializeAsync(Environment, url); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("tab init failed: " + ex.Message); }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender != _active) return;
        if (e.PropertyName is nameof(BrowserTab.Url) or nameof(BrowserTab.Favicon) or nameof(BrowserTab.Title) or nameof(BrowserTab.DisplayTitle)) UpdateAddressBar();
        if (e.PropertyName is nameof(BrowserTab.IsLoading) && sender == _active) UpdateLoadGlow();
    }

    public void Activate(BrowserTab tab) => Activate(tab, focusPage: true);

    public void Activate(BrowserTab tab, bool focusPage)
    {
        if (tab.IsClosed) return;
        if (_active != tab)
        {
            if (_fsByPage) SetFullScreen(false);
            _active?.SetActive(false);
            _active = tab;
            tab.SetActive(true);
        }
        Tabs.SetActive(tab);
        EmptyState.Visibility = Visibility.Collapsed;
        UpdateAddressBar();
        if (focusPage && !_editingAddress && (_search == null || !_search.IsOpen)) Dispatcher.BeginInvoke(() => { if (_active == tab && !tab.IsClosed) tab.View.Focus(); });
    }

    public void CloseTab(BrowserTab tab)
    {
        int idx = _tabs.IndexOf(tab);
        if (idx < 0) return;
        _tabs.RemoveAt(idx);
        tab.PropertyChanged -= OnTabPropertyChanged;
        Tabs.Remove(tab);
        if (!UrlHelper.IsBlank(tab.Url)) _closed.Push((tab.Url, idx));
        foreach (var t in _tabs) if (t.OpenerTag == tab) t.OpenerTag = null;

        if (tab == _active)
        {
            _active = null;
            if (_tabs.Count > 0) Activate(_tabs[Math.Min(idx, _tabs.Count - 1)]);
        }
        WebHost.Children.Remove(tab.View);
        tab.Close();

        if (BenchMonitor.Active) BenchMonitor.Mark($"tab_closed remaining={_tabs.Count}");
        if (_tabs.Count == 0)
        {
            // Last tab closed: the window stays open on the empty search state.
            _active = null;
            EmptyState.Visibility = Visibility.Visible;
            UpdateAddressBar();
            Title = "mzry";
            Dispatcher.BeginInvoke(EmptyState.FocusSearch, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void CloseActive()
    {
        if (_active != null) CloseTab(_active);
        else if (_search?.IsOpen != true) ShowSearch(); // never closes the window
    }

    private void RestoreClosed()
    {
        if (_closed.Count == 0) return;
        var (url, idx) = _closed.Pop();
        var tab = CreateTab(null, activate: true, opener: null);
        // Move the restored tab back near its old slot.
        int cur = _tabs.IndexOf(tab);
        int target = Math.Clamp(idx, 0, _tabs.Count - 1);
        if (cur != target)
        {
            _tabs.RemoveAt(cur); _tabs.Insert(target, tab);
            Tabs.Remove(tab); Tabs.Add(tab, target); Tabs.SetActive(tab);
        }
        _ = InitTab(tab, url);
    }

    private void Cycle(int dir)
    {
        if (_tabs.Count < 2 || _active == null) return;
        int i = (_tabs.IndexOf(_active) + dir + _tabs.Count) % _tabs.Count;
        Activate(_tabs[i]);
    }

    public void OnTabUrlChanged(BrowserTab tab)
    {
        if (tab == _active) UpdateAddressBar();
    }

    // ================================================================= address bar

    private void UpdateAddressBar()
    {
        var t = _active;
        Title = t == null ? "mzry" : $"{t.DisplayTitle} — mzry";
        if (_editingAddress) return;
        var text = t == null || UrlHelper.IsBlank(t.Url) ? Loc.T("search.hint") : t.Host;
        var fg = Kit.B(t == null || UrlHelper.IsBlank(t.Url) ? "B.Text3" : "B.Text");
        Motion.BlurSwap(AddrCollapsed, text, () => AddrCollapsed.Foreground = fg);
        if (AddrFavicon.Source != t?.Favicon)
        {
            AddrFavicon.Source = t?.Favicon;
            if (t?.Favicon != null) { var sc = Motion.EnsureScale(AddrFavicon); Motion.Set(sc, ScaleTransform.ScaleXProperty, 0.6); Motion.Set(sc, ScaleTransform.ScaleYProperty, 0.6); Motion.SpringScale(AddrFavicon, 1, Physics.Bouncy); }
        }
        AddrFallback.Visibility = t?.Favicon == null ? Visibility.Visible : Visibility.Collapsed;
        UpdateLoadGlow();
        _addrTarget = text; // the pill width springs to the new text while the text itself blur-swaps
        UpdateAddressWidth(false);
    }

    // Loading: a soft accent light sweeps along the bottom edge of the address pill (stops when idle: no idle loops).
    private System.Windows.Media.Animation.Storyboard? _glowSweep;
    private void UpdateLoadGlow()
    {
        bool loading = _active?.IsLoading == true;
        if (loading)
        {
            if (_glowSweep == null)
            {
                var a = new System.Windows.Media.Animation.DoubleAnimation(-1, 1, TimeSpan.FromMilliseconds(1300))
                { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, EasingFunction = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut } };
                System.Windows.Media.Animation.Storyboard.SetTarget(a, LoadGlow);
                System.Windows.Media.Animation.Storyboard.SetTargetProperty(a, new PropertyPath("Background.RelativeTransform.X"));
                _glowSweep = new System.Windows.Media.Animation.Storyboard { Children = { a } };
            }
            _glowSweep.Begin(LoadGlow, true);
            Motion.To(LoadGlow, OpacityProperty, 1, 200);
        }
        else if (LoadGlow.Opacity > 0 || _glowSweep != null)
            Motion.To(LoadGlow, OpacityProperty, 0, 380, Motion.Out, () => { if (_active?.IsLoading != true) _glowSweep?.Stop(LoadGlow); });
    }

    private string? _addrTarget;
    private double CollapsedWidth()
    {
        var ft = new FormattedText(_addrTarget ?? AddrCollapsed.Text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(AddrCollapsed.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13, Brushes.White,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return Math.Clamp(ft.Width + 11 + 16 + 8 + 12 + 6, 150, Math.Min(380, MaxAddressWidth()));
    }

    private double MaxAddressWidth() => Math.Max(150, ActualWidth - 2 * 130);
    private double ExpandedWidth() => Math.Min(680, MaxAddressWidth());

    private void UpdateAddressWidth(bool immediate)
    {
        if (!IsLoaded) return;
        var target = _editingAddress ? ExpandedWidth() : CollapsedWidth();
        if (immediate) Motion.Set(AddressPill, WidthProperty, target);
        else Physics.To(AddressPill, WidthProperty, target, Physics.Gentle);
    }

    private void AddressPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_editingAddress) return;
        ExpandAddress();
    }

    private void ExpandAddress()
    {
        _editingAddress = true;
        AddrInput.Text = _active == null || UrlHelper.IsBlank(_active.Url) ? "" : _active.Url;
        AddrInput.IsHitTestVisible = true;
        AddrCollapsed.HorizontalAlignment = HorizontalAlignment.Left;
        Motion.To(AddrCollapsed, OpacityProperty, 0, 90);
        Motion.To(AddrInput, OpacityProperty, 1, 180);
        Motion.To(AddressPill, WidthProperty, ExpandedWidth(), 360, Motion.Spring);
        AddressPill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0x5E, 0x6A, 0xD2));
        AddressPill.Background = new SolidColorBrush(Color.FromArgb(0x16, 255, 255, 255));
        AddrInput.Focus();
        Keyboard.Focus(AddrInput);
        Dispatcher.BeginInvoke(() => AddrInput.SelectAll(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void CollapseAddress(bool focusPage)
    {
        if (!_editingAddress) return;
        _editingAddress = false;
        AddrInput.IsHitTestVisible = false;
        AddrCollapsed.HorizontalAlignment = HorizontalAlignment.Left;
        Motion.To(AddrInput, OpacityProperty, 0, 100);
        Motion.To(AddrCollapsed, OpacityProperty, 1, 200);
        AddressPill.BorderBrush = Kit.B("B.Hairline");
        AddressPill.Background = new SolidColorBrush(Color.FromArgb(0x0D, 255, 255, 255));
        UpdateAddressBar();
        if (focusPage && _active != null) _active.View.Focus();
    }

    private void AddrInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var url = UrlHelper.Resolve(AddrInput.Text);
            if (url.Length == 0) return;
            if (_active == null) { CollapseAddress(false); CreateTab(url, true, null); }
            else { _active.Navigate(url); CollapseAddress(true); }
        }
        else if (e.Key == Key.Escape) { e.Handled = true; CollapseAddress(true); }
    }

    private void AddrInput_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => CollapseAddress(false);

    private void AddressPill_Hover(object sender, MouseEventArgs e)
    {
        if (_editingAddress) return;
        AddressPill.BorderBrush = AddressPill.IsMouseOver ? Kit.B("B.HairlineStrong") : Kit.B("B.Hairline");
        AddressPill.Background = new SolidColorBrush(Color.FromArgb((byte)(AddressPill.IsMouseOver ? 0x14 : 0x0D), 255, 255, 255));
    }

    // ================================================================= overlays

    private Rect ScreenRect(FrameworkElement el)
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget == null) return Rect.Empty;
        var m = src.CompositionTarget.TransformFromDevice;
        var a = m.Transform(el.PointToScreen(new Point(0, 0)));
        var b = m.Transform(el.PointToScreen(new Point(el.ActualWidth, el.ActualHeight)));
        return new Rect(a, b);
    }

    public void ShowSearch()
    {
        if (!_ready || WindowState == WindowState.Minimized) return;
        // On the start page the search box is already on screen: just focus it.
        if (_active == null && EmptyState.IsVisible) { CollapseAddress(false); EmptyState.FocusSearch(); return; }
        CollapseAddress(false);
        if (_search == null)
        {
            _search = new SearchPopup(() => History) { Owner = this };
            _search.Submitted += url =>
            {
                _search.HideAnimated();
                CreateTab(url, activate: true, opener: null);
            };
            _search.Hidden += () => { Sounds.Play(Sounds.Cue.Close); if (_active != null && !_editingAddress) _active.View.Focus(); };
        }
        var r = ScreenRect(ContentFrame);
        if (!_search.IsOpen) _search.Prepare();
        const double w = 600;
        _search.ShowAnimated(r.Left + (r.Width - w) / 2, r.Top + Math.Max(12, r.Height * 0.16 - 22));
    }


    /// <summary>
    /// Picture of this window for frosted overlays: the WPF chrome rendered off-screen, with the active page
    /// (WebView2 renders in its own HWND, invisible to WPF) composited in from CapturePreview.
    /// </summary>
    // ------------------------------------------------------------ glass backdrop (IBackdropSource)

    public ChromeShot? CaptureChrome(double downscale)
    {
        using var _span = FrameLog.Span("CaptureChrome");
        if (PresentationSource.FromVisual(this) is not HwndSource src || Content is not FrameworkElement root) return null;
        double s = src.CompositionTarget.TransformToDevice.M11 * downscale; // render small: the glass blurs it anyway
        double w = root.ActualWidth, h = root.ActualHeight;
        if (w < 1 || h < 1) return null;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, w, h));
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * s), (int)Math.Ceiling(h * s), 96 * s, 96 * s, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        var origin = src.CompositionTarget.TransformFromDevice.Transform(root.PointToScreen(new Point(0, 0)));
        var page = Rect.Empty;
        if (_active is { } t && t.View.IsVisible && t.View.ActualWidth > 0)
            page = new Rect(t.View.TranslatePoint(new Point(0, 0), root), new Size(t.View.ActualWidth, t.View.ActualHeight));
        return new ChromeShot(rtb, origin, new Size(w, h), page.IsEmpty ? new Rect(0, 0, 1, 1) : page);
    }

    public async Task<BitmapSource?> CapturePageAsync(double scale)
    {
        var tab = _active;
        if (tab?.Core is not { } core || !tab.View.IsVisible || tab.View.ActualWidth < 1) return null;
        try
        {
            using var ms = new System.IO.MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, ms);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = ms;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = Math.Max(16, (int)(tab.View.ActualWidth * scale)); // decode straight to the small size
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    // Live glass: one DevTools screencast shared by every open overlay. Chromium pushes a frame only when the page
    // actually repaints, already downscaled to the glass resolution, so a still page costs nothing and video or
    // scrolling stays fluid (~30 fps). It runs only while an overlay is open.
    private readonly List<Action<BitmapSource, Rect>> _castWatchers = new();
    private CoreWebView2? _castCore;
    private CoreWebView2DevToolsProtocolEventReceiver? _castRx;
    private double _castScale;
    private long _castLast;
    private static readonly int CastNth = int.TryParse(System.Environment.GetEnvironmentVariable("MZRY_CAST_NTH"), out var n) ? n : 2;
    private static readonly int CastMinMs = int.TryParse(System.Environment.GetEnvironmentVariable("MZRY_CAST_MINMS"), out var m) ? m : 30;

    public IDisposable? WatchPage(double scale, Func<Rect> region, Action<BitmapSource, Rect> onFrame)
    {
        _castWatchers.Add(onFrame);
        _castScale = scale;
        StartCast();
        return new Unsub(() => { _castWatchers.Remove(onFrame); if (_castWatchers.Count == 0) StopCast(); });
    }

    private sealed class Unsub(Action a) : IDisposable { private Action? _a = a; public void Dispose() { _a?.Invoke(); _a = null; } }

    private void StartCast()
    {
        var tab = _active;
        if (tab?.Core is not { } core || _castCore == core) return;
        StopCast();
        _castCore = core;
        try
        {
            _castRx = core.GetDevToolsProtocolEventReceiver("Page.screencastFrame");
            _castRx.DevToolsProtocolEventReceived += OnCastFrame;
            int mw = Math.Max(32, (int)(tab.View.ActualWidth * _castScale)), mh = Math.Max(32, (int)(tab.View.ActualHeight * _castScale));
            _ = core.CallDevToolsProtocolMethodAsync("Page.startScreencast",
                $"{{\"format\":\"jpeg\",\"quality\":55,\"maxWidth\":{mw},\"maxHeight\":{mh},\"everyNthFrame\":{CastNth}}}");
        }
        catch { StopCast(); }
    }

    private void StopCast()
    {
        var core = _castCore;
        _castCore = null;
        if (_castRx != null) { _castRx.DevToolsProtocolEventReceived -= OnCastFrame; _castRx = null; }
        if (core != null) { try { _ = core.CallDevToolsProtocolMethodAsync("Page.stopScreencast", "{}"); } catch { } }
    }

    private void OnCastFrame(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        var core = _castCore;
        if (core == null) return;
        using var _span = FrameLog.Span("castFrame");
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            int session = root.GetProperty("sessionId").GetInt32();
            _ = core.CallDevToolsProtocolMethodAsync("Page.screencastFrameAck", $"{{\"sessionId\":{session}}}");
            long now = System.Environment.TickCount64;
            if (now - _castLast < CastMinMs || _castWatchers.Count == 0) return;
            _castLast = now;
            if (_active is not { } tab || tab.Core != core || Content is not FrameworkElement host) return;
            var pageRect = new Rect(tab.View.TranslatePoint(new Point(0, 0), host), new Size(tab.View.ActualWidth, tab.View.ActualHeight));
            var bytes = Convert.FromBase64String(root.GetProperty("data").GetString()!);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.StreamSource = new System.IO.MemoryStream(bytes);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            foreach (var w in _castWatchers.ToArray()) w(bi, pageRect);
        }
        catch { /* a dropped frame is harmless */ }
    }

    public void ShowContextMenu(IReadOnlyList<(string label, string icon, Action run)> actions, Action onClosed)
    {
        _ctx ??= new ContextMenuWindow { Owner = this };
        Native.GetCursorPos(out var p);
        var src = PresentationSource.FromVisual(this);
        var pt = src?.CompositionTarget?.TransformFromDevice.Transform(new Point(p.X, p.Y)) ?? new Point(p.X, p.Y);
        _ctx.Open(actions, pt, ScreenRect(ContentFrame), onClosed);
    }

    private void EnsureHistory()
    {
        if (_history != null) return;
        _history = new HistoryPanel { Owner = this };
        _history.Open += url => { if (_active != null) _active.Navigate(url); else CreateTab(url, true, null); };
        _history.Hidden += () => Sounds.Play(Sounds.Cue.Close);
    }

    private void EnsureSettings()
    {
        if (_settings != null) return;
        _settings = new SettingsPanel { Owner = this, ClearSiteData = App.ClearWebsiteData };
        _settings.Hidden += () => Sounds.Play(Sounds.Cue.Close);
    }

    /// <summary>Builds the panels off-screen once the browser is idle, so their first open is as quick as later ones.</summary>
    private void WarmPanels()
    {
        if (!IsLoaded || WindowState == WindowState.Minimized) return;
        using var _span = FrameLog.Span("WarmPanels");
        EnsureSettings(); EnsureHistory();
        _settings!.Warm(); _history!.Warm();
        _downloads ??= new DownloadsPanel { Owner = this };
        _downloads.Warm();
    }

    private void ToggleHistory()
    {
        if (_history?.IsOpen == true) { _history.HideAnimated(); return; }
        HidePanels();
        EnsureHistory();
        _history.Prepare(History);
        var r = ScreenRect(ContentFrame);
        _history.ShowAnimated(r.Right - 420 - 10, r.Top + 10);
    }

    private void ToggleSettings()
    {
        if (_settings?.IsOpen == true) { _settings.HideAnimated(); return; }
        HidePanels();
        EnsureSettings();
        var r = ScreenRect(ContentFrame);
        FrameLog.Mark("settings open");
        using (FrameLog.Span("settings ShowAnimated")) _settings.ShowAnimated(r.Right - 356 - 10, r.Top + 10);
    }

    private void ToggleDownloads(bool forceOpen = false, bool activate = true)
    {
        if (_downloads?.IsOpen == true && !forceOpen) { _downloads.HideAnimated(); return; }
        if (_downloads?.IsOpen != true) HidePanels();
        _downloads ??= new DownloadsPanel { Owner = this };
        var r = ScreenRect(DownloadButton);
        _downloads.ShowAnimated(r.Right - 340, r.Bottom + 6, activate);
        if (activate) Sounds.Play(Sounds.Cue.Open);
    }

    private void HidePanels()
    {
        _history?.HideNow(); _settings?.HideNow(); _downloads?.HideNow(); _ctx?.HideNow();
    }

    private void OnMovedOrResized()
    {
        HidePanels();
        if (_search?.IsOpen == true)
        {
            var r = ScreenRect(ContentFrame);
            const double w = 600;
            _search.Left = r.Left + (r.Width - w) / 2;
            _search.Top = r.Top + Math.Max(12, r.Height * 0.16 - 22);
        }
    }

    // ================================================================= downloads indicator

    private void OnDownloadStarted(DownloadItem item)
    {
        item.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(UpdateDownloadRing);
        UpdateDownloadRing();
        // Nudge the icon, and open the panel in the window the user is working in.
        Motion.Set(DlIconShift, System.Windows.Media.TranslateTransform.YProperty, -4);
        Motion.To(DlIconShift, System.Windows.Media.TranslateTransform.YProperty, 0, 520, Motion.Spring);
        if (App.LastActive == this) ToggleDownloads(forceOpen: true, activate: false);
    }

    private void OnDownloadFinished(DownloadItem item)
    {
        UpdateDownloadRing();
        if (App.LastActive == this)
        {
            if (item.IsCompleted) Sounds.Play(Sounds.Cue.Done);
            _downloads?.ArmAutoClose();
        }
    }

    private void UpdateDownloadRing()
    {
        var active = DownloadManager.Items.Where(i => i.IsActive).ToList();
        bool any = active.Count > 0;
        DlRing.Visibility = DlRingTrack.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        DlIcon.Width = DlIcon.Height = 16;
        DlIcon.RenderTransform = DlIconShift;
        if (!any) return;
        double p = active.Average(i => i.Progress);
        DlRing.Data = Arc(10, 10, 9, Math.Max(0.02, p));
    }

    private static Geometry Arc(double cx, double cy, double r, double frac)
    {
        if (frac >= 0.999) return new EllipseGeometry(new Point(cx, cy), r, r);
        double a = frac * 2 * Math.PI;
        var start = new Point(cx, cy - r);
        var end = new Point(cx + r * Math.Sin(a), cy - r * Math.Cos(a));
        var fig = new PathFigure { StartPoint = start, IsClosed = false };
        fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, frac > 0.5, SweepDirection.Clockwise, true));
        return new PathGeometry(new[] { fig });
    }

    // ================================================================= chrome buttons & window state

    private void NewTab_Click(object sender, RoutedEventArgs e) => ShowSearch();
    private void Downloads_Click(object sender, RoutedEventArgs e)
    {
        if (_downloads is { IsOpen: false, JustClosed: true }) return; // this click already closed it
        ToggleDownloads();
    }
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e)
    {
        if (_fullScreen) { SetFullScreen(false); return; }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    // ================================================================= full screen (F11, or a page's video player)

    private bool _fullScreen, _fsByPage;
    private WindowState _preFsState;
    private Rect _preFsBounds = Rect.Empty;

    public void OnPageFullScreen(BrowserTab tab, bool on)
    {
        if (tab != _active) return;
        if (on && !_fullScreen) { SetFullScreen(true); _fsByPage = true; }
        else if (!on && _fsByPage) SetFullScreen(false); // only undo what the page started; F11 stays
    }

    /// <summary>Whole monitor, taskbar covered, no tabs or address bar: only the page.</summary>
    private void SetFullScreen(bool on)
    {
        if (on == _fullScreen) return;
        HidePanels(); _search?.HideNow();
        _fsByPage = false;
        if (on)
        {
            _preFsState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            var hwnd = new WindowInteropHelper(this).Handle;
            var mon = Native.MonitorRect(hwnd); // before leaving Maximized, so it is the monitor the window is on
            _fullScreen = true;
            // A normal window exactly the size of the monitor: that is what Windows treats as a full-screen app and
            // hides the taskbar for (a maximized window overhangs the monitor edges, so it doesn't count).
            _preFsBounds = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            Native.SetWindowPos(hwnd, IntPtr.Zero, mon.Left, mon.Top, mon.Right - mon.Left, mon.Bottom - mon.Top, Native.SWP_NOZORDER | Native.SWP_FRAMECHANGED);
        }
        else
        {
            _fullScreen = false;
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            if (!_preFsBounds.IsEmpty) { Left = _preFsBounds.Left; Top = _preFsBounds.Top; Width = _preFsBounds.Width; Height = _preFsBounds.Height; }
            if (_preFsState == WindowState.Maximized) WindowState = WindowState.Maximized;
            // A page still showing a video full screen is told to leave it, so its player matches the window.
            if (_active?.Core is { ContainsFullScreenElement: true } core)
                _ = core.ExecuteScriptAsync("document.fullscreenElement && document.exitFullscreen()");
        }
        ApplyFullScreenChrome();
    }

    private void ApplyFullScreenChrome()
    {
        var rows = RootGrid.RowDefinitions;
        rows[0].Height = new GridLength(_fullScreen ? 0 : 40);
        rows[1].Height = new GridLength(_fullScreen ? 0 : 38);
        foreach (UIElement c in RootGrid.Children)
            if (System.Windows.Controls.Grid.GetRow(c) < 2) c.Visibility = _fullScreen ? Visibility.Collapsed : Visibility.Visible;
        ContentFrame.Margin = _fullScreen ? new Thickness(0) : new Thickness(6, 0, 6, 6);
        ContentFrame.CornerRadius = new CornerRadius(0);
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome != null)
        {
            chrome.CaptionHeight = _fullScreen ? 0 : 78;
            chrome.ResizeBorderThickness = new Thickness(_fullScreen ? 0 : 6);
        }
        foreach (var t in _tabs) ApplyPageCorners(t.View);
        OnStateChanged();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// iOS-style rounded page corners. The page is a native child window (WPF can't clip it), so the host HWND gets a
    /// rounded window region that follows its size; Chromium's own windows are children of it and inherit the clip.
    /// </summary>
    private const double PageRadius = 0; // square corners (rounded regions alias on Win10)
    private void ApplyPageCorners(Microsoft.Web.WebView2.Wpf.WebView2 view)
    {
        if (view.Handle == IntPtr.Zero || view.ActualWidth < 1) return;
        var dpi = VisualTreeHelper.GetDpi(view);
        Native.SetRoundedRegion(view.Handle, (int)Math.Round(view.ActualWidth * dpi.DpiScaleX), (int)Math.Round(view.ActualHeight * dpi.DpiScaleY),
            _fullScreen ? 0 : (int)Math.Round(PageRadius * dpi.DpiScaleX));
    }

    private void RoundPageCorners(Microsoft.Web.WebView2.Wpf.WebView2 view)
    {
        void Apply() => ApplyPageCorners(view);
        view.SizeChanged += (_, _) => Apply();
        view.Loaded += (_, _) => Dispatcher.BeginInvoke(Apply, System.Windows.Threading.DispatcherPriority.Loaded);
        view.IsVisibleChanged += (_, _) => Apply();
        view.CoreWebView2InitializationCompleted += (_, _) => Apply();
    }

    private void OnStateChanged()
    {
        bool max = WindowState == WindowState.Maximized || _fullScreen; // square, borderless edges
        MaxIcon.Data = Geometry.Parse(max ? Icons.Restore : Icons.Maximize);
        Frame.CornerRadius = new CornerRadius(0);
        Frame.BorderThickness = new Thickness(max ? 0 : 1);
        FitMaximized();
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome != null) chrome.CornerRadius = new CornerRadius(0);
        if (WindowState == WindowState.Minimized) { HidePanels(); _search?.HideNow(); }
    }

    /// <summary>Keeps the maximized window exactly inside the monitor work area (taskbar stays visible, nothing clipped).</summary>
    private void FitMaximized()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (WindowState != WindowState.Maximized) { Frame.Margin = new Thickness(0); return; }
        var (l, t, r, b) = Native.MaximizedOverhang(hwnd);
        var dpi = VisualTreeHelper.GetDpi(this);
        Frame.Margin = new Thickness(l / dpi.DpiScaleX, t / dpi.DpiScaleY, r / dpi.DpiScaleX, b / dpi.DpiScaleY);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingDone) return;
        e.Cancel = true;
        _closingDone = true;
        HidePanels();
        _search?.HideNow();
        Hide();
        // Shutdown hygiene for the last normal window: wipe Chromium's own history/download records while a
        // controller is still alive (cookies, cache and storage are intentionally preserved).
        if (!Incognito && App.IsLastNormalWindow(this))
        {
            var core = _tabs.Select(t => t.Core).FirstOrDefault(c => c != null);
            if (core != null)
            {
                try
                {
                    var clear = core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory);
                    await Task.WhenAny(clear, Task.Delay(1500));
                }
                catch { }
            }
        }
        foreach (var t in _tabs.ToArray()) { t.PropertyChanged -= OnTabPropertyChanged; t.Close(); }
        _tabs.Clear();
        DownloadManager.Started -= OnDownloadStarted;
        DownloadManager.Finished -= OnDownloadFinished;
        foreach (var w in new Window?[] { _search, _ctx, _downloads, _history, _settings }) w?.Close();
        Close();
        App.WindowClosed(this);
    }
}
