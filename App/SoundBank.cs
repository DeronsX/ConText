using System.Runtime.InteropServices;

namespace ConText;

internal sealed class SoundBank : IDisposable
{
    [DllImport("winmm.dll")] static extern bool PlaySoundW(nint bytes, nint module, uint flags);
    GCHandle pin;
    long last;
    int level;
    public void Load(Preferences p)
    {
        if (pin.IsAllocated && p.Sounds && p.Volume==level) return;
        Dispose();
        level=p.Volume;
        if (p.Sounds && p.Volume > 0) pin = GCHandle.Alloc(Synthesize(p.Volume), GCHandleType.Pinned);
    }
    // A single short, low-pitched tap with a soft attack and a damped tail.
    public static byte[] Synthesize(int volume)
    {
        const int hz = 44100, n = hz * 85 / 1000;
        using var m = new MemoryStream(44 + 2 * n);
        using var w = new BinaryWriter(m);
        w.Write("RIFF"u8); w.Write(36 + 2 * n); w.Write("WAVEfmt "u8); w.Write(16); w.Write(0x10001); w.Write(hz); w.Write(hz * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(2 * n);
        double level = 16800 * Math.Clamp(volume, 0, 100) / 100d;
        for (int j = 0; j < n; j++)
        {
            double t = (double)j / hz;
            double env = (1 - Math.Exp(-650 * t)) * Math.Exp(-73 * t) * Math.Min(1, (n - 1 - j) / 220d);
            w.Write((short)(level * env * Math.Sin(Math.Tau * (238 * t - 620 * t * t))));
        }
        return m.ToArray();
    }
    public void Play()
    {
        if (pin.IsAllocated && Environment.TickCount64 - last > 65) { last = Environment.TickCount64; PlaySoundW(pin.AddrOfPinnedObject(), 0, 7); }
    }
    public void Dispose() { if (pin.IsAllocated) { PlaySoundW(0, 0, 0); pin.Free(); } }
}
