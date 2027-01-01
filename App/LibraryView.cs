using System.Collections.ObjectModel;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ConText;

public record RowView(Entry Item, string Folder, bool Enabled, int Depth=0, bool Open=false)
{
    public Thickness Indent => new(Math.Min(130, Depth * 15),0,0,0);
    public double Angle => Open?90:0;
    public Visibility Branch => Item.Folder ? Visibility.Visible : Visibility.Hidden;
    bool Caption => !Item.Folder && Item.Name.Length != 0 && Item.Badge.Length == 0 && Item.Text.Length != 0;
    public string Title => Caption ? Item.Preview : Item.Title;
    // Only the visible rows in quick search need the combined description.
    public string Detail => Folder + "   " + (Caption ? Item.Name : "") + string.Join(" · ", Item.Keys) + " " + Item.Hotkey;
    public string Badge => Caption ? Item.Name : Item.Badge;
    public string Preview => Item.Preview;
    public double Alpha => Enabled ? 1 : .46;
    public string Star => Item.Favorite ? "★  " : "";
    public Visibility HasKey => Badge.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
}
public partial class MainWindow
{
    static readonly string[] views = ["Все разделы", "Избранное", "Недавно использованные", "Отключённые", "Без раздела"];
    static readonly string[] sorts = ["Порядок", "Название", "Сокращение", "Изменение", "Частота"];
    Guid? CurrentFolder => Guid.TryParse(p.View, out var g) ? g : null;
    Guid? editing;
    bool dirty, updating;
    Func<bool>? saveAction;
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(55) };
    RowView RowOf(Entry e) => new(e, catalog.PathOf(e.Parent), catalog.Active(e));
    string CurrentView => p.Classic ? "tree" : p.View;
    Entry[] Selection() => Rows.SelectedItems.Cast<RowView>().Select(i => i.Item).Where(e=>!e.Folder).ToArray();
    void BindLibrary()
    {
        BindTree();
        New.Click += (_, _) => Add(); First.Click += (_, _) => Add();
        FromAText.Click += (_, _) => ImportPath(null, true);
        Import.Click += (_, _) => ImportPath(); Export.Click += (_, _) => ExportData(Lib);
        Settings.Click += (_, _) => Options();
        Sections.Click += (_, _) => SectionList();
        Search.TextChanged += (_, _) => { Placeholder.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed; debounce.Stop(); debounce.Start(); };
        debounce.Tick += (_, _) => { debounce.Stop(); Refresh(false); };
        SearchMode.Click += (_, _) => { p.AllSearch = !p.AllSearch; Refresh(false); };
        Rows.SelectionChanged += (_, _) =>
        {
            if (updating || Rows.SelectedItem is not RowView row || row.Item.Folder || row.Item.Id == editing) return;
            if (!Leave()) { Choose(editing); return; }
            OpenEdit(row.Item);
        };
        Rows.PreviewMouseRightButtonDown += (_, a) =>
        {
            if (ItemsControl.ContainerFromElement(Rows, a.OriginalSource as DependencyObject) is ListBoxItem item)
            {
                if (!item.IsSelected) Rows.SelectedItem = item.Content;
                a.Handled = true; Actions(item);
            }
        };
        Bulk.Click += (_, _) => Actions(Bulk);
        Sort.Click += (_, _) => Menu(Sort, sorts.Select(v => (v, (Action)(() => { p.Sort = v; Refresh(false); }))).ToArray());
        PreviewKeyDown += (_, a) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (a.Key == Key.N) Add();
                else if (a.Key == Key.S) saveAction?.Invoke();
                else if (a.Key == Key.D) Duplicate();
                else if (a.Key == Key.F) { Search.Focus(); Search.SelectAll(); } else return;
            }
            else if (a.Key == Key.Delete && Rows.IsKeyboardFocusWithin) Remove();
            else if (a.Key == Key.Escape) { if (Search.IsKeyboardFocusWithin) Search.Clear(); else CancelEdit(); }
            else return;
            a.Handled = true;
        };
        PreviewDragOver += (_, a) => { if (a.Data.GetDataPresent(DataFormats.FileDrop)) { a.Effects = DragDropEffects.Copy; a.Handled = true; } };
        PreviewDrop += (_, a) => { if (a.Data.GetData(DataFormats.FileDrop) is string[] paths) { a.Handled = true; foreach (var path in paths) ImportPath(path); } };
        Point start = default; Entry? dragging = null;
        Rows.PreviewMouseLeftButtonDown += (_, a) => { start = a.GetPosition(Rows); dragging = ((ItemsControl.ContainerFromElement(Rows, a.OriginalSource as DependencyObject) as ListBoxItem)?.Content as RowView)?.Item; };
        Rows.MouseMove += (_, a) =>
        {
            if (dragging != null && a.LeftButton == MouseButtonState.Pressed && (a.GetPosition(Rows) - start).Length > 8)
            {
                var source = dragging; dragging = null; DragDrop.DoDragDrop(Rows, source, DragDropEffects.Move);
            }
        };
        Rows.Drop += (_, a) =>
        {
            if (a.Data.GetData(typeof(Entry)) is not Entry s) return;
            if (ItemsControl.ContainerFromElement(Rows,a.OriginalSource as DependencyObject) is ListBoxItem item)
                DropEntry(s, ((RowView)item.Content).Item, a.GetPosition(item).Y/Math.Max(1,item.ActualHeight));
            else if (TreeMode) DropEntry(s,null,0);
        };
    }
    void Remember()
    {
        if (editing is Guid g && catalog.ById.ContainsKey(g)) p.Last[CurrentView] = g;
        if (Child<ScrollViewer>(Rows) is { } s) p.Scroll[CurrentView] = s.VerticalOffset;
    }
    void Choose(Guid? selected)
    {
        updating = true;
        Rows.SelectedItem = selected is Guid id && id != Guid.Empty
            ? Rows.Items.Cast<RowView>().FirstOrDefault(i => i.Item.Id == id) : null;
        if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
        updating = false;
    }
    void Refresh(bool restore = true, Guid? focus = null)
    {
        if (CurrentFolder is Guid g && !catalog.ById.ContainsKey(g)) p.View = views[0];
        LayoutMode();
        if (TreeMode && focus is Guid key && Lib.Get(key) is Entry found) p.Expanded.UnionWith(catalog.Ancestors(found.Parent));
        var folder = Lib.Get(CurrentFolder);
        SectionName.Text = folder == null ? p.View : folder.Title + (folder.Badge == "" ? "" : "   ·   " + folder.Badge);
        SearchMode.Content = p.AllSearch ? "Везде" : "Ctrl + F";
        Sort.Content = p.Sort + "  ↓";
        var total = Lib.Items.Count - catalog.FolderCount;
        Counts.Text = $"Шаблонов  {total}    ·    Разделов  {Lib.Items.Count - total}";
        string text = Search.Text.Trim();
        var data = catalog.Search(text);
        if (!p.AllSearch || text == "") data = p.View switch
        {
            "Избранное" => data.Where(i => i.Favorite),
            "Недавно использованные" => data.Where(i => i.LastUse != null),
            "Отключённые" => data.Where(i => !catalog.Active(i)),
            "Без раздела" => data.Where(i => i.Parent == null),
            _ => folder == null ? data : data.Where(i => i.Parent == folder.Id)
        };
        data = p.Sort switch
        {
            "Название" => data.OrderBy(i => i.Title),
            "Сокращение" => data.OrderBy(i => i.Badge),
            "Изменение" => data.OrderByDescending(i => i.Modified),
            "Частота" => data.OrderByDescending(i => i.Uses),
            _ => p.View == views[2] ? data.OrderByDescending(i => i.LastUse) : data.OrderBy(i => i.Order)
        };
        var rows = TreeMode ? TreeRows(text) : data.Select(RowOf).ToList();
        Browser.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Welcome.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WelcomeTitle.Text = text.Length > 0 ? "Ничего не найдено" : "Здесь пока нет шаблонов";
        WelcomeText.Text = text.Length > 0 ? "Измените запрос или включите поиск\nпо всей библиотеке." : "Импортируйте готовую библиотеку\nили создайте первый шаблон.";
        updating = true;
        if (Rows.ItemsSource is ObservableCollection<RowView> current && current.Count==rows.Count &&
            current.Select((r,i)=>r.Item.Id==rows[i].Item.Id).All(same=>same))
        {
            for(int i=0;i<rows.Count;i++) if (current[i]!=rows[i]) current[i]=rows[i];
        }
        else Rows.ItemsSource=new ObservableCollection<RowView>(rows);
        updating = false;
        var id = focus ?? (restore ? p.Last.GetValueOrDefault(CurrentView) : editing);
        Choose(id);
        if (restore)
        {
            OpenEdit(Rows.SelectedItem is RowView {Item.Folder:false} selected ? selected.Item : null);
            if (focus == null && p.Scroll.TryGetValue(CurrentView, out var y)) Dispatcher.InvokeAsync(() => Child<ScrollViewer>(Rows)?.ScrollToVerticalOffset(y), DispatcherPriority.Loaded);
        }
    }
    void Add() { if (!Leave()) return; var parent = Destination; Choose(null); OpenEdit(new Entry { Parent = parent, Order = Lib.Items.Count, Trigger = p.Trigger, AnyLayout = p.AnyLayout }); }
    bool Leave()
    {
        if (!dirty) return true;
        return Decide(this, "Есть несохранённые изменения", "Сохранить изменения в шаблоне?", "Сохранить", "Отменить изменения", "Продолжить") switch
        {
            0 => saveAction?.Invoke() == true,
            1 => Discard(),
            _ => false
        };
    }
    bool Discard() { OpenEdit(Lib.Get(editing)); return true; }
    void CancelEdit() { if (dirty && Decide(this, "Отменить изменения?", "Вернуть последнюю сохранённую версию?", "Отменить изменения", "Продолжить") != 0) return; OpenEdit(Lib.Get(editing)); }
    bool Commit(Library next, Guid? focus = null, bool backup = false)
    {
        try
        {
            var updated = new Catalog(next);
            FlushUsage();
            if (backup) db.Backup();
            db.SaveChanges(updated, catalog);
            var prior=catalog;
            catalog = updated; dirty = false;
            folderIndex=null; folderOptions=null;
            p.Expanded.RemoveWhere(id=>!catalog.ById.ContainsKey(id));
            Configure();
            if (!RefreshSingle(prior,focus)) Refresh(true,focus);
            return true;
        }
        catch (Exception ex) { NoticeDialog(this, ex.Message, "ConText"); return false; }
    }
    bool RefreshSingle(Catalog prior,Guid? focus)
    {
        int index=Rows.SelectedIndex;
        if (focus is not Guid id || Search.Text.Length!=0 || (!TreeMode && p.Sort!=sorts[0]) ||
            Rows.ItemsSource is not ObservableCollection<RowView> visible ||
            index<0 || visible[index].Item.Id!=id ||
            prior.ById.Count!=catalog.ById.Count || !catalog.ById.TryGetValue(id,out var item) || item.Folder) return false;
        var old=visible[index];
        if (item.Parent!=old.Item.Parent || item.Order!=old.Item.Order || item.Enabled!=old.Item.Enabled ||
            item.Favorite!=old.Item.Favorite || prior.Library.Items.Any(e=>e.Id!=id &&
                !ReferenceEquals(e,catalog.ById.GetValueOrDefault(e.Id)))) return false;
        updating=true;
        try { visible[index]=old with { Item=item }; Rows.SelectedIndex=index; }
        finally { updating=false; }
        OpenEdit(item);
        return true;
    }
    void Actions(FrameworkElement anchor)
    {
        if (Rows.SelectedItem is RowView { Item.Folder:true } folder) { SectionActions(anchor,folder.Item,null); return; }
        if (Selection().Length == 0) { Notify("Сначала выберите шаблон."); return; }
        Menu(anchor, ("Скопировать текст", () => Guard(() => Clipboard.SetText(string.Join("\r\n", Selection().Select(i => i.DisplayText))))),
        ("Дублировать", Duplicate), ("Переместить…", MoveItems), ("Изменить избранное", () => Mass(e => e with { Favorite = !e.Favorite })),
        ("Включить", () => Mass(e => e with { Enabled = true })), ("Отключить", () => Mass(e => e with { Enabled = false })),
        ("Экспортировать…", () => ExportData(Lib.Subset(Selection().Select(i => i.Id)))), ("Удалить…", Remove));
    }
    void Mass(Func<Entry, Entry> mutation)
    {
        var ids = Selection().Select(i => i.Id).ToArray();
        if (ids.Length == 0 || !Leave()) return;
        Commit(Lib.Put(ids.Select(id => mutation(catalog.ById[id]) with { Modified = DateTime.UtcNow })), ids[0], ids.Length > 1);
    }
    void Duplicate()
    {
        var picked = Selection(); if (picked.Length == 0 || !Leave()) return;
        var copies = picked.Select((i, n) => catalog.ById[i.Id].Duplicate(Lib.Items.Count + n) with { Name = i.Title + " · дубликат", Enabled = false }).ToList();
        Commit(Lib.Put(copies), copies[0].Id);
    }
    void Remove()
    {
        if (Rows.SelectedItem is RowView { Item.Folder:true } folder) { DeleteFolder(folder.Item); return; }
        var picked = Selection();
        if (picked.Length == 0 || !Leave() || Decide(this, "Удаление", $"Удалить выбранные шаблоны ({picked.Length})?", "Удалить", "Отмена") != 0) return;
        Commit(Lib.Delete(picked.Select(i => i.Id)), null, true);
    }
    Catalog? folderIndex;
    List<FolderOption>? folderOptions;
    ComboBox Folders(Guid? current, HashSet<Guid>? ignore = null)
    {
        if (folderIndex!=catalog || folderOptions==null)
        {
            folderOptions = [new(null,"Без раздела"),..catalog.Folders.Select(e => new FolderOption(e.Id,catalog.PathOf(e.Id))).OrderBy(x=>x.Name)];
            folderIndex=catalog;
        }
        var list=ignore==null?folderOptions:folderOptions.Where(v=>!v.Id.HasValue||!ignore.Contains(v.Id.Value)).ToList();
        return new ComboBox { ItemsSource = list, DisplayMemberPath = "Name", SelectedIndex = Math.Max(0, list.FindIndex(v => v.Id == current)) };
    }
    record FolderOption(Guid? Id, string Name) { public override string ToString() => Name; }
    static Guid? FolderId(ComboBox c) => (c.SelectedItem as FolderOption)?.Id;
    void MoveItems()
    {
        var w = Dialog(this, "Переместить в раздел"); var dest = Folders(Destination);
        w.Content = Stack(Field("Раздел", dest), Btn("Переместить", () => { w.Close(); Mass(i => i with { Parent = FolderId(dest) }); }, "Primary")).Gap(20, 20, 20, 20);
        w.ShowDialog();
    }
    void Switch(string view)
    {
        if (!Leave()) return; Remember(); p.View = view; Search.Clear(); debounce.Stop(); Refresh();
    }
    void SectionList()
    {
        var popup = new Popup { PlacementTarget = Sections, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 3 };
        var create = Btn("", () => { popup.IsOpen = false; EditSection(null); });
        create.Content = IconText("folder+", "Новый раздел", "Lilac"); create.Background = BrushOf("Selected"); create.HorizontalContentAlignment = HorizontalAlignment.Left;
        var list = new ListBox { MaxHeight = Math.Max(195, ActualHeight * .55), FontFamily=ListFace, FontWeight=FontWeights.SemiBold };
        ListBoxItem? active = null;
        void AddRow(string id, string name, string icon, int depth = 0, Entry? e = null)
        {
            var row = new ListBoxItem { Tag = id };
            var inner = new DockPanel();
            if (p.View == id) { var check = new System.Windows.Shapes.Path { Data = Geometry.Parse("M1,6 L5,10 14,1"), Stroke = BrushOf("Ink"), StrokeThickness = 1.6, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(check, Dock.Right); inner.Children.Add(check); active = row; }
            if (e != null && (e.Keys.Length > 0 || e.Hotkey != ""))
            {
                var badge = Label(string.Join(" · ", e.Keys.Append(e.Hotkey).Where(s => s != "")), "Lilac").Ref(TextBlock.FontSizeProperty, "DetailSize").Gap(6, 0, 6);
                DockPanel.SetDock(badge, Dock.Right); inner.Children.Add(badge);
            }
            FrameworkElement glyph = e != null && !string.IsNullOrEmpty(e.Icon) ? Label(e.Icon) : IconText(icon, "", icon == "star" ? "Gold" : "Ink");
            if (e != null && !string.IsNullOrEmpty(e.Color)) try { glyph = new TextBlock { Text = e.Icon == "" ? "●" : e.Icon, Foreground = new SolidColorBrush(ColorOf(e.Color)) }; } catch (Exception ex) { TraceLog.Fault("folder-color",ex); }
            inner.Children.Add(glyph.Gap(Math.Min(72, depth * 14), 0, 12));
            inner.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            row.Content = inner; row.ToolTip = name;
            if (e != null)
            {
                row.Opacity = catalog.Active(e) ? 1 : .5;
                row.PreviewMouseRightButtonDown += (_, a) => { a.Handled = true; popup.StaysOpen = true; SectionActions(row, e, popup); };
                row.AllowDrop = true; Point start = new();
                row.PreviewMouseLeftButtonDown += (_, a) => start = a.GetPosition(list);
                row.MouseMove += (_, a) => { if (a.LeftButton == MouseButtonState.Pressed && (a.GetPosition(list) - start).Length > 9) DragDrop.DoDragDrop(row, e, DragDropEffects.Move); };
                row.Drop += (_, a) => { if (a.Data.GetData(typeof(Entry)) is Entry src) { popup.IsOpen = false; DropEntry(src, e, a.GetPosition(row).Y/Math.Max(1,row.ActualHeight)); } };
            }
            row.PreviewMouseLeftButtonUp += (_, a) => { a.Handled = true; popup.IsOpen = false; Switch(id); };
            list.Items.Add(row);
        }
        string[] icons = ["folder", "star", "recent", "off", "folder"];
        for (int j = 0; j < views.Length; j++) AddRow(views[j], views[j], icons[j]);
        foreach (var (f,depth) in catalog.Outline(null,true)) AddRow(f.Id.ToString(), f.Title, "folder", depth, f);
        list.PreviewKeyDown += (_, a) =>
        {
            if (a.Key == Key.Escape) popup.IsOpen = false;
            if (a.Key == Key.Enter && list.SelectedItem is ListBoxItem item) { popup.IsOpen = false; Switch((string)item.Tag); }
        };
        popup.Child = new Border { Width = Math.Max(320, Sections.ActualWidth), CornerRadius = new(Math.Clamp(p.Look.Radius, 0, 20)), Background = BrushOf("Panel"), BorderThickness = new(1), BorderBrush = BrushOf("Line"), Padding = new(8), Child = Stack(create, new Separator().Gap(2, 5, 2, 4), list) };
        popup.Opened += (_, _) => { list.SelectedItem = active; active?.Focus(); if (active != null) list.ScrollIntoView(active); };
        popup.IsOpen = true;
    }
    void SectionActions(FrameworkElement row, Entry e, Popup? popup)
    {
        void Do(Action a) { if (popup!=null) popup.IsOpen = false; if (Leave()) a(); }
        var menu = new ContextMenu { PlacementTarget = row, Placement = PlacementMode.MousePoint };
        void ActionItem(string label, Action action) { var m = new MenuItem { Header = label }; m.Click += (_, _) => Do(action); menu.Items.Add(m); }
        ActionItem("Изменить раздел…", () => EditSection(e));
        ActionItem("Добавить вложенный…", () => EditSection(null, e.Id));
        ActionItem(e.Enabled ? "Отключить раздел" : "Включить раздел", () => Commit(Lib.Put(e with { Enabled = !e.Enabled })));
        ActionItem("Дублировать", () =>
        {
            var branch = Lib.Subset([e.Id], false);
            var ids = branch.Items.ToDictionary(i => i.Id, i => Guid.NewGuid());
            var copies = branch.Items.Select(i => i.Duplicate(i.Order) with { Id = ids[i.Id], Parent = i.Id == e.Id ? e.Parent : ids[i.Parent!.Value], Name = i.Id == e.Id ? e.Title + " · дубликат" : i.Name, Enabled = i.Id != e.Id && i.Enabled });
            Commit(Lib.Put(copies)); Switch(ids[e.Id].ToString());
        });
        ActionItem("Экспорт раздела…", () => ExportData(Lib.Subset([e.Id], false)));
        ActionItem("Переместить…", () =>
        {
            var w=Dialog(this,"Переместить папку");
            var dest=Folders(e.Parent,Lib.Branch(e.Id));
            w.Content=Stack(Field("Родительская папка",dest),Btn("Переместить",()=>Guard(()=>
            {
                if (Commit(Lib.Move(e.Id,FolderId(dest)),e.Id)) w.Close();
            }),"Primary")).Gap(20,20,20,20);
            w.ShowDialog();
        });
        ActionItem("Удалить…", () => DeleteFolder(e));
        if (popup!=null) menu.Closed += (_, _) => popup.IsOpen = false;
        menu.IsOpen = true;
    }
    void EditSection(Entry? old, Guid? parent = null)
    {
        if (!Leave()) return;
        var src = old ?? new Entry { Folder = true, Parent = parent, Order = Lib.Items.Count };
        var w = Dialog(this, old == null ? "Новый раздел" : "Изменить раздел");
        var name = Box(src.Name); var keys = Box(string.Join(", ",src.Keys)); var hot = Box(src.Hotkey);
        var parents = Folders(src.Parent, Lib.Branch(src.Id)); var icon = Box(src.Icon); var color = Box(src.Color); var on = Check("Раздел активен", src.Enabled);
        var more = new Expander
        {
            Header = "Дополнительные параметры",
            Content = Stack(Field("Родительский раздел", parents),
            Pair(Field("Значок", icon), Field("Цвет HEX", color)), Btn("Выбрать цвет", () => color.Text = PickColor(color.Text) ?? color.Text), on)
        };
        var ok = Btn(old == null ? "Создать" : "Сохранить", () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text)) { name.Focus(); return; }
            var e = src with { Name = name.Text.Trim(), Keys = keys.Text==string.Join(", ",src.Keys)?src.Keys:keys.Text.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray(), Hotkey = hot.Text.Trim(), Parent = FolderId(parents), Icon = icon.Text, Color = color.Text, Enabled = on.IsChecked == true, Modified = DateTime.UtcNow };
            if (!CheckEntry(w, e, out var next)) return;
            if (Commit(next,e.Id)) { w.Close(); if (!TreeMode) Switch(e.Id.ToString()); }
        }, "Primary"); ok.IsDefault = true;
        w.Content = Stack(Field("Название", name), Pair(Field("Сокращение", keys), Field("Горячая клавиша", hot)), more, Line(ok, Btn("Отмена", w.Close).Gap(9)).Gap(top: 8)).Gap(20, 20, 20, 20);
        w.ContentRendered += (_, _) => name.Focus(); w.ShowDialog();
    }
    bool CheckEntry(Window owner, Entry e, out Library next)
    {
        next = Lib.Put(e);
        if (e.Hotkey != "" && !Engine.TryKey(e.Hotkey, out _, out _)) { NoticeDialog(owner, "Используйте сочетание с модификатором, например Ctrl+Alt+K."); return false; }
        var conflicts = catalog.Conflicts(e).ToList();
        if (e.Enabled && conflicts.Count > 0)
        {
            int choice = Decide(owner, "Сокращения пересекаются", string.Join("\n", conflicts.Take(6).Select(i => i.Title + " · " + i.Badge)) + "\nМожно изменить сочетание или способ активации.", "Вернуться", "Отключить конфликтующие", "Оставить");
            if (choice == 1) next = next.Put(conflicts.Select(i => i with { Enabled = false }));
            else if (choice != 2) return false;
        }
        return true;
    }
}
