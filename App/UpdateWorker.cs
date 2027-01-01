using System.Diagnostics;

namespace ConText;

// A short-lived instance in the verified staging directory. Never execute a
// caller-supplied installation path, command, script or elevated process.
internal static class UpdateWorker
{
    internal const string LockName = @"Local\ConText-update-v1";
    const string Prefix = ".context-update-";
    public static string CreateSession() => Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, Prefix + Guid.NewGuid().ToString("N"))).FullName;
    public static bool Running()
    {
        if (!Mutex.TryOpenExisting(LockName, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }
    static Process Launch(string directory, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(directory, "ConText.exe"))
            { UseShellExecute = false, WorkingDirectory = directory };
        foreach (var a in args) info.ArgumentList.Add(a);
        return Process.Start(info) ?? throw new IOException();
    }
    static string Signal(string id) => @"Local\ConText-" + Guid.ParseExact(id,"N").ToString("N");
    public static bool Start(string session)
    {
        var id = Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id));
        using var helper = Launch(Path.Combine(session, "incoming"), "--apply-update", Environment.ProcessId.ToString(), id);
        return ready.WaitOne(TimeSpan.FromSeconds(15)) && !helper.HasExited;
    }
    public static void Confirm(string[] args)
    {
        try
        {
            if (args.Length != 2) return;
            using var signal = EventWaitHandle.OpenExisting(Signal(args[1]));
            signal.Set();
        }
        catch (Exception ex) { TraceLog.Fault("update-ready", ex); }
    }
    public static int Run(string[] args)
    {
        using var gate = new Mutex(true, LockName, out var first);
        if (!first || args.Length != 3) return 2;
        try
        {
            var source = new DirectoryInfo(AppContext.BaseDirectory);
            var session = source.Parent!;
            var root = session.Parent!.FullName;
            if (source.Name != "incoming" || !session.Name.StartsWith(Prefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(session.Name[Prefix.Length..], "N", out _) ||
                (source.Attributes & FileAttributes.ReparsePoint) != 0 ||
                (session.Attributes & FileAttributes.ReparsePoint) != 0) return 3;
            using var parent = Process.GetProcessById(int.Parse(args[1]));
            if (!string.Equals(parent.MainModule?.FileName, Path.Combine(root,"ConText.exe"), StringComparison.OrdinalIgnoreCase)) return 4;
            using var ready = EventWaitHandle.OpenExisting(Signal(args[2]));
            ready.Set();
            if (!parent.WaitForExit(60000)) return 5;
            try
            {
                UpdateFiles.Install(root, session.FullName, () =>
                {
                    var id = Guid.NewGuid().ToString("N");
                    using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, Signal(id));
                    using var app = Launch(root, "--updated", id);
                    var timer = Stopwatch.StartNew();
                    while (!signal.WaitOne(200))
                    {
                        if (app.HasExited) return false;
                        if (timer.Elapsed >= TimeSpan.FromMinutes(1)) throw new TimeoutException();
                    }
                    return !app.WaitForExit(1500);
                });
                return 0;
            }
            catch
            {
                if (File.Exists(Path.Combine(session.FullName, "rolled-back")) || !File.Exists(Path.Combine(session.FullName,"started")))
                {
                    gate.Dispose();
                    using var original = Launch(root, "--no-update-check");
                }
                MessageBox.Show("Не удалось завершить обновление. Проверьте папку обновления и наличие свободного места.", "ConText");
                return 6;
            }
        }
        catch (Exception ex) { TraceLog.Fault("update-worker", ex); return 7; }
    }
    public static void Cleanup()
    {
        if (Running()) return;
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        foreach (var dir in root.EnumerateDirectories(Prefix + "*"))
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !Guid.TryParseExact(dir.Name[Prefix.Length..], "N", out _)) continue;
            if (File.Exists(Path.Combine(dir.FullName,"complete")) || File.Exists(Path.Combine(dir.FullName,"rolled-back")))
                dir.Delete(true);
        }
    }
}
