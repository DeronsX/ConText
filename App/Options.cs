using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace ConText;

public partial class MainWindow
{
    void Options()
    {
        if (!Leave()) return;
        bool original = Painted;
        var cfg = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(p))!;
        var w = Dialog(this, "Настройки ConText", 875, 650); w.MinWidth = 710; w.MinHeight = 475;
        var tabs = new ListBox { Width = 223, ItemsSource = new[] { "Общие", "Подстановка текста", "Горячие клавиши", "Звуки", "Внешний вид", "Исключения приложений", "Импорт и экспорт", "Резервное копирование", "Диагностика", "О приложении" } };
        var panel = new StackPanel();
        bool saved = false;
        void Add(params FrameworkElement[] controls) { foreach (var el in controls) panel.Children.Add(el); }
        void Safe(Action act) { try { act(); } catch (Exception ex) { NoticeDialog(w, ex.Message, "ConText"); } }
        TextBox Input(string current, Action<string> set, bool multiline = false)
        {
            var t = Box(current); if (multiline) { t.Height = 92; t.AcceptsReturn = true; t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; t.VerticalContentAlignment = VerticalAlignment.Top; }
            t.TextChanged += (_, _) => set(t.Text); return t;
        }
        StackPanel Num(string label, double v, double min, double max, Action<double> set, double step = 1)
        {
            var t = Label(label + "   " + v, "Muted", 13);
            var s = new Slider { Minimum = min, Maximum = max, Value = v, TickFrequency = step, IsSnapToTickEnabled = true };
            s.ValueChanged += (_, _) => { double val = Math.Round(s.Value, 2); t.Text = label + "   " + val; set(val); };
            return Stack(t, s.Gap(top: 6)).Gap(bottom: 14);
        }
        string? ChooseFile(string filter, bool write = false, string? dir = null)
        {
            FileDialog d = write ? new SaveFileDialog() : new OpenFileDialog(); d.Filter = filter; if (dir != null) d.InitialDirectory = dir;
            return d.ShowDialog(w) == true ? d.FileName : null;
        }
        string selectedTheme = "";
        void UpdateLook() { ShowBrand(); Theme(cfg.Look); }
        void Draw()
        {
            panel.Children.Clear(); Add(Heading((string)tabs.SelectedItem));
            switch (tabs.SelectedIndex)
            {
                case 0:
                    Add(Check("Запускать при входе в Windows", cfg.AutoStart, b => cfg.AutoStart = b),
                    Check("Запускать в трее", cfg.StartHidden, b => cfg.StartHidden = b), Check("Сворачивать в трей", cfg.ToTray, b => cfg.ToTray = b),
                    Check("Поиск сразу во всех разделах", cfg.AllSearch, b => cfg.AllSearch = b),
                    Label("Закрытие окна оставляет ConText в трее. Для полного завершения выберите «Выход».", "Muted").Gap(top: 12)); break;
                case 1:
                    Add(Check("Распознавать сокращения во всех приложениях", cfg.Hook, b => cfg.Hook = b),
                    Field("Способ вставки", Combo(methods, methods[(int)cfg.Method], v => cfg.Method = (Paste)Array.IndexOf(methods, v))),
                    Num("Ожидание продолжения сокращения, мс", cfg.PrefixDelay, 60, 500, v => cfg.PrefixDelay = (int)v, 10),
                    Check("Учитывать скорость набора при общем начале сокращений", cfg.AdaptivePrefix, v => cfg.AdaptivePrefix = v),
                    Label("Только для совпадающих начал. При медленном наборе пауза может увеличиться до 400 мс. Пробел подтверждает выбор сразу.", "Muted", 13).Gap(bottom: 10),
                    Num("Задержка возврата буфера после чтения, мс", cfg.PostReadDelay, 0, 5000, v => cfg.PostReadDelay = (int)v, 10),
                    Label("Для новых шаблонов", "Lilac").Gap(top: 10, bottom: 8),
                    Field("Активация", Combo(activations, activations[(int)cfg.Trigger], v => cfg.Trigger = (Trigger)Array.IndexOf(activations, v))),
                    Label("Сокращения распознаются с начала слова с учётом регистра.", "Muted", 13).Gap(bottom: 6), Check("Обе раскладки RU / EN", cfg.AnyLayout, b => cfg.AnyLayout = b)); break;
                case 2:
                    Add(Field("Быстрый поиск", Input(cfg.SearchKey, v => cfg.SearchKey = v)), Field("Пауза и возобновление", Input(cfg.PauseKey, v => cfg.PauseKey = v)), Label("Пример сочетания  Ctrl+Shift+Space. Очистите поле, чтобы отключить сочетание.", "Muted")); break;
                case 3:
                    Add(Check("Тихий сигнал после подстановки", cfg.Sounds, b => cfg.Sounds = b),
                    Num("Громкость, %", cfg.Volume, 0, 100, v => cfg.Volume = (int)v),
                    Btn("Прослушать", () => Safe(() => { sound.Load(cfg); sound.Play(); }), "Primary")); break;
                case 4:
                    string[] positions = ["Отображать у текстового курсора", "Отображать по центру экрана", "Отображать у указателя мыши"];
                    var l = cfg.Look; string[] modes = ["Тёмная", "Светлая", "Системная"];
                    var themes = Combo(modes, l.Mode, v => {
                        Painted=false; l.Mode=v;
                        l.Colors = l.Colors.Where(k => k.Key is "Accent" or "Bright" or "Lilac" or "OnAccent").ToDictionary();
                        UpdateLook(); Draw();
                    });
                    if (Painted) themes.SelectedIndex=-1;
                    Add(Field("Вид интерфейса", Combo(["Стандартный", "Классический"], cfg.Classic ? "Классический" : "Стандартный", v => cfg.Classic = v == "Классический")),
                    Field("Меню сокращения раздела", Combo(positions,positions[(int)cfg.MenuPosition],
                        v => cfg.MenuPosition=(MenuPosition)Array.IndexOf(positions,v))),
                    Pair(Field("Тема", themes),
                    Field("Шрифт", Combo(new[] { "Inter", "Manrope" }.Concat(Fonts.SystemFontFamilies.Select(f => f.Source).Order()).Distinct(), l.Font, s => { l.Font = s; UpdateLook(); }))),
                    Pair(Num("Размер", l.Size, 11, 19, v => { l.Size = v; UpdateLook(); }), Num("Насыщенность", l.Weight, 300, 800, v => { l.Weight = (int)v; UpdateLook(); }, 100)),
                    Pair(Num("Скругление", l.Radius, 0, 20, v => { l.Radius = v; UpdateLook(); }), Num("Плотность", l.Density, .6, 1.5, v => { l.Density = v; UpdateLook(); }, .1)));
                    var savedThemes = Combo(cfg.Themes.Keys.Order(),selectedTheme);
                    if (!cfg.Themes.ContainsKey(selectedTheme)) savedThemes.SelectedIndex = -1;
                    var applyTheme = Btn("Применить", () =>
                    {
                        if (savedThemes.SelectedItem is not string key) return;
                        selectedTheme=key;
                        Painted=false; cfg.Look=cfg.Themes[key].Snapshot(); UpdateLook(); Draw();
                    });
                    var deleteTheme = Btn("Удалить", () =>
                    {
                        if (savedThemes.SelectedItem is not string key ||
                            Decide(w,"Удалить тему?",key,"Удалить","Отмена") != 0) return;
                        cfg.Themes.Remove(key); selectedTheme=""; Draw();
                    });
                    void Selection() => applyTheme.IsEnabled=deleteTheme.IsEnabled=savedThemes.SelectedIndex>=0;
                    savedThemes.SelectionChanged+=(_,_)=>Selection();
                    Selection();
                    Add(Field("Мои темы",savedThemes), Wrap(Btn("Сохранить как…", () =>
                    {
                        var key=Ask(w,"Название темы",savedThemes.SelectedItem as string ?? "")?.Trim();
                        if (string.IsNullOrEmpty(key)) return;
                        if (key.Length>80) { NoticeDialog(w,"Название должно содержать до 80 символов.","Мои темы"); return; }
                        if (cfg.Themes.ContainsKey(key) && Decide(w,"Заменить тему?",key,"Заменить","Отмена")!=0) return;
                        cfg.Themes[key]=cfg.Look.Snapshot(); selectedTheme=key; Draw();
                    }),applyTheme.Gap(8),deleteTheme.Gap(8)).Gap(bottom:14));
                    string[] captions = ["Основной фон", "Глубокий фон", "Панели", "Элементы", "Акцент", "Яркий акцент", "Дополнительный", "Выделение", "Редактор", "Текст", "Подписи", "Границы", "Активность", "Текст кнопки", "Избранное"];
                    for (int i = 0; i < Names.Length; i++)
                    {
                        var key = Names[i]; var hex = Box(BrushOf(key).ToString());
                        var chip = Btn("", () => hex.Text = PickColor(hex.Text) ?? hex.Text); chip.Width = 45; chip.SetResourceReference(BackgroundProperty, key);
                        hex.Width = 126; hex.TextChanged += (_, _) =>
                        {
                            if (!TryColor(hex.Text,out _)) { hex.ToolTip="Пример цвета #9067F3"; return; }
                            hex.ToolTip=null; l.Colors[key] = hex.Text; UpdateLook();
                        };
                        Add(Pair(Label(captions[i]), Line(chip, hex.Gap(8))).Gap(bottom: 5));
                    }
                    Add(Wrap(Btn("Импорт темы", () => Safe(() =>
                    {
                        if (ChooseFile("Тема JSON|*.json", false, Paths.FileIn("themes")) is string f)
                        {
                            var look = JsonSerializer.Deserialize<Look>(File.ReadAllText(f))!;
                            if (look.Colors == null || look.Font == null) throw new InvalidDataException();
                            Painted=false; cfg.Look = look; UpdateLook(); Draw();
                        }
                    })), Btn("Экспорт темы", () => Safe(() => { if (ChooseFile("Тема JSON|*.json", true, Paths.FileIn("themes")) is string f) Atomic.Json(f, l); })).Gap(8),
                    Btn("Сброс", () => { Painted=false; cfg.Look = new(); UpdateLook(); Draw(); }).Gap(8))); break;
                case 5:
                    Add(Field("Имена процессов или пути к EXE, по одному в строке", Input(cfg.Exclusions, v => cfg.Exclusions = v, true)),
                    Field("Игры · пауза, пока игра на переднем плане", Input(cfg.Games, v => cfg.Games = v, true)),
                    Field("Профили вставки · пример.exe=Unicode или редактор.exe=Clipboard", Input(cfg.Profiles, v => cfg.Profiles = v, true))); break;
                case 6:
                    Add(Field("Формат экспорта", Combo(exportLabels, cfg.Format == extensions[1] ? exportLabels[1] : cfg.Format, v => cfg.Format = extensions[Array.IndexOf(exportLabels, v)])), Wrap(
                        Btn("Импорт настроек", () => Safe(() =>
                        {
                            if (ChooseFile("Настройки JSON|*.json") is string path)
                            {
                                var data = Preferences.Read(path); data.AutoStart = cfg.AutoStart; data.BackupFolder = cfg.BackupFolder; cfg = data; UpdateLook(); Draw();
                            }
                        })), Btn("Экспорт настроек", () => Safe(() => { if (ChooseFile("Настройки JSON|*.json", true) is string path) Atomic.Json(path, cfg); })).Gap(8)),
                        Label("Для переноса библиотеки с полным набором параметров используйте формат .context.", "Muted").Gap(top: 12)); break;
                case 7:
                    var history = new ListBox { ItemsSource = db.History().Select(Path.GetFileName).ToList(), Height = 190 };
                    Add(Num("Интервал в часах · 0 отключает расписание", cfg.BackupHours, 0, 168, v => cfg.BackupHours = (int)v),
                    Num("Количество копий", cfg.Keep, 1, 100, v => cfg.Keep = (int)v),
                    Label(cfg.BackupFolder == "" ? Paths.FileIn("backups") : cfg.BackupFolder, "Muted", 12),
                    Wrap(Btn("Выбрать папку", () =>
                    {
                        var d = new OpenFolderDialog(); if (d.ShowDialog(w) != true) return;
                        if (Paths.Portable && !d.FolderName.StartsWith(Paths.Root, StringComparison.OrdinalIgnoreCase)) { NoticeDialog(w, "Выберите папку внутри ConText Portable."); return; }
                        cfg.BackupFolder = Paths.Portable ? Path.GetRelativePath(Paths.Root, d.FolderName) : d.FolderName; Draw();
                    }), Btn("Создать копию", () => Safe(() => { FlushUsage(); db.Backup(); Draw(); })).Gap(8)).Gap(top: 8, bottom: 10), history,
                    Btn("Восстановить выбранную копию", () => Safe(() =>
                    {
                        if (history.SelectedIndex < 0) return;
                        var f = Path.Combine(db.BackupDir, (string)history.SelectedItem);
                        if (Decide(w, "Восстановить библиотеку?", "Текущее содержимое будет сохранено в отдельной копии.", "Восстановить", "Отмена") != 0) return;
                        FlushUsage();
                        catalog = new(db.Restore(f)); Configure(); Refresh(); Draw();
                    })).Gap(top: 6)); break;
                case 8:
                    using (var process = Process.GetCurrentProcess())
                    {
                        Add(Label($"Рабочий набор  {process.WorkingSet64 / 1048576d:F1} МиБ\nЗаписей в базе  {Lib.Items.Count}\n.NET  {Environment.Version}\n\nПапка данных\n{Paths.Root}"),
                        Btn("Проверить библиотеку", () => Safe(() => { db.Load().Check(); NoticeDialog(w, "Структура библиотеки корректна."); })).Gap(top: 16));
                    }
                    break;
                case 9:
                    var version = Label("ConText " + DisplayVersion);
                    version.Inlines.Add(new System.Windows.Documents.Run("  By Derons") { FontSize = 11, FontWeight = FontWeights.Normal, FontStyle = FontStyles.Italic, Foreground = AuthorBrush() });
                    Add(Line(version, Label("  ·  Windows x64", "Muted", 13)).Gap(bottom: 16),
                        Label("Текстовые шаблоны и автоподстановка\nОфлайн, без телеметрии.\n\nCtrl+N   Создать шаблон\nCtrl+F   Найти\nCtrl+S   Сохранить\nCtrl+D   Дублировать\n\nЛицензии находятся в папке Licenses."));
                    break;
            }
        }
        tabs.SelectionChanged += (_, _) => Draw(); tabs.SelectedIndex = 0;
        var ok = Btn("Сохранить", () => Safe(() =>
        {
            if (new[] { cfg.SearchKey, cfg.PauseKey }.Any(k => k != "" && !Engine.TryKey(k, out _, out _))) { NoticeDialog(w, "Проверьте горячие клавиши."); return; }
            if (!Lab.Active && p.AutoStart != cfg.AutoStart)
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (run == null) throw new UnauthorizedAccessException();
                if (cfg.AutoStart) run.SetValue("ConText", "\"" + Environment.ProcessPath + "\""); else run.DeleteValue("ConText", false);
            }
            p = cfg; ApplyPreferences(); SavePrefs(); saved = true; w.Close();
        }), "Primary");
        var body = new DockPanel(); body.Children.Add(tabs); body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }.Gap(18, 3));
        w.Content = Fill(null, Line(ok, Btn("Отмена", w.Close).Gap(8)).Gap(240, 12), body).Gap(16, 18, 18, 16); w.ShowDialog();
        if (!saved) { Painted=original; ShowBrand(); Theme(p.Look); sound.Load(p); }
    }
}
