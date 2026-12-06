using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Mzry.Core;

/// <summary>Spring parameters (react-spring / Motion style): stiffness, damping, mass.</summary>
public readonly record struct SpringConfig(double Stiffness, double Damping, double Mass = 1)
{
    /// <summary>A spring that "takes" about this long to settle, with this bounce (0 = none, 0.3 = lively).</summary>
    public static SpringConfig FromFeel(double settleMs, double bounce)
    {
        double zeta = Math.Clamp(1 - bounce, 0.05, 1);
        double omega = 4.6 / (zeta * settleMs / 1000.0); // ~1% band
        return new SpringConfig(omega * omega, 2 * zeta * omega);
    }
}

/// <summary>
/// Physics springs driven by the WPF render loop. Unlike time-based easing, a spring keeps its velocity when
/// it is retargeted mid-flight (a tab that is still sliding left keeps that momentum when it is told to go
/// right), and can start from a thrown velocity (drag release). The ticker runs only while something moves.
/// </summary>
public static class Physics
{
    public static readonly SpringConfig Smooth = SpringConfig.FromFeel(420, 0.0);   // layout: no overshoot
    public static readonly SpringConfig Gentle = SpringConfig.FromFeel(520, 0.12);  // soft settle
    public static readonly SpringConfig Bouncy = SpringConfig.FromFeel(560, 0.28);  // pops, entrances
    public static readonly SpringConfig Snappy = SpringConfig.FromFeel(220, 0.0);   // exits, presses

    private sealed class State
    {
        public required DependencyObject Target;
        public required DependencyProperty Prop;
        public double X, V, To;
        public SpringConfig Cfg;
        public Action? Done;
    }

    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, State>> _map = new();
    private static readonly List<State> _active = new();
    private static TimeSpan _last;
    private static bool _ticking;

    /// <summary>Spring the property to a target. Keeps current velocity if it is already moving.</summary>
    public static void To(DependencyObject target, DependencyProperty dp, double to, SpringConfig cfg, Action? done = null, double? velocity = null)
    {
        var dict = _map.GetOrCreateValue(target);
        if (!dict.TryGetValue(dp, out var st) || !_active.Contains(st))
        {
            double current = (double)target.GetValue(dp);
            if (double.IsNaN(current)) current = to;
            if (target is IAnimatable an) an.BeginAnimation(dp, null); // release any time-based animation, keep its current value
            target.SetValue(dp, current);
            st = new State { Target = target, Prop = dp, X = current };
            dict[dp] = st;
            _active.Add(st);
        }
        st.To = to;
        st.Cfg = cfg;
        if (velocity is { } v) st.V = v;
        st.Done = done;
        if (!_ticking) { _ticking = true; _last = TimeSpan.Zero; CompositionTarget.Rendering += Tick; }
    }

    /// <summary>Stops any spring on the property (its value stays where it is).</summary>
    public static void Stop(DependencyObject target, DependencyProperty dp)
    {
        if (_map.TryGetValue(target, out var d) && d.TryGetValue(dp, out var st)) { _active.Remove(st); d.Remove(dp); }
    }

    public static bool IsMoving(DependencyObject target, DependencyProperty dp) =>
        _map.TryGetValue(target, out var d) && d.TryGetValue(dp, out var st) && _active.Contains(st);

    private static void Tick(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (_last == TimeSpan.Zero) { _last = now; return; }
        if (now == _last) return; // same frame raised twice
        double dt = Math.Clamp((now - _last).TotalSeconds, 0, 1 / 20.0);
        _last = now;
        if (dt <= 0) return;

        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var s = _active[i];
            // Semi-implicit Euler in fixed sub-steps: stable for stiff springs at any frame rate.
            int steps = (int)Math.Ceiling(dt / (1 / 240.0));
            double h = dt / steps;
            for (int k = 0; k < steps; k++)
            {
                double a = (-s.Cfg.Stiffness * (s.X - s.To) - s.Cfg.Damping * s.V) / s.Cfg.Mass;
                s.V += a * h;
                s.X += s.V * h;
            }
            double span = Math.Max(1e-3, Math.Abs(s.To) * 1e-4);
            bool rest = Math.Abs(s.X - s.To) < Math.Max(0.002, span) && Math.Abs(s.V) < 0.05;
            if (rest)
            {
                s.Target.SetValue(s.Prop, s.To);
                s.V = 0;
                _active.RemoveAt(i);
                if (_map.TryGetValue(s.Target, out var d)) d.Remove(s.Prop);
                s.Done?.Invoke();
            }
            else s.Target.SetValue(s.Prop, s.X);
        }
        if (_active.Count == 0) { CompositionTarget.Rendering -= Tick; _ticking = false; }
    }
}
