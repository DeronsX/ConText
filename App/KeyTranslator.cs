using static ConText.Native;

namespace ConText;

// One instance per hook thread. Only lock toggles are seeded from its queue.
// The active HKL comes from the actual foreground thread.
internal sealed class KeyTranslator
{
    readonly byte[] state = new byte[256];
    readonly ushort[] output = new ushort[8];
    bool afterDead, capsDown, numDown;
    public void Start()
    {
        Array.Clear(state);
        if (!GetKeyboardState(state)) TraceLog.Write("GetKeyboardState", "unavailable");
        byte caps = (byte)(state[20] & 1), num = (byte)(state[144] & 1);
        Array.Clear(state);
        state[20] = caps; state[144] = num;
        afterDead = capsDown = numDown = false;
    }
    public void Toggle(int vk, bool down)
    {
        ref bool held = ref (vk == 20 ? ref capsDown : ref numDown);
        if (down && !held) state[vk] ^= 1;
        held = down;
    }
    public bool TryRead(int key, uint scan, nint layout, out char c)
    {
        c = default;
        state[16] = (byte)(Down(16) ? 128 : 0);
        int n = Translate((uint)key, scan, state, output, layout);
        char value = (char)output[0];
        Array.Clear(output);
        // Never flush a dead key in the foreground app, or match half a surrogate.
        bool skip = afterDead;
        afterDead = n < 0;
        if (skip || n != 1 || char.IsSurrogate(value) || value == 0) return false;
        c = value;
        return true;
    }
}
