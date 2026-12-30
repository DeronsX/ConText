using System.Diagnostics;
using System.Threading.Channels;

namespace ConText;

// Only internal event names, numeric results and stack frames. Never log input,
// window titles, argument values, exception messages or clipboard data.
internal static class TraceLog
{
    readonly record struct Row(DateTimeOffset At, int Thread, string Area, string Stage, int Code, double Ms, Exception? Error);
    static readonly Channel<Row> queue = Channel.CreateBounded<Row>(new BoundedChannelOptions(512)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest, AllowSynchronousContinuations = false
    });
    static Task? writer;
    static System.Threading.Timer? stats;
    static long count, total, peak;
    static volatile bool enabled;
    public static bool Enabled => enabled;
    public static void Start(string file)
    {
        writer = Task.Run(() => Drain(file));
        enabled = true;
        stats = new System.Threading.Timer(_ => Metrics(), null, 5000, 5000);
    }
    public static void Write(string area, string stage, int code = 0, long since = 0, Exception? error = null)
    {
        if (enabled) queue.Writer.TryWrite(new(DateTimeOffset.Now, Environment.CurrentManagedThreadId,
            area, stage, code, since == 0 ? 0 : Stopwatch.GetElapsedTime(since).TotalMilliseconds, error));
    }
    public static void Fault(string area, Exception ex) => Write(area, "exception", ex.HResult, error: ex);
    public static void Callback(long start)
    {
        if (!enabled) return;
        long elapsed = Stopwatch.GetTimestamp() - start;
        Interlocked.Increment(ref count);
        Interlocked.Add(ref total, elapsed);
        if (elapsed > Interlocked.Read(ref peak)) Interlocked.Exchange(ref peak, elapsed);
    }
    static void Metrics()
    {
        if (!enabled) return;
        long n = Interlocked.Exchange(ref count, 0), sum = Interlocked.Exchange(ref total, 0), max = Interlocked.Exchange(ref peak, 0);
        if (n > 0) Write("hook", FormattableString.Invariant($"calls={n} mean_us={sum * 1e6 / Stopwatch.Frequency / n:F2} max_us={max * 1e6 / Stopwatch.Frequency:F2}"));
        Write("runtime", $"gc={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
    }
    static async Task Drain(string path)
    {
        try
        {
            await foreach (var row in queue.Reader.ReadAllAsync())
            {
                if (File.Exists(path) && new FileInfo(path).Length >= 2 * 1024 * 1024)
                    File.Move(path, path + ".1", true);
                string msg = FormattableString.Invariant($"{row.At:O} tid={row.Thread} {row.Area} {row.Stage} code={row.Code} ms={row.Ms:F3}");
                if (row.Error != null)
                {
                    var detail = $"{row.Error.GetType().FullName}\n{new StackTrace(row.Error, false)}";
                    msg += " " + detail[..Math.Min(detail.Length, 4096)];
                }
                await File.AppendAllTextAsync(path, msg + Environment.NewLine);
            }
        }
        catch (Exception ex) { enabled = false; Debug.WriteLine(ex.GetType().Name); }
    }
    public static void Stop()
    {
        stats?.Dispose();
        Metrics();
        enabled = false;
        queue.Writer.TryComplete();
        if (writer != null && Task.CurrentId != writer.Id) writer.Wait(450);
    }
}
