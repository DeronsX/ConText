using System.Diagnostics;
using System.Net.Http;
using System.Windows.Media.Animation;

namespace ConText;

public partial class MainWindow
{
    static readonly Version BuildVersion = typeof(MainWindow).Assembly.GetName().Version!;
    internal static readonly string DisplayVersion = BuildVersion.ToString(BuildVersion.Build==0 ? 2 : 3);
    static readonly string CurrentVersion = BuildVersion.ToString(3);
    static Brush AuthorBrush() { var b = BrushOf("Muted").Clone(); b.Opacity = .64; return b; }
    Window? updateOffer;
    CancellationTokenSource? operation;
    bool manualRequest, handingOff;

    internal void StartUpdates()
    {
        _ = Task.Run(() => { try { UpdateWorker.Cleanup(); } catch (Exception ex) { TraceLog.Fault("update-cleanup",ex); } });
        _ = CheckFeed(false);
    }
    void StopUpdates()
    {
        operation?.Cancel();
        if (!handingOff) updateOffer?.Close();
    }
    void CheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (updateOffer != null) { updateOffer.Activate(); return; }
        if (operation != null) { manualRequest = true; return; }
        _ = CheckFeed(true);
    }
    static HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    static async Task<string?> Credential(CancellationToken token)
    {
        // Only queried after an anonymous request fails. No app token or local cache.
        var value = Environment.GetEnvironmentVariable("GH_TOKEN") ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(value)) return value;
        var gh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe");
        if (!File.Exists(gh)) return null;
        using var p = Process.Start(new ProcessStartInfo(gh, "auth token --hostname github.com")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(gh)!
        });
        if (p == null) return null;
        var stdout = p.StandardOutput.ReadToEndAsync(token);
        var stderr = p.StandardError.ReadToEndAsync(token);
        await p.WaitForExitAsync(token);
        await stderr;
        var result = await stdout;
        return p.ExitCode == 0 ? result.Trim() : null;
    }
    static string UpdateError(Exception ex) => ex switch
    {
        UnauthorizedAccessException => "Проверьте доступ к репозиторию ConText и права записи в папку программы.",
        HttpRequestException or OperationCanceledException => "Сервис обновлений недоступен. Проверьте соединение и повторите позже.",
        InvalidDataException or System.Text.Json.JsonException => "Пакет не прошёл проверку. Обновление отменено.",
        IOException => "Не удалось сохранить обновление. Проверьте место на диске и права записи.",
        _ => "Не удалось выполнить обновление. Повторите позже."
    };
    async Task CheckFeed(bool manual)
    {
        if (operation != null || quitting) return;
        using var cts = operation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        manualRequest = manual;
        var transform = new RotateTransform();
        RefreshGlyph.RenderTransform = transform;
        transform.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
        try
        {
            var available = await Task.Run(async () =>
            {
                using var http = Client();
                return await new ReleaseFeed(http, Credential).Latest(CurrentVersion, cts.Token);
            });
            if (quitting) return;
            UpdateDot.Visibility = available == null ? Visibility.Collapsed : Visibility.Visible;
            if (available != null) Offer(available);
            else if (manualRequest) Notify("Установлена последняя версия");
        }
        catch (Exception ex) { if (!quitting && (manualRequest || IsVisible)) Notify(UpdateError(ex)); }
        finally { transform.BeginAnimation(RotateTransform.AngleProperty, null); operation = null; }
    }
    void Offer(Upgrade upgrade)
    {
        var w = updateOffer = Dialog(this, "Обновление ConText", 414);
        w.ShowInTaskbar = !IsVisible;
        w.ShowActivated = false;
        string? session = null;
        var message = Label($"ConText  {CurrentVersion}   →   {upgrade.Version}", "Muted");
        var bar = new ProgressBar { Height = 5, Maximum = 100, Visibility = Visibility.Collapsed }.Ref(ForegroundProperty,"Lilac").Ref(BackgroundProperty,"Line");
        bool downloading = false, ready = false;
        var later = Btn("Позже", w.Close);
        var accept = new Button { Content="Обновить", Style=(Style)FindResource("Primary") };
        w.Content = Stack(Heading("Доступно обновление"), message, bar.Gap(top: 10),
            Wrap(accept.Gap(0, 12, 8), later.Gap(top: 12))).Gap(20, 20, 20, 18);
        void Discard()
        {
            if (session is not string dir) return;
            session = null;
            _ = Task.Run(() => { try { Directory.Delete(dir, true); } catch (Exception ex) { TraceLog.Fault("remove-session",ex); } });
        }
        w.Closing += (_, e) => { if (handingOff && !quitting) e.Cancel = true; };
        w.Closed += (_, _) =>
        {
            updateOffer = null;
            if (downloading) operation?.Cancel();
            else if (!handingOff) Discard();
        };
        accept.Click += async (_, _) =>
        {
            if (operation != null || handingOff || quitting) return;
            accept.IsEnabled = false;
            try
            {
                if (ready)
                {
                    if (!Leave()) return;
                    handingOff = true;
                    later.IsEnabled = IsEnabled = false;
                    if (!await Task.Run(() => UpdateWorker.Start(session!))) throw new IOException();
                    Quit(false);
                    return;
                }
                using var cts = operation = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                downloading = true;
                later.Content = "Отменить";
                bar.Visibility = Visibility.Visible;
                message.Text = "Подготовка загрузки…";
                var progress = new Progress<int>(v =>
                {
                    if (downloading && updateOffer == w)
                    {
                        bar.Value = v;
                        message.Text = v < 100 ? $"Загрузка  {v} %" : "Проверка файлов…";
                    }
                });
                await Task.Run(async () =>
                {
                    var ct = cts.Token;
                    session = UpdateWorker.CreateSession();
                    var archive = Path.Combine(session, "update.zip");
                    using var http = Client();
                    await new ReleaseFeed(http, Credential).Download(upgrade, archive, progress, ct);
                    UpdateFiles.Extract(archive, Path.Combine(session,"incoming"), upgrade.Version, ct);
                    File.Delete(archive);
                    ct.ThrowIfCancellationRequested();
                });
                if (updateOffer != w || quitting) { Discard(); return; }
                ready = true;
                message.Text = $"Версия {upgrade.Version} готова к установке.";
                accept.Content = "Обновить и перезапустить";
            }
            catch (Exception ex)
            {
                if (handingOff) { handingOff = false; later.IsEnabled = IsEnabled = true; }
                if (!ready) Discard();
                if (updateOffer == w && !quitting) message.Text = UpdateError(ex);
            }
            finally
            {
                downloading = false;
                operation = null;
                bar.Visibility = Visibility.Collapsed;
                later.Content = "Позже";
                accept.IsEnabled = true;
            }
        };
        w.Show();
    }
}
