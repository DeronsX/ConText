using Microsoft.Win32;
using System.Text;

namespace ConText;

public partial class SetupWindow : Window
{
    internal const string CloseEvent = @"Local\ConText-close-for-setup-v2";
    const string ProductKey = @"HKEY_CURRENT_USER\Software\ConText";
    const string RunKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run";
    static readonly string Source = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    readonly bool remove, upgrade;
    bool busy, done;
    int result = 1;

    public SetupWindow(bool remove)
    {
        InitializeComponent();
        this.remove = remove;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        VersionLabel.Text = MainWindow.DisplayVersion;
        string? existing = Registry.GetValue(ProductKey, "Path", null) as string;
        upgrade = existing != null && File.Exists(Path.Combine(existing,"installed.flag"));
        Folder.Text = upgrade ? existing! : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","ConText");
        Folder.IsReadOnly = upgrade;
        Browse.Visibility = upgrade ? Visibility.Collapsed : Visibility.Visible;
        if (remove)
        {
            Choices.Visibility = Visibility.Collapsed;
            Purge.Visibility = Visibility.Visible;
            Intro.Text = "По умолчанию ваши шаблоны и настройки останутся на компьютере. При повторной установке ConText откроет их автоматически.";
        }
        else
        {
            DesktopLink.IsChecked = !upgrade || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"ConText.lnk"));
            Startup.IsChecked = string.Equals(Registry.GetValue(RunKey,"ConText",null) as string,
                $"\"{Path.Combine(Folder.Text,"ConText.exe")}\"",StringComparison.OrdinalIgnoreCase);
            Intro.Text = upgrade ? "Обновим программу в текущей папке. Ваша библиотека и настройки сохранятся." :
                "Выберите папку и параметры запуска. Программа будет доступна в вашей учётной записи Windows.";
        }
        Title = HeadingText.Text = (remove ? "Удаление" : upgrade ? "Обновление" : "Установка") + " ConText";
        ApplyButton.Content = remove ? "Удалить" : upgrade ? "Обновить" : "Установить";
        Status.Text = remove || upgrade ? "Перед продолжением сохраните открытые изменения." : "Windows x64   ·   Права администратора не нужны";
        Closing += (_,e)=>e.Cancel=busy;
        Closed += (_,_)=>Application.Current.Shutdown(result);
        PreviewKeyDown += (_,e)=>{if(e.Key==Key.Escape && !busy) Close();};
    }

    void DragTitle(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton==MouseButtonState.Pressed) DragMove();
    }
    void Cancel(object sender, RoutedEventArgs e) => Close();
    void Pick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title="Папка для ConText" };
        if (dialog.ShowDialog(this)==true)
        {
            var dir = new DirectoryInfo(dialog.FolderName);
            Folder.Text = dir.Name.Equals("ConText", StringComparison.OrdinalIgnoreCase)
                ? dir.FullName : Path.Combine(dir.FullName,"ConText");
        }
    }

    static void CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith('\\') || path.Length>180 ||
            path.Contains('"') || path[2..].Contains(':') || path.Any(char.IsControl) ||
            Path.GetPathRoot(path)==path || Path.GetFullPath(path)!=path || path.Split('\\').Any(s=>s.EndsWith(' ') || s.EndsWith('.')))
            throw new InvalidOperationException("Выберите локальную папку с полным путём длиной до 180 символов.");
        for (var dir=new DirectoryInfo(path); dir!=null; dir=dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("Выберите папку без ссылок и перенаправлений.");
    }
    static void CheckDataFolders(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var dir))
            foreach (var child in Directory.EnumerateDirectories(dir))
            {
                if (File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidOperationException("Папка данных содержит ссылки. Снимите флажок удаления данных.");
                pending.Push(child);
            }
    }
    static bool AppRunning()
    {
        if (!Mutex.TryOpenExisting(@"Local\ConText-v1",out var mutex)) return false;
        mutex.Dispose();
        return true;
    }
    static void StopApp()
    {
        if (!AppRunning()) return;
        if (EventWaitHandle.TryOpenExisting(CloseEvent,out var request))
        {
            using (request) request.Set();
            if (Mutex.TryOpenExisting(@"Local\ConText-v1",out var instance))
            {
                using (instance)
                {
                    try { if (instance.WaitOne(TimeSpan.FromSeconds(15))) instance.ReleaseMutex(); }
                    catch (AbandonedMutexException) { instance.ReleaseMutex(); }
                }
            }
        }
        if (AppRunning())
            throw new InvalidOperationException("Сохраните изменения, выберите «Выход» в меню ConText в трее и повторите попытку.");
    }
    void Progress(int percent, string text)
    {
        Fill.Width = (Width-62)*percent/100;
        Status.Text = text;
    }

    async void Apply(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (done) { result = Launch.IsChecked==true ? 11 : 10; Close(); return; }
        bool purge = remove && Purge.IsChecked==true;
        if (purge && Decide(this,"Удалить данные безвозвратно?",
                "Библиотека, настройки и резервные копии в папке данных ConText будут удалены. Восстановить их из программы не получится.",
                "Отмена","Удалить данные")!=1) return;
        Choices.IsEnabled = Purge.IsEnabled = ApplyButton.IsEnabled = BackButton.IsEnabled = CloseButton.IsEnabled = false;
        busy = true;
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Folder.Text.Trim());
            CheckPath(path);
            var dataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ConText","UserData");
            if ((path+"\\").StartsWith(dataPath+"\\",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выберите папку вне хранилища данных ConText.");
            if (remove && (!upgrade || !string.Equals(path,Source,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Папка установки не совпадает с зарегистрированной в Windows.");
            if (!upgrade && Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                throw new InvalidOperationException("Выберите пустую папку. Существующие файлы останутся на месте.");
            Progress(4,"Проверяем, закрыта ли программа…");
            using var guard = new Mutex(false,UpdateWorker.LockName,out bool first);
            if (!first) throw new InvalidOperationException("Дождитесь окончания другого обновления.");
            await Task.Run(StopApp);
            if (remove)
            {
                if (purge && Directory.Exists(Paths.Root))
                {
                    CheckPath(Paths.Root);
                    await Task.Run(()=>CheckDataFolders(Paths.Root));
                }
                result = purge ? 11 : 10; busy = false; Close(); return;
            }
            var options = $"[Setup]\r\nPath={path}\r\nDesktop={(DesktopLink.IsChecked==true?1:0)}\r\nStart={(Startup.IsChecked==true?1:0)}\r\n";
            var progress = new Progress<int>(value=>{if (busy) Progress(value, value<70?"Копируем файлы программы…":"Проверяем и устанавливаем файлы…");});
            await Task.Run(()=>Install(path,options,progress));
            done = true; result = 10;
            HeadingText.Text = "Всё готово";
            Intro.Text = $"ConText {MainWindow.DisplayVersion} установлен. Изменить параметры запуска можно в настройках.";
            Choices.Visibility = BackButton.Visibility = Visibility.Collapsed;
            Launch.Visibility = Visibility.Visible;
            Progress(100,"Файлы программы установлены");
            ApplyButton.Content = "Готово";
        }
        catch (Exception ex)
        {
            TraceLog.Fault("setup",ex);
            Progress(0, ex switch {
                InvalidOperationException => ex.Message,
                UnauthorizedAccessException => "Нет прав для записи. Выберите папку в своём профиле.",
                InvalidDataException => "Не удалось проверить файлы программы. Загрузите установщик заново.",
                IOException => "Проверьте свободное место и доступ к файлам. Закройте ConText через трей и повторите попытку.",
                _ => "Установка прервана. Проверьте путь и пакет установки."
            });
        }
        finally
        {
            busy = false;
            Choices.IsEnabled = Purge.IsEnabled = ApplyButton.IsEnabled = BackButton.IsEnabled = CloseButton.IsEnabled = true;
        }
    }

    void Install(string path,string options,IProgress<int> progress)
    {
        if (!File.Exists(Path.Combine(Source,"Uninstall.exe")) || File.Exists(Path.Combine(Source,"installed.flag")))
            throw new InvalidDataException();
        var files = UpdateFiles.Files(Source);
        string parent = Directory.CreateDirectory(Path.GetDirectoryName(path)!).FullName;
        string session = Directory.CreateDirectory(Path.Combine(parent,".ConText-setup-"+Guid.NewGuid().ToString("N"))).FullName;
        var incoming = Directory.CreateDirectory(Path.Combine(session,"incoming")).FullName;
        try
        {
            File.WriteAllText(Path.Combine(Source,"options.ini"),options,Encoding.Unicode);
            int i=0;
            foreach (var name in files.Append("Uninstall.exe"))
            {
                var dest = Path.Combine(incoming,name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(Path.Combine(Source,name),dest);
                if (++i%12==0) progress.Report(8+60*i/(files.Count+1));
            }
            progress.Report(74);
            if (!UpdateFiles.Files(incoming).SetEquals(files)) throw new InvalidDataException();
            if (upgrade)
            {
                UpdateFiles.Install(path,session,()=>
                {
                    File.Move(Path.Combine(incoming,"Uninstall.exe"), Path.Combine(path,"Uninstall.exe"),true);
                    return true;
                });
            }
            else
            {
                File.WriteAllText(Path.Combine(incoming,"installed.flag"),"");
                if (Directory.Exists(path)) Directory.Delete(path,false);
                Directory.Move(incoming,path);
            }
        }
        finally
        {
            if (!File.Exists(Path.Combine(session,"started")) || File.Exists(Path.Combine(session,"complete")) ||
                File.Exists(Path.Combine(session,"rolled-back")))
                try { Directory.Delete(session,true); }
                catch (Exception ex) { TraceLog.Fault("setup-cleanup",ex); }
        }
    }
}
