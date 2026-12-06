using Mzry.Core;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Mzry.UI;

/// <summary>Custom frosted-glass context menu: only Open image in new tab, Save image as, Copy.</summary>
public sealed class ContextMenuWindow : GlassOverlay
{
    private readonly StackPanel _items = new() { Margin = new Thickness(5), MinWidth = 210 };
    private Action? _onClosed;

    public ContextMenuWindow() : base(blur: true, radius: 12)
    {
        Card.Child = _items;
        Hidden += () => { var c = _onClosed; _onClosed = null; c?.Invoke(); };
    }

    public void Open(IReadOnlyList<(string label, string icon, Action run)> actions, Point screenDip, Rect bounds, Action onClosed)
    {
        if (IsOpen) HideNow();
        _onClosed = onClosed;
        _items.Children.Clear();
        foreach (var (label, icon, run) in actions)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Icons.Make(icon, 16, Kit.B("B.Text2"));
            ic.Margin = new Thickness(0, 0, 10, 0);
            sp.Children.Add(ic);
            sp.Children.Add(Kit.Text(label, 13));
            var r = run;
            _items.Children.Add(Kit.Row(sp, () => { r(); HideAnimated(); }, new Thickness(10, 7, 14, 7)));
        }
        Card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // DesiredSize includes the shadow margin; positioning is about the visible card only.
        var size = new Size(Card.DesiredSize.Width - Card.Margin.Left - Card.Margin.Right, Card.DesiredSize.Height - Card.Margin.Top - Card.Margin.Bottom);
        double x = Math.Min(screenDip.X, bounds.Right - size.Width - 4);
        double y = screenDip.Y + size.Height > bounds.Bottom ? screenDip.Y - size.Height : screenDip.Y;
        ShowAnimated(Math.Max(bounds.Left, x), Math.Max(bounds.Top, y));
    }
}

/// <summary>Floating download panel. Opens on new downloads, auto-dismisses ~4s after completion when idle.</summary>
public sealed class DownloadsPanel : GlassOverlay
{
    private readonly StackPanel _list = new();
    private readonly TextBlock _empty;
    private DispatcherTimer? _autoClose;

    public DownloadsPanel() : base(blur: true, radius: 16)
    {
        var root = new StackPanel { Width = 340, Margin = new Thickness(0, 0, 0, 8) };
        var head = Kit.LocText("downloads", 13, "B.Text", FontWeights.SemiBold);
        head.Margin = new Thickness(16, 14, 16, 8);
        root.Children.Add(head);
        _empty = Kit.LocText("downloads.empty", 12.5, "B.Text3");
        _empty.Margin = new Thickness(16, 2, 16, 10);
        root.Children.Add(_empty);
        var sv = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Margin = new Thickness(6, 0, 6, 0) };
        root.Children.Add(sv);
        Card.Child = root;

        DownloadManager.Items.CollectionChanged += (_, _) => Rebuild();
        MouseEnter += (_, _) => _autoClose?.Stop();
        MouseLeave += (_, _) => ArmAutoClose();
        Rebuild();
    }

    public void ArmAutoClose()
    {
        _autoClose?.Stop();
        if (!IsOpen || DownloadManager.AnyActive || IsMouseOver || DownloadManager.Items.Count == 0) return;
        _autoClose = Kit.Once(TimeSpan.FromSeconds(4), () => { if (!IsMouseOver && !DownloadManager.AnyActive) HideAnimated(); });
    }

    private void Rebuild()
    {
        _list.Children.Clear();
        _empty.Visibility = DownloadManager.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in DownloadManager.Items) _list.Children.Add(BuildRow(item));
    }

    private UIElement BuildRow(DownloadItem item)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Kit.Text(item.FileName, 13);
        // Finished: a small accent check before the name.
        var check = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M2,7.5 L5.5,11 L12,3.5"), Stroke = Kit.B("B.Accent"), StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            Width = 14, Height = 14, Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(check);
        title.Children.Add(name);
        info.Children.Add(title);

        var track = new Border { Height = 3, CornerRadius = new CornerRadius(2), Background = Kit.B("B.Hairline"), Margin = new Thickness(0, 7, 0, 5) };
        var bar = new Border { Height = 3, CornerRadius = new CornerRadius(2), Background = Kit.B("B.Accent"), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Child = bar;
        info.Children.Add(track);
        var detail = Kit.Text(item.Detail, 11.5, "B.Text3");
        detail.FontFeatures();
        info.Children.Add(detail);
        g.Children.Add(info);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Opacity = 0, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 1);
        g.Children.Add(actions);

        void Refresh()
        {
            detail.Text = item.NeedsReview && item.IsActive ? Loc.T("dl.review")
                : item.State switch
                {
                    DlState.Completed => $"{Loc.T("dl.done")} · {item.Detail} · {Loc.T("dl.open")}",
                    _ => item.Detail,
                };
            detail.Foreground = Kit.B(item.IsCompleted ? "B.Text2" : item.NeedsReview ? "B.Accent" : "B.Text3");
            check.Visibility = item.IsCompleted ? Visibility.Visible : Visibility.Collapsed;
            track.Visibility = item.IsActive && !item.NeedsReview ? Visibility.Visible : Visibility.Collapsed;
            var w = Math.Max(0, (track.ActualWidth > 0 ? track.ActualWidth : 230) * item.Progress);
            Motion.To(bar, WidthProperty, w, 260, Motion.Out);
            actions.Children.Clear();
            if (item.IsActive)
            {
                actions.Children.Add(Kit.IconButton(Icons.Stop, "dl.cancel", () => DownloadManager.Cancel(item)));
                actions.Children.Add(Kit.IconButton(Icons.Folder, "dl.show", () => DownloadManager.ShowInExplorer(item)));
            }
            else if (item.IsCompleted)
            {
                actions.Children.Add(Kit.IconButton(Icons.Folder, "dl.show", () => DownloadManager.ShowInExplorer(item)));
                actions.Children.Add(Kit.IconButton(Icons.Trash, "dl.delete", () => _ = DownloadManager.Delete(item)));
            }
        }
        PropertyChangedEventHandler h = (_, _) => Dispatcher.BeginInvoke(Refresh);
        item.PropertyChanged += h;
        track.SizeChanged += (_, _) => Refresh();
        Refresh();

        // Click: a finished file opens; a held one opens the engine's dialog to keep it.
        var row = Kit.Row(g, () =>
        {
            if (item.IsCompleted) { DownloadManager.Open(item); HideAnimated(); }
            else if (item.NeedsReview) item.Review?.Invoke();
        }, new Thickness(10, 9, 8, 9));
        void SyncCursor() => row.Cursor = item.IsCompleted || item.NeedsReview ? Cursors.Hand : Cursors.Arrow;
        item.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(SyncCursor);
        SyncCursor();
        row.MouseEnter += (_, _) => Motion.To(actions, OpacityProperty, 1, 140);
        row.MouseLeave += (_, _) => Motion.To(actions, OpacityProperty, 0, 200);
        row.Unloaded += (_, _) => item.PropertyChanged -= h;
        return row;
    }
}

/// <summary>Ctrl+H: session-only history with filter, per-entry delete and clear all.</summary>
public sealed class HistoryPanel : GlassOverlay
{
    private readonly TextBox _filter;
    private readonly StackPanel _list = new();
    private readonly TextBlock _empty;
    private SessionHistory _source = SessionHistory.Normal;
    public event Action<string>? Open;

    public HistoryPanel() : base(blur: true, radius: 18)
    {
        var root = new DockPanel { Width = 420, Height = 540 };

        var head = new Grid { Margin = new Thickness(18, 16, 14, 4) };
        var titles = new StackPanel();
        titles.Children.Add(Kit.LocText("history", 14, "B.Text", FontWeights.SemiBold));
        var note = Kit.LocText("history.note", 11.5, "B.Text3");
        note.Margin = new Thickness(0, 2, 0, 0);
        titles.Children.Add(note);
        head.Children.Add(titles);
        var clear = Kit.Pill("history.clear", () => { _source.Clear(); Rebuild(); });
        clear.HorizontalAlignment = HorizontalAlignment.Right;
        clear.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(clear);
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var fbox = new Border
        {
            Margin = new Thickness(14, 10, 14, 8), Padding = new Thickness(10, 0, 10, 0), Height = 34,
            CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(0x0C, 255, 255, 255)),
            BorderBrush = Kit.B("B.Hairline"), BorderThickness = new Thickness(1),
        };
        var fg = new Grid();
        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        fg.ColumnDefinitions.Add(new ColumnDefinition());
        var si = Icons.Make(Icons.Search, 14, Kit.B("B.Text3"));
        si.Margin = new Thickness(0, 0, 8, 0);
        si.VerticalAlignment = VerticalAlignment.Center;
        fg.Children.Add(si);
        var ph = Kit.LocText("history.filter", 12.5, "B.Text3");
        ph.IsHitTestVisible = false;
        Grid.SetColumn(ph, 1);
        fg.Children.Add(ph);
        _filter = new TextBox { Style = (Style)Application.Current.Resources["S.Input"], FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(_filter, 1);
        fg.Children.Add(_filter);
        fbox.Child = fg;
        _filter.TextChanged += (_, _) => { ph.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Rebuild(); };
        DockPanel.SetDock(fbox, Dock.Top);
        root.Children.Add(fbox);

        _empty = Kit.LocText("history.empty", 12.5, "B.Text3");
        _empty.Margin = new Thickness(18, 8, 18, 0);
        DockPanel.SetDock(_empty, Dock.Top);
        root.Children.Add(_empty);

        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _list, Margin = new Thickness(6, 0, 6, 8) };
        root.Children.Add(sv);
        Card.Child = root;
    }

    public void Prepare(SessionHistory source)
    {
        if (_source != source) _source.Entries.CollectionChanged -= OnChanged;
        _source = source;
        _source.Entries.CollectionChanged -= OnChanged;
        _source.Entries.CollectionChanged += OnChanged;
        _filter.Text = "";
        Rebuild();
    }

    protected override void OnOpening()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _filter.Focus());
        Sounds.Play(Sounds.Cue.Open);
    }

    private void OnChanged(object? s, NotifyCollectionChangedEventArgs e) { if (IsOpen) Rebuild(); }

    private void Rebuild()
    {
        _list.Children.Clear();
        var q = _filter.Text.Trim();
        var items = _source.Entries.Where(e => q.Length == 0 || e.Url.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Title.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(300).ToList();
        _empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var entry in items)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel();
            info.Children.Add(Kit.Text(string.IsNullOrWhiteSpace(entry.Title) ? entry.Host : entry.Title, 13));
            var sub = Kit.Text($"{entry.Host}  ·  {entry.TimeText}", 11.5, "B.Text3");
            sub.Margin = new Thickness(0, 2, 0, 0);
            info.Children.Add(sub);
            g.Children.Add(info);
            var e2 = entry;
            var del = Kit.IconButton(Icons.Close, null, () => _source.Remove(e2), 26, 14);
            del.Opacity = 0;
            del.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(del, 1);
            g.Children.Add(del);
            var row = Kit.Row(g, () => { Open?.Invoke(e2.Url); HideAnimated(); }, new Thickness(12, 8, 6, 8));
            row.MouseEnter += (_, _) => Motion.To(del, OpacityProperty, 1, 120);
            row.MouseLeave += (_, _) => Motion.To(del, OpacityProperty, 0, 200);
            _list.Children.Add(row);
        }
    }
}

/// <summary>Ctrl+I: compact, fixed-layout settings (language, sounds, website data, blocker status).</summary>
public sealed class SettingsPanel : GlassOverlay
{
    private readonly Border _ptSeg, _enSeg, _segThumb;
    private readonly Border _toggle, _knob;
    private readonly TextBlock _blockerText;
    private readonly Button _clearBtn;
    public Func<Task>? ClearSiteData;

    public SettingsPanel() : base(blur: true, radius: 18)
    {
        var root = new StackPanel { Width = 320, Margin = new Thickness(18, 16, 18, 16) };
        root.Children.Add(Kit.LocText("settings", 14, "B.Text", FontWeights.SemiBold));
        root.Children.Add(Kit.Hairline(new Thickness(0, 12, 0, 6)));

        // Language — segmented control with sliding thumb.
        var seg = new Grid { Width = 168, Height = 30 };
        seg.ColumnDefinitions.Add(new ColumnDefinition());
        seg.ColumnDefinitions.Add(new ColumnDefinition());
        var segBg = new Border { CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Color.FromArgb(0x0E, 255, 255, 255)), BorderBrush = Kit.B("B.Hairline"), BorderThickness = new Thickness(1) };
        Grid.SetColumnSpan(segBg, 2);
        seg.Children.Add(segBg);
        _segThumb = new Border { CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)), BorderBrush = Kit.B("B.HairlineStrong"), BorderThickness = new Thickness(1), Margin = new Thickness(2), RenderTransform = new TranslateTransform() };
        seg.Children.Add(_segThumb);
        _ptSeg = SegItem("Português", 0, () => SetLang(Loc.PtBr));
        _enSeg = SegItem("English", 1, () => SetLang(Loc.En));
        seg.Children.Add(_ptSeg);
        seg.Children.Add(_enSeg);
        root.Children.Add(SettingRow("settings.language", seg));

        // Sounds — toggle switch.
        _knob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 0, 0), RenderTransform = new TranslateTransform() };
        _toggle = new Border { Width = 38, Height = 22, CornerRadius = new CornerRadius(11), Child = _knob, BorderBrush = Kit.B("B.HairlineStrong"), BorderThickness = new Thickness(1), Cursor = Cursors.Arrow };
        _toggle.MouseLeftButtonUp += (_, _) => { Settings.Sounds = Sounds.Enabled = !Sounds.Enabled; SyncToggle(true); if (Sounds.Enabled) Sounds.Play(Sounds.Cue.Open); };
        Motion.SetTactile(_toggle, true);
        root.Children.Add(SettingRow("settings.sounds", _toggle));

        // Ad blocker status (always on; no toggle by design).
        _blockerText = Kit.Text("", 12, "B.Text2");
        root.Children.Add(SettingRow("settings.blocker", _blockerText));

        // Website data — explicit user clear of cookies/cache/storage.
        _clearBtn = Kit.Pill("settings.clear.btn", async () =>
        {
            if (ClearSiteData == null) return;
            _clearBtn!.IsEnabled = false;
            await ClearSiteData();
            _clearBtn.Content = Kit.LocText("settings.cleared", 12);
            Kit.Once(TimeSpan.FromSeconds(2), () => { _clearBtn.Content = Kit.LocText("settings.clear.btn", 12); _clearBtn.IsEnabled = true; });
        });
        root.Children.Add(SettingRow("settings.clear", _clearBtn));

        // Default browser: Windows 10 only lets the user choose it, in Settings > Default apps.
        root.Children.Add(SettingRow("settings.default", _defaultHost));

        // Start-page clock: every change applies live to the clock behind this panel.
        root.Children.Add(Kit.Hairline(new Thickness(0, 6, 0, 10)));
        root.Children.Add(Kit.LocText("clock", 12, "B.Text3", FontWeights.SemiBold));
        var bgItems = new[] { "start.bg.aurora", "start.bg.image", "start.bg.none" }.Select(k => (UIElement)Kit.LocText(k, 12)).ToArray();
        root.Children.Add(SettingRow("start.bg", Choice(bgItems, 62, () => Settings.StartBackground, v =>
        {
            if (v == 1 && (string.IsNullOrEmpty(Settings.Wallpaper) || !System.IO.File.Exists(Settings.Wallpaper)) && !PickWallpaper()) return;
            Settings.StartBackground = v;
        })));
        root.Children.Add(SettingRow("start.wall", Kit.Pill("start.wall.pick", () => { if (PickWallpaper()) Settings.StartBackground = 1; })));
        var fonts = StartPage.Fonts.Select(f => (UIElement)new TextBlock { Text = "Aa", FontFamily = f.family, FontWeight = f.weight, FontSize = 14, Foreground = Kit.B("B.Text") }).ToArray();
        root.Children.Add(SettingRow("clock.card", Toggle(() => Settings.ClockCard, v => Settings.ClockCard = v)));
        root.Children.Add(SettingRow("clock.font", Choice(fonts, 34, () => Settings.ClockFont, v => Settings.ClockFont = v)));
        root.Children.Add(SettingRow("clock.color", Swatches()));
        root.Children.Add(SettingRow("clock.size", Choice(new[] { "P", "M", "G", "GG" }.Select(t => (UIElement)Kit.Text(t, 12)).ToArray(), 36, () => Settings.ClockSize, v => Settings.ClockSize = v)));
        root.Children.Add(SettingRow("clock.format", Choice(new[] { "24h", "12h" }.Select(t => (UIElement)Kit.Text(t, 12)).ToArray(), 52, () => Settings.Clock24h ? 0 : 1, v => Settings.Clock24h = v == 0)));
        root.Children.Add(SettingRow("clock.seconds", Toggle(() => Settings.ClockSeconds, v => Settings.ClockSeconds = v)));
        root.Children.Add(SettingRow("clock.date", Toggle(() => Settings.ClockDate, v => Settings.ClockDate = v)));

        root.Children.Add(Kit.Hairline(new Thickness(0, 8, 0, 10)));
        var foot = new StackPanel { Orientation = Orientation.Horizontal };
        var mark = Icons.Mark(16);
        mark.Margin = new Thickness(0, 0, 8, 0);
        foot.Children.Add(mark);
        foot.Children.Add(Kit.Text("mzry " + (typeof(SettingsPanel).Assembly.GetName().Version?.ToString(3) ?? ""), 11.5, "B.Text3"));
        root.Children.Add(foot);
        Card.Child = root;

        Loc.I.LanguageChanged += () => SyncSeg(true);
        Core.AdBlock.FilterListService.EngineChanged += () => Dispatcher.BeginInvoke(SyncBlocker);
        Loc.I.LanguageChanged += SyncBlocker;
    }

    protected override void OnOpening()
    {
        SyncSeg(false); SyncToggle(false); SyncBlocker(); SyncDefault();
        Sounds.Play(Sounds.Cue.Open);
    }

    private readonly ContentControl _defaultHost = new() { Focusable = false };

    private void SyncDefault()
    {
        if (IsDefaultBrowser()) { _defaultHost.Content = Kit.LocText("settings.default.yes", 12, "B.Text2"); return; }
        _defaultHost.Content = Kit.Pill("settings.default.btn", () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); } catch { }
        });
    }

    /// <summary>True when Windows sends https links to mzry (the user's choice in Default apps).</summary>
    private static bool IsDefaultBrowser()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            return string.Equals(k?.GetValue("ProgId") as string, "mzryHTML", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private void SyncBlocker()
    {
        var n = Core.AdBlock.FilterListService.Engine.RuleCount;
        _blockerText.Text = n > 0 ? string.Format(Loc.T("settings.blocker.on"), n.ToString("N0", Loc.I.Culture)) : Loc.T("settings.blocker.loading");
    }

    /// <summary>Lets the user pick an image; it is copied into mzry's folder. Returns true if one was set.</summary>
    private bool PickWallpaper()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("start.wall"),
            Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.gif;*.tif;*.tiff|*.*|*.*",
            Multiselect = false,
        };
        CloseOnDeactivate = false; // the dialog takes focus; keep the panel open behind it
        try
        {
            if (dlg.ShowDialog(this) != true) return false;
            // Validate it decodes before accepting it.
            var test = new System.Windows.Media.Imaging.BitmapImage();
            test.BeginInit(); test.UriSource = new Uri(dlg.FileName); test.DecodePixelWidth = 64; test.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; test.EndInit();
            var dir = AppData.Root;
            foreach (var old in System.IO.Directory.GetFiles(dir, "wallpaper-*")) { try { System.IO.File.Delete(old); } catch { } }
            var dest = System.IO.Path.Combine(dir, $"wallpaper-{DateTime.UtcNow:yyyyMMddHHmmss}{System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant()}");
            System.IO.File.Copy(dlg.FileName, dest, true);
            Settings.Wallpaper = dest;
            return true;
        }
        catch { return false; }
        finally { CloseOnDeactivate = true; Activate(); }
    }

    /// <summary>Segmented control with a spring-sliding thumb.</summary>
    private static FrameworkElement Choice(UIElement[] items, double itemW, Func<int> get, Action<int> set)
    {
        var g = new Grid { Height = 30, Width = itemW * items.Length + 4 };
        var bg = new Border { CornerRadius = new CornerRadius(15), Background = new SolidColorBrush(Color.FromArgb(0x0E, 255, 255, 255)), BorderBrush = Kit.B("B.Hairline"), BorderThickness = new Thickness(1) };
        var tx = new TranslateTransform();
        var thumb = new Border { Width = itemW, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2), CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(Color.FromArgb(0x24, 255, 255, 255)), BorderBrush = Kit.B("B.HairlineStrong"), BorderThickness = new Thickness(1), RenderTransform = tx };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 0) };
        g.Children.Add(bg); g.Children.Add(thumb); g.Children.Add(row);
        void Sync(bool animate)
        {
            int i = get();
            if (animate) Physics.To(tx, TranslateTransform.XProperty, i * itemW, Physics.Bouncy); else Motion.Set(tx, TranslateTransform.XProperty, i * itemW);
            for (int k = 0; k < row.Children.Count; k++) Motion.To(row.Children[k], OpacityProperty, k == i ? 1 : 0.55, 160);
        }
        for (int k = 0; k < items.Length; k++)
        {
            int idx = k;
            if (items[k] is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Center; fe.VerticalAlignment = VerticalAlignment.Center; }
            var cell = new Border { Width = itemW, Background = Brushes.Transparent, Child = items[k], Cursor = Cursors.Arrow };
            cell.MouseLeftButtonUp += (_, _) => { set(idx); Sync(true); };
            row.Children.Add(cell);
        }
        g.Loaded += (_, _) => Sync(false);
        return g;
    }

    private static FrameworkElement Swatches()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var rings = new List<System.Windows.Shapes.Ellipse>();
        void Sync() { for (int i = 0; i < rings.Count; i++) Motion.To(rings[i], OpacityProperty, i == Settings.ClockColor ? 1 : 0, 160); }
        for (int i = 0; i < StartPage.Colors.Length; i++)
        {
            int idx = i;
            var dot = new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, Fill = new SolidColorBrush(StartPage.Colors[i]) };
            var ring = new System.Windows.Shapes.Ellipse { Width = 24, Height = 24, Stroke = Kit.B("B.Text"), StrokeThickness = 1.4, Opacity = 0 };
            rings.Add(ring);
            var cell = new Grid { Width = 26, Height = 26, Background = Brushes.Transparent, Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0), Children = { ring, dot } };
            cell.MouseLeftButtonUp += (_, _) => { Settings.ClockColor = idx; Sync(); Motion.SpringScale(dot, 1.25, Physics.Snappy); Kit.Once(TimeSpan.FromMilliseconds(110), () => Motion.SpringScale(dot, 1, Physics.Bouncy)); };
            Motion.SetTactile(cell, true);
            row.Children.Add(cell);
        }
        row.Loaded += (_, _) => Sync();
        return row;
    }

    private static FrameworkElement Toggle(Func<bool> get, Action<bool> set)
    {
        var knob = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 0, 0), RenderTransform = new TranslateTransform() };
        var t = new Border { Width = 38, Height = 22, CornerRadius = new CornerRadius(11), Child = knob, BorderBrush = Kit.B("B.HairlineStrong"), BorderThickness = new Thickness(1), Cursor = Cursors.Arrow };
        void Sync(bool animate)
        {
            bool on = get();
            if (animate) Physics.To(knob.RenderTransform, TranslateTransform.XProperty, on ? 16 : 0, Physics.Bouncy);
            else Motion.Set(knob.RenderTransform, TranslateTransform.XProperty, on ? 16 : 0);
            t.Background = on ? Kit.B("B.Accent") : new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255));
        }
        t.MouseLeftButtonUp += (_, _) => { set(!get()); Sync(true); };
        Motion.SetTactile(t, true);
        t.Loaded += (_, _) => Sync(false);
        return t;
    }

    private static Grid SettingRow(string key, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 6, 0, 6), MinHeight = 28 };
        g.Children.Add(Kit.LocText(key, 13, "B.Text"));
        if (control is FrameworkElement fe) { fe.HorizontalAlignment = HorizontalAlignment.Right; fe.VerticalAlignment = VerticalAlignment.Center; }
        g.Children.Add(control);
        return g;
    }

    private Border SegItem(string label, int col, Action click)
    {
        var t = Kit.Text(label, 12);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        var b = new Border { Background = Brushes.Transparent, Child = t };
        Grid.SetColumn(b, col);
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private static void SetLang(string lang)
    {
        Settings.Language = lang;
        Loc.I.SetLanguage(lang);
    }

    private void SyncSeg(bool animate)
    {
        bool en = Loc.I.Language == Loc.En;
        Grid.SetColumn(_segThumb, 0);
        Grid.SetColumnSpan(_segThumb, 1);
        var x = en ? 84 : 0;
        if (animate) Motion.To(_segThumb.RenderTransform, TranslateTransform.XProperty, x, 320, Motion.Spring);
        else Motion.Set(_segThumb.RenderTransform, TranslateTransform.XProperty, x);
        ((TextBlock)_ptSeg.Child).Foreground = Kit.B(en ? "B.Text2" : "B.Text");
        ((TextBlock)_enSeg.Child).Foreground = Kit.B(en ? "B.Text" : "B.Text2");
    }

    private void SyncToggle(bool animate)
    {
        bool on = Sounds.Enabled;
        var x = on ? 16 : 0;
        if (animate) Motion.To(_knob.RenderTransform, TranslateTransform.XProperty, x, 320, Motion.Spring);
        else Motion.Set(_knob.RenderTransform, TranslateTransform.XProperty, x);
        _toggle.Background = on ? Kit.B("B.Accent") : new SolidColorBrush(Color.FromArgb(0x1A, 255, 255, 255));
        _knob.Opacity = on ? 1 : 0.75;
    }
}

internal static class TextExt
{
    public static void FontFeatures(this TextBlock t) => System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
}
