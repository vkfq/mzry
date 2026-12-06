using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;

namespace Mzry.Core;

/// <summary>
/// Measurement probe, active ONLY when the MZRY_BENCH_LOG environment variable is set (benchmark runs).
/// In normal use nothing here is created, so there is no idle timer or render hook.
/// Logs: frame pacing while WPF is actually rendering (animations), UI-thread dispatch latency, tab counts.
/// </summary>
public static class BenchMonitor
{
    private static string? _log;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double _lastFrame = -1;
    private static readonly List<double> Frames = new();
    private static double _maxLag;
    private static int _lagSamples;
    private static readonly List<double> Lags = new();

    public static bool Active => _log != null;

    public static void Start(string path)
    {
        _log = path;
        CompositionTarget.Rendering += (_, _) =>
        {
            double now = Clock.Elapsed.TotalMilliseconds;
            if (_lastFrame >= 0)
            {
                double dt = now - _lastFrame;
                if (dt < 250) Frames.Add(dt); // gaps >250 ms = renderer idle, not a dropped frame
            }
            _lastFrame = now;
        };
        // UI-thread responsiveness probe: how late does a normal-priority dispatch run?
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };
        double expected = 0;
        t.Tick += (_, _) =>
        {
            double now = Clock.Elapsed.TotalMilliseconds;
            if (expected > 0)
            {
                var lag = Math.Max(0, now - expected);
                Lags.Add(lag);
                _maxLag = Math.Max(_maxLag, lag);
                _lagSamples++;
            }
            expected = now + 50;
        };
        t.Start();
    }

    public static void Mark(string what) => Write($"t={Clock.Elapsed.TotalMilliseconds:0} {what}");

    /// <summary>Dumps and resets frame/latency statistics (called by the harness via a marker file).</summary>
    public static void Flush(string label)
    {
        if (_log == null) return;
        var f = Frames.ToArray(); Frames.Clear();
        var l = Lags.ToArray(); Lags.Clear();
        string fs = f.Length == 0 ? "frames=0" :
            $"frames={f.Length} avg_ms={f.Average():0.0} p95_ms={Pct(f, 0.95):0.0} max_ms={f.Max():0.0} over_25ms={f.Count(x => x > 25)} over_50ms={f.Count(x => x > 50)}";
        string ls = l.Length == 0 ? "lag=n/a" : $"ui_lag_avg_ms={l.Average():0.0} ui_lag_p95_ms={Pct(l, 0.95):0.0} ui_lag_max_ms={l.Max():0.0}";
        Write($"[{label}] {fs} {ls}");
        _maxLag = 0; _lagSamples = 0;
    }

    private static double Pct(double[] a, double p)
    {
        var s = a.OrderBy(x => x).ToArray();
        return s[Math.Min(s.Length - 1, (int)(p * s.Length))];
    }

    private static void Write(string line)
    {
        try { File.AppendAllText(_log!, line + Environment.NewLine); } catch { }
    }
}
