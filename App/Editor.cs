using System.Windows.Documents;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace ConText;

public partial class MainWindow
{
    static readonly string[] activations = ["Сразу", "Пробел", "Enter", "Tab", "Свой символ", "Горячая клавиша"];
    static readonly string[] methods = ["Автоматически", "Буфер обмена", "Unicode"];
    static readonly string[] formats = ["Автоматически", "Обычный текст", "С оформлением"];
    static ComboBox Select(string[] values, int index) => Combo(values, values[index]);
    void OpenEdit(Entry? src)
    {
        editing = src?.Id; dirty = false; saveAction = null; Edit.Content = null;
        Empty.Visibility = src == null ? Visibility.Visible : Visibility.Collapsed;
        if (src == null) return;
        if (catalog.ById.ContainsKey(src.Id)) p.Last[CurrentView] = src.Id;
        var name = Box(src.Name); var keys = Box(string.Join(", ", src.Keys)); var hot = Box(src.Hotkey);
        var folders = Folders(src.Parent);
        foreach (var field in new[] { name, keys, hot }) field.SetResourceReference(StyleProperty, "Metadata");
        foreach (Control control in new Control[] { name, keys, hot, folders })
            control.SetResourceReference(MinHeightProperty, "FieldHeight");
        var activation = Select(activations, (int)src.Trigger); var separator = Box(src.Delimiter);
        var method = Select(methods, (int)src.Paste); var mode = Select(formats, (int)src.Mode);
        var enabled = Check("Активен", src.Enabled); var favorite = Check("Избранное", src.Favorite);
        var keep = Check("Оставлять разделитель", src.Keep); var layout = Check("Обе раскладки RU / EN", src.AnyLayout);
        foreach (var check in new[] { keep, layout })
            check.Content = Label((string)check.Content);
        foreach (var methodField in new Control[] { activation, separator, method, mode })
            methodField.SetResourceReference(MinHeightProperty, "FieldHeight");
        var options = Stack(Heading("Дополнительные параметры"),
            Pair(Field("Активация", activation), Field("Свой разделитель", separator)),
            Pair(Field("Способ вставки", method), Field("Содержимое", mode)),
            Label("Учитывается регистр. Сокращение должно начинаться с нового слова.", "Muted", 13), Pair(keep, layout));
        var switchLabel = Label("Дополнительные параметры", "Muted", 15);
        var extra = new Expander { Header = switchLabel, Margin = new Thickness(0, 4, 0, 0) };
        var rich = new RichTextBox { FontFamily = TemplateFace, FontWeight = FontWeights.Normal, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true, MinHeight = 70, BorderThickness = new(0), Padding = new(6), IsUndoEnabled = true };
        rich.SetResourceReference(BackgroundProperty, "Editor"); rich.SetResourceReference(ForegroundProperty, "Ink");
        try { rich.Document = RichBody.Load(src.Html, src.Text); } catch { rich.Document = RichBody.Load(null, src.Text); }
        bool changed = false;
        var fields = new FieldEditor(this,rich,src,()=>dirty=changed=true);
        rich.TextChanged += (_, _) => dirty = changed = true;
        foreach (var box in new[] { name, keys, hot, separator }) box.TextChanged += (_, _) => dirty = true;
        foreach (var combo in new[] { folders, activation, method, mode }) combo.SelectionChanged += (_, _) => dirty = true;
        foreach (var c in new[] { enabled, favorite, keep, layout }) c.Click += (_, _) => dirty = true;
        var top = Stack(Pair(Field("Название", name), Field("Раздел", folders), 1.5),
            Pair(Field("Сокращения через запятую", keys), Field("Горячая клавиша", hot), 1.5),
            Toolbar(rich,fields).Gap(bottom: 5));
        var editor = new Border { Child = rich, CornerRadius = new(8), BorderThickness = new(1), Padding = new(2) }.Ref(Border.BorderBrushProperty, "Line").Ref(Border.BackgroundProperty, "Editor");
        Entry Draft()
        {
            var latest = Lib.Get(src.Id) ?? src;
            return latest with
            {
                Name = name.Text.Trim(),
                Parent = FolderId(folders),
                Keys = keys.Text == string.Join(", ", src.Keys) ? src.Keys : keys.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray(),
                Hotkey = hot.Text.Trim(),
                Text = changed ? FieldEditor.TextWithIds(rich.Document) : src.Text,
                Fields = changed ? fields.Used() : src.Fields,
                Html = changed ? RichBody.Html(rich.Document) : src.Html,
                Rtf = changed ? fields.Used().Length == 0 ? RichBody.Rtf(rich.Document) : null : src.Rtf,
                BodyEdited = changed || src.BodyEdited,
                Enabled = enabled.IsChecked == true,
                Favorite = favorite.IsChecked == true,
                AnyLayout = layout.IsChecked == true,
                Keep = keep.IsChecked == true,
                Delimiter = separator.Text,
                Trigger = (Trigger)activation.SelectedIndex,
                Paste = (Paste)method.SelectedIndex,
                Mode = (ContentMode)mode.SelectedIndex,
                Modified = DateTime.UtcNow
            };
        }
        saveAction = () =>
        {
            try
            {
                var e = Draft();
                if (e.Text.Length == 0 && e.Html == null) { Notify("Введите текст шаблона."); return false; }
                if (e.Trigger == Trigger.Custom && e.Delimiter.Length != 1) { Notify("Укажите один разделитель."); return false; }
                if (e.Trigger == Trigger.Hotkey && e.Hotkey == "") { Notify("Задайте сочетание клавиш."); return false; }
                if (!CheckEntry(this, e, out var next)) return false;
                if (!Commit(next, e.Id)) return false;
                Notify("Шаблон сохранён"); return true;
            }
            catch (Exception ex) { NoticeDialog(this, ex.Message); return false; }
        };
        var commands = Wrap(Btn("Сохранить", () => saveAction?.Invoke(), "Primary"), Btn("Отменить", CancelEdit).Gap(8),
            Btn("Тестировать", () => Guard(() => Test(Draft()))).Gap(8));
        foreach (Button button in commands.Children) button.Padding = new(9, 6, 9, 6);
        var toggles = Line(enabled.Gap(0, 4, 0, 4), favorite.Gap(12, 4, 0, 4));
        toggles.VerticalAlignment = VerticalAlignment.Center;
        // Keep both checkboxes together, even with a narrow splitter position.
        var actions = Wrap(commands.Gap(right: 10), toggles);
        var footer = Stack(actions.Gap(top: 8), extra);
        // Keep actions in place and reuse the whole viewport for advanced options.
        // Switching pages preserves the draft, caret and undo stack.
        var form = Fill(top, null, editor);
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = form
        };
        void Resize(object sender, SizeChangedEventArgs args)
        {
            form.Height = Math.Max(top.DesiredSize.Height + 78, scroller.ActualHeight);
        }
        scroller.SizeChanged += Resize;
        top.SizeChanged += Resize;
        void SwitchPage(object sender, RoutedEventArgs args)
        {
            bool advanced = extra.IsExpanded;
            switchLabel.Text = advanced ? "Вернуться к редактору" : "Дополнительные параметры";
            scroller.Content = advanced ? options : form;
            scroller.ScrollToTop();
        }
        extra.Expanded += SwitchPage;
        extra.Collapsed += SwitchPage;
        Edit.Content = Fill(null, footer, scroller);
        if (!catalog.ById.ContainsKey(src.Id)) Dispatcher.InvokeAsync(() => name.Focus(), DispatcherPriority.Loaded);
    }
    WrapPanel Toolbar(RichTextBox box,FieldEditor fields)
    {
        var tools = new WrapPanel { ItemHeight = 34 };
        StackPanel? group = null;
        void AddTool(string caption, string tip, Action fn)
        {
            if (group == null || caption is "B" or "A▾" or "• ≡" or "↗" or "↶" or "☺")
            {
                group = Line();
                group.Margin = new Thickness(0, 0, 5, 0);
                tools.Children.Add(group);
            }
            var b = Btn(caption, () => { box.Focus(); Guard(fn); }, "Flat");
            b.Width = b.Height = 32;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.Padding = new Thickness(0);
            b.FontSize = 14;
            b.FontWeight = FontWeights.SemiBold;
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            string? path = caption switch
            {
                "I" => "M6,1 H15 M1,15 H10 M10.5,1 L5.5,15",
                "B" => "M3,1 V15 H9 C16,15 16,8 9,8 H3 M3,1 H8 C15,1 15,8 8,8",
                "1." => "M0,3 L2,1 V6 M0,11 Q3,8 3,11 L0,15 H3 M7,3 H16 M7,8 H16 M7,13 H16",
                "↶" => "M1,7 L6,2 M1,7 L6,12 M2,7 H10 Q17,7 15,15",
                "↷" => "M15,7 L10,2 M15,7 L10,12 M14,7 H6 Q-1,7 1,15",
                "↗" => "M6,10 L10,6 M7,5 L10,2 C14,-1 18,4 15,7 L12,10 M4,7 L2,10 C-1,14 4,18 7,15 L10,12",
                "☺" => "M8,0 A8,8 0 1 0 8.01,0 M5,5 V7 M11,5 V7 M4,10 Q8,15 12,10",
                "≡" => "M1,2 H16 M1,6 H11 M1,10 H16 M1,14 H11",
                "• ≡" => "M0,3 H2 M0,8 H2 M0,13 H2 M5,3 H16 M5,8 H16 M5,13 H16",
                "▧" => "M2,12 L10,2 15,7 7,16 Z M1,16 H16",
                "U̲" => "M2,1 V7 Q2,16 12,12 Q14,11 14,7 V1 M1,16 H15",
                "S̶" => "M13,3 Q8,-1 4,2 Q0,7 8,8 Q16,9 12,14 Q8,17 3,14 M0,8 H16",
                _ => null
            };
            if (path != null)
            {
                var geometry = Geometry.Parse(path);
                geometry.Freeze();
                b.Content = new System.Windows.Shapes.Path
                {
                    Data = geometry, Width = 16, Height = 16, Stretch = Stretch.Uniform,
                    StrokeThickness = caption == "B" ? 2.25 : 1.55,
                    StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round, SnapsToDevicePixels = false
                }.Ref(System.Windows.Shapes.Shape.StrokeProperty, "Ink");
            }
            else if (caption == "15↕") b.Content = "15";
            else if (caption == "A▾") b.Content = Label("A", "Lilac", 15);
            b.ToolTip = tip;
            b.Focusable = false;
            group.Children.Add(b);
        }
        void Cmd(string label, string tip, RoutedCommand cmd) => AddTool(label, tip, () => cmd.Execute(null, box));
        void Set(DependencyProperty prop, object v) { box.Selection.ApplyPropertyValue(prop, v); box.Focus(); }
        void ColorTool(DependencyProperty prop) { if (PickColor("#9874ED") is string c) Set(prop, new SolidColorBrush(ColorOf(c))); }
        AddTool("Aa", "Шрифт", () => { if (Ask(this, "Шрифт", "", Fonts.SystemFontFamilies.Select(i => i.Source).Order().ToArray()) is string font) Set(TextElement.FontFamilyProperty, font == "Agency FB" ? TemplateFace : new FontFamily(font)); });
        AddTool("15↕", "Размер", () => { if (double.TryParse(Ask(this, "Размер шрифта", "15"), out var v)) Set(TextElement.FontSizeProperty, Math.Clamp(v, 7, 120)); });
        Cmd("B", "Полужирный", EditingCommands.ToggleBold); Cmd("I", "Курсив", EditingCommands.ToggleItalic); Cmd("U̲", "Подчёркивание", EditingCommands.ToggleUnderline);
        AddTool("S̶", "Зачёркивание", () => Set(Inline.TextDecorationsProperty, box.Selection.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection d && d.Any(x => x.Location == TextDecorationLocation.Strikethrough) ? new TextDecorationCollection() : TextDecorations.Strikethrough));
        AddTool("A▾", "Цвет текста", () => ColorTool(TextElement.ForegroundProperty)); AddTool("▧", "Выделение", () => ColorTool(TextElement.BackgroundProperty));
        Cmd("• ≡", "Маркированный список", EditingCommands.ToggleBullets); Cmd("1.", "Нумерация", EditingCommands.ToggleNumbering);
        AddTool("≡", "Выравнивание", () =>
        {
            int v = Decide(this, "Выравнивание", "Положение абзаца", "Слева", "По центру", "Справа", "По ширине", "RTL");
            if (v is >= 0 and <= 3) Set(Block.TextAlignmentProperty, new[] { TextAlignment.Left, TextAlignment.Center, TextAlignment.Right, TextAlignment.Justify }[v]);
            if (v == 4) Set(Block.FlowDirectionProperty, box.Selection.GetPropertyValue(Block.FlowDirectionProperty) is FlowDirection.RightToLeft ? FlowDirection.LeftToRight : FlowDirection.RightToLeft);
        });
        AddTool("↗", "Гиперссылка", () =>
        {
            if (Ask(this, "Адрес ссылки", "https://") is not string url || !SafeMarkup.Link(url)) return;
            if (box.Selection.IsEmpty) box.Selection.Text = url;
            _ = new Hyperlink(box.Selection.Start, box.Selection.End) { NavigateUri = new(url) };
        });
        AddTool("Tx", "Очистить форматирование", box.Selection.ClearAllProperties);
        Cmd("↶", "Отменить", ApplicationCommands.Undo); Cmd("↷", "Повторить", ApplicationCommands.Redo);
        AddTool("☺", "Эмодзи", () => Emoji(box)); AddTool("{x}", "Переменная", () => Variable(box));
        AddTool("+", "Добавить поле", fields.Add);
        return tools;
    }
    static void PutText(RichTextBox b, string text) { b.Selection.Text = text; b.CaretPosition = b.Selection.End; b.Focus(); }
    void Variable(RichTextBox b)
    {
        string[] tags = ["date", "time", "cursor", "field", "list", "var", "if", "include"];
        string[] names = ["Дата", "Время", "Курсор", "Поле ввода", "Список", "Переменная", "Условие", "Вложенный шаблон"];
        string[] samples = ["dd.MM.yyyy", "HH:mm", "", "Имя", "Город|Москва|Казань", "Имя|Значение", "Город|Казань|Да|Нет", ""];
        var w = Dialog(this, "Вставить переменную");
        var arg = Box(samples[0]);
        var options = Lib.Items.Where(i => !i.Folder && i.Id != editing).ToList();
        var nested = new ComboBox { ItemsSource = options, DisplayMemberPath = "Title", SelectedIndex = 0, Visibility = Visibility.Collapsed };
        var select = Combo(names, names[0], s =>
        {
            int i = Array.IndexOf(names, s); arg.Text = samples[i]; arg.Visibility = tags[i] is "cursor" or "include" ? Visibility.Collapsed : Visibility.Visible;
            nested.Visibility = tags[i] == "include" ? Visibility.Visible : Visibility.Collapsed;
        });
        w.Content = Stack(Field("Тип", select), arg, nested, Label("Разделяйте варианты знаком |. Для условия укажите имя, значение, текст при совпадении и при несовпадении.", "Muted", 12).Gap(top: 10),
            Btn("Вставить", () =>
            {
                int j = select.SelectedIndex;
                if (j < 0 || (tags[j] == "include" && nested.SelectedItem == null)) return;
                string value = tags[j] == "include" ? ((Entry)nested.SelectedItem!).Id.ToString() : arg.Text;
                PutText(b, "{{" + tags[j] + (value.Length > 0 ? ":" + value : "") + "}}"); w.Close();
            }, "Primary").Gap(top: 12)).Gap(20, 20, 20, 20);
        w.ShowDialog();
    }
    void Emoji(RichTextBox b)
    {
        var w = Dialog(this, "Эмодзи", 405, 360);
        var categories = new Dictionary<string, string>
        {
            ["Недавние"] = string.Join(" ", p.Recent),
            ["Эмоции"] = "🙂 😀 😄 😁 😅 😂 🤣 😊 😉 😇 😍 🥰 😎 🤗 🤔 🫡 🥳 🥹 😭 😔 🙁 😮 😴 😬 😡 🤯 🙃 🤩 🥲 😌 🤓 🫠",
            ["Жесты"] = "👍 👍🏽 👎 🙌 👋 👏 🤝 🙏 💪 🤞 👌 🤌 🫶 ✌️ 👇 👉 🧑‍💻 👨‍👩‍👧‍👦",
            ["Символы"] = "❤️ 💜 💚 💙 💛 🖤 ✅ ❌ ⚠️ ❗ ❓ 🔥 ✨ ⭐ 💯 🎉 💡 📌 🔔 💬 📧 📞 📎 📅 ⏰ 🚀",
            ["Природа"] = "🐈 🐶 🦊 🐻 🐼 🦉 🐳 🌿 🌸 🌹 🍀 🌈 ☀️ 🌙 ☁️ 🌧️ 🌍 🍎 ☕"
        };
        var q = Box(); var grid = new WrapPanel(); var cat = Combo(categories.Keys, "Эмоции");
        void Draw()
        {
            grid.Children.Clear();
            var words = "улыбка 🙂 😀 😄 😊;смех 😂 🤣;сердце ❤️ 💜 💚 💙 💛 🖤;огонь 🔥;хорошо 👍 👌;спасибо 🙏;привет 👋;галочка ✅;внимание ⚠️;праздник 🎉 🥳;ракета 🚀;кофе ☕;кот 🐈;время ⏰;семья 👨‍👩‍👧‍👦".Split(';');
            var query = q.Text.Trim();
            foreach (var em in categories.Where(k => query != "" || k.Key == (string)cat.SelectedItem).SelectMany(k => k.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(v => v.Contains(query) || k.Key.Contains(query, StringComparison.OrdinalIgnoreCase) || words.Any(s => s.Contains(query, StringComparison.OrdinalIgnoreCase) && s.Contains(v)))).Distinct())
            {
                var choice = Btn(em, () => { p.Recent.Remove(em); p.Recent.Insert(0, em); p.Recent = p.Recent.Take(22).ToList(); PutText(b, em); w.Close(); }, "Flat");
                EmojiGlyph(choice, em); grid.Children.Add(choice);
            }
        }
        q.TextChanged += (_, _) => Draw(); cat.SelectionChanged += (_, _) => Draw(); Draw();
        w.Content = Fill(Pair(Field("Поиск", q), Field("Категория", cat)), null, new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }).Gap(14, 14, 14, 14);
        w.ShowDialog();
    }
    void Test(Entry item)
    {
        var w = Dialog(this, "Проверка подстановки", 585, 410);
        var input = new RichTextBox { FontFamily = TemplateFace, FontWeight = FontWeights.Normal, Document = RichBody.Load(null), VerticalScrollBarVisibility = ScrollBarVisibility.Auto }.Ref(BackgroundProperty, "Editor").Ref(ForegroundProperty, "Ink");
        var m = new Matcher(new Catalog(new Library().Put(item with { Enabled = true, Parent = null })));
        void Show(int count = 0, string suffix = "")
        {
            var result = FieldWindow.Resolve(w, catalog, item, engine.UserClipboard);
            if (result.Text.Length == 0) return;
            if (count > 0) input.CaretPosition.DeleteTextInRun(-count);
            if (item.Html != null && item.Mode != ContentMode.Plain && !Variables.Dynamic(item.Text))
            {
                using var st = new MemoryStream(System.Text.Encoding.Latin1.GetBytes(RichBody.ToRtf(item.Html)));
                input.Selection.Load(st, DataFormats.Rtf); input.CaretPosition = input.Selection.End;
            }
            else PutText(input, result.Text);
            if (suffix != "") PutText(input, suffix);
            sound.Play();
        }
        input.PreviewTextInput += (_, a) =>
        {
            if (a.Text.Length == 1 && m.Feed(a.Text[0]) is Hit h)
            {
                a.Handled = true; Guard(() => Show(h.Delete - (item.Trigger == Trigger.Instant ? 1 : 0), h.Suffix));
            }
        };
        input.PreviewKeyDown += (_, a) =>
        {
            if (a.Key == Key.Back) m.Back();
            else if (a.Key is Key.Tab or Key.Enter)
            {
                if (m.Feed(a.Key == Key.Tab ? '\t' : '\r') is Hit h) { a.Handled = true; Guard(() => Show(h.Delete, h.Suffix)); }
            }
            else if (a.Key is Key.Left or Key.Right or Key.Up or Key.Down) m.Reset();
        };
        w.Content = Fill(Label("Введите сокращение или вставьте шаблон кнопкой.").Gap(bottom: 10), Line(Btn("Вставить", () => Guard(() => Show()), "Primary"), Btn("Закрыть", w.Close).Gap(8)).Gap(top: 10), input).Gap(20, 20, 20, 20);
        w.ContentRendered += (_, _) => input.Focus(); w.ShowDialog();
    }
    async void QuickFind(Native.Target target)
    {
        var w = Dialog(null, "Быстрый поиск", 560, 456); w.Topmost = true;
        var q = Box(); var list = new ListBox { ItemTemplate = (DataTemplate)FindResource("QuickRow") }; Entry? picked = null;
        void Update() { list.ItemsSource = catalog.Search(q.Text.Trim()).Where(catalog.Active).OrderByDescending(i => i.LastUse).Select(RowOf).ToList(); list.SelectedIndex = 0; }
        void SelectRow() { if (list.SelectedItem is RowView row) { picked = row.Item; w.Close(); } }
        bool enter = false;
        w.PreviewKeyUp += (_, a) => { if (a.Key == Key.Enter && enter) { a.Handled = true; enter = false; SelectRow(); } };
        q.TextChanged += (_, _) => Update(); Update(); list.MouseDoubleClick += (_, _) => SelectRow();
        w.PreviewKeyDown += (_, a) =>
        {
            if (a.Key == Key.Enter) { a.Handled = true; if (!a.IsRepeat) enter = true; }
            if (a.Key is Key.Down or Key.Up && list.Items.Count > 0) { a.Handled = true; list.SelectedIndex = Math.Clamp(list.SelectedIndex + (a.Key == Key.Up ? -1 : 1), 0, list.Items.Count - 1); list.ScrollIntoView(list.SelectedItem); }
        };
        w.Content = Fill(q.Gap(bottom: 10), null, list).Gap(16, 16, 16, 16); w.ContentRendered += (_, _) => { w.Activate(); q.Focus(); }; w.ShowDialog();
        if (picked == null) return;
        bool can = target.Valid && (target.Same || Native.SetForegroundWindow(target.Hwnd));
        for(int i=0;can && !target.Same && i<12;i++)
        {
            var foreground=Native.GetForegroundWindow();
            if (foreground!=0 && foreground!=target.Hwnd) break;
            await Task.Delay(10);
        }
        if (can && target.Same && !paused) engine.Insert(target, new(picked, 0, ""));
        else if (Decide(null, "Нет безопасного поля ввода", "Скопировать выбранный текст в буфер обмена?", "Копировать", "Отмена") == 0) Guard(() => Clipboard.SetText(FieldWindow.Resolve(null,catalog,picked,engine.UserClipboard).Text));
    }
}
