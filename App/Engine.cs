using System.Runtime.InteropServices;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Diagnostics;
using static ConText.Native;

namespace ConText;

internal sealed class Engine : IDisposable
{
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Hook keyboard, mouse;
    readonly EventProc change;
    readonly MenuGate gate = new();
    readonly KeyTranslator translator = new();
    readonly ClipboardLease clip;
    internal void RenderClipboard(uint format) => clip.Render(format);
    readonly nint owner;
    readonly Thread thread;
    readonly ManualResetEventSlim started = new();
    readonly Dictionary<int, Action> actions = [];
    Dispatcher pump = null!;
    DispatcherTimer defer = null!;
    volatile SectionPopup? menu;
    Target menuTarget, current;
    Hit? group;
    long userInput, menuStamp, revision, last, configuration, lastCharacter;
    (Target target, Hit hit, long stamp, long start)? pending;
    nint keyHandle, mouseHandle, focusHandle, foregroundHandle, layout;
    int posted, faulted;
    bool retiring, processing, excluded;
    uint filterPid;
    volatile bool suspended, disposed;
    readonly InstantSlot instant = new();
    // Single UI-thread producer. Maximum deletion pairs and one Ctrl+V.
    readonly Input[] pasteBatch = new Input[Native.PasteCapacity];
    TaskCompletionSource? release;
    bool busy;
    (Target target, Hit hit, long stamp, long start, bool tracked)? next;
    Task<bool>? passwordCheck;
    Catalog catalog = null!;
    Catalog inputCatalog = null!;
    Matcher matcher = new(null);
    Matcher? prepared;
    Preferences prefs = new(), inputPrefs = new();
    public event Action<Entry>? Completed;
    public event Action<string>? Warning;
    public event Action? Disabled;
    internal string UserClipboard() => clip.UserText();
    public Action<Target> Quick = null!;
    public Action Toggle = null!;

    public Engine(nint hwnd)
    {
        owner = hwnd; clip = new(hwnd);
        keyboard = Keyboard; mouse = Mouse; change = Changed;
        thread = new Thread(Run) { IsBackground = true, Name = "ConText input" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!started.Wait(TimeSpan.FromSeconds(5)) || pump == null || faulted != 0)
            throw new InvalidOperationException("Не запущен поток ввода.");
    }
    void Run()
    {
        try
        {
            // Prioritize only the short-lived work in the hook message loop.
            // Leave UI, rendering, SQLite, conversion and clipboard I/O at normal priority.
            if (Environment.ProcessorCount > 1)
            {
                try { Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; }
                catch (ThreadStateException ex) { TraceLog.Fault("input-priority", ex); }
            }
            TraceLog.Write("input-priority", Thread.CurrentThread.Priority.ToString());
            pump = Dispatcher.CurrentDispatcher;
            defer = new DispatcherTimer(DispatcherPriority.Input);
            defer.Tick += (_, _) =>
            {
                defer.Stop();
                if (pending is not { } p) return;
                pending = null;
                if (!Fresh(p.stamp)) return;
                matcher.Reset();
                if (p.hit.Alternatives != null)
                {
                    gate.Show();
                    if (!Post(() => ShowMenu(p.target,p.hit,p.stamp,p.start))) gate.Close();
                }
                else Post(() => Insert(p.target, p.hit, p.stamp, p.start));
            };
            started.Set();
            Dispatcher.Run();
        }
        catch (Exception ex) { Fail(ex); }
        finally
        {
            Unhook();
            GC.KeepAlive(keyboard); GC.KeepAlive(mouse); GC.KeepAlive(change);
        }
    }
    bool Fresh(long stamp) => !disposed && !suspended && stamp == Interlocked.Read(ref revision);
    void Fail(Exception ex)
    {
        if (Interlocked.Exchange(ref faulted, 1) != 0) return;
        suspended = true;
        Interlocked.Increment(ref revision);
        TraceLog.Fault("hook", ex);
        try
        {
            if (pump != null && !pump.HasShutdownStarted) pump.BeginInvoke(DispatcherPriority.Send, Unhook);
            if (!ui.HasShutdownStarted) ui.BeginInvoke(DispatcherPriority.Send, () =>
            {
                if (disposed) return;
                Disabled?.Invoke();
                Warning?.Invoke("Распознавание остановлено. Проверьте диагностику и перезапустите ConText.");
            });
        }
        catch (Exception failure) { TraceLog.Fault("disable", failure); }
    }
    // Backpressure applies only to expansions/menu commands, never to ordinary typing.
    bool Post(Action action)
    {
        if (disposed || ui.HasShutdownStarted) return false;
        if (Interlocked.Increment(ref posted) > 32)
        {
            Interlocked.Decrement(ref posted);
            Fail(new InvalidOperationException("Queue limit"));
            return false;
        }
        ui.BeginInvoke(DispatcherPriority.Send, () =>
        {
            try { if (!disposed && faulted == 0) action(); }
            catch (Exception ex) { Fail(ex); }
            finally { Interlocked.Decrement(ref posted); }
        });
        return true;
    }
    void Changed(nint hook, uint evt, nint w, int obj, int child, uint tid, uint time)
    {
        try
        {
            if (disposed || suspended) return;
            if (evt == 3 || w == current.Focus || w == Current().Focus)
            {
                Invalidate();
                if (evt == 3) { clip.UserActivity(Post, true); UpdateFilter(); }
            }
        }
        catch (Exception ex) { Fail(ex); }
    }
    void UpdateFilter()
    {
        // WinEvent notification / configuration only. No process lookups on a keystroke.
        var t = Current(); filterPid = t.Pid;
        if (!t.Valid || (inputPrefs.Exclusions.Length == 0 && inputPrefs.Games.Length == 0)) { excluded = false; return; }
        string path = t.ProcessPath();
        excluded = path.Length == 0 || Matches(path, inputPrefs.Games) || Matches(path, inputPrefs.Exclusions);
    }
    void Invalidate()
    {
        matcher.Reset();
        lastCharacter = 0;
        instant.Take();
        Interlocked.Exchange(ref release, null)?.TrySetResult();
        pending = null;
        long before = Interlocked.Increment(ref revision) - 1;
        if (gate.Open)
        {
            gate.Close();
            Post(() => { if (menuStamp <= before) Finish(null); });
        }
    }
    void Finish(Entry? choice)
    {
        if (group == null) return;
        var parent = group; group = null;
        menu?.Hide();
        long stamp = menuStamp;
        var target = menuTarget;
        if (!Fresh(stamp)) return;
        pump.BeginInvoke(DispatcherPriority.Send, () =>
        {
            if (!Fresh(stamp)) return;
            gate.Close(); matcher.Reset();
            if (choice != null) Post(() => Insert(target, parent.Pick(choice), stamp));
        });
    }
    void ShowMenu(Target target, Hit hit, long stamp, long start)
    {
        if (!Fresh(stamp)) return;
        group = hit; menuTarget = target; menuStamp = stamp;
        var rows = hit.Alternatives ?? catalog.Menu(hit.Item.Id);
        if (rows.Length == 0 || !target.Same || !Fresh(stamp) || target.Protected() ||
            !Allowed(target, out _)) { Finish(null); return; }
        menu ??= new SectionPopup { Finish = Finish };
        menu.Open(target, rows, catalog.Menu, prefs.MenuPosition);
        if (group != null && Lab.Active) Lab.Signal(owner, 2);
        TraceLog.Write("menu", group == null ? "cancel" : "open", since: start);
    }
    void Manual(Entry e)
    {
        var t = Current();
        long stamp = Interlocked.Read(ref revision);
        if (!e.Folder) { Insert(t, new(e, 0, ""), stamp); return; }
        if (!t.Valid || !Fresh(stamp)) return;
        long start = Stopwatch.GetTimestamp();
        pump.BeginInvoke(DispatcherPriority.Send, () =>
        {
            if (!Fresh(stamp) || keyHandle == 0) return;
            current = t;
            gate.Show();
            Post(() => ShowMenu(t, new(e, 0, ""), stamp, start));
        });
    }
    public void Configure(Catalog data, Preferences settings, bool pause, bool renew = false)
    {
        if (disposed) return;
        bool changed = !ReferenceEquals(data, catalog);
        if (changed) formats.Clear();
        prefs = settings; catalog = data;
        bool active = !pause && (Lab.PassThrough || settings.Hook && data.Library.Items.Any(i =>
            (i.Keys.Length > 0 || i.Folder && i.Hotkey.Length > 0) && data.Active(i)));
        long version = Interlocked.Increment(ref configuration);
        suspended = true;
        Interlocked.Increment(ref revision);
        group = null; menu?.Hide(clearRows:true);
        if (changed) prepared=null;
        var index=active && !Lab.PassThrough ? prepared ??= new Matcher(data) : null;
        if (faulted == 0)
        {
            pump.BeginInvoke(DispatcherPriority.Send, () =>
            {
                try
                {
                    if (disposed || faulted != 0 || version != Interlocked.Read(ref configuration)) return;
                    Invalidate();
                    if (index != null) { index.Reset(); matcher=index; }
                    else if (changed) matcher=new(null);
                    inputCatalog = data; inputPrefs = settings;
                    defer.Interval = TimeSpan.FromMilliseconds(settings.PrefixDelay);
                    retiring = false;
                    if (!active)
                    {
                        if (gate.Held) retiring = true;
                        else Unhook();
                    }
                    else
                    {
                        // A suspended desktop can lose the low-level hooks. Do not
                        // interrupt the key-up belonging to a held menu command.
                        if (renew && !gate.Held && keyHandle != 0) Unhook();
                        if (keyHandle == 0 && faulted == 0) Install();
                    }
                    UpdateFilter();
                    suspended = pause || faulted != 0 || version != Interlocked.Read(ref configuration);
                    if (Lab.Active && faulted == 0) Lab.Signal(owner, 1);
                }
                catch (Exception ex) { Fail(ex); }
            });
        }
        if (active && !Lab.PassThrough && menu == null && data.Library.Items.Any(i => i.Folder && (i.Keys.Length > 0 || i.Hotkey != "")))
        {
            menu = new SectionPopup { Finish = Finish };
            ui.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (!disposed && group == null) menu.Prepare();
            });
        }
        if (changed && active && !Lab.PassThrough && Lab.Stage == "full")
        {
            // Warm the rich-text converter on one small static template at idle.
            // Never evaluate variables or read the clipboard speculatively.
            ui.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (disposed || version != Interlocked.Read(ref configuration) || busy) return;
                var first = data.Library.Items.FirstOrDefault(e => !e.Folder && data.Active(e)
                    && e.Mode != ContentMode.Plain && e.Paste != Paste.Unicode
                    && (e.Paste == Paste.Clipboard || settings.Method != Paste.Unicode)
                    && e.Html is { Length: > 0 and <= 8192 } && e.Text.Length <= 8192 && !e.Text.Contains("{{"));
                if (first == null) return;
                try { Format(first, ""); }
                catch (Exception ex) { TraceLog.Fault("warm-format", ex); }
            });
        }
        ClearKeys();
        void Bind(string key, Action action)
        {
            if (string.IsNullOrWhiteSpace(key)) return;
            int id = 100 + actions.Count;
            if (!TryKey(key, out uint mods, out uint vk) || !RegisterHotKey(owner, id, mods | 0x4000, vk))
            {
                Warning?.Invoke("Недоступно сочетание " + key); return;
            }
            actions.Add(id, action);
        }
        if (Lab.NoHook || Lab.PassThrough || Lab.Active) return;
        Bind(settings.SearchKey, () => Quick(Current())); Bind(settings.PauseKey, Toggle);
        if (!pause) foreach (var e in data.Library.Items.Where(i => (!i.Folder || settings.Hook) && data.Active(i) && i.Hotkey.Length > 0))
            Bind(e.Hotkey, () => Manual(e));
    }
    public static bool TryKey(string value, out uint mods, out uint vk)
    {
        mods = vk = 0;
        try
        {
            var gesture = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(value)!;
            mods = (uint)gesture.Modifiers; vk = (uint)KeyInterop.VirtualKeyFromKey(gesture.Key);
            return vk != 0 && mods != 0;
        }
        catch (Exception ex) { TraceLog.Fault("gesture", ex); return false; }
    }
    public void Hotkey(int id) { if (actions.TryGetValue(id, out var a)) a(); }
    void ClearKeys() { foreach (var id in actions.Keys) UnregisterHotKey(owner, id); actions.Clear(); }
    void Install()
    {
        var module = GetModuleHandle(null);
        // Warm the managed path before time-sensitive low-level callbacks start.
        System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(keyboard);
        System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(mouse);
        translator.Start();
        if (!Lab.PassThrough)
        {
            // Exercise the configured index without dispatching a match.
            matcher.Feed('a'); matcher.Reset();
            gate.Handle(0, false);
            if (Lab.Stage != "decode") translator.TryRead(65, 30, GetKeyboardLayout(0), out _);
            translator.Start();
        }
        void Check(nint handle, string id)
        {
            int error = handle == 0 ? Marshal.GetLastPInvokeError() : 0;
            TraceLog.Write(id, "install", error);
            if (handle == 0) throw new System.ComponentModel.Win32Exception(error);
        }
        keyHandle = SetWindowsHookEx(13, keyboard, module, 0);
        Check(keyHandle, "WH_KEYBOARD_LL");
        if (Lab.PassThrough) return;
        mouseHandle = SetWindowsHookEx(14, mouse, module, 0);
        Check(mouseHandle, "WH_MOUSE_LL");
        focusHandle = SetWinEventHook(0x8005, 0x8005, 0, change, 0, 0, 0);
        Check(focusHandle, "focus");
        foregroundHandle = SetWinEventHook(3, 3, 0, change, 0, 0, 0);
        Check(foregroundHandle, "foreground");
    }
    void Unhook()
    {
        void Remove(ref nint h, string name, bool events = false)
        {
            if (h == 0) return;
            bool ok = events ? UnhookWinEvent(h) : UnhookWindowsHookEx(h);
            int error = ok ? 0 : Marshal.GetLastPInvokeError();
            if (!events && error == 1404) ok = true; // ERROR_INVALID_HOOK_HANDLE, already gone.
            TraceLog.Write(name, ok ? "removed" : "remove-failed", error);
            if (ok) h = 0;
            else { suspended = true; Fail(new InvalidOperationException("Unhook")); }
        }
        Remove(ref keyHandle, "WH_KEYBOARD_LL");
        Remove(ref mouseHandle, "WH_MOUSE_LL");
        Remove(ref focusHandle, "focus", true);
        Remove(ref foregroundHandle, "foreground", true);
        gate.Reset(); retiring = false;
    }
    nint Mouse(int n, nuint w, nint l)
    {
        try
        {
            if (n == 0 && l != 0 && !suspended && w == 0x20a && gate.Open &&
                menu?.ContainsPoint(new(Marshal.ReadInt32(l), Marshal.ReadInt32(l, 4))) == true)
            {
                int delta = Marshal.ReadInt32(l, 8) >> 16;
                long stamp = Interlocked.Read(ref revision);
                Post(() => { if (Fresh(stamp) && stamp == menuStamp) menu?.Wheel(delta); });
                return 1;
            }
            if (n == 0 && l != 0 && !suspended && w is 513 or 516 or 519 or 523)
            {
                Interlocked.Increment(ref userInput);
                if (gate.Open)
                {
                    var point = new System.Drawing.Point(Marshal.ReadInt32(l), Marshal.ReadInt32(l, 4));
                    long stamp = Interlocked.Read(ref revision);
                    Post(() =>
                    {
                        if (Fresh(stamp) && menu?.ContainsPoint(point) != true)
                        {
                            Finish(null);
                            pump.BeginInvoke(DispatcherPriority.Send, () => { if (Fresh(stamp)) Invalidate(); });
                        }
                    });
                }
                else Invalidate();
            }
        }
        catch (Exception ex) { Fail(ex); }
        return CallNextHookEx(0, n, w, l);
    }
    nint Keyboard(int n, nuint w, nint l)
    {
        if (n != 0 || l == 0 || w is not (256 or 257 or 260 or 261) || processing || disposed || Lab.PassThrough)
            return CallNextHookEx(0, n, w, l);
        long start = TraceLog.Enabled ? Stopwatch.GetTimestamp() : 0;
        processing = true;
        try
        {
            var key = Marshal.PtrToStructure<KeyboardData>(l);
            bool down = w is 256 or 260;
            if (down && (uint)key.extra != OwnInput) Interlocked.Increment(ref userInput);
            if (key.Injected && !(Lab.Active && key.extra == Lab.Synthetic && Lab.Alive))
            {
                if ((uint)key.extra == OwnInput)
                {
                    if (key.extra != OwnInput && instant.Suppress(key.extra, Interlocked.Read(ref revision))) return 1;
                }
                else if (down && !suspended) Invalidate();
            }
            else if (key.vkCode <= 255 && HandleKey((int)key.vkCode, key.scanCode, down, key.Extended)) return 1;
        }
        catch (Exception ex) { Fail(ex); }
        finally { processing = false; if (start != 0) TraceLog.Callback(start); }
        return CallNextHookEx(0, n, w, l);
    }
    async void ManualPaste(Target destination, long request, int key, bool shift)
    {
        bool Valid() => Fresh(request) && destination.Same;
        try
        {
            if (!await clip.ReturnUserCopy(Valid) || !Valid()) return;
            if (Modifiers() && !await WaitForRelease(request)) return;
            if (!Valid() || clip.Published || Modifiers()) return;
            ReplayPaste(destination, key, shift);
        }
        catch (Exception ex) { TraceLog.Fault("manual-paste", ex); }
    }
    bool HandleKey(int vk, uint scan, bool down, bool extended)
    {
        if (Lab.Stage is "decode" or "idle") return false;
        if (suspended || retiring || faulted != 0)
        {
            if (!gate.Held) return false;
            gate.Close();
            bool consumed = gate.Handle(vk, down, extended) == Command.Consume;
            if (retiring && !gate.Held) pump.BeginInvoke(DispatcherPriority.Send, () => { if (retiring) Unhook(); });
            return consumed;
        }
        if (down && vk is 17 or 162 or 163 or 16 or 160 or 161)
            clip.UserActivity(Post, false);
        if (down && clip.Published && !gate.Held && !gate.Open &&
            ((vk == 86 && Down(17)) || (vk == 45 && Down(16) && !Down(17))) &&
            !Down(18) && !Down(91) && !Down(92))
        {
            // Never pass a physical paste through while a temporary template
            // is still public. The UI thread restores and replays it once.
            var destination = Current();
            if (destination.Valid)
            {
                bool shift = Down(16);
                Invalidate();
                long request = Interlocked.Read(ref revision);
                gate.BlockUntilUp(vk, extended);
                Post(() => ManualPaste(destination, request, vk, shift));
                return true;
            }
        }
        if (vk is 20 or 144) translator.Toggle(vk, down);
        if (!down && vk is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165)
            Interlocked.Exchange(ref release, null)?.TrySetResult();
        if (gate.Open && down && (vk is 13 or 27 or 37 or 39 or 38 or 40 or 9) && !current.Same)
        {
            Invalidate();
            if (vk == 13) { gate.BlockUntilUp(vk, extended); return true; }
        }
        // Printable dismissals pass through ProcessKey, which already checks focus and layout.
        var cmd = gate.Handle(vk, down, extended, deferCommit: true);
        if (cmd != Command.Pass)
        {
            if (cmd == Command.Consume) return true;
            // A printable key dismisses the menu but may complete a longer alias
            // (e.g. folder "промо" followed by the template digit "1").
            if (cmd != Command.Dismiss) matcher.Reset();
            long stamp = Interlocked.Read(ref revision);
            Post(() =>
            {
                if (menuStamp != stamp) return;
                if (!Fresh(stamp)) { Finish(null); return; }
                if (cmd == Command.Commit) menu?.Commit();
                else if (cmd == Command.Back) menu?.Back();
                else if (cmd == Command.Forward) menu?.EnterFolder();
                else if (cmd is Command.Previous or Command.Next) menu?.Move(cmd == Command.Next ? 1 : -1);
                else Finish(null);
            });
            if (cmd != Command.Dismiss) return true;
        }
        return down && !gate.Open && ProcessKey(vk, scan, extended);
    }
    bool ProcessKey(int key, uint scan, bool extended)
    {
        if (key is 16 or 160 or 161) return false;
        var lastHit = instant.Take();
        var previous = pending;
        pending = null;
        if (previous != null) defer.Stop();
        long stamp = Interlocked.Increment(ref revision);
        if (Down(17) || Down(18) || Down(91) || Down(92) || key is 17 or 18 or 20 or 27 or >= 33 and <= 40 or 45 or 46 or 91 or 92 or >= 112 and <= 135 or 144 or >= 162 and <= 165)
        {
            if (key is 20 or 144) matcher.Restart();
            else matcher.Reset();
            return false;
        }
        var target = Current();
        if (!target.Valid || (inputPrefs.Exclusions.Length != 0 || inputPrefs.Games.Length != 0) &&
            (filterPid != target.Pid || excluded)) { matcher.Reset(); return false; }
        var lang = GetKeyboardLayout(target.Thread);
        long now = Environment.TickCount64;
        if (target != current || lang != layout || now - last > 12000)
        {
            if (target != current) matcher.Reset();
            else matcher.Restart();
            previous = null; lastHit = null; lastCharacter = 0;
        }
        current = target; layout = lang; last = now;
        if (key == 8) { matcher.Back(); return false; }
        if (!translator.TryRead(key, scan, lang, out char c)) { matcher.Reset(); return false; }
        if (Lab.Stage == "translate") return false;
        long start = Stopwatch.GetTimestamp();
        double gap = lastCharacter == 0 ? -1 : Stopwatch.GetElapsedTime(lastCharacter, start).TotalMilliseconds;
        bool burst = gap is >= 0 and < 10;
        lastCharacter = start;
        var hit = key == 32 && c == ' ' && lastHit != null ? InstantSlot.WithSpace(lastHit) : null;
        hit ??= matcher.Feed(c, previous?.hit);
        if (hit == null) return false;
        TraceLog.Write("matcher", hit.Item.Folder ? "group" : "hit", since: start);
        if (Lab.Stage == "match" || !Fresh(stamp)) return false;
        if (hit.Alternatives == null ? hit.Item.Folder : !hit.MayContinue)
        {
            if (hit.Alternatives == null && inputCatalog.Menu(hit.Item.Id).Length == 0) return false;
            gate.Show();
            if (!Post(() => ShowMenu(target, hit, stamp, start))) { gate.Close(); return false; }
        }
        else if (hit.MayContinue)
        {
            pending = (target, hit, stamp, start);
            defer.Interval = TimeSpan.FromMilliseconds(inputPrefs.ContinuationDelay(hit.Delete > 1 ? gap : -1));
            defer.Start();
        }
        else
        {
            bool tracked = hit.Item.Trigger == Trigger.Instant && hit.Suffix.Length == 0 && hit.Delete < 256;
            if (tracked) instant.Offer(hit);
            if (!Post(() => DispatchHit(target, hit, stamp, start, tracked, burst)))
            {
                if (tracked) instant.Claim(hit);
                return false;
            }
        }
        if (hit.Item.Trigger == Trigger.Instant) return false;
        gate.BlockUntilUp(key, extended);
        return true;
    }
    async void DispatchHit(Target target, Hit hit, long stamp, long start, bool tracked, bool burst)
    {
        // With simultaneous keydowns the next physical space can still be
        // in the input queue. Give just that burst one chance to drain.
        // Ordinary typing and the space-confirmed hit go straight through.
        if (tracked && burst && Fresh(stamp))
        {
            int remaining = 5 - (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (remaining > 0) await Task.Delay(remaining);
        }
        if (Fresh(stamp)) Insert(target, hit, stamp, start, tracked);
    }
    static bool Matches(string path, string rules) => rules.Split(['\n', '\r', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Any(v => v.Equals(path, StringComparison.OrdinalIgnoreCase) || v.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) || v.Equals(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase));
    public bool Game(string path) => Matches(path, prefs.Games);
    bool Allowed(Target target, out string path)
    {
        path = "";
        if (prefs.Games.Length == 0 && prefs.Exclusions.Length == 0 && prefs.Profiles.Length == 0) return true;
        path = target.ProcessPath();
        return path.Length > 0 && !Game(path) && !Matches(path, prefs.Exclusions);
    }
    // Cache only static sanitized formats on the UI thread, never fields, variables or clipboard contents.
    readonly Dictionary<(Guid Id, string Suffix), (string Html, string? Rtf)> formats = [];
    (string Html, string? Rtf) Format(Entry e, string suffix)
    {
        var key = (e.Id, suffix);
        if (formats.TryGetValue(key, out var cached)) return cached;
        string html = SafeMarkup.Clean(e.Html!) + (suffix == "\r\n" ? "<br>" : System.Net.WebUtility.HtmlEncode(suffix));
        string? rtf = null;
        try { rtf = RichBody.ToRtf(html); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { TraceLog.Fault("RTF", ex); }
        if (html.Length + (rtf?.Length ?? 0) <= 65536)
        {
            if (formats.Count == 32) formats.Remove(formats.Keys.First());
            formats[key] = (html, rtf);
        }
        return (html, rtf);
    }
    async Task<bool> SafeField(Target target)
    {
        if (!target.Same || target.Protected(out bool standard)) return false;
        if (standard) return true;
        // Don't queue more UIA work behind a provider that stopped responding.
        if (passwordCheck is { IsCompleted: false }) return false;
        passwordCheck = Task.Run(() =>
        {
            try
            {
                // Ask UIA for the property with the focused element, in one provider round trip.
                var request = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeScope = TreeScope.Element };
                request.Add(AutomationElement.IsPasswordProperty);
                using var scope = request.Activate();
                var field = AutomationElement.FocusedElement;
                return field != null && field.GetCachedPropertyValue(AutomationElement.IsPasswordProperty, true) is false && target.Same;
            }
            catch (Exception ex) { TraceLog.Fault("UIA", ex); return false; }
        });
        try { return await passwordCheck.WaitAsync(TimeSpan.FromMilliseconds(400)); }
        catch (TimeoutException) { TraceLog.Write("UIA", "timeout"); return false; }
    }
    // Only after a manual prompt. Never query external text during ordinary
    // typing. Providers with caret ranges can verify the exact suffix.
    Task<bool>? rangeCheck;
    async Task<bool> AtShortcut(Target target, Hit hit)
    {
        if (hit.Delete == 0) return target.Same;
        if (DirectEdit.StillPresent(target,hit) is bool result) return result;
        if (hit.Expected is not string key || rangeCheck is { IsCompleted:false }) return false;
        rangeCheck = Task.Run(() =>
        {
            try
            {
                if (!target.Same) return false;
                var field = AutomationElement.FocusedElement;
                if (field == null || field.Current.IsPassword) return false;
                if (!field.TryGetCurrentPattern(TextPattern.Pattern, out object raw)) return target.Same;
                var ranges = ((TextPattern)raw).GetSelection();
                if (ranges.Length==0) return target.Same;
                if (ranges.Length!=1) return false;
                var range = ranges[0];
                const System.Windows.Automation.Text.TextPatternRangeEndpoint start = System.Windows.Automation.Text.TextPatternRangeEndpoint.Start;
                if (range.CompareEndpoints(start,range,System.Windows.Automation.Text.TextPatternRangeEndpoint.End)!=0) return false;
                range.MoveEndpointByUnit(start,System.Windows.Automation.Text.TextUnit.Character,-hit.Delete-1);
                var actual=range.GetText(key.Length+3);
                int offset=actual.Length-key.Length;
                return actual.EndsWith(key,StringComparison.Ordinal) && (offset==0 || !Matcher.WordCharacter(actual[offset-1])) && target.Same;
            }
            catch (Exception ex) { TraceLog.Fault("range",ex); return false; }
        });
        try { return await rangeCheck.WaitAsync(TimeSpan.FromMilliseconds(400)); }
        catch (TimeoutException) { TraceLog.Write("range","timeout"); return false; }
    }
    // Key-up wakes the dispatcher immediately. A timeout also covers a lost
    // key-up or a hotkey-only configuration without an installed hook.
    async Task<bool> WaitForRelease(long stamp)
    {
        long deadline = Environment.TickCount64 + 900;
        while (Fresh(stamp))
        {
            int left = (int)(deadline - Environment.TickCount64);
            if (left <= 0) return false;
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref release, signal);
            try
            {
                if (!Modifiers()) return Fresh(stamp);
                await Task.WhenAny(signal.Task, Task.Delay(Math.Min(left, 32)));
            }
            finally { Interlocked.CompareExchange(ref release, null, signal); }
            // WH_KEYBOARD_LL fires just before the asynchronous key state changes.
            if (!Modifiers()) return Fresh(stamp);
            if (signal.Task.IsCompleted) await Task.Yield();
        }
        return false;
    }
    public async void Insert(Target target, Hit hit, long? stamp = null, long start = 0, bool tracked = false)
    {
        if (disposed || suspended || !target.Valid) { TraceLog.Write("insert", "inactive-or-focus"); return; }
        stamp ??= Interlocked.Read(ref revision);
        if (busy)
        {
            if (Fresh(stamp.Value)) next = (target, hit, stamp.Value, start, tracked);
            TraceLog.Write("insert", "busy"); return;
        }
        busy = true;
        if (start == 0) start = Stopwatch.GetTimestamp();
        TraceLog.Write("insert", "start", since: start);
        string outcome = "stale";
        try
        {
            var e = hit.Item;
            async ValueTask<(bool Accepted, bool PasteQueued)> Submit(string? value, int left, Func<bool> check)
            {
                var packet = tracked ? instant.Start(hit, stamp.Value) : null;
                try
                {
                    bool accepted = SendChecked(target, hit.Delete, value, left, check,
                        () => Fresh(stamp.Value), out bool queued, packet?.Tag ?? OwnInput, pasteBatch);
                    if (packet != null && (accepted || queued))
                    {
                        // Usually the hook has answered before SendInput returns.
                        // No retries on a missing hook, a partial batch or a timeout.
                        try
                        {
                            if (!await packet.Started.Task.WaitAsync(TimeSpan.FromMilliseconds(180)))
                                return (false, false);
                        }
                        catch (TimeoutException) { TraceLog.Write("insert", "unconfirmed-batch"); }
                    }
                    return (accepted, queued);
                }
                finally { if (packet != null) instant.End(packet); }
            }
            void Complete(bool accepted)
            {
                outcome = accepted ? "accepted" : "cancelled";
                if (disposed) return;
                if (accepted) Completed?.Invoke(e);
                else if (Valid()) Warning?.Invoke("Вставка отменена. Проверьте поле ввода и буфер обмена.");
            }
            bool Authorized() => Fresh(stamp.Value) && !target.Protected();
            bool Valid() => target.Same && Authorized();
            if (!Fresh(stamp.Value)) return;
            if (!Allowed(target, out string path)) { outcome = "excluded"; return; }
            var method = e.Paste == Paste.Auto ? prefs.Method : e.Paste;
            if (prefs.Profiles.Length != 0)
            {
                foreach (var line in prefs.Profiles.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var a = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (a.Length == 2 && Matches(path, a[0]) && Enum.TryParse<Paste>(a[1], true, out var mode)) method = mode;
                }
            }
            bool dynamic = Variables.Dynamic(e.Text);
            bool rich = method != Paste.Unicode && e.Mode != ContentMode.Plain && !dynamic && !string.IsNullOrWhiteSpace(e.Html);
            if (!await SafeField(target)) { outcome = "protected-or-unknown"; return; }
            if (!Fresh(stamp.Value)) return;
            bool asked = false;
            if (dynamic && !Valid()) return;
            var result = dynamic ? FieldWindow.Resolve(null,catalog,e,UserClipboard,() =>
            {
                if (tracked)
                {
                    if (!instant.Claim(hit)) throw new OperationCanceledException();
                    tracked = false;
                }
                asked = true;
            },target) : new Rendered(e.Text, 0);
            if (asked)
            {
                long input = Interlocked.Read(ref userInput);
                bool Unchanged() => !disposed && !suspended && input == Interlocked.Read(ref userInput);
                // Activation and focus notifications are queued separately. A late
                // notification must not invalidate the confirmed, rechecked range.
                for (int i=0; i<20 && Unchanged() && !target.Same; i++)
                {
                    var active=GetForegroundWindow();
                    if (active!=0 && active!=target.Hwnd)
                    {
                        GetWindowThreadProcessId(active,out uint pid);
                        if (pid!=Environment.ProcessId) return;
                    }
                    if (i==0 && active!=target.Hwnd &&
                        GetWindowThreadProcessId(target.Hwnd,out var ownerPid)==target.Thread && ownerPid==target.Pid)
                        SetForegroundWindow(target.Hwnd);
                    await Task.Delay(10);
                }
                outcome="focus-changed";
                if (!Unchanged() || !target.Same) return;
                // Drain already queued focus events on the hook dispatcher.
                await pump.InvokeAsync(()=>{}, DispatcherPriority.Background);
                for (int retry=0;;retry++)
                {
                    if (!Unchanged() || !target.Same) return;
                    stamp=Interlocked.Read(ref revision);
                    outcome="protected-or-unknown";
                    if (await SafeField(target))
                    {
                        outcome="shortcut-changed";
                        if (await AtShortcut(target,hit) && Valid() && Unchanged()) { outcome="stale"; break; }
                    }
                    if (retry!=0 || !Unchanged() || !target.Same || target.Protected()) return;
                    await Task.Delay(18);
                }
            }
            if (Modifiers() && (!await WaitForRelease(stamp.Value) || !Valid())) return;
            string text = result.Text + hit.Suffix;
            if (result.Text.Length == 0 || text.Contains('\0')) { outcome = "invalid-content"; return; }
            (string? html, string? rtf) = rich ? Format(e, hit.Suffix) : (null, null);
            bool multiline = text.IndexOfAny(['\n', '\r', '\t']) >= 0;
            int left = result.Left > 0 ? result.Left + (hit.Suffix == "" ? 0 : 1) : 0;
            if (left > 8000 || !Fresh(stamp.Value)) return;
            // Prefer a single undoable edit or one complete paste.
            if (method == Paste.Auto && !rich && left == 0 &&
                DirectEdit.Replace(target, hit, text, Valid, () => !tracked || instant.Claim(hit)) is bool direct)
            {
                TraceLog.Write("insert", direct ? "direct" : "direct-cancelled");
                Complete(direct);
                return;
            }
            bool useClipboard = method != Paste.Unicode || multiline || text.Length > 128;
            if (useClipboard)
            {
                var status = await clip.Paste(target, text, html, rtf, prefs.PostReadDelay, Valid,
                    check => Submit(null, left, check));
                // Only an unavailable snapshot BEFORE publication allows a fallback.
                // Never issue another deletion after an attempted or unconfirmed paste.
                if (status != PasteResult.Unavailable || !Valid())
                {
                    Complete(status == PasteResult.Accepted);
                    return;
                }
                TraceLog.Write("insert", "clipboard-unavailable");
                if ((multiline || text.Length > 8000) && left == 0 &&
                    DirectEdit.Replace(target, hit, text, Valid, () => !tracked || instant.Claim(hit)) is bool edit)
                {
                    Complete(edit);
                    return;
                }
                if (!Native.CanType(text)) { Complete(false); return; }
            }
            Complete((await Submit(text, left, Authorized)).Accepted);
        }
        catch (OperationCanceledException) { outcome = "cancelled"; if (!disposed && !target.Same && !suspended && Native.GetForegroundWindow()==0) SetForegroundWindow(target.Hwnd); }
        catch (Exception ex)
        {
            outcome = "failed";
            TraceLog.Fault("insert", ex);
            if (!disposed) Warning?.Invoke("Вставка отменена · " + ex.GetType().Name);
        }
        finally
        {
            if (tracked) instant.Claim(hit);
            busy = false;
            TraceLog.Write("insert", outcome, since: start);
            if (next is { } queued)
            {
                next = null;
                if (Fresh(queued.stamp)) Post(() => Insert(queued.target, queued.hit, queued.stamp, queued.start, queued.tracked));
            }
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        suspended = disposed = true;
        Interlocked.Increment(ref revision);
        ClearKeys();
        pump.BeginInvokeShutdown(DispatcherPriority.Send);
        menu?.Close(); clip.Dispose();
        if (!thread.Join(500)) TraceLog.Write("hook", "shutdown-timeout");
        started.Dispose();
    }
}
