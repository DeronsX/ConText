using System.Runtime.InteropServices;
using System.Text;
using ConText.Core;

namespace ConText;

// Only standard, unprotected EDIT fields implement these system messages
// across processes. A null result means no change was attempted.
internal static class DirectEdit
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l,
        uint flags, uint timeout, out nuint result);
    internal static bool? StillPresent(Native.Target t, Hit hit)
    {
        if (hit.Delete==0) return true;
        var name=new StringBuilder(128);
        if (GetClassName(t.Focus,name,name.Capacity)==0) return false;
        string cls=name.ToString();
        Native.NativeEdit(cls,0,out bool standard);
        if (!standard) return null;
        bool Send(uint msg, nint w, nint l, out nuint result) =>
            SendMessageTimeoutW(t.Focus,msg,w,l,0x23,160,out result)!=0;
        if (!Send(0xb0,0,0,out var sel)) return false;
        if ((uint)sel==uint.MaxValue) return null; // Long documents need a UIA range.
        if ((sel >> 16)!=(sel&65535)) return false;
        int end=(int)(sel & 65535);
        if (hit.Expected is not string expected || end<expected.Length) return false;
        // WM_GETTEXT is marshalled between processes. RichEdit 2+ uses
        // one caret position per paragraph but may return a CR/LF pair.
        bool rich=cls.Contains("RichEdit",StringComparison.OrdinalIgnoreCase);
        var buffer=new char[(rich ? end*2 : end)+1];
        var pin=GCHandle.Alloc(buffer,GCHandleType.Pinned);
        try
        {
            if (!Send(0xd,buffer.Length,pin.AddrOfPinnedObject(),out var n) || n>=(nuint)buffer.Length) return false;
            if (rich)
            {
                int written=0;
                for (int i=0;i<(int)n && written<end;i++)
                {
                    char c=buffer[i];
                    buffer[written++]=c;
                    if (c=='\r' && i+1<(int)n && buffer[i+1]=='\n') i++;
                }
                if (written!=end) return false;
            }
            else if (n!=(nuint)end) return false;
            int offset=end-expected.Length;
            return buffer.AsSpan(offset,expected.Length).SequenceEqual(expected) &&
                (offset==0 || !Matcher.WordCharacter(buffer[offset-1])) &&
                Send(0xb0,0,0,out var again) && again==sel && t.Same;
        }
        finally { pin.Free(); Array.Clear(buffer); }
    }
    internal static bool? Replace(Native.Target target, Hit hit, string value, Func<bool> valid, Func<bool> claim)
    {
        var alias = hit.Section ?? hit.Item;
        if (hit.Delete is < 1 or > 256 || alias.Trigger != Trigger.Instant ||
            hit.Suffix is not ("" or " ") || !valid()) return null;
        var name = new StringBuilder(128);
        if (GetClassName(target.Focus, name, name.Capacity) == 0) return null;
        string cls = name.ToString();
        if (!cls.Equals("Edit", StringComparison.OrdinalIgnoreCase) &&
            !cls.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase)) return null;
        bool Send(uint msg, nint w, nint l, out nuint result) =>
            SendMessageTimeoutW(target.Focus, msg, w, l, 0x23, 160, out result) != 0;
        // EM_GETSEL may report -1 for large selections. Never guess a range.
        if (!Send(0xb0, 0, 0, out var sel) || (sel >> 16) != (sel & 65535)) return null;
        int end = (int)(sel & 65535), start = end - hit.Delete;
        if (start < 0 || end > 4096 || !valid()) return null;
        // The last physical key can still be queued. Check only the expected
        // suffix, never record the field and clear the temporary copy on exit.
        var buffer = System.Buffers.ArrayPool<char>.Shared.Rent(end + 1);
        var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        bool matches = false;
        try
        {
            if (!Send(0xd, end + 1, pin.AddrOfPinnedObject(), out var n) || n != (nuint)end) return null;
            var typed = buffer.AsSpan(start, hit.Delete);
            foreach (var key in alias.Keys)
                if (typed.Length == key.Length + hit.Suffix.Length && typed.StartsWith(key, StringComparison.Ordinal) &&
                    typed.EndsWith(hit.Suffix, StringComparison.Ordinal)) { matches = true; break; }
            if (!matches) return null;
            if (start > 0 && Matcher.WordCharacter(buffer[start-1])) return false;
        }
        finally { pin.Free(); System.Buffers.ArrayPool<char>.Shared.Return(buffer, clearArray:true); }
        if (!Send(0xb0, 0, 0, out var again)) return null;
        if (again != sel || !valid() || !claim()) return false;
        nint str = Marshal.StringToHGlobalUni(value);
        try
        {
            if (!Send(0xb1, start, end, out _)) return false;
            if (!valid() || !Send(0xb0, 0, 0, out var range) || range != (nuint)(start | (end << 16)))
            {
                if (target.Same) Send(0xb1, end, end, out _);
                return false;
            }
            // EM_REPLACESEL, one undoable edit. Never retry a timed-out write.
            return Send(0xc2, 1, str, out _);
        }
        finally { Marshal.ZeroFreeGlobalAllocUnicode(str); }
    }
}
