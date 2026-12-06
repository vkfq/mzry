using System.IO;
using System.Runtime.InteropServices;

namespace Mzry.Core;

/// <summary>
/// Subtle UI feedback sounds, synthesized in memory at startup (no audio assets, no audio framework).
/// Played through winmm PlaySound (async, from a pinned buffer), which is completely independent of
/// WebView2 page audio. Never triggered on hover.
/// </summary>
public static class Sounds
{
    public enum Cue { Open, Close, Done }

    [DllImport("winmm.dll", SetLastError = true)]
    private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);
    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;

    private static readonly Dictionary<Cue, GCHandle> Buffers = new();
    public static bool Enabled { get; set; } = true;
    private static long _lastTick;

    public static void Init()
    {
        Buffers[Cue.Open] = Pin(Synth(new[] { (1046.5, 0.0, 0.055) }, 0.075, 0.10, rise: 1.06));
        Buffers[Cue.Close] = Pin(Synth(new[] { (987.8, 0.0, 0.05) }, 0.065, 0.08, rise: 0.94));
        Buffers[Cue.Done] = Pin(Synth(new[] { (783.99, 0.0, 0.16), (1174.66, 0.07, 0.22) }, 0.30, 0.10, rise: 1.0));
    }

    public static void Play(Cue cue)
    {
        if (!Enabled || !Buffers.TryGetValue(cue, out var h)) return;
        var now = Environment.TickCount64;
        if (now - _lastTick < 40) return; // never machine-gun (e.g. held Ctrl+W)
        _lastTick = now;
        PlaySound(h.AddrOfPinnedObject(), IntPtr.Zero, SND_ASYNC | SND_MEMORY | SND_NODEFAULT);
    }

    private static GCHandle Pin(byte[] wav) => GCHandle.Alloc(wav, GCHandleType.Pinned);

    /// <summary>Sine partials with a fast attack and exponential decay; mono 16-bit 44.1 kHz WAV.</summary>
    private static byte[] Synth((double freq, double start, double len)[] notes, double total, double amp, double rise)
    {
        const int rate = 44100;
        int n = (int)(total * rate);
        var samples = new double[n];
        foreach (var (freq, start, len) in notes)
        {
            int s0 = (int)(start * rate), sl = (int)(len * rate);
            double phase = 0;
            for (int i = 0; i < sl && s0 + i < n; i++)
            {
                double t = (double)i / sl;
                double f = freq * (1 + (rise - 1) * t);
                phase += 2 * Math.PI * f / rate;
                double attack = Math.Min(1, i / (rate * 0.004));
                double env = attack * Math.Exp(-5.5 * t);
                samples[s0 + i] += Math.Sin(phase) * env * amp + Math.Sin(phase * 2) * env * amp * 0.12;
            }
        }
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataLen = n * 2;
        w.Write("RIFF"u8); w.Write(36 + dataLen); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(dataLen);
        foreach (var v in samples) w.Write((short)Math.Clamp(v * short.MaxValue, short.MinValue, short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
