using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using static ConText.Native;

namespace ConText;

// Snapshot only movable data. Ownership and the sequence number are checked under OpenClipboard.
internal enum PasteResult { Cancelled, Unavailable, Accepted }
internal sealed class ClipboardLease(nint owner) : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern nint GetOpenClipboardWindow();
    readonly uint marker = RegisterClipboardFormat("ConText.Lease.v1");
    readonly uint exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    readonly uint history = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    readonly uint cloud = RegisterClipboardFormat("CanUploadToCloudClipboard");
    static readonly byte[] Disabled = new byte[sizeof(uint)];
    static readonly byte[] Excluded = BitConverter.GetBytes(1);
    bool OwnsClipboard() => GetClipboardOwner() == owner && sequence != 0 &&
        GetClipboardSequenceNumber() == sequence && (!marked || IsClipboardFormatAvailable(marker));
    // Only while holding OpenClipboard. Windows can increment the sequence
    // after WM_RENDERFORMAT returns, e.g. when it synthesizes another format.
    // Never mistake a delayed rendering of our own text for a new user copy.
    bool OwnsOpenClipboard()
    {
        if (OwnsClipboard()) return true;
        if (!marked || current is not { } item || GetClipboardOwner() != owner ||
            !IsClipboardFormatAvailable(marker)) return false;
        var handle = GetClipboardData(marker);
        if (handle == 0 || GlobalSize(handle) < (nuint)item.Id.Length) return false;
        var ptr = GlobalLock(handle);
        if (ptr == 0) return false;
        try
        {
            for (int i = 0; i < item.Id.Length; i++)
                if (Marshal.ReadByte(ptr, i) != item.Id[i]) return false;
            sequence = GetClipboardSequenceNumber();
            return true;
        }
        finally { GlobalUnlock(handle); }
    }
    [DllImport("user32.dll", SetLastError = true)] static extern uint EnumClipboardFormats(uint previous);
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint fmt);
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint fmt, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] static extern nint GlobalFree(nint h);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint h);
    Dictionary<uint, byte[]>? saved;
    uint sequence;
    int token;
    bool disposed, marked;
    Task<SnapshotData?>? reading;
    volatile Publication? current;
    // Remain published until CloseClipboard has finished the restoration.
    // A recipient can show the replacement before the dispatcher runs again.
    volatile bool published;
    internal bool Published => published;
    // Called only for an explicitly configured Clipboard field. Never read a
    // transient template or interpret pasted text as template syntax.
    internal string UserText()
    {
        if (published && GetClipboardOwner()==owner)
        {
            if (saved==null || !saved.TryGetValue(13,out var bytes)) return "";
            var text=Encoding.Unicode.GetString(bytes);
            int end=text.IndexOf('\0');
            return end>=0 ? text[..end] : text;
        }
        return Clipboard.ContainsText() ? Clipboard.GetText() : "";
    }
    internal async Task<bool> ReturnUserCopy(Func<bool> valid)
    {
        var observed = current;
        for (int attempt = 0; attempt < 16 && !disposed && valid(); attempt++)
        {
            if (!published) return true;
            if (current != observed) return false;
            observed?.Read.TrySetResult();
            if (Restore()) { token++; return !published; }
            await Task.Delay(Math.Min(128, 4 << Math.Min(5,attempt)));
        }
        return false;
    }

    // From the input thread only enqueue work. No clipboard I/O or waiting
    // inside a hook. Bind each request to the exact publication it observed.
    public void UserActivity(Func<Action,bool> post, bool switching)
    {
        if (current is not { } observed) return;
        post(() =>
        {
            if (disposed || current != observed || !observed.Sent ||
                (!switching && !observed.CanReplace)) return;
            if (switching && observed.Window == GetForegroundWindow()) return;
            observed.CanReplace = true;
            observed.Read.TrySetResult();
            if (Restore()) token++;
        });
    }

    // Windows requests each advertised format at most once. Only an identifiable
    // reader in the recipient process can shorten the conservative timeout.
    sealed class Publication(Dictionary<uint, byte[]> formats, Target target)
    {
        public readonly byte[] Id = Guid.NewGuid().ToByteArray();
        public readonly Dictionary<uint, byte[]> Pending = formats;
        public readonly uint Pid = target.Pid;
        public readonly nint Window = target.Hwnd;
        public readonly TaskCompletionSource Read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Sent, CanReplace;
    }

    static bool Offer(uint format)
    {
        // For delayed rendering a null return is also the successful result.
        SetClipboardData(format, 0);
        return IsClipboardFormatAvailable(format);
    }

    internal void Render(uint format)
    {
        // WM_RENDERFORMAT runs on the owner STA. The reader already has the
        // clipboard open. Never open, close or read from it in this callback.
        try
        {
            if (current is not { } item || !item.Pending.TryGetValue(format, out var bytes) ||
                GetClipboardOwner() != owner) return;
            var readerWindow = GetOpenClipboardWindow();
            if (!Put(format, bytes)) return;
            item.Pending.Remove(format);
            sequence = GetClipboardSequenceNumber();
            if (!item.Sent) return;
            // OpenClipboard(NULL) is common. Allow a new expansion after this
            // read, but don't shorten the timeout for an unidentified reader.
            if (readerWindow == 0) item.CanReplace = true;
            else if (GetWindowThreadProcessId(readerWindow, out var pid) != 0 && pid == item.Pid)
            {
                item.CanReplace = true;
                item.Read.TrySetResult();
            }
        }
        catch (Exception ex) { TraceLog.Fault("render", ex); }
    }
    sealed record SnapshotData(Dictionary<uint, byte[]> Blocks, uint Sequence);

    static bool Put(uint fmt, byte[] content)
    {
        var handle = GlobalAlloc(0x42, (nuint)content.Length);
        if (handle == 0) return false;
        var ptr = GlobalLock(handle);
        if (ptr != 0)
        {
            Marshal.Copy(content, 0, ptr, content.Length); GlobalUnlock(handle);
            if (SetClipboardData(fmt, handle) != 0) return true;
        }
        GlobalFree(handle); return false;
    }
    static Dictionary<uint, byte[]>? Snapshot()
    {
        var map = new Dictionary<uint, byte[]>();
        int left = 48 * 1024 * 1024;
        for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
        {
            if (f == 2 && (IsClipboardFormatAvailable(8) || IsClipboardFormatAvailable(17))) continue; // Windows synthesizes CF_DIB for bitmaps.
            if (map.Count >= 128 || f is 2 or 3 or 9 or 14 or >= 128 and < 0xC000) return null;
            var handle = GetClipboardData(f);
            if (handle == 0) return null;
            var size = GlobalSize(handle);
            if (size == 0 || size > (nuint)left) return null;
            var ptr = GlobalLock(handle); if (ptr == 0) return null;
            try { var data = new byte[(int)size]; Marshal.Copy(ptr, data, 0, data.Length); map[f] = data; left -= data.Length; }
            finally { GlobalUnlock(handle); }
        }
        return Marshal.GetLastPInvokeError() == 0 ? map : null;
    }
    // A clipboard provider may render data lazily. Isolate that call from the
    // hook and WPF. A late read has no authority to empty or publish anything.
    readonly BlockingCollection<(uint Expected, TaskCompletionSource<SnapshotData?> Completion)> requests = new(1);
    Thread? reader;
    Task<SnapshotData?> ReadAsync(uint expected)
    {
        if (reader == null)
        {
            var worker = new Thread(ReadLoop) { IsBackground = true, Name = "ConText clipboard read" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            reader = worker;
        }
        var tcs = new TaskCompletionSource<SnapshotData?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!requests.TryAdd((expected, tcs))) tcs.TrySetResult(null);
        return tcs.Task;
    }
    void ReadLoop()
    {
        foreach (var (expected, tcs) in requests.GetConsumingEnumerable())
        {
            SnapshotData? result = null;
            try
            {
                if (OpenClipboard(0))
                {
                    try
                    {
                        // A new user copy between the two opens must win. Rendering a
                        // delayed format inside the lock may itself advance the sequence.
                        if (GetClipboardSequenceNumber() != expected) continue;
                        var blocks = Snapshot();
                        if (blocks != null) result = new(blocks, GetClipboardSequenceNumber());
                    }
                    finally { CloseClipboard(); }
                }
            }
            catch (Exception ex) { TraceLog.Fault("snapshot", ex); }
            finally { tcs.TrySetResult(result); }
        }
    }
    async Task<bool> Open(Func<bool> valid)
    {
        for (int i = 0; i < 6 && !disposed && valid(); i++)
        {
            if (OpenClipboard(owner)) return true;
            if (i == 5) { TraceLog.Write("OpenClipboard", "busy", Marshal.GetLastPInvokeError()); break; }
            await Task.Delay(15);
        }
        return false;
    }
    public async Task<PasteResult> Paste(Target target, string text, string? html, string? rtf, int delay, Func<bool> valid,
        Func<Func<bool>, ValueTask<(bool Accepted, bool PasteQueued)>> submit)
    {
        if (disposed || !valid()) return PasteResult.Cancelled;
        if (current is { Sent: true, CanReplace: false } && GetClipboardOwner() == owner)
            return PasteResult.Cancelled;
        if (reading is { IsCompleted: false }) return PasteResult.Unavailable;
        var formats = new Dictionary<uint, byte[]> { [13] = Encoding.Unicode.GetBytes(text + "\0") };
        if (html != null) formats[RegisterClipboardFormat("HTML Format")] = Encoding.UTF8.GetBytes(SafeMarkup.ClipboardHtml(html) + "\0");
        if (rtf != null) formats[RegisterClipboardFormat("Rich Text Format")] = Encoding.Latin1.GetBytes(rtf + "\0");
        if (formats.ContainsKey(0) || marker == 0 || exclude == 0 || history == 0 || cloud == 0) return PasteResult.Cancelled;

        // Preserve the very first snapshot throughout a burst of pastes.
        if (!await Open(valid)) return PasteResult.Unavailable;
        bool reuse = saved != null && OwnsOpenClipboard();
        if (reuse && current is { Sent: true, CanReplace: false })
        {
            // Do not overwrite an unread paste or delete another abbreviation.
            CloseClipboard();
            return PasteResult.Cancelled;
        }
        if (!reuse)
        {
            current = null; saved = null; published = false;
            uint expected = GetClipboardSequenceNumber();
            CloseClipboard();
            reading = ReadAsync(expected);
            SnapshotData? snapshot;
            try { snapshot = await reading.WaitAsync(TimeSpan.FromMilliseconds(350)); }
            catch (TimeoutException) { TraceLog.Write("clipboard", "read-timeout"); return PasteResult.Unavailable; }
            reading = null;
            if (snapshot == null || !await Open(valid)) return PasteResult.Unavailable;
            if (GetClipboardSequenceNumber() != snapshot.Sequence) { CloseClipboard(); return PasteResult.Unavailable; }
            saved = snapshot.Blocks;
        }
        var item = new Publication(formats, target);
        bool emptied = false, ready = false, queued = false;
        int ticket = 0;
        try
        {
            try
            {
                if (!valid() || !target.Same || !EmptyClipboard()) return PasteResult.Cancelled;
                emptied = true;
                published = true;
                ticket = ++token;
                current?.Pending.Clear();
                current = item;
                marked = Put(marker, item.Id);
                // Publish the Windows privacy flags eagerly, before advertising
                // any template format. Do not send Ctrl+V if a flag failed.
                ready = marked && Put(exclude, Excluded) && Put(history, Disabled) &&
                    Put(cloud, Disabled) && formats.Keys.All(Offer);
            }
            finally
            {
                CloseClipboard();
                // Publication can advance the sequence at CloseClipboard.
                // Owner + marker must still agree before either paste or restore.
                if (emptied) sequence = GetClipboardSequenceNumber();
            }
            if (!ready || !OwnsClipboard()) return PasteResult.Cancelled;
            item.Sent = true;
            var result = await submit(() => valid() && OwnsClipboard());
            queued = result.PasteQueued;
            return result.Accepted ? PasteResult.Accepted : PasteResult.Cancelled;
        }
        finally
        {
            if (emptied)
            {
                item.Sent = queued;
                _ = RestoreAfter(ticket, item, Math.Clamp(delay, 0, 5000));
            }
            else if (!reuse) saved = null;
        }
    }
    async Task RestoreAfter(int ticket, Publication item, int delay)
    {
        try
        {
            if (item.Sent)
            {
                // A successful SendInput only queues Ctrl+V. Start the grace
                // period at the read, not at the moment we queued the keys.
                try { await item.Read.Task.WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (TimeoutException) { if (token == ticket) TraceLog.Write("clipboard", "unconfirmed-read"); }
                if (ticket != token || disposed) return;
                // Let the recipient close all formats and complete an immediate
                // copy before competing for OpenClipboard. This is after paste,
                // never a delay on text insertion or an explicit user paste.
                await Task.Delay(Math.Max(48, delay));
            }
            // Opening the clipboard can fail while the recipient is still
            // reading. Back off without blocking input. Stop on supersession.
            int retryMs = 8;
            for (int attempt = 0; attempt < 32 && token == ticket && !disposed; attempt++)
            {
                if (Restore()) return;
                if (retryMs == 8) TraceLog.Write("clipboard", "restore-pending");
                await Task.Delay(retryMs);
                retryMs = Math.Min(retryMs * 2, 1000);
            }
            if (token == ticket && !disposed) TraceLog.Write("clipboard", "restore-timeout");
        }
        catch (Exception ex) { TraceLog.Fault("restore", ex); }
    }
    bool Restore()
    {
        if (saved == null) return true;
        // A user copy may still have the clipboard open. Don't compete for
        // the lock if our publication is already gone.
        if (published && GetClipboardOwner() != owner)
        {
            current = null;
            saved = null;
            published = false;
            TraceLog.Write("clipboard", "new-owner-or-sequence");
            return true;
        }
        if (!OpenClipboard(owner)) return false;
        try
        {
            if (!OwnsOpenClipboard()) { current = null; saved = null; TraceLog.Write("clipboard", "new-owner-or-sequence"); return true; }
            if (!EmptyClipboard()) return false;
            current?.Pending.Clear();
            current = null; marked = false;
            bool ok = true;
            foreach (var pair in saved) ok &= Put(pair.Key, pair.Value);
            sequence = GetClipboardSequenceNumber();
            TraceLog.Write("clipboard", ok ? "restored" : "restore-failed");
            if (ok) saved = null;
            return ok;
        }
        finally
        {
            CloseClipboard();
            if (saved == null) published = false;
        }
    }
    public void Dispose()
    {
        disposed = true;
        requests.CompleteAdding();
        token++;
        if (!Restore()) TraceLog.Write("clipboard", "busy-on-exit");
    }
}
