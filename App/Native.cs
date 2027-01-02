using System.Runtime.InteropServices;
using System.Text;

namespace ConText;

internal static class Native
{
    const string U = "user32.dll";
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate nint Hook(int code, nuint w, nint l);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    internal delegate void EventProc(nint hook, uint evt, nint window, int obj, int child, uint tid, uint time);
    [DllImport(U, EntryPoint = "SetWindowsHookExW", ExactSpelling = true, SetLastError = true)] internal static extern nint SetWindowsHookEx(int kind, Hook handler, nint module, uint thread);
    [DllImport(U, SetLastError = true)] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport(U)] internal static extern nint CallNextHookEx(nint h, int n, nuint w, nint l);
    [DllImport(U, SetLastError = true)] internal static extern nint SetWinEventHook(uint min, uint max, nint dll, EventProc proc, uint pid, uint tid, uint flags);
    [DllImport(U, SetLastError = true)] internal static extern bool UnhookWinEvent(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandle(string? name);
    [DllImport(U)] internal static extern short GetAsyncKeyState(int key);
    [DllImport(U)] internal static extern nint GetKeyboardLayout(uint thread);
    [DllImport(U)] internal static extern bool GetKeyboardState([Out] byte[] keys);
    [DllImport(U, ExactSpelling = true)] internal static extern uint MapVirtualKeyExW(uint key, uint mode, nint layout);

    // ToUnicodeEx has no A/W suffix. cchBuff counts WCHARs, never bytes.
    [DllImport(U, ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int ToUnicodeEx(uint key, uint scan, [In] byte[] state,
        [Out] ushort[] utf16, int cchBuff, uint flags, nint layout);
    internal static int Translate(uint key, uint scan, byte[] state, ushort[] utf16, nint layout)
    {
        if (state.Length != 256 || utf16.Length == 0 || layout == 0) return 0;
        if (scan == 0) scan = MapVirtualKeyExW(key, 0, layout);
        return ToUnicodeEx(key, scan, state, utf16, utf16.Length, 4, layout); // preserve dead-key state
    }
    [DllImport(U)] internal static extern nint GetForegroundWindow();
    [DllImport(U)] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport(U)] internal static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport(U, SetLastError = true)] internal static extern bool RegisterHotKey(nint hwnd, int id, uint mod, uint key);
    [DllImport(U, SetLastError = true)] internal static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(nint h, uint flags, StringBuilder path, ref int size);
    [DllImport(U, SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport(U, SetLastError = true)] static extern bool GetGUIThreadInfo(uint id, ref Gui g);
    [DllImport(U)] static extern bool ClientToScreen(nint h, ref System.Drawing.Point p);
    [DllImport(U)] static extern bool GetCursorPos(out System.Drawing.Point p);
    [DllImport(U)] static extern bool SetWindowPos(nint h,nint after,int x,int y,int width,int height,uint flags);
    [DllImport(U)] static extern bool GetWindowRect(nint h,out WindowBounds rect);
    [StructLayout(LayoutKind.Sequential)] struct WindowBounds { public int Left,Top,Right,Bottom; }
    internal static void Center(nint hwnd,System.Drawing.Rectangle area)
    {
        if (GetWindowRect(hwnd,out var r))
            SetWindowPos(hwnd,0,area.Left+Math.Max(0,(area.Width-r.Right+r.Left)/2),
                area.Top+Math.Max(0,(area.Height-r.Bottom+r.Top)/2),0,0,0x15);
    }
    public static System.Drawing.Point Caret(Target t)
    {
        var g = new Gui { size = Marshal.SizeOf<Gui>() };
        if (GetGUIThreadInfo(t.Thread, ref g) && g.caret != 0)
        {
            var p = new System.Drawing.Point(g.left, g.bottom); if (ClientToScreen(g.caret, ref p)) return p;
        }
        GetCursorPos(out var mouse); return mouse;
    }
    [DllImport(U, CharSet = CharSet.Unicode)] static extern int GetClassName(nint hwnd, StringBuilder s, int len);
    [DllImport(U, ExactSpelling = true, SetLastError = true)] static extern int GetWindowLongW(nint hwnd, int index);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Gui { public int size, flags; public nint active, focus, capture, menu, moving, caret; public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyboardData
    {
        public uint vkCode, scanCode, flags, time;
        public nuint extra;
        public readonly bool Injected => (flags & 0x12) != 0;
        public readonly bool Extended => (flags & 1) != 0;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyInput
    {
        public ushort vk, scan;
        public uint flags, time;
        public nuint extra;
    }
    // Win64 INPUT contains an 8-aligned union sized for MOUSEINPUT (32 bytes).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct Input
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KeyInput key;
    }
    internal const uint OwnInput = 0x43545831;
    internal static void CheckAbi()
    {
        if (IntPtr.Size != 8 || Marshal.SizeOf<KeyboardData>() != 24 || Marshal.SizeOf<KeyInput>() != 24 ||
            Marshal.SizeOf<Input>() != 40 || Marshal.SizeOf<Gui>() != 72 ||
            Marshal.OffsetOf<KeyboardData>(nameof(KeyboardData.extra)) != 16 ||
            Marshal.OffsetOf<KeyInput>(nameof(KeyInput.extra)) != 16 ||
            Marshal.OffsetOf<Input>(nameof(Input.key)) != 8)
            throw new PlatformNotSupportedException("Требуется Win64.");
    }
    internal static bool Down(int key) => GetAsyncKeyState(key) < 0;
    internal static bool Modifiers() => Down(16) || Down(17) || Down(18) || Down(91) || Down(92);
    // Windows 11 Notepad uses RichEditD2DPT. It has the native RichEdit
    // style contract even when its UI Automation provider is unavailable.
    internal static bool NativeEdit(string name, int style, out bool standard)
    {
        if (name.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase))
            name = name.Split('.')[1];
        standard = name.ToUpperInvariant() is "EDIT" or "RICHEDIT" or "RICHEDIT20W" or
            "RICHEDIT50W" or "RICHEDITD2DPT" or "RICHEDITD2D";
        const int Password = 0x20, ReadOnly = 0x800;
        return (style & Password) == 0 && (!standard || (style & ReadOnly) == 0);
    }
    internal readonly record struct Target(nint Hwnd, nint Focus, uint Thread, uint Pid)
    {
        public bool Valid => Hwnd != 0 && Focus != 0 && Thread != 0 && Pid != 0 && Pid != Environment.ProcessId && Lab.Allows(Hwnd, Pid);
        public bool Same => Valid && Current() == this;
        public bool Protected() => Protected(out _);
        public bool Protected(out bool standard)
        {
            standard = false;
            var s = new StringBuilder(128);
            if (GetClassName(Focus, s, 128) == 0) return true;
            string name = s.ToString();
            if (!name.Contains("Edit", StringComparison.OrdinalIgnoreCase)) return false;
            int style = GetWindowLongW(Focus, -16);
            if (style == 0 && Marshal.GetLastPInvokeError() != 0) return true;
            return !NativeEdit(name, style, out standard);
        }
        public string ProcessPath()
        {
            var proc = OpenProcess(0x1000, false, Pid);
            if (proc == 0) return "";
            int size = 2048; var path = new StringBuilder(size);
            try { return QueryFullProcessImageName(proc, 0, path, ref size) ? path.ToString() : ""; }
            finally { CloseHandle(proc); }
        }
    }
    internal static Target Current()
    {
        var w = GetForegroundWindow();
        if (w == 0) return default;
        var tid = GetWindowThreadProcessId(w, out var pid);
        var g = new Gui { size = Marshal.SizeOf<Gui>() };
        return tid != 0 && GetGUIThreadInfo(tid, ref g) && g.focus != 0 && g.active == w &&
            GetForegroundWindow() == w ? new(w, g.focus, tid, pid) : default;
    }
    internal const int PasteCapacity = 2 * (256 + 2);
    // Enter and Tab are never replayed as virtual keys.
    internal static void ReplayPaste(Target target, int key, bool shift)
    {
        static Input Key(int vk, bool up = false) => new()
        {
            type = 1, key = new() { vk = (ushort)vk, flags = (up ? 2u : 0u) | (vk == 45 ? 1u : 0u), extra = OwnInput }
        };
        Input[] batch = key == 45
            ? [Key(16), Key(45), Key(45,true), Key(16,true)]
            : shift ? [Key(17), Key(16), Key(86), Key(86,true), Key(16,true), Key(17,true)]
            : Batch(0, null, 0);
        if (target.Same && !Modifiers())
        {
            uint sent = SendInput((uint)batch.Length, batch, Marshal.SizeOf<Input>());
            TraceLog.Write("manual-paste", sent == batch.Length ? "accepted" : "partial");
        }
    }
    internal static bool CanType(string text) => text.Length is > 0 and <= 8000 &&
        text.IndexOfAny(['\r', '\n', '\t', '\0']) < 0;
    internal static Input[] Batch(int delete, string? unicode, int left, nuint tag = OwnInput)
        => BuildBatch(delete, unicode, left, tag, null, out _);
    internal static Input[] BuildBatch(int delete, string? unicode, int left, nuint tag, Input[]? scratch, out int count)
    {
        count = 0;
        if (delete is < 0 or > 256 || left is < 0 or > 8000 || unicode != null && !CanType(unicode)) return [];
        count = 2 * (delete + (unicode?.Length ?? 2) + left);
        var batch = unicode == null && scratch != null && scratch.Length >= count ? scratch : new Input[count];
        int pos = 0;
        void Key(ushort vk, uint flags = 0, ushort scan = 0) => batch[pos++] = new()
        {
            type = 1, key = new() { vk = vk, scan = scan, flags = flags, extra = tag }
        };
        for (int i = 0; i < delete; i++) { Key(8); Key(8, 2); }
        if (unicode == null) { Key(17); Key(86); Key(86, 2); Key(17, 2); }
        else foreach (char c in unicode) { Key(0, 4, c); Key(0, 6, c); }
        for (int i = 0; i < left; i++) { Key(37, 1); Key(37, 3); }
        return batch;
    }
    internal static bool Send(Target t, int delete, string? unicode, int left, Func<bool> valid) =>
        Send(t, delete, unicode, left, valid, out _);
    internal static bool Send(Target t, int delete, string? unicode, int left, Func<bool> valid, out bool pasteQueued) =>
        SendChecked(t, delete, unicode, left, valid, null, out pasteQueued);
    internal static bool SendChecked(Target t, int delete, string? unicode, int left, Func<bool> valid,
        Func<bool>? commit, out bool pasteQueued, nuint tag = OwnInput, Input[]? scratch = null)
    {
        pasteQueued = false;
        var batch = BuildBatch(delete, unicode, left, tag, scratch, out int count);
        if (count == 0 || !valid() || Modifiers() || !t.Same || commit?.Invoke() == false) return false;
        uint sent = SendInput((uint)count, batch, Marshal.SizeOf<Input>());
        int error = Marshal.GetLastPInvokeError();
        // Even a partial batch can include V-down after the deletion pairs and Ctrl-down.
        pasteQueued = unicode == null && sent >= delete * 2 + 2;
        TraceLog.Write("SendInput", sent == count ? "accepted" : sent == 0 ? "rejected" : "partial", error);
        // Never repeat a partially accepted batch (in particular its Backspaces).
        return sent == count;
    }
}
