using Mzry.Browser;
using Mzry.Core;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Mzry.UI;

/// <summary>Visual for one tab: favicon (or fallback / loading arc), title, hover-revealed close.</summary>
internal sealed class TabView : Border
{
    public BrowserTab Tab { get; }
    public readonly Grid Root = new();
    private readonly Image _favicon = new() { Width = 16, Height = 16 };
    private readonly Path _fallback = Icons.Make(Icons.Globe, 16, null, 1.3);
    private readonly Path _spinner;
    private readonly TextBlock _title;
    public readonly Button CloseButton;
    private readonly SolidColorBrush _fill = new(Color.FromArgb(0, 0x13, 0x14, 0x17));
    private readonly SolidColorBrush _stroke = new(Color.FromArgb(0, 255, 255, 255));
    private bool _active;
    public bool Closing;
    public double Slot; // target x
    private readonly Storyboard _spin;
    private readonly Grid _iconHost = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };

    public TabView(BrowserTab tab, Action<TabView> close)
    {
        Tab = tab;
        Height = 30;
        CornerRadius = new CornerRadius(9);
        Background = _fill;
        BorderBrush = _stroke;
        BorderThickness = new Thickness(1);
        Padding = new Thickness(9, 0, 4, 0);
        ClipToBounds = true;
        SnapsToDevicePixels = true;

        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Root.ColumnDefinitions.Add(new ColumnDefinition());
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconHost = _iconHost;
        RenderOptions.SetBitmapScalingMode(_favicon, BitmapScalingMode.HighQuality);
        _spinner = new Path
        {
            Data = Geometry.Parse("M8,2 A6,6 0 0 1 14,8"),
            Stroke = Kit.B("B.Text"), StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 16, Height = 16, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(), Visibility = Visibility.Collapsed,
        };
        iconHost.Children.Add(_fallback);
        iconHost.Children.Add(_favicon);
        iconHost.Children.Add(_spinner);
        Root.Children.Add(iconHost);

        _title = new TextBlock
        {
            FontSize = 12.5, Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.None, Foreground = Kit.B("B.Text2"),
            OpacityMask = new LinearGradientBrush(new GradientStopCollection { new(Colors.Black, 0), new(Colors.Black, 0.86), new(Colors.Transparent, 1) }, 0),
        };
        _title.SetBinding(TextBlock.TextProperty, new Binding(nameof(BrowserTab.DisplayTitle)) { Source = tab });
        Grid.SetColumn(_title, 1);
        Root.Children.Add(_title);

        CloseButton = Kit.IconButton(Icons.Close, "tab.close", () => close(this), 20, 12);
        CloseButton.Opacity = 0;
        CloseButton.VerticalAlignment = VerticalAlignment.Center;
        ((Path)CloseButton.Content).StrokeThickness = 1.5 * 16 / 12.0;
        Grid.SetColumn(CloseButton, 2);
        Root.Children.Add(CloseButton);
        Child = Root;

        var rot = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(800)) { RepeatBehavior = RepeatBehavior.Forever };
        Storyboard.SetTarget(rot, _spinner);
        Storyboard.SetTargetProperty(rot, new PropertyPath("RenderTransform.Angle"));
        _spin = new Storyboard { Children = { rot } };

        tab.PropertyChanged += OnTabChanged;
        SyncIcon();

        MouseEnter += (_, _) => SyncVisual();
        MouseLeave += (_, _) => SyncVisual();
    }

    public void Detach() { Tab.PropertyChanged -= OnTabChanged; _spin.Stop(); }

    private void OnTabChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BrowserTab.Favicon) or nameof(BrowserTab.IsLoading)) SyncIcon();
    }

    private bool _hadFavicon;
    private void SyncIcon()
    {
        if (Tab.Favicon != null && !_hadFavicon && IsLoaded)
        {
            // Favicon arrives: small spring pop instead of a hard swap.
            var sc = Motion.EnsureScale(_iconHost);
            Motion.Set(sc, ScaleTransform.ScaleXProperty, 0.55); Motion.Set(sc, ScaleTransform.ScaleYProperty, 0.55);
            Motion.SpringScale(_iconHost, 1, Physics.Bouncy);
        }
        _hadFavicon = Tab.Favicon != null;
        _favicon.Source = Tab.Favicon;
        bool loading = Tab.IsLoading;
        _spinner.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        _favicon.Visibility = !loading && Tab.Favicon != null ? Visibility.Visible : Visibility.Collapsed;
        _fallback.Visibility = !loading && Tab.Favicon == null ? Visibility.Visible : Visibility.Collapsed;
        // The spinner only animates while a page is actually loading — no idle animation loops.
        if (loading) _spin.Begin(this, true); else _spin.Stop(this);
    }

    private bool _lifted;
    /// <summary>While dragged: always the solid active fill plus a soft shadow, so it floats above its neighbours.</summary>
    public void Lift(bool on)
    {
        _lifted = on;
        Effect = on ? new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Direction = 270, Opacity = 0.55, Color = Colors.Black } : null;
        SyncVisual();
    }

    public bool Active { get => _active; set { _active = value; SyncVisual(); } }
    private bool _compact;

    public void SyncVisual()
    {
        bool hover = IsMouseOver;
        // Opaque fills (pre-blended over the window canvas) so a tab dragged over its neighbours hides them instead of showing through.
        var fill = _active || _lifted ? Color.FromRgb(0x20, 0x21, 0x24) : hover ? Color.FromRgb(0x13, 0x14, 0x17) : Color.FromArgb(0, 0x13, 0x14, 0x17);
        var stroke = _active ? Color.FromArgb(0x1E, 255, 255, 255) : Color.FromArgb(0, 255, 255, 255);
        _fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(fill, TimeSpan.FromMilliseconds(hover ? 120 : 200)));
        _stroke.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(stroke, TimeSpan.FromMilliseconds(180)));
        _title.Foreground = Kit.B(_active ? "B.Text" : "B.Text2");
        // Wide tabs: close shows on hover and on the active tab. Compact tabs: close swaps in over the icon on hover.
        bool showClose = _compact ? hover : (hover || _active);
        Motion.To(CloseButton, OpacityProperty, showClose ? 1 : 0, showClose ? 140 : 180);
        CloseButton.IsHitTestVisible = showClose;
        Motion.To(_iconHost, OpacityProperty, _compact && hover ? 0 : 1, 140);
    }

    public void ApplyCompact(double width)
    {
        bool compact = width < 56;
        if (compact == _compact) return;
        _compact = compact;
        _title.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Padding = compact ? new Thickness(0) : new Thickness(9, 0, 4, 0);
        Root.ColumnDefinitions[0].Width = compact ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Root.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(CloseButton, compact ? 0 : 2);
        CloseButton.HorizontalAlignment = HorizontalAlignment.Center;
        _iconHost.HorizontalAlignment = HorizontalAlignment.Center;
        SyncVisual();
    }
}
/// <summary>
/// Horizontal tab strip with spring-animated layout. Tabs reflow fluidly on open/close/resize, shrink to a
/// compact width, and reorder by drag with animated sibling displacement. Model changes are applied instantly
/// (animations are purely visual), so rapid Ctrl+W never waits on an animation.
/// </summary>
public sealed class TabStrip : Canvas
{
    private readonly List<TabView> _views = new();       // live tabs, in order
    private readonly List<TabView> _leaving = new();      // closing tabs still animating out
    private const double Gap = 4, MaxW = 232, MinW = 36, Compact = 56;
    private double _frozenW = -1;
    private double _scroll;

    private TabView? _drag;
    private Point _dragStart;
    private double _dragOrigin;
    private bool _dragging;
    private double _dragVel, _lastMoveX;
    private long _lastMoveT;

    public event Action<BrowserTab>? Activated;
    public event Action<BrowserTab, bool>? CloseRequested; // (tab, viaMouse)
    public event Action<BrowserTab, int>? Moved;
    /// <summary>Raised on mouse-up after a tab press, so the host can move focus into the page without breaking drag capture.</summary>
    public event Action<BrowserTab>? Released;

    public TabStrip()
    {
        ClipToBounds = true;
        Background = null; // empty area falls through to the window caption (drag/double-click to maximize)
        SizeChanged += (_, _) => Layout(animate: false);
        MouseLeave += (_, _) => { if (_frozenW >= 0) { _frozenW = -1; Layout(true); } };
    }

    public double ContentWidth { get; private set; }

    // The "+" button rides right after the last tab (Chrome/Safari style) and springs along as tabs open/close.
    private FrameworkElement? _trailing;
    private const double TrailGap = 6;
    private double TrailW => _trailing == null ? 0 : _trailing.Width + TrailGap;

    public void SetTrailing(FrameworkElement el)
    {
        _trailing = el;
        Children.Add(el);
        WindowChromeHit(el);
        Layout(animate: false);
    }

    public void Add(BrowserTab tab, int index)
    {
        var v = new TabView(tab, tv => { _frozenW = SlotWidth(); CloseRequested?.Invoke(tv.Tab, true); });
        v.MouseLeftButtonDown += OnTabDown;
        v.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; _frozenW = SlotWidth(); CloseRequested?.Invoke(v.Tab, true); } };
        v.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) e.Handled = true; };
        WindowChromeHit(v);
        index = Math.Clamp(index, 0, _views.Count);
        _views.Insert(index, v);
        Children.Add(v);
        double w = SlotWidth();
        SetLeft(v, index * (w + Gap) - _scroll);
        v.Width = 0;
        v.Opacity = 0;
        Layout(animate: true);
        Motion.To(v, OpacityProperty, 1, 200);
    }

    private static void WindowChromeHit(UIElement el) => System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(el, true);

    public void Remove(BrowserTab tab)
    {
        var v = _views.FirstOrDefault(x => x.Tab == tab);
        if (v == null) return;
        _views.Remove(v);
        v.Closing = true;
        v.IsHitTestVisible = false;
        v.Detach();
        _leaving.Add(v);
        Motion.To(v, OpacityProperty, 0, 140, Motion.Out);
        Motion.To(v, WidthProperty, 0, 200, Motion.Out, () => { Children.Remove(v); _leaving.Remove(v); });
        if (_drag == v) EndDrag(false);
        Layout(animate: true);
    }

    public void SetActive(BrowserTab? tab)
    {
        foreach (var v in _views) v.Active = v.Tab == tab;
        EnsureVisible(tab);
    }

    private double SlotWidth()
    {
        if (_frozenW >= 0) return _frozenW;
        int n = Math.Max(1, _views.Count);
        double avail = Math.Max(0, ActualWidth - TrailW);
        return Math.Clamp((avail - Gap * (n - 1)) / n, MinW, MaxW);
    }

    private void Layout(bool animate)
    {
        double w = SlotWidth();
        ContentWidth = _views.Count * (w + Gap) - Gap;
        double viewW = Math.Max(0, ActualWidth - TrailW);
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, ContentWidth - viewW));
        if (_trailing != null)
        {
            double tx = Math.Min(Math.Max(0, ContentWidth) - _scroll, viewW) + TrailGap;
            if (_views.Count == 0) tx = 0;
            SetTop(_trailing, Math.Max(0, (ActualHeight - _trailing.Height) / 2));
            if (animate) Physics.To(_trailing, LeftProperty, tx, Physics.Gentle);
            else Motion.Set(_trailing, LeftProperty, tx);
        }
        for (int i = 0; i < _views.Count; i++)
        {
            var v = _views[i];
            v.Slot = i * (w + Gap) - _scroll;
            SetTop(v, Math.Max(0, (ActualHeight - v.Height) / 2));
            v.ApplyCompact(w);
            if (v == _drag && _dragging) { v.Width = w; continue; }
            if (animate)
            {
                Physics.To(v, LeftProperty, v.Slot, Physics.Gentle);
                Physics.To(v, WidthProperty, w, Physics.Smooth);
            }
            else
            {
                Motion.Set(v, LeftProperty, v.Slot);
                Motion.Set(v, WidthProperty, w);
            }
            v.SyncVisual();
        }
    }

    private void EnsureVisible(BrowserTab? tab)
    {
        var i = _views.FindIndex(v => v.Tab == tab);
        if (i < 0) return;
        double w = SlotWidth();
        double x = i * (w + Gap);
        if (x < _scroll) _scroll = x;
        else if (x + w > _scroll + ActualWidth - TrailW) _scroll = x + w - (ActualWidth - TrailW);
        Layout(animate: true);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (ContentWidth <= ActualWidth - TrailW) return;
        _scroll -= e.Delta / 2.0;
        Layout(animate: true);
        e.Handled = true;
    }

    // ------------------------------------------------------------ drag reorder

    private void OnTabDown(object sender, MouseButtonEventArgs e)
    {
        var v = (TabView)sender;
        if (e.OriginalSource is DependencyObject d && IsInside(d, v.CloseButton)) return;
        Activated?.Invoke(v.Tab);
        _drag = v;
        _dragStart = e.GetPosition(this);
        _dragOrigin = GetLeft(v);
        _dragging = false;
        CaptureMouse();
        e.Handled = true;
    }

    private static bool IsInside(DependencyObject d, DependencyObject container)
    {
        for (var p = d; p != null; p = VisualTreeHelper.GetParent(p)) if (p == container) return true;
        return false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        double dx = p.X - _dragStart.X;
        if (!_dragging && Math.Abs(dx) < 5) return;
        if (!_dragging)
        {
            _dragging = true;
            Panel.SetZIndex(_drag, 10);
            _drag.Lift(true);
            _lastMoveX = GetLeft(_drag); _lastMoveT = Environment.TickCount64; _dragVel = 0;
            Motion.SpringScale(_drag, 1.03, Physics.Bouncy);
        }
        double w = SlotWidth();
        double x = Math.Clamp(_dragOrigin + dx, -_scroll - 8, Math.Max(0, ContentWidth - w) - _scroll + 8);
        // Track the pointer's speed so a released tab is "thrown" into its slot instead of just easing there.
        var t = Environment.TickCount64;
        double dtm = Math.Max(1, t - _lastMoveT);
        double inst = (x - _lastMoveX) / (dtm / 1000.0);
        _dragVel = _dragVel * 0.6 + inst * 0.4;
        _lastMoveX = x; _lastMoveT = t;
        Motion.Set(_drag, LeftProperty, x);

        int from = _views.IndexOf(_drag);
        int to = Math.Clamp((int)Math.Round((x + _scroll) / (w + Gap)), 0, _views.Count - 1);
        if (to != from)
        {
            _views.RemoveAt(from);
            _views.Insert(to, _drag);
            Layout(animate: true);
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag != null) EndDrag(true);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag != null) EndDrag(true);
    }

    private void EndDrag(bool commit)
    {
        var v = _drag;
        bool wasDragging = _dragging;
        _drag = null;
        _dragging = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (v == null) return;
        Panel.SetZIndex(v, 0);
        v.Lift(false);
        Motion.SpringScale(v, 1, Physics.Bouncy);
        if (wasDragging) Physics.To(v, LeftProperty, GetLeft(v), Physics.Gentle, velocity: Math.Clamp(_dragVel, -4000, 4000));
        if (!v.Closing) Released?.Invoke(v.Tab);
        if (wasDragging)
        {
            Layout(animate: true);
            if (commit && !v.Closing) Moved?.Invoke(v.Tab, _views.IndexOf(v));
        }
    }
}
