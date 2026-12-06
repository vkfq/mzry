using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Mzry.Core;

/// <summary>Critically-tuned damped spring as a WPF easing function (normalized to settle by t = 1).</summary>
public sealed class SpringEase : EasingFunctionBase
{
    public double Damping { get; set; } = 0.72;
    public double Stiffness { get; set; } = 9.0;

    protected override double EaseInCore(double t)
    {
        if (t >= 1) return 1;
        double z = Damping, w = Stiffness;
        if (z >= 1) return 1 - Math.Exp(-w * t) * (1 + w * t);
        double wd = w * Math.Sqrt(1 - z * z);
        return 1 - Math.Exp(-z * w * t) * (Math.Cos(wd * t) + (z * w / wd) * Math.Sin(wd * t));
    }

    protected override Freezable CreateInstanceCore() => new SpringEase { Damping = Damping, Stiffness = Stiffness };
}

public static class Motion
{
    public static readonly IEasingFunction Spring = Freeze(new SpringEase());
    public static readonly IEasingFunction SoftSpring = Freeze(new SpringEase { Damping = 0.86, Stiffness = 8 });
    public static readonly IEasingFunction Out = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
    public static readonly IEasingFunction InOut = Freeze(new CubicEase { EasingMode = EasingMode.EaseInOut });
    public static readonly IEasingFunction ExpoOut = Freeze(new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 });

    private static IEasingFunction Freeze(EasingFunctionBase e) { e.Freeze(); return e; }

    /// <summary>Interruptible animation (snapshot-and-replace): never blocks input, always retargetable.</summary>
    public static void To(IAnimatable target, DependencyProperty dp, double to, double ms, IEasingFunction? ease = null, Action? done = null)
    {
        if (target is DependencyObject d) Physics.Stop(d, dp);
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? Out };
        if (done != null) a.Completed += (_, _) => done();
        a.Freeze();
        target.BeginAnimation(dp, a, HandoffBehavior.SnapshotAndReplace);
    }

    public static void Set(IAnimatable target, DependencyProperty dp, double value)
    {
        Physics.Stop((DependencyObject)target, dp);
        target.BeginAnimation(dp, null);
        ((DependencyObject)target).SetValue(dp, value);
    }

    public static ScaleTransform EnsureScale(UIElement el)
    {
        if (el.RenderTransform is ScaleTransform s && !s.IsFrozen) return s;
        if (el.RenderTransform is TransformGroup g)
            foreach (var t in g.Children) if (t is ScaleTransform st) return st;
        s = new ScaleTransform(1, 1);
        el.RenderTransform = s;
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        return s;
    }

    /// <summary>Uniform scale on a physics spring (velocity carries over when interrupted).</summary>
    public static void SpringScale(UIElement el, double to, SpringConfig cfg)
    {
        var s = EnsureScale(el);
        Physics.To(s, ScaleTransform.ScaleXProperty, to, cfg);
        Physics.To(s, ScaleTransform.ScaleYProperty, to, cfg);
    }

    public static void Scale(UIElement el, double to, double ms, IEasingFunction? ease = null)
    {
        var s = EnsureScale(el);
        To(s, ScaleTransform.ScaleXProperty, to, ms, ease);
        To(s, ScaleTransform.ScaleYProperty, to, ms, ease);
    }

    /// <summary>Focus-pull text change: the old text melts into blur, the new one resolves out of it (no slide, no snap).</summary>
    public static void BlurSwap(TextBlock t, string text, Action? apply = null)
    {
        if (t.Text == text) { apply?.Invoke(); return; }
        if (!t.IsVisible || t.ActualWidth < 1) { t.Text = text; apply?.Invoke(); return; }
        var fx = t.Effect as System.Windows.Media.Effects.BlurEffect ?? new System.Windows.Media.Effects.BlurEffect { Radius = 0, RenderingBias = System.Windows.Media.Effects.RenderingBias.Quality };
        t.Effect = fx;
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var outA = new DoubleAnimation(6, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease };
        outA.Completed += (_, _) =>
        {
            t.Text = text; apply?.Invoke();
            var inA = new DoubleAnimation(0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
            inA.Completed += (_, _) => { if (t.Effect == fx) t.Effect = null; };
            fx.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, inA);
            To(t, UIElement.OpacityProperty, 1, 260, ease);
        };
        fx.BeginAnimation(System.Windows.Media.Effects.BlurEffect.RadiusProperty, outA);
        To(t, UIElement.OpacityProperty, 0.15, 150, ease);
    }

    /// <summary>Line-drawing reveal (Vivus-style): every stroked path in the element draws itself in.</summary>
    public static void DrawIn(DependencyObject root, double ms, double delayMs = 0)
    {
        foreach (var p in Descendants<System.Windows.Shapes.Path>(root))
        {
            if (p.Stroke == null || p.Data == null || p.StrokeThickness <= 0) continue;
            double len = 0;
            foreach (var f in p.Data.GetFlattenedPathGeometry().Figures)
            {
                var pt = f.StartPoint;
                foreach (var seg in f.Segments)
                    if (seg is PolyLineSegment pl) foreach (var q in pl.Points) { len += (q - pt).Length; pt = q; }
                    else if (seg is LineSegment ls) { len += (ls.Point - pt).Length; pt = ls.Point; }
            }
            if (len <= 0) continue;
            double units = len / p.StrokeThickness + 1;
            p.StrokeDashArray = new DoubleCollection { units, units };
            p.StrokeDashOffset = units;
            var a = new DoubleAnimation(units, 0, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            };
            var path = p;
            a.Completed += (_, _) => { path.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null); path.StrokeDashArray = null; };
            p.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, a);
        }
    }

    /// <summary>Anime.js-style stagger: children settle in one after another (opacity + small rise).</summary>
    private static readonly BitmapCache StaggerCache = MakeCache();
    private static BitmapCache MakeCache() { var c = new BitmapCache { SnapsToDevicePixels = true }; c.Freeze(); return c; }

    public static void Stagger(Panel panel, double stepMs = 26, int max = 12)
    {
        int i = 0;
        foreach (UIElement c in panel.Children)
        {
            if (c.Visibility != Visibility.Visible) continue;
            if (i >= max) break;
            var tt = c.RenderTransform as TranslateTransform;
            if (tt == null && (c.RenderTransform == null || c.RenderTransform == Transform.Identity)) { tt = new TranslateTransform(); c.RenderTransform = tt; }
            var el = c;
            var prevCache = el.CacheMode == StaggerCache ? null : el.CacheMode;
            el.CacheMode ??= StaggerCache;
            Set(el, UIElement.OpacityProperty, 0);
            if (tt != null) Set(tt, TranslateTransform.YProperty, 7);
            var a = new DoubleAnimation(1, TimeSpan.FromMilliseconds(240)) { BeginTime = TimeSpan.FromMilliseconds(40 + i * stepMs), EasingFunction = Out };
            a.Completed += (_, _) => { el.BeginAnimation(UIElement.OpacityProperty, null); el.Opacity = 1; Kit2.After(260, () => { if (el.CacheMode == StaggerCache) el.CacheMode = prevCache; }); };
            el.BeginAnimation(UIElement.OpacityProperty, a);
            if (tt != null)
            {
                var t2 = tt;
                Kit2.After(40 + i * stepMs, () => Physics.To(t2, TranslateTransform.YProperty, 0, Physics.Gentle));
            }
            i++;
        }
    }

    public static IEnumerable<T> Descendants<T>(DependencyObject d) where T : DependencyObject
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) yield return t;
            foreach (var x in Descendants<T>(c)) yield return x;
        }
    }

    // ---- Attached "tactile" behaviour: hover micro-scale + press compression with spring rebound ----

    public static readonly DependencyProperty TactileProperty =
        DependencyProperty.RegisterAttached("Tactile", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnTactile));

    public static void SetTactile(DependencyObject d, bool v) => d.SetValue(TactileProperty, v);
    public static bool GetTactile(DependencyObject d) => (bool)d.GetValue(TactileProperty);

    private static void OnTactile(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el || e.NewValue is not true) return;
        // Physics springs: a quick press-release keeps momentum, so the rebound overshoots a touch, like a real key.
        el.MouseEnter += (_, _) => SpringScale(el, 1.04, Physics.Gentle);
        el.MouseLeave += (_, _) => SpringScale(el, 1.0, Physics.Gentle);
        el.PreviewMouseLeftButtonDown += (_, _) => SpringScale(el, 0.9, Physics.Snappy);
        el.PreviewMouseLeftButtonUp += (_, _) => SpringScale(el, el.IsMouseOver ? 1.04 : 1.0, Physics.Bouncy);
    }
}

internal static class Kit2
{
    public static void After(double ms, Action a)
    {
        if (ms <= 0) { a(); return; }
        var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); a(); };
        t.Start();
    }
}

/// <summary>Minimal ICommand for button bindings in code-behind.</summary>
public sealed class RelayCommand(Action<object?> run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? p) => true;
    public void Execute(object? p) => run(p);
}
