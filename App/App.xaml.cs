using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Diagnostics;
using System.Text.Json;
using Forms = System.Windows.Forms;
namespace ConText;

public partial class App : Application
{
    Mutex? singleton;
    protected override void OnStartup(StartupEventArgs e)
    {
        var timer = Stopwatch.GetTimestamp();
        base.OnStartup(e);
        DispatcherUnhandledException += (_, a) => TraceLog.Fault("Dispatcher", a.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            if (a.ExceptionObject is Exception ex) TraceLog.Fault("AppDomain", ex);
            if (a.IsTerminating) TraceLog.Stop();
        };
        TaskScheduler.UnobservedTaskException += (_, a) => { TraceLog.Fault("task", a.Exception); a.SetObserved(); };
        try
        {
            if (e.Args is ["--setup" or "--remove"])
            {
                singleton = new Mutex(true, @"Local\ConText-setup-v2", out bool singleSetup);
                if (!singleSetup || UpdateWorker.Running())
                {
                    MessageBox.Show("Установка или обновление ConText уже выполняется.", "ConText");
                    Shutdown(2); return;
                }
                Theme(new Look());
                MainWindow = new SetupWindow(e.Args[0] == "--remove");
                MainWindow.Show();
                return;
            }
            if (e.Args.FirstOrDefault() == "--apply-update")
            {
                Shutdown(UpdateWorker.Run(e.Args));
                return;
            }
            bool upgraded = e.Args.FirstOrDefault() == "--updated";
            if (!upgraded && UpdateWorker.Running()) { Shutdown(2); return; }
            Lab.Init(e.Args);
            System.Windows.Media.RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            singleton = new Mutex(true, @"Local\ConText-v1", out bool first);
            if (!first)
            {
                if (!Lab.Active && !e.Args.Contains("--updated")) MessageBox.Show("ConText уже работает. Откройте окно через значок в трее.", "ConText");
                Shutdown(2); return;
            }
            if (Lab.Active || e.Args.Contains("--diagnostics")) TraceLog.Start(Paths.FileIn("logs", "debug.log"));
            TraceLog.Write("startup", Lab.Active ? Lab.Stage : "start");
            Native.CheckAbi();
            foreach (var dir in new[] { "config", "data", "sounds", "themes", "logs", "backups" }) Paths.FileIn(dir);
            var prefs = File.Exists(Paths.Config) ? Preferences.Read(Paths.Config) : new();
            if (Lab.Active)
            {
                prefs.Sounds = false;
                if (e.Args.Contains("--clipboard-fixture")) prefs.Method = Paste.Clipboard;
                prefs.SearchKey = prefs.PauseKey = "";
                prefs.BackupHours = 0;
            }
            else
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                prefs.AutoStart = string.Equals(run?.GetValue("ConText") as string, "\"" + Environment.ProcessPath + "\"", StringComparison.OrdinalIgnoreCase);
            }
            Theme(prefs.Look);
            var main = new MainWindow(prefs); MainWindow = main;
            if (!prefs.StartHidden && !e.Args.Contains("--tray")) main.Show();
            TraceLog.Write("startup", "ready", since: timer);
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                if (upgraded) UpdateWorker.Confirm(e.Args);
                if (!Lab.Active && !e.Args.Contains("--no-update-check")) main.StartUpdates();
            });
        }
        catch (Exception ex) { TraceLog.Fault("startup", ex); if (!Lab.Active && !e.Args.Contains("--updated")) MessageBox.Show("Не удалось открыть ConText. Проверьте права записи и файлы данных.\n" + ex.Message, "ConText"); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { TraceLog.Write("app", "exit", e.ApplicationExitCode); TraceLog.Stop(); singleton?.Dispose(); base.OnExit(e); }
}
public partial class MainWindow : Window
{
    Preferences p;
    readonly Store db;
    Catalog catalog;
    Library Lib => catalog.Library;
    readonly Engine engine;
    readonly SoundBank sound = new();
    readonly Forms.NotifyIcon tray;
    readonly DispatcherTimer resume = new(), backups = new();
    bool paused, quitting, locked;
    DateTime? until;
    readonly HwndSource source;
    readonly EventWaitHandle? closeRequest;
    readonly RegisteredWaitHandle? closeListener;
    public MainWindow(Preferences preferences)
    {
        p = preferences;
        InitializeComponent();
        VersionText.Text = "ConText " + DisplayVersion;
        Width = Math.Clamp(p.W, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width));
        Height = Math.Clamp(p.H, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height));
        if (p.X >= SystemParameters.VirtualScreenLeft && p.X < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120 &&
            p.Y >= SystemParameters.VirtualScreenTop && p.Y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 60)
        {
            WindowStartupLocation = WindowStartupLocation.Manual; Left = p.X; Top = p.Y;
        }
        LeftPane.Width = new(p.Ratio, GridUnitType.Star); RightPane.Width = new(1 - p.Ratio, GridUnitType.Star);
        db = new Store(Paths.FileIn("data", "library.db"), BackupFolder());
        if (Lab.Active) db.Save(Lab.Samples());
        catalog = new(db.Load());
        TraceLog.Write("storage", "loaded");
        nint hwnd = new WindowInteropHelper(this).EnsureHandle();
        source = HwndSource.FromHwnd(hwnd);
        engine = new(hwnd) { Quick = QuickFind, Toggle = () => Pause(!paused) };
        engine.Disabled += () => { if (!quitting) Pause(true); };
        engine.Completed += Used; engine.Warning += Notify;
        source.AddHook(Messages);
        if (!Lab.Active && !Paths.Portable)
        {
            closeRequest = new EventWaitHandle(false,EventResetMode.AutoReset,SetupWindow.CloseEvent);
            closeListener = ThreadPool.RegisterWaitForSingleObject(closeRequest,(_,_) =>
                Dispatcher.BeginInvoke(() =>
                {
                    if (!quitting && !Application.Current.Windows.OfType<Window>().Any(w=>w!=this && w.IsVisible))
                        Quit(true);
                }),null,Timeout.Infinite,false);
        }
        tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Text = "ConText", Visible = true };
        tray.DoubleClick += (_, _) => OpenMain();
        tray.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) TrayMenu(); };
        State.Click += (_, _) => Menu(State, (paused ? "Возобновить" : "Приостановить", () => Pause(!paused)), ("На 5 минут", () => Pause(true, 5)), ("На 15 минут", () => Pause(true, 15)), ("На 1 час", () => Pause(true, 60)));
        Settings.Content = IconText("settings");
        First.Content = IconText("new", "Добавить шаблон"); FromAText.Content = IconText("in", "Импорт библиотеки", "OnAccent");
        Import.ToolTip = "Импорт"; Export.ToolTip = "Экспорт";
        bool? compact = null, shortWindow = null;
        void FitHeader()
        {
            bool low = ActualHeight < 690;
            if (shortWindow != low)
            {
                shortWindow = low;
                TitleRow.Height = new(low ? 52 : 66);
                ToolsRow.Height = new(low ? 60 : 74);
                LibraryTools.Margin = low ? new(30, 8, 30, 8) : new(30, 14, 30, 15);
                StatusRow.Height = new(low ? 36 : 46);
            }
            bool narrow = ActualWidth < 1100 + Math.Max(0, FontSize - 15) * 32;
            if (compact == narrow) return;
            compact = narrow;
            Import.Content = IconText("in", narrow ? "" : "Импорт");
            Export.Content = IconText("out", narrow ? "" : "Экспорт");
            Sections.Padding = narrow ? new(9, 6, 9, 6) : new(12, 6, 12, 6);
            New.Content = IconText("new", narrow ? "Добавить" : "Добавить шаблон", "OnAccent");
        }
        FitHeader();
        SizeChanged += (_, _) => FitHeader();

        Mini.Click += (_, _) => WindowState = WindowState.Minimized;
        Maxi.Click += (_, _) => Maximize(); Exit.Click += (_, _) => Close();
        // Let Windows own minimize and restore. Only closing hides the window.
        Closing += (_, a) =>
        {
            if (quitting) return;
            a.Cancel = true;
            if (!Leave()) return;
            SaveWindow(); Hide();
        };
        SystemEvents.PowerModeChanged += Power; SystemEvents.SessionSwitch += Session; SystemEvents.UserPreferenceChanged += Appearance;
        resume.Tick += (_, _) => Pause(false);
        usageTimer.Tick += (_, _) => Guard(FlushUsage);
        backups.Tick += (_, _) => Guard(() => { FlushUsage(); db.Backup(); });
        BindLibrary();
        ApplyPreferences(initial: true);
        if (Lab.Active)
        {
            var limit = DateTime.UtcNow.AddMinutes(63);
            var watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            watchdog.Tick += (_, _) => { if (!Lab.Alive || DateTime.UtcNow >= limit) { watchdog.Stop(); Quit(false); } };
            watchdog.Start();
        }
        if (p.Max) WindowState = WindowState.Maximized;
        void FirstDisplay(object sender,RoutedEventArgs args)
        {
            Loaded-=FirstDisplay;
            Refresh();
        }
        Loaded+=FirstDisplay;
    }
    void DragTitle(object sender, MouseButtonEventArgs a) { if (a.ClickCount == 2) Maximize(); else if (a.ButtonState == MouseButtonState.Pressed) DragMove(); }
    void Maximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Appearance(object sender, UserPreferenceChangedEventArgs e) { if (p.Look.Mode == "Системная") Dispatcher.InvokeAsync(() => Theme(p.Look)); }
    void Power(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            Dispatcher.InvokeAsync(() => Configure(renew: true));
    }
    void Session(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            Dispatcher.InvokeAsync(() => { locked = e.Reason == SessionSwitchReason.SessionLock; Configure(renew: !locked); });
    }
    nint Messages(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x0305) // WM_RENDERFORMAT
        {
            handled = true;
            engine.RenderClipboard((uint)w);
            return 0;
        }
        if (Lab.Active && msg == 0x8000 + 52)
        {
            handled = true;
            if (w == 1) OpenMain();
            if (w == 2) WindowState = WindowState.Minimized;
            if (w == 3) { p.Sounds = !p.Sounds; sound.Load(p); TraceLog.Write("sound", p.Sounds ? "on" : "off"); }
        }
        if (Lab.Active && msg == 0x8000 + 51) { handled = true; Dispatcher.InvokeAsync(() => Quit(false)); }
        if (msg == 0x312) { handled = true; Dispatcher.InvokeAsync(() => engine.Hotkey((int)w)); }
        if (msg == 0x16 && w != 0) Quit(false);
        return 0;
    }
    void OpenMain()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    sealed class TrayColors : Forms.ProfessionalColorTable
    {
        static System.Drawing.Color Color(string key)
        {
            var c=((SolidColorBrush)BrushOf(key)).Color;
            return System.Drawing.Color.FromArgb(c.R,c.G,c.B);
        }
        public override System.Drawing.Color ToolStripDropDownBackground => Color("Panel");
        public override System.Drawing.Color MenuBorder => Color("Line");
        public override System.Drawing.Color MenuItemBorder => Color("Selected");
        public override System.Drawing.Color MenuItemSelected => Color("Selected");
        public override System.Drawing.Color MenuItemSelectedGradientBegin => Color("Selected");
        public override System.Drawing.Color MenuItemSelectedGradientEnd => Color("Selected");
        public override System.Drawing.Color ImageMarginGradientBegin => Color("Panel");
        public override System.Drawing.Color ImageMarginGradientMiddle => Color("Panel");
        public override System.Drawing.Color ImageMarginGradientEnd => Color("Panel");
    }
    void TrayMenu()
    {
        var last = Native.Current();
        var ink=((SolidColorBrush)BrushOf("Ink")).Color;
        var menu = new Forms.ContextMenuStrip { ShowImageMargin=false, Renderer=new Forms.ToolStripProfessionalRenderer(new TrayColors()),
            ForeColor=System.Drawing.Color.FromArgb(ink.R,ink.G,ink.B) };
        void Add(string title, Action click) => menu.Items.Add(title, null, (_, _) => Dispatcher.InvokeAsync(click));
        Add("Открыть ConText", OpenMain); Add("Быстрый поиск", () => QuickFind(last));
        Add(paused ? "Возобновить" : "Приостановить", () => Pause(!paused));
        var sub = new Forms.ToolStripMenuItem("Приостановить на…");
        foreach (int n in new[] { 5, 15, 60 }) sub.DropDownItems.Add(n == 60 ? "1 час" : n + " минут", null, (_, _) => Pause(true, n));
        sub.DropDown.Renderer=menu.Renderer;
        sub.DropDown.ForeColor=menu.ForeColor;
        menu.Items.Add(sub);
        Add(p.Sounds ? "Отключить звуки" : "Включить звуки", () => { p.Sounds = !p.Sounds; sound.Load(p); SavePrefs(); });
        Add("Настройки", () => { OpenMain(); Options(); }); Add("Выход", () => Quit(true));
        menu.Closed += (_, _) => Dispatcher.InvokeAsync(menu.Dispose, DispatcherPriority.Background);
        menu.Show(Forms.Cursor.Position);
    }
    void Pause(bool value, int minutes = 0)
    {
        paused = value; resume.Stop(); until = null;
        if (value && minutes > 0) { until = DateTime.Now.AddMinutes(minutes); resume.Interval = TimeSpan.FromMinutes(minutes); resume.Start(); }
        Configure();
    }
    void Configure(bool renew = false)
    {
        engine.Configure(catalog, p, paused || locked || Lab.NoHook, renew);
        StateText.Text = paused ? until == null ? "Подстановка на паузе" : $"Пауза до {until:HH:mm}" : Lab.PassThrough ? "Режим проверки" : p.Hook && !Lab.NoHook ? "Подстановка активна" : "Перехват отключён";
        Light.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, paused || !p.Hook || Lab.NoHook || Lab.PassThrough ? "Gold" : "Live");
        tray.Text = "ConText · " + StateText.Text;
    }
    string BackupFolder()
    {
        if (string.IsNullOrWhiteSpace(p.BackupFolder)) return Paths.FileIn("backups");
        var full = Path.GetFullPath(p.BackupFolder, Paths.Root);
        if (Paths.Portable && !full.StartsWith(Paths.Root, StringComparison.OrdinalIgnoreCase)) return Paths.FileIn("backups");
        return full;
    }
    void ApplyPreferences(bool initial = false)
    {
        if (!initial) Theme(p.Look);
        db.BackupDir = BackupFolder(); db.Keep = p.Keep;
        backups.Stop();
        if (p.BackupHours > 0)
        {
            backups.Interval = TimeSpan.FromHours(p.BackupHours); backups.Start();
            if (Lib.Items.Count > 0) Guard(() =>
            {
                var latest = db.History().FirstOrDefault();
                if (latest == null || DateTime.UtcNow - File.GetLastWriteTimeUtc(latest) > backups.Interval) db.Backup();
            });
        }
        sound.Load(p); Configure();
        // Loaded populates the library once, on first display (including tray startup).
        if (!initial) Refresh();
    }
    void SavePrefs() => Atomic.Json(Paths.Config, p);
    void SaveWindow()
    {
        Remember();
        var b = RestoreBounds;
        if (!b.IsEmpty && double.IsFinite(b.X) && b.Width > 0) { p.W = b.Width; p.H = b.Height; p.X = b.Left; p.Y = b.Top; }
        p.Max = WindowState == WindowState.Maximized;
        if (LeftPane.ActualWidth > 0) p.Ratio = LeftPane.ActualWidth / (LeftPane.ActualWidth + RightPane.ActualWidth);
        Guard(SavePrefs);
    }
    void Quit(bool confirm)
    {
        if (quitting || confirm && !Leave()) return;
        quitting = true;
        closeListener?.Unregister(null); closeRequest?.Dispose();
        StopUpdates();
        TraceLog.Write("app", confirm ? "tray-exit" : "session-or-test-exit");
        SaveWindow(); backups.Stop(); resume.Stop(); debounce.Stop(); usageTimer.Stop(); source.RemoveHook(Messages); SystemEvents.PowerModeChanged -= Power; SystemEvents.SessionSwitch -= Session; SystemEvents.UserPreferenceChanged -= Appearance;
        engine.Dispose(); Guard(FlushUsage); sound.Dispose(); tray.Visible = false; tray.Icon?.Dispose(); tray.Dispose(); db.Dispose(); Application.Current.Shutdown();
    }
    // Keep counters current in memory, coalesce repeat hits into one SQLite transaction.
    readonly DispatcherTimer usageTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<Guid, Entry> usage = [];
    void Used(Entry e)
    {
        sound.Play();
        if (catalog.RecordUse(e.Id) is not Entry used) return;
        usage[e.Id] = used;
        if (!usageTimer.IsEnabled) usageTimer.Start();
    }
    void FlushUsage()
    {
        usageTimer.Stop();
        if (usage.Count == 0) return;
        db.UpdateUsage(usage.Values);
        usage.Clear();
    }
    int noticeId;
    async void Notify(string message)
    {
        Notice.Text = message; int n = ++noticeId;
        if (!IsVisible) { tray.ShowBalloonTip(2500, "ConText", message, Forms.ToolTipIcon.Info); Notice.Text=""; return; }
        await Task.Delay(5500); if (n == noticeId) Notice.Text = "";
    }
    void Guard(Action action)
    {
        try { action(); } catch (OperationCanceledException) { return; } catch (Exception ex) { Notify("Ошибка · " + ex.GetType().Name); if (IsVisible) NoticeDialog(this,ex.Message); }
    }
}
