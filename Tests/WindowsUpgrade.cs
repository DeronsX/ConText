using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

// CI only. Two copies of the actual release package, fresh portable profile,
// no hooks, no external input. Never targets a process outside the test root.
[SupportedOSPlatform("windows")]
internal static class WindowsUpgrade
{
    [DllImport("kernel32.dll", ExactSpelling=true)]
    static extern bool GetExitCodeProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out uint code);
    [DllImport("user32.dll", ExactSpelling=true)]
    static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern nint SendMessageTimeoutW(nint hwnd,uint msg,nint w,nint l,uint flags,uint timeout,out nuint result);

    static void TestWindow(nint hwnd,Action<bool,string> check)
    {
        // Run the system commands through the real WPF window and wait for
        // its handlers to finish before testing WS_VISIBLE and minimized state.
        bool Send(uint message,nint command) =>
            SendMessageTimeoutW(hwnd,message,command,0,2,10000,out _)!=0;
        for (int i=0;i<3;i++)
        {
            check(Send(0x0112,0xF020) && IsIconic(hwnd) && IsWindowVisible(hwnd),
                "minimize keeps window on taskbar");
            check(Send(0x0112,0xF120) && !IsIconic(hwnd) && IsWindowVisible(hwnd),
                "taskbar restores same window");
        }
        check(Send(0x0010,0) && !IsWindowVisible(hwnd),"close hides main window in tray");
    }
    static Process Start(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(dir,"ConText.exe"))
            { WorkingDirectory = dir, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new IOException();
    }
    static void CloseTestApp(Process p, string dir, Action<bool,string>? checkWindow=null)
    {
        if (!string.Equals(p.MainModule!.FileName, Path.Combine(dir,"ConText.exe"), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected test process");
        if (!SpinWait.SpinUntil(() => { p.Refresh(); return p.MainWindowHandle != 0; }, 30000))
            throw new IOException("Test window did not start");
        // Exercise the app's own graceful shutdown handler on this HWND only.
        // A process discovered by PID was launched by the worker, not this
        // test. Keep its handle open until we've checked the exit status.
        var handle = p.SafeHandle;
        var hwnd = p.MainWindowHandle;
        if (checkWindow!=null) TestWindow(hwnd,checkWindow);
        if (!PostMessageW(hwnd, 0x0016, 1, 0) || !p.WaitForExit(20000) ||
            !GetExitCodeProcess(handle, out uint code) || code != 0)
            throw new IOException("Test shutdown failed");
    }
    public static void Verify(string temp, string zip, string version, Action<bool,string> check)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        var root = Path.Combine(temp, "portable");
        var session = Path.Combine(root, ".context-update-"+Guid.NewGuid().ToString("N"));
        var source = Path.Combine(session, "incoming");
        UpdateFiles.Extract(zip, root, version, default);
        UpdateFiles.Extract(zip, source, version, default);
        Directory.CreateDirectory(Path.Combine(root, "config"));
        var folder = new Entry { Folder=true, Name="Раздел" };
        var sub = new Entry { Folder=true, Parent=folder.Id, Name="Вложение" };
        var field = new FieldSpec { Name="Поле ввода" };
        var entry = new Entry { Parent=sub.Id, Name="Ответ", Text="Добрый день, "+field.Token+" ♡ "+field.Token, Fields=[field] };
        string database = Path.Combine(root,"data","library.db");
        string settings = Path.Combine(root,"config","settings.json");
        using (var store = new Store(database,Path.Combine(root,"backups"))) store.Save(new Library().Put(folder,sub,entry));
        Atomic.Json(settings,new ConText.Preferences { Classic=true, Expanded=[folder.Id,sub.Id], Last=new() { ["tree"]=entry.Id },
            MenuPosition=MenuPosition.Mouse,Themes=new() { ["Утро"]=new ConText.Look {Mode="Светлая",Size=17} },
            Hook=false,Sounds=false,SearchKey="",PauseKey="",BackupHours=0 });

        // An existing profile may still contain the retired minimize-to-tray option.
        var prior = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        prior["ToTray"] = true;
        File.WriteAllText(settings,prior.ToJsonString());
        string marker = Path.Combine(root, "README.md");
        File.WriteAllText(marker,"before");
        string custom = Path.Combine(root,"config","user.txt");
        File.WriteAllText(custom, "user");
        using var parent = Start(root, "--no-hook", "--no-update-check");
        if (!parent.WaitForInputIdle(30000)) throw new IOException("Startup timeout");
        string id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\ConText-" + id);
        string[] args = ["--apply-update",parent.Id.ToString(),id];
        using var worker = Start(source, args);
        check(ready.WaitOne(30000) && !worker.HasExited,"worker handshake");
        using var second = Start(source, args);
        check(second.WaitForExit(15000) && second.ExitCode == 2, "second update refused");
        CloseTestApp(parent,root,check);
        check(worker.WaitForExit(90000) && worker.ExitCode == 0 && File.Exists(Path.Combine(session,"complete")),
            "worker replaced files and restarted WPF");
        using var restarted = Process.GetProcessesByName("ConText").Single(p => !p.HasExited &&
            string.Equals(p.MainModule?.FileName,Path.Combine(root,"ConText.exe"),StringComparison.OrdinalIgnoreCase));
        CloseTestApp(restarted,root);
        var prefs=ConText.Preferences.Read(settings);
        using var updated=new Store(database,Path.Combine(root,"backups"));
        check(prefs.MenuPosition==MenuPosition.Mouse && prefs.Themes["Утро"] is { Mode:"Светлая", Size:17 },
            "WPF menu placement and named theme survive update");
        check(prefs.Classic && prefs.Expanded.SetEquals([folder.Id,sub.Id]) && updated.Load().Get(entry.Id)?.Fields.Single().Id==field.Id,
            "WPF tree and inline field profile survive update");
        check(File.ReadAllText(custom) == "user" && File.ReadAllText(marker) != "before" &&
            File.ReadAllText(Path.Combine(session,"backup","README.md")) == "before", "real restart preserves portable profile");
    }
}
