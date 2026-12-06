using System.Diagnostics;
using System.Windows.Media;

namespace Mzry.Core;

/// <summary>
/// Dev-only frame timing (set MZRY_FRAMELOG=1): logs every UI frame gap over 20 ms and named spans, to
/// %TEMP%\mzry-frames.log. Off by default and costs nothing then.
/// </summary>
public static class FrameLog
{
    public static readonly bool On = System.Environment.GetEnvironmentVariable("MZRY_FRAMELOG") == "1";
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static TimeSpan _last;
    private static long _busy;
    private static System.IO.StreamWriter? _w;

    public static void Start()
    {
        if (!On) return;
        _w = new System.IO.StreamWriter(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mzry-frames.log"), false) { AutoFlush = true };
        // UI-thread busy time between frames: tells a busy UI thread apart from a slow render thread / GPU.
        var hooks = System.Windows.Threading.Dispatcher.CurrentDispatcher.Hooks;
        long opStart = 0;
        hooks.OperationStarted += (_, _) => opStart = Clock.ElapsedTicks;
        hooks.OperationCompleted += (_, _) => { if (opStart != 0) { _busy += Clock.ElapsedTicks - opStart; opStart = 0; } };
        CompositionTarget.Rendering += (_, e) =>
        {
            var t = ((System.Windows.Media.RenderingEventArgs)e).RenderingTime;
            if (_last != TimeSpan.Zero && t != _last)
            {
                double gap = (t - _last).TotalMilliseconds;
                _w.WriteLine($"{Clock.ElapsedMilliseconds,8} frame {gap:F1} ui {_busy * 1000.0 / Stopwatch.Frequency:F1}");
                _busy = 0;
            }
            _last = t;
        };
    }

    public static void Mark(string what) { if (On) _w?.WriteLine($"{Clock.ElapsedMilliseconds,8} mark {what}"); }

    public static IDisposable? Span(string what) => On ? new SpanT(what) : null;

    private sealed class SpanT(string what) : IDisposable
    {
        private readonly long _t0 = Clock.ElapsedTicks;
        public void Dispose() => _w?.WriteLine($"{Clock.ElapsedMilliseconds,8} span {what} {(Clock.ElapsedTicks - _t0) * 1000.0 / Stopwatch.Frequency:F1}");
    }
}
