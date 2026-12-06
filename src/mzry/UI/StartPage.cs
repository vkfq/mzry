using Mzry.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Mzry.UI;

/// <summary>
/// What the window shows with no tabs: a slow, soft aurora; a live clock on a frosted-glass card; a glass search
/// box under it. Pure WPF (no page behind it), so the glass is real backdrop blur of the aurora.
/// The aurora drifts at a low frame rate and everything stops while the page is hidden.
/// </summary>
public sealed class StartPage : Grid
{
    // Choices exposed to Settings (index-stable: they are persisted by index).
    public static readonly (string name, FontFamily family, FontWeight weight)[] Fonts =
    {
        ("Clean", new FontFamily("Segoe UI Variable Display Light, Segoe UI Light, Segoe UI"), FontWeights.Light),
        ("Bold", new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeights.SemiBold),
        ("Narrow", new FontFamily("Bahnschrift, Segoe UI"), FontWeights.Normal),
        ("Serif", new FontFamily("Georgia"), FontWeights.Normal),
        ("Mono", new FontFamily("Cascadia Mono, Consolas"), FontWeights.Normal),
    };
    public static readonly Color[] Colors =
    {
        Color.FromRgb(0xF4, 0xF5, 0xF7), Color.FromRgb(0xA9, 0xB1, 0xF5), Color.FromRgb(0xFF, 0xD6, 0xA5),
        Color.FromRgb(0xA8, 0xF0, 0xD1), Color.FromRgb(0xF5, 0xA8, 0xD4),
    };
    public static readonly double[] Sizes = { 64, 92, 124, 156 };

    public event Action<string>? Submitted;

    private readonly Canvas _aurora = new() { IsHitTestVisible = false, ClipToBounds = true };
    // Everything the glass refracts: wallpaper (+ a light scrim for legibility) and/or the aurora.
    private readonly Grid _backdrop = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Image _wall = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _wallScrim = new() { Background = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)) };
    private readonly List<Border> _veils = new();
    private string? _wallLoaded;
    private readonly List<(Ellipse e, TranslateTransform t)> _blobs = new();
    private readonly Storyboard _drift = new();
    private readonly TextBlock _hhmm = new(), _sec = new(), _ampm = new(), _date = new();
    private readonly StackPanel _timeRow = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBox _input;
    private readonly TextBlock _placeholder;
    private readonly DispatcherTimer _tick = new(DispatcherPriority.Render);
    private readonly Border _clockCard, _searchCard;
    private readonly StackPanel _clockText = new();

    public StartPage()
    {
        ClipToBounds = true;
        // Follow the page frame's rounded corners (a wallpaper would otherwise poke out square).
        SizeChanged += (_, _) => { var g = new RectangleGeometry(new Rect(RenderSize), 12, 12); g.Freeze(); Clip = g; };
        BuildAurora();
        RenderOptions.SetBitmapScalingMode(_wall, BitmapScalingMode.HighQuality);
        _backdrop.Background = Kit.B("B.Base");
        _backdrop.Children.Add(_wall);
        _backdrop.Children.Add(_wallScrim);
        _backdrop.Children.Add(_aurora);
        Children.Add(_backdrop);

        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -40, 0, 0) };

        // --- clock card
        foreach (var t in new[] { _hhmm, _sec, _ampm }) { t.VerticalAlignment = VerticalAlignment.Bottom; _timeRow.Children.Add(t); }
        _sec.Opacity = 0.42;
        _ampm.Opacity = 0.55;
        _date.HorizontalAlignment = HorizontalAlignment.Center;
        _date.Foreground = Kit.B("B.Text2");
        _date.FontSize = 15;
        _date.Margin = new Thickness(0, 2, 0, 0);
        var clock = _clockText;
        clock.Children.Add(_timeRow); clock.Children.Add(_date);
        _clockCard = Glass(clock, 30, new Thickness(44, 14, 44, 22));
        _clockCard.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(_clockCard);

        // --- search box
        var bar = new Grid { Width = 540, Height = 52 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = Icons.Make(Icons.Search, 18, Kit.B("B.Text2"));
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(20, 0, 12, 0);
        bar.Children.Add(icon);
        _placeholder = Kit.LocText("search.hint", 15.5, "B.Text3");
        _placeholder.IsHitTestVisible = false;
        _input = new TextBox { Style = (Style)Application.Current.Resources["S.Input"], FontSize = 15.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-2, 0, 18, 0) };
        Grid.SetColumn(_placeholder, 1); Grid.SetColumn(_input, 1);
        bar.Children.Add(_placeholder); bar.Children.Add(_input);
        _searchCard = Glass(bar, 26, new Thickness(0));
        _searchCard.Margin = new Thickness(0, 26, 0, 0);
        _searchCard.Cursor = Cursors.IBeam;
        _searchCard.MouseLeftButtonDown += (_, e) => { _input.Focus(); e.Handled = true; };
        center.Children.Add(_searchCard);
        Children.Add(center);

        _input.TextChanged += (_, _) => Motion.To(_placeholder, OpacityProperty, _input.Text.Length == 0 ? 1 : 0, _input.Text.Length == 0 ? 160 : 70);
        _input.GotKeyboardFocus += (_, _) => FocusRing(true);
        _input.LostKeyboardFocus += (_, _) => FocusRing(false);
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _input.Text.Trim().Length > 0)
            {
                e.Handled = true;
                var url = UrlHelper.Resolve(_input.Text);
                if (!string.IsNullOrEmpty(url)) { Submitted?.Invoke(url); _input.Text = ""; }
            }
            else if (e.Key == Key.Escape) { _input.Text = ""; e.Handled = true; }
        };

        _tick.Tick += (_, _) => UpdateTime(animate: true);
        Settings.ClockChanged += () => { ApplyStyle(); ApplyBackground(); ApplyClockCard(animate: true); UpdateTime(animate: false); };
        Loc.I.LanguageChanged += () => UpdateTime(animate: false);
        IsVisibleChanged += (_, _) => { if (IsVisible) Start(); else Stop(); };
        ApplyStyle();
        ApplyClockCard(animate: false);
    }

    // ------------------------------------------------------------------ glass

    /// <summary>A frosted card: the aurora behind it, blurred on the GPU through a live VisualBrush, plus veil, sheen and rim.</summary>
    private Border Glass(UIElement content, double radius, Thickness padding)
    {
        const double pad = 60;
        var brush = new VisualBrush(_backdrop) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
        var frost = new Rectangle { Fill = brush, Margin = new Thickness(-pad), IsHitTestVisible = false, Effect = new BlurEffect { Radius = 34, RenderingBias = RenderingBias.Performance } };
        var frostHost = new Grid { IsHitTestVisible = false, Children = { frost } };
        var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(0x14, 255, 255, 255)), IsHitTestVisible = false };
        _veils.Add(veil);
        var sheen = new Border { Background = Kit.B("B.GlassFill"), IsHitTestVisible = false };
        var body = new Border { Padding = padding, Child = content, Margin = new Thickness(1) };
        // Glass = plate (tint, rim, shadow) + clipped frost layers. Both can fade away, leaving just the content.
        var surface = new Grid { IsHitTestVisible = false, Children = { frostHost, veil, sheen } };
        var plate = new Border
        {
            CornerRadius = new CornerRadius(radius), BorderBrush = Kit.B("B.Rim"), BorderThickness = new Thickness(1), IsHitTestVisible = false,
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0x10, 0x11, 0x16)),
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Direction = 270, Opacity = 0.45, Color = System.Windows.Media.Colors.Black, RenderingBias = RenderingBias.Performance },
        };
        var layers = new Grid { Children = { plate, surface, body } };
        var card = new Border { Child = layers, Background = Brushes.Transparent, Tag = (plate, surface) };
        Size lastSize = default; Rect lastBox = default;
        void Sync()
        {
            if (layers.ActualWidth < 1 || _backdrop.ActualWidth < 1 || !IsVisible) return;
            var size = new Size(layers.ActualWidth, layers.ActualHeight);
            if (size != lastSize)
            {
                lastSize = size;
                double r = Math.Max(0, radius - 1);
                var clip = new RectangleGeometry(new Rect(size), r, r);
                clip.Freeze();
                surface.Clip = clip;
            }
            // Layout position only (ignores the card's own entrance transform, like real glass staying put).
            var p = layers.TransformToAncestor(this).Transform(new Point(0, 0));
            var box = new Rect(p.X - pad, p.Y - pad, size.Width + 2 * pad, size.Height + 2 * pad);
            if (box != lastBox) { lastBox = box; brush.Viewbox = box; }
        }
        layers.SizeChanged += (_, _) => Sync();
        LayoutUpdated += (_, _) => Sync();
        return card;
    }

    private void FocusRing(bool on)
    {
        _searchCard.BorderBrush = on ? new LinearGradientBrush(Color.FromArgb(0xB0, 0xA9, 0xB1, 0xF5), Color.FromArgb(0x40, 0x5E, 0x6A, 0xD2), 90) : Kit.B("B.Rim");
        Motion.SpringScale(_searchCard, on ? 1.015 : 1, Physics.Gentle);
    }

    // ------------------------------------------------------------------ aurora

    private void BuildAurora()
    {
        var spec = new (Color c, double size, double x, double y, double dx, double dy, double secs)[]
        {
            (Color.FromArgb(0x8C, 0x5E, 0x6A, 0xD2), 760, 0.18, 0.20, 140, 90, 23),
            (Color.FromArgb(0x66, 0x8B, 0x5C, 0xF6), 640, 0.72, 0.30, -160, 110, 29),
            (Color.FromArgb(0x4D, 0x14, 0xB8, 0xA6), 560, 0.55, 0.85, 120, -120, 31),
            (Color.FromArgb(0x40, 0xF0, 0x6B, 0xA8), 480, 0.10, 0.80, 150, -60, 37),
        };
        foreach (var (c, size, x, y, dx, dy, secs) in spec)
        {
            var e = new Ellipse
            {
                Width = size, Height = size * 0.78,
                Fill = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B)) { GradientStops = { new GradientStop(c, 0), new GradientStop(Color.FromArgb((byte)(c.A / 3), c.R, c.G, c.B), 0.55), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) } },
                Tag = (x, y),
            };
            var t = new TranslateTransform();
            e.RenderTransform = t;
            _aurora.Children.Add(e);
            _blobs.Add((e, t));
            AddDrift(t, TranslateTransform.XProperty, dx, secs);
            AddDrift(t, TranslateTransform.YProperty, dy, secs * 1.3);
        }
        _aurora.SizeChanged += (_, _) => PlaceBlobs();
        // Slow ambient motion doesn't need 60 fps: 24 fps keeps it smooth and cheap.
        Timeline.SetDesiredFrameRate(_drift, 24);
    }

    private void AddDrift(TranslateTransform t, DependencyProperty dp, double by, double secs)
    {
        var a = new DoubleAnimation(-by / 2, by / 2, TimeSpan.FromSeconds(secs))
        { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(a, t);
        Storyboard.SetTargetProperty(a, new PropertyPath(dp));
        _drift.Children.Add(a);
    }

    private void PlaceBlobs()
    {
        foreach (var (e, _) in _blobs)
        {
            var (x, y) = ((double, double))e.Tag;
            Canvas.SetLeft(e, _aurora.ActualWidth * x - e.Width / 2);
            Canvas.SetTop(e, _aurora.ActualHeight * y - e.Height / 2);
        }
    }

    // ------------------------------------------------------------------ clock

    private void ApplyStyle()
    {
        var f = Fonts[Math.Clamp(Settings.ClockFont, 0, Fonts.Length - 1)];
        var size = Sizes[Math.Clamp(Settings.ClockSize, 0, Sizes.Length - 1)];
        var brush = new SolidColorBrush(Colors[Math.Clamp(Settings.ClockColor, 0, Colors.Length - 1)]);
        brush.Freeze();
        foreach (var t in new[] { _hhmm, _sec, _ampm })
        {
            t.FontFamily = f.family; t.FontWeight = f.weight; t.Foreground = brush;
            TextOptions.SetTextFormattingMode(t, TextFormattingMode.Ideal);
        }
        _hhmm.FontSize = size;
        _date.Margin = new Thickness(0, Math.Max(2, size * 0.08), 0, 0);
        _sec.FontSize = size * 0.42; _sec.Margin = new Thickness(size * 0.06, 0, 0, size * 0.16);
        _ampm.FontSize = size * 0.26; _ampm.Margin = new Thickness(size * 0.08, 0, 0, size * 0.2);
        System.Windows.Documents.Typography.SetNumeralAlignment(_hhmm, FontNumeralAlignment.Tabular);
        System.Windows.Documents.Typography.SetNumeralAlignment(_sec, FontNumeralAlignment.Tabular);
        _sec.Visibility = Settings.ClockSeconds ? Visibility.Visible : Visibility.Collapsed;
        _ampm.Visibility = Settings.Clock24h ? Visibility.Collapsed : Visibility.Visible;
        _date.Visibility = Settings.ClockDate ? Visibility.Visible : Visibility.Collapsed;
        _date.FontFamily = (FontFamily)Application.Current.Resources["F.UI"];
        if (IsVisible) Schedule();
    }

    private void UpdateTime(bool animate)
    {
        var now = DateTime.Now;
        var c = Loc.I.Culture;
        string hm = now.ToString(Settings.Clock24h ? "HH:mm" : "h:mm", c);
        string ss = now.ToString(":ss", c);
        string ap = now.ToString("tt", System.Globalization.CultureInfo.GetCultureInfo("en-US"));
        string date = now.ToString(Loc.I.Language == Loc.En ? "dddd, MMMM d" : "dddd, d 'de' MMMM", c);
        if (date.Length > 0) date = char.ToUpper(date[0], c) + date[1..];
        Set(_hhmm, hm, animate); Set(_sec, ss, animate); Set(_ampm, ap, animate); Set(_date, date, animate);
        Schedule();
    }

    private static void Set(TextBlock t, string v, bool animate)
    {
        if (t.Text == v) return;
        if (animate && t.IsVisible) Motion.BlurSwap(t, v); else t.Text = v;
    }

    /// <summary>Wakes exactly at the next second (or minute) boundary: no drift, no wasted ticks.</summary>
    private void Schedule()
    {
        if (!IsVisible) return;
        var now = DateTime.Now;
        double ms = Settings.ClockSeconds ? 1000 - now.Millisecond : (60 - now.Second) * 1000 - now.Millisecond;
        _tick.Stop();
        _tick.Interval = TimeSpan.FromMilliseconds(Math.Max(20, ms + 15));
        _tick.Start();
    }

    // ------------------------------------------------------------------ lifecycle

    private void Start()
    {
        UpdateTime(animate: false);
        ApplyBackground();
        foreach (var (el, delay) in new (FrameworkElement, double)[] { (_clockCard, 0), (_searchCard, 70) })
        {
            el.Opacity = 0;
            var tt = new TranslateTransform(0, 14);
            el.RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), tt } };
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            var a = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = Motion.Out };
            el.BeginAnimation(OpacityProperty, a);
            Kit2.After(delay, () => Physics.To(tt, TranslateTransform.YProperty, 0, Physics.Gentle));
        }
    }

    private void Stop()
    {
        _tick.Stop();
        _drift.Stop(this);
    }

    /// <summary>Aurora / wallpaper / plain, applied live. The aurora only animates while it is the chosen background.</summary>
    private void ApplyBackground()
    {
        int mode = Settings.StartBackground;
        var path = Settings.Wallpaper;
        bool image = mode == 1 && !string.IsNullOrEmpty(path) && System.IO.File.Exists(path);
        if (image && _wallLoaded != path)
        {
            try
            {
                var bi = new System.Windows.Media.Imaging.BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(path!);
                bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; // file isn't kept open
                bi.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;
                bi.DecodePixelWidth = (int)Math.Min(3840, SystemParameters.PrimaryScreenWidth * 1.5); // enough for the screen, not the 50 MP original
                bi.EndInit();
                bi.Freeze();
                _wall.Source = bi;
                _wallLoaded = path;
            }
            catch { image = false; }
        }
        bool aurora = mode == 0;
        _wall.Visibility = _wallScrim.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
        if (!image) { _wall.Source = null; _wallLoaded = null; }
        _aurora.Visibility = aurora ? Visibility.Visible : Visibility.Collapsed;
        // Over a photo the glass needs a darker veil so white digits stay readable on bright areas.
        var veil = image ? Color.FromArgb(0x4A, 0x12, 0x13, 0x18) : Color.FromArgb(0x14, 255, 255, 255);
        foreach (var v in _veils) v.Background = new SolidColorBrush(veil);
        if (aurora && IsVisible) _drift.Begin(this, true); else _drift.Stop(this);
    }

    /// <summary>The clock's glass card can be switched off: the glass fades out and the digits float on the background.</summary>
    private void ApplyClockCard(bool animate)
    {
        bool on = Settings.ClockCard;
        if (_clockCard.Tag is not (Border plate, Grid surface)) return;
        foreach (var el in new UIElement[] { plate, surface })
            if (animate) Motion.To(el, OpacityProperty, on ? 1 : 0, 320, Motion.InOut); else Motion.Set(el, OpacityProperty, on ? 1 : 0);
        // Without the card, a soft shadow under the digits keeps them readable on bright wallpapers.
        _clockText.Effect = on ? null : new DropShadowEffect { BlurRadius = 24, ShadowDepth = 2, Direction = 270, Opacity = 0.55, Color = System.Windows.Media.Colors.Black, RenderingBias = RenderingBias.Performance };
    }

    public void FocusSearch()
    {
        _input.Focus();
        Keyboard.Focus(_input);
        Motion.SpringScale(_searchCard, 1.03, Physics.Bouncy);
        Kit2.After(140, () => Motion.SpringScale(_searchCard, _input.IsKeyboardFocused ? 1.015 : 1, Physics.Gentle));
    }
}
