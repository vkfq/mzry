using Mzry.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Mzry.UI;

/// <summary>A small snapshot of the owner window's own chrome (the page area shows as the empty frame).</summary>
public readonly record struct ChromeShot(BitmapSource Bitmap, Point OriginDip, Size SizeDip, Rect PageRectDip);

/// <summary>What sits behind an overlay: the owner's chrome (static) and its live page (streamed).</summary>
public interface IBackdropSource
{
    /// <summary>Owner client area rendered at (device scale × downscale); page area excluded.</summary>
    ChromeShot? CaptureChrome(double downscale);
    /// <summary>One frame of the active page at the given px-per-DIP, or null.</summary>
    Task<BitmapSource?> CapturePageAsync(double scale);
    /// <summary>Keeps sending small frames of the page area behind <paramref name="region"/> (owner-root DIPs) until disposed.</summary>
    IDisposable? WatchPage(double scale, Func<Rect> region, Action<BitmapSource, Rect> onFrame);
}

/// <summary>
/// Border whose Child is hosted above a live frosted-glass layer. Subclasses keep writing <c>Card.Child = ...</c>.
/// </summary>
public sealed class GlassCard : Border
{
    public readonly Grid Layers = new();
    public readonly Grid FrostClip = new() { IsHitTestVisible = false };
    public readonly Canvas FrostLayer = new();   // carries the GPU blur
    public readonly Canvas Source = new();       // owner-space content, translated under the card
    public readonly Image ChromeImage = new() { Stretch = Stretch.Fill };
    public readonly Image PageImage = new() { Stretch = Stretch.Fill };
    public readonly Border Veil = new() { IsHitTestVisible = false };
    private readonly Border _content = new();

    public GlassCard()
    {
        RenderOptions.SetBitmapScalingMode(ChromeImage, BitmapScalingMode.Linear);
        RenderOptions.SetBitmapScalingMode(PageImage, BitmapScalingMode.Linear);
        Source.Children.Add(ChromeImage);
        Source.Children.Add(PageImage);
        FrostLayer.Children.Add(Source);
        FrostClip.Children.Add(FrostLayer);
        Layers.Children.Add(FrostClip);
        Layers.Children.Add(Veil);
        Layers.Children.Add(_content);
        base.Child = Layers;
        Layers.SizeChanged += (_, _) => UpdateClip();
    }

    public new UIElement? Child { get => _content.Child; set => _content.Child = value; }

    private void UpdateClip()
    {
        double r = Math.Max(0, CornerRadius.TopLeft - BorderThickness.Left);
        var g = new RectangleGeometry(new Rect(0, 0, Layers.ActualWidth, Layers.ActualHeight), r, r);
        g.Freeze();
        FrostClip.Clip = g;
        Veil.CornerRadius = new CornerRadius(r);
    }
}

/// <summary>
/// Floating frosted-glass surface (owned, borderless, per-pixel transparent window so it can float above the
/// WebView2 HWND). The glass is drawn by mzry itself, Apple-style, and is live:
///  • the owner's chrome is snapshotted once on open (it barely changes);
///  • the page underneath is streamed through DevTools' screencast at low resolution — frames arrive only when the
///    page actually repaints (video, scrolling), so a static page costs nothing and a moving one stays fluid;
///  • the blur itself runs on the GPU (WPF BlurEffect in the visual tree), with a saturation lift and a veil whose
///    density follows how bright the content behind is, so text stays legible without the glass turning grey.
/// Windows 10 DWM acrylic is not used: it ignores window regions (square corners) and can't be rounded.
/// </summary>
public class GlassOverlay : Window
{
    public GlassCard Card { get; }
    private readonly bool _frost;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _shift = new();
    private readonly TranslateTransform _srcShift = new();
    public bool IsOpen { get; private set; }
    private bool _closing;
    private Action? _afterHide;
    protected bool CloseOnDeactivate { get; set; } = true;
    protected bool StaggerOnOpen { get; set; } = true;

    private IDisposable? _watch;
    private readonly DispatcherTimer _chromeTimer;
    private ChromeShot? _chrome;
    private WriteableBitmap? _pageBmp;
    private readonly SolidColorBrush _veilTint = new(Color.FromArgb(0x50, 0x16, 0x16, 0x1A));
    private byte _tintNow = 0x50;

    /// <summary>Raised once each time the overlay finishes hiding.</summary>
    public event Action? Hidden;

    private const byte TintMin = 0x2A, TintMax = 0x8C;
    private const double Saturation = 1.45;
    private const double BlurDip = 28;
    private static readonly double FrostScale = double.TryParse(System.Environment.GetEnvironmentVariable("MZRY_FROSTSCALE"), System.Globalization.CultureInfo.InvariantCulture, out var fs) ? fs : 0.35;
    private const double Downscale = 0.25;  // the blur hides detail anyway: sample at quarter resolution
    private static readonly SolidColorBrush Fallback = Freeze(new SolidColorBrush(Color.FromArgb(0xE6, 0x1E, 0x1E, 0x22)));

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public GlassOverlay(bool blur, double radius = 16, bool shadow = false)
    {
        _frost = blur;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = !DwmAlpha;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = (FontFamily)Application.Current.Resources["F.UI"];
        Foreground = (Brush)Application.Current.Resources["B.Text"];
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        Card = new GlassCard
        {
            CornerRadius = new CornerRadius(radius),
            Background = blur ? Fallback : (Brush)Application.Current.Resources["B.GlassFill"],
            BorderBrush = (Brush)Application.Current.Resources["B.Rim"],
            BorderThickness = new Thickness(1),
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0),
            RenderTransform = new TransformGroup { Children = { _scale, _shift } },
            Margin = new Thickness(36, 22, 36, 48),
            Effect = (Effect)Application.Current.Resources["E.Float"],
        };
        if (blur)
        {
            // Cache the blurred result: caret blinks / hover changes on the card don't re-run the blur, only new frames do.
            // The blur is rendered into a small cache (a fraction of the card's pixels) and scaled up: a blurred image
            // has no detail to lose, and the GPU blur pass touches ~8x fewer pixels per new page frame.
            Card.FrostLayer.CacheMode = new BitmapCache { SnapsToDevicePixels = false, RenderAtScale = FrostScale };
            Card.FrostLayer.Effect = new BlurEffect { Radius = BlurDip, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
            Card.Source.RenderTransform = _srcShift;
            var veil = new DrawingGroup();
            var unit = new RectangleGeometry(new Rect(0, 0, 1, 1));
            veil.Children.Add(new GeometryDrawing(_veilTint, null, unit));
            veil.Children.Add(new GeometryDrawing((Brush)Application.Current.Resources["B.GlassFill"], null, unit));
            Card.Veil.Background = new DrawingBrush(veil) { Stretch = Stretch.Fill };
        }
        if (blur)
        {
            // The shadow lives on its own plate behind the card, so new glass frames never re-render the shadow blur.
            var plate = new Border
            {
                CornerRadius = Card.CornerRadius, Margin = Card.Margin, Background = Fallback, IsHitTestVisible = false,
                RenderTransformOrigin = Card.RenderTransformOrigin, RenderTransform = Card.RenderTransform,
                Effect = Card.Effect, CacheMode = new BitmapCache(),
            };
            plate.SetBinding(OpacityProperty, new System.Windows.Data.Binding(nameof(Opacity)) { Source = Card });
            Card.Effect = null;
            Content = new Grid { Children = { plate, Card } };
        }
        else Content = Card;

        // The chrome rarely changes (a tab spinner, a title): re-snapshot it slowly; the page is the live part.
        _chromeTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(900) };
        _chromeTimer.Tick += (_, _) => RefreshChrome();
        Card.SizeChanged += (_, _) => { if (IsOpen) Align(); };
        LocationChanged += (_, _) => { if (IsOpen) Align(); };

        Deactivated += (_, _) => { if (CloseOnDeactivate && IsOpen) HideAnimated(); };
        PreviewMouseDown += (_, e) =>
        {
            if (!IsOpen || !CloseOnDeactivate) return;
            var p = e.GetPosition(Card);
            if (p.X < 0 || p.Y < 0 || p.X > Card.ActualWidth || p.Y > Card.ActualHeight) { e.Handled = true; HideAnimated(); }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && IsOpen) { e.Handled = true; HideAnimated(); return; }
            if (Owner is MainWindow mw && mw.HandleShortcut(e)) e.Handled = true;
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource src)
        {
            src.CompositionTarget.BackgroundColor = Colors.Transparent;
            if (DwmAlpha)
            {
                var m = new Margins { L = -1, R = -1, T = -1, B = -1 };
                DwmExtendFrameIntoClientArea(src.Handle, ref m);
            }
        }
    }

    // Per-pixel transparency through DWM (the client area is all "glass"), not a WPF layered window: a layered window
    // makes WPF copy the whole surface back from the GPU on every frame, which stalls animations. MZRY_LAYERED=1
    // restores the old path for comparison.
    internal static readonly bool DwmAlpha = System.Environment.GetEnvironmentVariable("MZRY_LAYERED") != "1";
    private struct Margins { public int L, R, T, B; }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref Margins m);

    private double PxPerDip => PresentationSource.FromVisual(this)?.CompositionTarget.TransformToDevice.M11 ?? 1;

    /// <summary>Card content box (inside the rim) in screen DIPs, from layout (the entrance transform is ignored).</summary>
    private Point CardOriginDip() => new(Left + Card.Margin.Left + Card.BorderThickness.Left, Top + Card.Margin.Top + Card.BorderThickness.Top);

    private void RefreshChrome()
    {
        if (!_frost || Owner is not IBackdropSource src) return;
        var shot = src.CaptureChrome(Downscale);
        if (shot is not { } s) return;
        _chrome = s;
        Card.ChromeImage.Source = s.Bitmap;
        Card.ChromeImage.Width = s.SizeDip.Width; Card.ChromeImage.Height = s.SizeDip.Height;
        Align();
    }

    /// <summary>Slides the owner-space source under the card so the glass shows exactly what is behind it.</summary>
    private void Align()
    {
        if (_chrome is not { } c) return;
        var o = CardOriginDip();
        double ox = c.OriginDip.X - o.X, oy = c.OriginDip.Y - o.Y;
        _srcShift.X = ox; _srcShift.Y = oy;
        // Only the neighbourhood of the card goes through the blur (smaller GPU surface).
        double pad = BlurDip * 2;
        var clip = new RectangleGeometry(new Rect(-ox - pad, -oy - pad, Card.ActualWidth + 2 * pad, Card.ActualHeight + 2 * pad));
        clip.Freeze();
        Card.Source.Clip = clip;
    }

    /// <summary>New page frame: saturation lift (tiny bitmap, CPU), adaptive veil from the brightness behind the card.</summary>
    /// <summary>Area of the owner (root DIPs) that the glass needs: the card plus the blur's reach.</summary>
    private Rect FrostRegion()
    {
        if (_chrome is not { } c) return Rect.Empty;
        var o = CardOriginDip();
        double pad = BlurDip * 2;
        var r = new Rect(o.X - c.OriginDip.X - pad, o.Y - c.OriginDip.Y - pad, Card.ActualWidth + 2 * pad, Card.ActualHeight + 2 * pad);
        r.Intersect(c.PageRectDip);
        return r;
    }

    private void OnPageFrame(BitmapSource frame, Rect region)
    {
        if (!IsOpen || _chrome is not { } c || region.IsEmpty) return;
        using var _span = FrameLog.Span("OnPageFrame");
        Canvas.SetLeft(Card.PageImage, region.X); Canvas.SetTop(Card.PageImage, region.Y);
        Card.PageImage.Width = region.Width; Card.PageImage.Height = region.Height;
        var src = frame.Format == PixelFormats.Bgra32 || frame.Format == PixelFormats.Pbgra32 ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
        if (w < 2 || h < 2) return;
        var px = new byte[stride * h];
        src.CopyPixels(px, stride, 0);

        // Region of the frame that is behind the card, for the brightness estimate.
        var o = CardOriginDip();
        double kx = w / region.Width, ky = h / region.Height;
        int x0 = (int)Math.Clamp((o.X - c.OriginDip.X - region.X) * kx, 0, w), y0 = (int)Math.Clamp((o.Y - c.OriginDip.Y - region.Y) * ky, 0, h);
        int x1 = (int)Math.Clamp(x0 + Card.ActualWidth * kx, 0, w), y1 = (int)Math.Clamp(y0 + Card.ActualHeight * ky, 0, h);
        double sum = 0; int n = 0;
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            bool inY = y >= y0 && y < y1;
            for (int x = 0; x < w; x++)
            {
                int i = row + x * 4;
                double b = px[i], g = px[i + 1], r = px[i + 2];
                double l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                if (inY && x >= x0 && x < x1) { sum += l; n++; }
                px[i] = (byte)Math.Clamp(l + (b - l) * Saturation, 0, 255);
                px[i + 1] = (byte)Math.Clamp(l + (g - l) * Saturation, 0, 255);
                px[i + 2] = (byte)Math.Clamp(l + (r - l) * Saturation, 0, 255);
                px[i + 3] = 255;
            }
        }
        if (_pageBmp == null || _pageBmp.PixelWidth != w || _pageBmp.PixelHeight != h)
        {
            _pageBmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            Card.PageImage.Source = _pageBmp;
        }
        _pageBmp.WritePixels(new Int32Rect(0, 0, w, h), px, stride, 0);
        if (_enterOnFrame == _enterToken) { _enterOnFrame = -1; Dispatcher.BeginInvoke(() => { if (IsOpen && Card.Opacity < 0.05) Enter(); }, DispatcherPriority.Render); }

        if (n > 0)
        {
            double luma = sum / n / 255.0;
            byte tint = (byte)Math.Round(TintMin + (TintMax - TintMin) * Math.Clamp((luma - 0.18) / 0.62, 0, 1));
            if (Math.Abs(tint - _tintNow) > 3)
            {
                _tintNow = tint;
                _veilTint.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(tint, 0x16, 0x16, 0x1A), TimeSpan.FromMilliseconds(320)) { EasingFunction = Motion.Out });
            }
        }
    }

    private int _enterToken, _enterOnFrame = -1;

    /// <summary>Positions the CARD (DIPs, its top-left) then shows with a spring scale/fade entrance.</summary>
    public void ShowAnimated(double left, double top, bool activate = true)
    {
        _closing = false;
        _afterHide = null;
        Left = left - Card.Margin.Left; Top = top - Card.Margin.Top;
        ShowActivated = activate;
        if (!IsVisible) Show();
        if (activate) { Activate(); }
        IsOpen = true;
        OnOpening();
        if (_frost && Owner is IBackdropSource src)
        {
            RefreshChrome();
            _chromeTimer.Start();
            double scale = PxPerDip * Downscale;
            _watch?.Dispose();
            _watch = src.WatchPage(scale, FrostRegion, OnPageFrame);
            if (Card.Opacity < 0.05 && _chrome is { } c0 && !c0.PageRectDip.IsEmpty && c0.PageRectDip.Width > 1)
            {
                // Wait for the first live page frame (the screencast sends one at once, ~20-40 ms) so the glass never
                // shows an empty frame, but never hold the entrance back for long.
                _enterOnFrame = ++_enterToken;
                int token = _enterOnFrame;
                Kit.Once(TimeSpan.FromMilliseconds(70), () => { if (token == _enterToken && IsOpen) Enter(); });
                return;
            }
        }
        Enter();
    }

    /// <summary>Creates the window and runs its first layout off-screen, so the first real open is instant.</summary>
    public void Warm()
    {
        if (IsVisible || IsOpen) return;
        double l = Left, t = Top;
        ShowActivated = false;
        Left = -32000; Top = -32000;
        Show();
        UpdateLayout();
        Hide();
        Left = l; Top = t;
    }

    private void Enter()
    {
        _enterToken++;
        FrameLog.Mark("Enter");
        Motion.Set(Card, OpacityProperty, Card.Opacity);
        if (Card.Opacity < 0.05 && StaggerOnOpen && Card.Child is Panel p) Motion.Stagger(p);
        if (Card.Opacity < 0.05) { Motion.Set(_scale, ScaleTransform.ScaleXProperty, 0.94); Motion.Set(_scale, ScaleTransform.ScaleYProperty, 0.94); Motion.Set(_shift, TranslateTransform.YProperty, -6); }
        Motion.To(Card, OpacityProperty, 1, 220, Motion.Out);
        Physics.To(_scale, ScaleTransform.ScaleXProperty, 1, Physics.Bouncy);
        Physics.To(_scale, ScaleTransform.ScaleYProperty, 1, Physics.Bouncy);
        Physics.To(_shift, TranslateTransform.YProperty, 0, Physics.Bouncy);
    }

    protected virtual void OnOpening() { }
    protected virtual void OnHiding() { }

    private void StopFrost()
    {
        _chromeTimer.Stop();
        _watch?.Dispose(); _watch = null;
    }

    private long _hiddenAt;
    /// <summary>True right after the panel closed; a click on its own toolbar button first deactivates the panel
    /// (closing it), and that same click must not open it again.</summary>
    public bool JustClosed => System.Environment.TickCount64 - _hiddenAt < 350;

    public void HideAnimated(Action? after = null)
    {
        if (!IsOpen) { after?.Invoke(); return; }
        _hiddenAt = System.Environment.TickCount64;
        IsOpen = false;
        _closing = true;
        _afterHide = after;
        StopFrost();
        OnHiding();
        _enterToken++;
        Motion.To(Card, OpacityProperty, 0, 160, Motion.Out, FinishHide);
        Physics.To(_scale, ScaleTransform.ScaleXProperty, 0.965, Physics.Snappy);
        Physics.To(_scale, ScaleTransform.ScaleYProperty, 0.965, Physics.Snappy);
        Physics.To(_shift, TranslateTransform.YProperty, -4, Physics.Snappy);
    }

    private void FinishHide()
    {
        if (!_closing) return;
        _closing = false;
        Hide();
        var a = _afterHide; _afterHide = null;
        Hidden?.Invoke();
        a?.Invoke();
    }

    /// <summary>Immediate hide (window closing / moving).</summary>
    public void HideNow()
    {
        if (!IsOpen && !IsVisible) return;
        bool wasOpen = IsOpen || _closing;
        IsOpen = false; _closing = false;
        StopFrost();
        Motion.Set(Card, OpacityProperty, 0);
        Hide();
        if (wasOpen) { OnHiding(); var a = _afterHide; _afterHide = null; Hidden?.Invoke(); a?.Invoke(); }
    }
}

/// <summary>Small builders so panels share exact visual language.</summary>
public static class Kit
{
    public static Brush B(string key) => (Brush)Application.Current.Resources[key];

    public static TextBlock Text(string text, double size = 13, string brush = "B.Text", FontWeight? weight = null) => new()
    {
        Text = text, FontSize = size, Foreground = B(brush), FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };

    public static TextBlock LocText(string key, double size = 13, string brush = "B.Text", FontWeight? weight = null)
    {
        var t = Text(Loc.T(key), size, brush, weight);
        t.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding($"[{key}]") { Source = Loc.I });
        return t;
    }

    public static Button IconButton(string icon, string? tipKey, Action click, double size = 28, double iconSize = 16)
    {
        var b = new Button
        {
            Style = (Style)Application.Current.Resources["S.Bare"],
            Width = size, Height = size,
            Content = Icons.Make(icon, iconSize),
        };
        _ = tipKey; // hover tooltips are intentionally off everywhere
        b.Click += (_, _) => click();
        Motion.SetTactile(b, true);
        return b;
    }

    public static Button Pill(string key, Action click)
    {
        var b = new Button { Style = (Style)Application.Current.Resources["S.Pill"], Content = LocText(key, 12) };
        b.Click += (_, _) => click();
        Motion.SetTactile(b, true);
        return b;
    }

    public static Border Hairline(Thickness margin) => new() { Height = 1, Background = B("B.Hairline"), Margin = margin };

    /// <summary>A hoverable row with luminance lift; returns the border so callers can add content.</summary>
    public static Border Row(UIElement content, Action? click, Thickness padding)
    {
        var bd = new Border { CornerRadius = new CornerRadius(10), Padding = padding, Background = Brushes.Transparent, Child = content, Cursor = Cursors.Arrow };
        var fill = new SolidColorBrush(Color.FromArgb(0, 255, 255, 255));
        bd.Background = fill;
        bd.MouseEnter += (_, _) => fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0x12, 255, 255, 255), TimeSpan.FromMilliseconds(120)));
        bd.MouseLeave += (_, _) => fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(Color.FromArgb(0, 255, 255, 255), TimeSpan.FromMilliseconds(200)));
        if (click != null)
        {
            bd.MouseLeftButtonDown += (_, e) => { e.Handled = true; Motion.Scale(bd, 0.985, 80); };
            bd.MouseLeftButtonUp += (_, e) => { e.Handled = true; Motion.Scale(bd, 1, 260, Motion.Spring); if (bd.IsMouseOver) click(); };
        }
        return bd;
    }

    public static DispatcherTimer Once(TimeSpan delay, Action a)
    {
        var t = new DispatcherTimer { Interval = delay };
        t.Tick += (_, _) => { t.Stop(); a(); };
        t.Start();
        return t;
    }
}
