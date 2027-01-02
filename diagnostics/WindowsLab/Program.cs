using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;


internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new LabWindow());
    }
}

internal sealed class LabWindow : Form, IMessageFilter
{
    const int Signal = 0x8000 + 50;
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetFocus();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", ExactSpelling = true)] static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort vk;
        [FieldOffset(12)] public uint flags;
        [FieldOffset(24)] public nuint extra;
    }
    readonly string dir = Path.Combine(AppContext.BaseDirectory, "diagnostics");
    readonly ComboBox stage = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 125 };
    readonly Label state = new() { AutoSize = true, Text = "Готов к запуску" };
    readonly Label counter = new() { AutoSize = true, ForeColor = Color.DarkRed };
    readonly TextBox single = new() { Width = 670, PlaceholderText = "Обычное поле" };
    readonly TextBox multi = new() { Width = 670, Height = 85, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical };
    readonly RichTextBox rich = new() { Width = 670, Height = 80, DetectUrls = false };
    readonly TextBox chat = new() { Width = 670, PlaceholderText = "Локальный чат. Любой Enter здесь считается ошибкой." };
    readonly Button start = new() { Text = "Запустить", AutoSize = true };
    readonly Button stop = new() { Text = "Остановить", AutoSize = true, Enabled = false };
    readonly CheckBox longRun = new() { Text = "Фон 60 мин", AutoSize = true };
    readonly CheckBox cycles = new() { Text = "20 запусков", AutoSize = true };
    readonly Button stress = new() { Text = "Нагрузка в поле чата", AutoSize = true, Enabled = false };
    CancellationTokenSource? run, input;
    Process? child;
    nint main;
    bool menu;
    int downs, ups, sent, injected, choices, replacements;
    readonly object sync = new();
    readonly string log = $"lab-{DateTime.UtcNow:yyyyMMdd-HHmmss}.log";
    public LabWindow()
    {
        Text = "ConText · стенд Windows x64";
        Font = new Font("Segoe UI", 10);
        ClientSize = new(755, 640);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, Padding = new(16), WrapContents = false, AutoScroll = true };
        Controls.Add(panel);
        stage.Items.AddRange(["idle", "off", "pass", "decode", "translate", "match", "full"]);
        stage.SelectedIndex = 0;
        var tools = new FlowLayoutPanel { AutoSize = true };
        tools.Controls.AddRange([stage, start, stop, cycles, longRun]);
        panel.Controls.Add(tools);
        panel.Controls.Add(state);
        panel.Controls.Add(new Label { AutoSize = true, Text = "full   •   zzx → OK     zzg → список     zzm → две строки     zzr → жирный     zzl → 10 000 знаков" });
        panel.Controls.Add(single);
        panel.Controls.Add(multi);
        panel.Controls.Add(rich);
        if (clipboardTest && Environment.GetCommandLineArgs().Contains("--multiline"))
        {
            int height = chat.Height;
            chat.Multiline = true;
            chat.Height = height;
        }
        panel.Controls.Add(chat);
        panel.Controls.Add(counter);
        var controls = new FlowLayoutPanel { AutoSize = true };
        controls.Controls.Add(stress);
        foreach (var (name, code) in new[] { ("Показать ConText", 1), ("Свернуть", 2), ("Звук вкл/выкл", 3) })
        {
            var action = new Button { Text = name, AutoSize = true };
            action.Click += (_, _) =>
            {
                if (input == null && child is { HasExited:false } && IsChild(main, child))
                    PostMessageW(main, Signal + 2, code, 0);
            };
            controls.Controls.Add(action);
        }
        panel.Controls.Add(controls);
        panel.Controls.Add(new Label { AutoSize = true, Text = "Нагрузка использует SendInput. Только в отдельном сеансе с EN/RU.\nEsc или смена активного окна прекращает тест. Содержимое полей не записывается." });
        start.Click += async (_, _) => await Run();
        stop.Click += (_, _) => { input?.Cancel(); run?.Cancel(); };
        stress.Click += async (_, _) => await Stress();
        Deactivate += (_, _) => input?.Cancel();
        chat.LostFocus += (_, _) => input?.Cancel();
        FormClosing += (_, e) =>
        {
            if (run != null) { e.Cancel = true; input?.Cancel(); run.Cancel(); return; }
            Application.RemoveMessageFilter(this);
        };
        Application.AddMessageFilter(this);
        Count();
    }
    void Count() => counter.Text = $"Enter в чате     нажатий {downs}     отпусканий {ups}     отправок {sent}";
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(nint h);
    static readonly uint lease = RegisterClipboardFormat("ConText.Lease.v1");
    static readonly uint exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    static readonly uint history = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    static readonly uint cloud = RegisterClipboardFormat("CanUploadToCloudClipboard");
    static byte[] ClipboardBlock(uint format)
    {
        var h = GetClipboardData(format);
        if (h == 0 || GlobalSize(h) is 0 or > 1000000) throw new InvalidOperationException();
        var p = GlobalLock(h);
        if (p == 0) throw new InvalidOperationException();
        try
        {
            var bytes = new byte[(int)GlobalSize(h)];
            Marshal.Copy(p, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(h); }
    }
    bool holdRead, anonymousRead;
    void ProbeRead()
    {
        // Only in the isolated fixture. Read multiple formats from the same
        // open clipboard and keep it locked beyond the old cleanup deadline.
        if (!OpenClipboard(anonymousRead ? 0 : chat.Handle)) throw new InvalidOperationException();
        string value;
        try
        {
            if (BitConverter.ToInt32(ClipboardBlock(history)) != 0 || BitConverter.ToInt32(ClipboardBlock(cloud)) != 0)
                throw new InvalidOperationException();
            value = Encoding.Unicode.GetString(ClipboardBlock(13)).TrimEnd('\0');
            var html = Encoding.UTF8.GetString(ClipboardBlock(RegisterClipboardFormat("HTML Format")));
            var rtf = Encoding.Latin1.GetString(ClipboardBlock(RegisterClipboardFormat("Rich Text Format")));
            if (!html.Contains("Тест") || !rtf.StartsWith(@"{\rtf")) throw new InvalidOperationException();
            if (holdRead) Thread.Sleep(1450);
        }
        finally { CloseClipboard(); }
        if (!OwnsChat() || input is not { IsCancellationRequested:false }) throw new OperationCanceledException();
        chat.SelectedText = value;
    }
    int readDelay, pasteCount;
    bool ignorePaste, manualCheck;
    public bool PreFilterMessage(ref Message m)
    {
        if (m.HWnd == chat.Handle && m.Msg == 256 && m.WParam == 86 && input != null &&
            !manualCheck && clipboardTest && (ModifierKeys & Keys.Control) != 0)
        {
            pasteCount++;
            if (!IsClipboardFormatAvailable(lease) || !IsClipboardFormatAvailable(exclude) ||
                !IsClipboardFormatAvailable(history) || !IsClipboardFormatAvailable(cloud))
            {
                Log("missing clipboard privacy flags");
                input.Cancel();
                return true;
            }
            if (ignorePaste) return true;
            if (holdRead || anonymousRead)
            {
                try { ProbeRead(); }
                catch (Exception ex) { Log("probe " + ex.GetType().Name); input?.Cancel(); }
                return true;
            }
            // Simulate an application that handles Ctrl+V late. Only the test recipient waits.
            if (readDelay > 0) Thread.Sleep(readDelay);
            if (input.IsCancellationRequested || !OwnsChat()) return true;
        }
        if (m.Msg == 256 && m.WParam == 27 && input != null) input.Cancel();
        if (m.HWnd != chat.Handle || m.WParam != 13 || m.Msg is not (256 or 257 or 260 or 261)) return false;
        if (m.Msg is 256 or 260) { downs++; sent++; chat.Clear(); }
        else ups++;
        Count();
        Log($"ERROR Enter down={downs} up={ups} sent={sent}");
        input?.Cancel();
        return true;
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Signal && child != null && GetWindowThreadProcessId(m.WParam, out uint pid) != 0 && pid == child.Id)
        {
            if (m.LParam == 1) main = m.WParam;
            if (m.LParam == 2) menu = true;
            return;
        }
        base.WndProc(ref m);
    }
    void Log(string value)
    {
        try
        {
            lock (sync)
            {
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, log);
                if (!File.Exists(file) || new FileInfo(file).Length < 2_000_000)
                    File.AppendAllText(file, $"{DateTimeOffset.Now:O} tid={Environment.CurrentManagedThreadId} {value}\r\n", Encoding.UTF8);
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
    }
    static bool IsChild(nint hwnd, Process p) => hwnd != 0 && GetWindowThreadProcessId(hwnd, out var id) != 0 && id == p.Id;
    async Task MonitorChild(Process p, TimeSpan limit, CancellationToken token)
    {
        // This thread is independent of both window message loops. Never enumerate or kill by name.
        var timer = Stopwatch.StartNew();
        try
        {
            while (!p.HasExited && !token.IsCancellationRequested && timer.Elapsed < limit)
            {
                p.Refresh();
                Log($"pid={p.Id} elapsed_ms={timer.ElapsedMilliseconds} CPU_ms={p.TotalProcessorTime.TotalMilliseconds:F2} WS={p.WorkingSet64} private={p.PrivateMemorySize64} threads={p.Threads.Count} handles={p.HandleCount}");
                if (p.PrivateMemorySize64 > 768L * 1024 * 1024 || p.HandleCount > 6000) { Log("resource limit"); break; }
                if (p.WaitForExit(1000)) break;
            }
        }
        catch (Exception ex) { Log("monitor " + ex.GetType().Name); }
        finally
        {
            if (!p.HasExited)
            {
                nint hwnd = Volatile.Read(ref main);
                if (IsChild(hwnd, p)) PostMessageW(hwnd, Signal + 1, 0, 0);
                if (!p.WaitForExit(4500)) { Log("watchdog terminating its child"); p.Kill(false); p.WaitForExit(3000); }
            }
            if (p.HasExited) Log($"pid={p.Id} exit=0x{p.ExitCode:X8} duration_ms={timer.ElapsedMilliseconds}");
        }
    }
    async Task Run()
    {
        if (run != null || input != null) return;
        using var cts = new CancellationTokenSource();
        run = cts;
        start.Enabled = cycles.Enabled = longRun.Enabled = stage.Enabled = false;
        stop.Enabled = true;
        string mode = (string)stage.SelectedItem!;
        int count = cycles.Checked ? 20 : 1;
        var limit = TimeSpan.FromSeconds(count > 1 ? 25 : longRun.Checked ? 3620 : 240);
        downs = ups = sent = 0; Count();
        try
        {
            Log($"OS={Environment.OSVersion.Version} x64={Environment.Is64BitProcess} .NET={Environment.Version} mode={mode} runs={count}");
            for (int i = 1; i <= count && !cts.IsCancellationRequested; i++)
            {
                state.Text = $"Запуск {i}/{count} · {mode}";
                main = 0;
                var exe = Path.Combine(AppContext.BaseDirectory, "ConText.exe");
                var started = Stopwatch.StartNew();
                using var p = Process.Start(new ProcessStartInfo(exe, $"--tray --diagnostics --lab={Handle},{Environment.ProcessId},{mode}{(clipboardTest ? " --clipboard-fixture" : "")}") { UseShellExecute = false })!;
                child = p;
                using var stopChild = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                var monitor = Task.Run(() => MonitorChild(p, limit, stopChild.Token));
                try
                {
                    while (main == 0 && !monitor.IsCompleted && !cts.IsCancellationRequested && started.ElapsedMilliseconds < 15000) await Task.Delay(25);
                    if (main == 0) { Log("not ready"); break; }
                    Log($"ready run={i} ms={started.ElapsedMilliseconds}");
                    state.Text = $"Работает · {mode} · PID {p.Id} · {i}/{count}";
                    if (count > 1)
                    {
                        if (IsChild(main, p)) PostMessageW(main, Signal + 2, 1, 0);
                        await Task.Delay(1100);
                        if (IsChild(main, p)) PostMessageW(main, Signal + 2, 2, 0);
                        await Task.Delay(450);
                    }
                    else
                    {
                        stress.Enabled = mode == "full" && !longRun.Checked;
                        single.Focus();
                        await monitor;
                    }
                }
                finally
                {
                    input?.Cancel(); stress.Enabled = false; stopChild.Cancel();
                    await monitor;
                    if (p.HasExited) state.Text = $"Запуск {i}/{count} · код завершения 0x{p.ExitCode:X8} · журнал /diagnostics";
                    child = null;
                }
                if (!p.HasExited || p.ExitCode != 0) break;
            }
        }
        catch (Exception ex) { Log("run " + ex.GetType().Name); state.Text = ex.GetType().Name; }
        finally
        {
            child = null; run = null; main = 0;
            start.Enabled = cycles.Enabled = longRun.Enabled = stage.Enabled = true;
            stop.Enabled = stress.Enabled = false;
        }
    }
    bool OwnsChat() => GetForegroundWindow() == Handle && GetFocus() == chat.Handle && child is { HasExited:false }
        && IsChild(main, child);
    bool FocusedChat() => OwnsChat() && !new[] {16,17,18,91,92}.Any(k => GetAsyncKeyState(k) < 0);
    void SendKeysChecked(string keys, CancellationToken token, bool extended = false, bool shift = false, int arrowRepeat = 1)
    {
        var batch = new List<Input>();
        void Shift(bool down) => batch.Add(new Input { type = 1, vk = 160, flags = down ? 0u : 2u, extra = 0x4C414231 });
        bool held = shift;
        if (held) Shift(true);
        foreach (char vk in keys)
        {
            if (held && vk == 32) { Shift(false); held = false; }
            int repeat = vk == 13 ? 4 : (vk == (char)38 || vk == (char)40) ? arrowRepeat : 1;
            for (int i = 0; i <= repeat; i++) batch.Add(new Input
            {
                type = 1, vk = vk, flags = (extended ? 1u : 0) | (i == repeat ? 2u : 0), extra = 0x4C414231
            });
        }
        if (held) Shift(false);
        var events = batch.ToArray();
        token.ThrowIfCancellationRequested();
        if (!FocusedChat()) throw new OperationCanceledException();
        if (SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) != events.Length) throw new InvalidOperationException();
        injected += events.Length;
    }
    async Task WaitFor(Func<bool> done, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        // A target can receive the entire text before Ctrl-up in the same
        // Ctrl+V batch. Wait without sending input until modifiers are up.
        // Always abort immediately if the test no longer owns focus.
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!OwnsChat()) throw new OperationCanceledException();
            if (done() && FocusedChat()) return;
            if (timer.ElapsedMilliseconds > 1700) throw new TimeoutException();
            await Task.Delay(10, token);
        }
    }
    // Stop the clock on the actual change of the receiving control, not on SendInput return.
    async Task Measure(string category, string keys, string expected, int count, CancellationToken token, int split = 0, bool shift = false)
    {
        var times = new double[count];
        // Prefix outside the abbreviation exposes a stray second Backspace.
        string prefix = category is "english-space" or "english-shift-space" or "rich-space" ? "123 " : "";
        expected = prefix + expected;
        for (int i = 0; i < count; i++)
        {
            chat.Clear();
            if (prefix.Length != 0)
            {
                chat.Text = prefix;
                chat.Select(prefix.Length, 0);
            }
            if (split > 0)
            {
                SendKeysChecked(keys[..split], token, shift: shift);
                if (category == "last-key")
                {
                    await WaitFor(() => chat.TextLength == split, token);
                    await Task.Delay(35, token);
                }
                else await WaitFor(() => menu && chat.TextLength == split, token);
            }
            long start = 0;
            var changed = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Received(object? sender, EventArgs args)
            {
                if (start != 0 && chat.Text == expected && OwnsChat())
                    changed.TrySetResult(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            chat.TextChanged += Received;
            try
            {
                start = Stopwatch.GetTimestamp();
                SendKeysChecked(keys[split..], token, shift: shift);
                times[i] = await changed.Task.WaitAsync(TimeSpan.FromMilliseconds(1700), token);
            }
            catch (TimeoutException)
            {
                Log($"timeout {category} iteration={i+1} empty={chat.TextLength == 0} targetWithExtra={chat.Text.Contains(expected.TrimEnd())}");
                throw;
            }
            finally { chat.TextChanged -= Received; menu = false; }
            // A paste raises TextChanged before Windows finishes the batch.
            await WaitFor(() => true, token);
            // Let the receiver drain trailing key-ups outside the measured interval.
            if (category is "rich" or "rich-space" || prefix.Length != 0)
            {
                await Task.Delay(35, token);
                if (chat.Text != expected) throw new InvalidOperationException("late edit");
            }
        }
        var first = times[0];
        Array.Sort(times);
        Log(FormattableString.Invariant($"visible {category} n={count} first_ms={first:F2} median_ms={times[count/2]:F2} p95_ms={times[(int)Math.Ceiling(count*.95)-1]:F2} p99_ms={times[(int)Math.Ceiling(count*.99)-1]:F2} max_ms={times[^1]:F2}"));
    }
    readonly bool clipboardTest = Environment.GetCommandLineArgs().Contains("--clipboard");
    async Task VerifyClipboard(CancellationToken token)
    {
        const string original = "Исходное сообщение 104", newer = "Новая копия 104";
        if (!FocusedChat() || Clipboard.GetDataObject()?.GetFormats().Length != 0)
            throw new InvalidOperationException("Needs an isolated empty clipboard");
        void Copy(string value)
        {
            token.ThrowIfCancellationRequested();
            if (!FocusedChat()) throw new OperationCanceledException();
            chat.Text = value; chat.SelectAll(); chat.Copy(); chat.Clear();
            if (Clipboard.GetText() != value) throw new InvalidOperationException();
        }
        async Task VerifyManualPaste(string expected)
        {
            if (!FocusedChat()) throw new OperationCanceledException();
            chat.Clear();
            manualCheck = true;
            try
            {
                Input[] events = [
                    new() { type = 1, vk = 17, extra = 0x4C414231 },
                    new() { type = 1, vk = 86, extra = 0x4C414231 },
                    new() { type = 1, vk = 86, flags = 2, extra = 0x4C414231 },
                    new() { type = 1, vk = 17, flags = 2, extra = 0x4C414231 }];
                token.ThrowIfCancellationRequested();
                if (!FocusedChat() || SendInput(4, events, Marshal.SizeOf<Input>()) != 4)
                    throw new InvalidOperationException();
                injected += 4;
                await WaitFor(() => chat.Text == expected, token);
                await Task.Delay(50, token);
                if (chat.Text != expected) throw new InvalidOperationException();
                Log("manual Ctrl+V exact once");
            }
            finally { manualCheck = false; }
        }
        await Measure("empty", "ZZX", "OK", 1, token);
        replacements++;
        var cleanup = Stopwatch.StartNew();
        await WaitFor(() => !IsClipboardFormatAvailable(lease), token);
        if (IsClipboardFormatAvailable(13) || Clipboard.GetDataObject()?.GetFormats().Length != 0 || cleanup.ElapsedMilliseconds > 250)
            throw new InvalidOperationException();
        Log($"clipboard empty restored in {cleanup.ElapsedMilliseconds} ms after text arrived");
        Copy(original);
        Log("clipboard seeded");
        pasteCount = 0;
        await Measure("plain", "ZZX", "OK", 3, token);
        await Measure("legacy-clip", "ZZC", "Только шаблон", 1, token);
        await Measure("imported", "GHJVJ1", "Promo", 1, token);
        replacements += 5;
        chat.Clear();
        SendKeysChecked("ZZB", token);
        await Task.Delay(550, token);
        if (!FocusedChat() || pasteCount != 5 || !chat.Text.Equals("zzb", StringComparison.OrdinalIgnoreCase)
            || Clipboard.GetText() != original) throw new InvalidOperationException();
        Log("clipboard plain, legacy and imported exact, token-only abbreviation preserved, one paste per answer");
        foreach (int delay in new[] { 0, 650, 1200 })
        {
            readDelay = delay; pasteCount = 0;
            chat.Clear();
            SendKeysChecked("ZZR", token);
            await Task.Delay(delay + 180, token);
            if (!FocusedChat()) throw new OperationCanceledException();
            Log($"clipboard lag_ms={delay} paste_count={pasteCount} template={chat.Text == "Тест"} old={chat.Text == original}");
            if (chat.Text != "Тест" || pasteCount != 1) throw new InvalidOperationException();
            replacements++;
            await Task.Delay(500, token);
            if (Clipboard.GetText() != original) throw new InvalidOperationException();
            Log("clipboard original restored");
        }
        readDelay = 0;
        await Measure("rich", "ZZR", "Тест", 20, token);
        replacements += 20;
        await WaitFor(() => !IsClipboardFormatAvailable(lease), token);
        await Task.Delay(550, token);
        if (Clipboard.GetText() != original) throw new InvalidOperationException();
        Log("clipboard original restored after burst");
        holdRead = true;
        try
        {
            chat.Clear();
            SendKeysChecked("ZZR", token);
            await Task.Delay(1650, token);
            await WaitFor(() => !IsClipboardFormatAvailable(lease), token);
            if (chat.Text != "Тест" || Clipboard.GetText() != original) throw new InvalidOperationException();
            replacements++;
            Log("clipboard privacy flags, HTML and RTF, original restored after 1450 ms lock");
        }
        finally { holdRead = false; }
        await Measure("long", "ZZL", new string('A', 10000), 1, token);
        await Task.Delay(550, token);
        if (Clipboard.GetText() != original) throw new InvalidOperationException();
        replacements++;
        Log("clipboard original restored after long text");
        if (chat.Multiline)
        {
            readDelay = 650;
            await Measure("multiline", "ZZM", "Привет 👋\r\nHello", 1, token);
            replacements++;
            readDelay = 0;
            await Task.Delay(550, token);
            if (Clipboard.GetText() != original) throw new InvalidOperationException();
            Log("clipboard multiline emoji exact, original restored");
        }
        chat.Clear(); pasteCount = 0;
        ignorePaste = true;
        try
        {
            SendKeysChecked("ZZR", token);
            await Task.Delay(3800, token);
            if (!FocusedChat() || pasteCount != 1 || chat.TextLength != 0 || Clipboard.GetText() != original)
                throw new InvalidOperationException();
            Log("clipboard original restored after ignored paste");
        }
        finally { ignorePaste = false; }
        anonymousRead = true;
        try
        {
            await Measure("anonymous", "ZZR", "Тест", 1, token);
            replacements++;
            await Task.Delay(3250, token);
            if (!FocusedChat() || IsClipboardFormatAvailable(lease) || Clipboard.GetText() != original)
                throw new InvalidOperationException();
            Log("clipboard original restored after anonymous read");
            await Measure("anonymous", "ZZR", "Тест", 1, token);
            replacements++;
            await VerifyManualPaste(original);
            await Measure("anonymous", "ZZR", "Тест", 1, token);
            replacements++;
            Copy(newer);
            await VerifyManualPaste(newer);
            await Task.Delay(3250, token);
        }
        finally { anonymousRead = false; }
        if (Clipboard.GetText() != newer) throw new InvalidOperationException();
        Log("clipboard newer copy preserved");
        // The isolated fixture is the only writer. Leave the clipboard locked
        // past the open deadline, then simulate a non-serializable owner format.
        pasteCount = 0;
        if (!FocusedChat() || !OpenClipboard(Handle)) throw new InvalidOperationException();
        try { await Measure("clipboard-busy", "ZZR", "Тест", 1, token); }
        finally { CloseClipboard(); }
        if (pasteCount != 0 || Clipboard.GetText() != newer) throw new InvalidOperationException();
        if (!FocusedChat() || !OpenClipboard(Handle)) throw new InvalidOperationException();
        try
        {
            if (!EmptyClipboard()) throw new InvalidOperationException();
            SetClipboardData(128, 0); // CF_OWNERDISPLAY
        }
        finally { CloseClipboard(); }
        if (!IsClipboardFormatAvailable(128)) throw new InvalidOperationException();
        uint before = GetClipboardSequenceNumber();
        await Task.Delay(13000, token);
        await Measure("idle-owner-display", "ZZX", "OK", 2, token);
        await Task.Delay(80, token);
        if (chat.Text != "OK" || pasteCount != 0 || GetClipboardSequenceNumber() != before ||
            !IsClipboardFormatAvailable(128)) throw new InvalidOperationException();
        Copy(newer);
        await Measure("clipboard-recovered", "ZZX", "OK", 1, token);
        await WaitFor(() => !IsClipboardFormatAvailable(lease), token);
        if (pasteCount != 1 || Clipboard.GetText() != newer) throw new InvalidOperationException();
        replacements += 4;
        Log("clipboard locked, idle, unsupported format and automatic recovery passed");
        if (downs != 0 || ups != 0 || sent != 0) throw new InvalidOperationException();
    }
    async Task Stress()
    {
        if (run == null || input != null || child == null) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(run.Token);
        cancel.CancelAfter(TimeSpan.FromSeconds(180));
        var token = cancel.Token;
        stress.Enabled = false;
        chat.Focus(); chat.Clear();
        input = cancel;
        injected = choices = replacements = downs = ups = sent = 0; Count();
        try
        {
            await Task.Delay(250, token);
            if (Environment.GetCommandLineArgs().Contains("--speed"))
            {
                await Measure("last-key", "VPN", "Tunnel", 50, token, 2, shift: true);
                await Measure("english", "VPS", "Tunnel", 40, token);
                await Measure("english-shift", "VPN", "Tunnel", 40, token, shift: true);
                await Measure("english-shift-space", "VPN ", "Tunnel ", 40, token, shift: true);
                await Measure("english-space", "VPS ", "Tunnel ", 40, token);
                // Clearing the test control from code does not send a navigation
                // key. Signal a fresh caret between independent negative cases.
                void FreshField()
                {
                    chat.Clear();
                    SendKeysChecked(((char)Keys.End).ToString(), token);
                }
                foreach (string raw in new[] { "WORDZZX", "0ZZX", "XZZG", "AGHJVJ1", "XZZP1", "ZZZZX" })
                {
                    FreshField();
                    menu = false;
                    SendKeysChecked(raw, token);
                    await Task.Delay(480, token);
                    if (!FocusedChat() || chat.Text != raw.ToLowerInvariant() || menu)
                        throw new InvalidOperationException("word boundary");
                }
                Log("left word boundary unchanged n=6");
                FreshField();
                await Measure("word-start", "A ZZX", "a OK", 1, token);
                // Negative cases must leave the original letters and space intact.
                foreach (var raw in new[] { "vpn", "Vpn", "vPn", "VpN", "vpn ", "Vpn ", "VPS", "Vps", "GHJVJ1" })
                {
                    FreshField();
                    foreach (char ch in raw)
                        SendKeysChecked(char.ToUpperInvariant(ch).ToString(), token, shift: char.IsUpper(ch));
                    await WaitFor(() => chat.Text == raw, token);
                    await Task.Delay(250, token);
                    if (chat.Text != raw || menu) throw new InvalidOperationException("case mismatch expanded");
                }
                Log("case mismatches unchanged n=9");
                FreshField();
                await Measure("rich-space", "ZZR ", "Тест ", 15, token);
                await Measure("longer-alias", "ZZP1", "Extended", 20, token);
                if (downs != 0 || ups != 0 || sent != 0) throw new InvalidOperationException();
                Log("stress PASS");
                return;
            }
            if (clipboardTest)
            {
                await VerifyClipboard(token);
                Log("stress PASS");
                return;
            }
            if (!Environment.GetCommandLineArgs().Contains("--response"))
            {
                for (int i = 0; i < 100; i++)
                {
                    chat.Clear();
                    SendKeysChecked(new string('A', 50), token);
                    await WaitFor(() => chat.TextLength == 50, token);
                }
                SendKeysChecked(((char)Keys.End).ToString(), token);
                for (int i = 0; i < 1000; i++)
                {
                    chat.Clear(); SendKeysChecked("ZZX", token);
                    await WaitFor(() => chat.Text == "OK", token);
                    replacements++;
                }
                for (int i = 0; i < 100; i++)
                {
                    menu = false; chat.Clear(); SendKeysChecked("ZZG", token);
                    await WaitFor(() => menu && chat.TextLength == 3, token);
                    SendKeysChecked("\r", token, (i & 1) != 0);
                    try { await WaitFor(() => chat.Text == "One", token); }
                    catch (TimeoutException)
                    {
                        Log($"menu timeout empty={chat.TextLength == 0} unchanged={chat.Text == "zzg"} second={chat.Text == "Two"}");
                        throw;
                    }
                    choices++;
                }
                foreach (var test in new[] { (Key: Keys.Down, Count: 11), (Key: Keys.Up, Count: 9) })
                {
                    menu = false; chat.Clear(); SendKeysChecked("ZZG", token);
                    await WaitFor(() => menu && chat.TextLength == 3, token);
                    SendKeysChecked(((char)test.Key).ToString(), token, extended:true, arrowRepeat:test.Count);
                    await Task.Delay(90, token);
                    SendKeysChecked("\r", token);
                    await WaitFor(() => chat.Text == "Two", token);
                    Log($"typematic {test.Key} PASS");
                }
                await Task.Delay(250, token);
                menu=false; chat.Clear(); SendKeysChecked("ZZN", token);
                await WaitFor(() => menu && chat.TextLength == 3, token);
                SendKeysChecked(new string([(char)Keys.Right,(char)Keys.Left]), token, extended:true);
                SendKeysChecked("\r", token);
                await Task.Delay(100, token);
                SendKeysChecked("\r", token);
                await WaitFor(() => chat.Text == "Nested", token);
                Log("nested navigation PASS");
                state.Text = "Проверка отклика";
                Log($"base events={injected} expansions={replacements} choices={choices} EnterDown={downs} EnterUp={ups}");
            }
            await Measure("plain", "ZZX", "OK", 100, token);
            await Measure("rich", "ZZR", "Тест", 20, token);
            await Measure("prefix", "ZZP", "Prefix", 10, token);
            await Measure("continued", "ZZP1", "Extended", 20, token);
            await Measure("group-digit", "GHJVJ1", "Promo", 20, token, 5);
            await Measure("group-burst", "GHJVJ1", "Promo", 20, token);
            await Measure("group-long", "GHJVJ20", "Long", 20, token);
            await Measure("group-short", "GHJVJ2", "Short", 10, token);
            await Measure("space", "GHJVJ2 ", "Short ", 10, token);
            if (downs != 0 || ups != 0 || sent != 0) throw new InvalidOperationException();
            state.Text = $"Пройдено · событий {injected} · измерений отклика 230";
            Log("stress PASS");
        }
        catch (Exception ex) { state.Text = "Нагрузка остановлена · " + ex.GetType().Name; Log("stress STOP " + ex.GetType().Name); }
        finally
        {
            Log($"events={injected} expansions={replacements} choices={choices} EnterDown={downs} EnterUp={ups}");
            input = null; stress.Enabled = child is { HasExited:false };
        }
    }
}
