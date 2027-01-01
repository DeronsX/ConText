using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Threading;

namespace ConText;

public partial class MainWindow
{
    void ShowBrand()
    {
        Brand.Visibility = Painted ? Visibility.Collapsed : Visibility.Visible;
        PaintMark.Visibility = Painted ? Visibility.Visible : Visibility.Collapsed;
    }

    void BindTree()
    {
        RichTextBox? underline = null;
        PreviewKeyDown += (_, a) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || a.Key is not (Key.U or Key.M)) return;
            if (Keyboard.IsKeyDown(a.Key == Key.U ? Key.M : Key.U))
            {
                a.Handled = true;
                underline = null;
                if (!a.IsRepeat) { Painted = true; ShowBrand(); Theme(p.Look); }
            }
            else if (a.Key == Key.U && Keyboard.FocusedElement is RichTextBox box)
            {
                a.Handled = true;
                if (!a.IsRepeat) underline = box;
            }
        };
        PreviewKeyUp += (_, a) =>
        {
            if (a.Key != Key.U) return;
            if (underline?.IsKeyboardFocusWithin == true) EditingCommands.ToggleUnderline.Execute(null, underline);
            underline = null;
        };
        Deactivated += (_, _) => underline = null;
        FolderTree.Click += (_, _) => FolderPopup();
        NewFolder.Content = IconText("folder+", "Новая папка");
        NewFolder.Click += (_, _) => EditSection(null);
        Rows.PreviewMouseLeftButtonUp += (_, a) =>
        {
            if (!p.Classic || a.OriginalSource is not DependencyObject source ||
                ItemsControl.ContainerFromElement(Rows,source) is not ListBoxItem { Content: RowView { Item.Folder:true } row }) return;
            a.Handled = true;
            Expand(row.Item, !row.Open);
        };
        Rows.PreviewKeyDown += (_, a) =>
        {
            if (!p.Classic || Rows.SelectedItem is not RowView row) return;
            var e = row.Item;
            if (a.Key == Key.Left)
            {
                if (e.Folder && row.Open) Expand(e,false);
                else if (e.Parent is Guid id) FocusRow(id);
            }
            else if (e.Folder && a.Key == Key.Right)
            {
                if (!row.Open) Expand(e,true);
                else if (Rows.SelectedIndex + 1 < Rows.Items.Count && Rows.Items[Rows.SelectedIndex+1] is RowView next && next.Item.Parent==e.Id)
                {
                    Rows.SelectedItem=next;
                    FocusRow((Rows.SelectedItem as RowView)?.Item.Id);
                }
            }
            else if (e.Folder && a.Key is Key.Return or Key.Space) Expand(e,!row.Open);
            else if (e.Folder && a.Key==Key.F2) EditSection(e);
            else if (a.Key==Key.Apps || a.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift) Actions(Rows);
            else return;
            a.Handled=true;
        };
    }

    void FocusRow(Guid? id)
    {
        Choose(id);
        Dispatcher.InvokeAsync(() =>
        {
            if (Rows.SelectedItem != null && Rows.ItemContainerGenerator.ContainerFromItem(Rows.SelectedItem) is ListBoxItem row)
                row.Focus();
        },DispatcherPriority.Loaded);
    }

    Guid? Destination => !p.Classic ? CurrentFolder :
        Rows.SelectedItem is RowView row ? row.Item.Folder ? row.Item.Id : row.Item.Parent : null;

    void Expand(Entry item, bool open)
    {
        if (Search.Text.Length!=0) { Search.Clear(); debounce.Stop(); p.Expanded.UnionWith(catalog.Ancestors(item.Parent)); }
        if (open) p.Expanded.Add(item.Id); else p.Expanded.Remove(item.Id);
        Refresh(false, item.Id);
        FocusRow(item.Id);
    }

    void LayoutMode()
    {
        StandardNav.Visibility=Sort.Visibility=SearchMode.Visibility=p.Classic ? Visibility.Collapsed : Visibility.Visible;
        NewFolder.Visibility=p.Classic ? Visibility.Visible : Visibility.Collapsed;
        var mode=p.Classic ? SelectionMode.Single : SelectionMode.Extended;
        if (Rows.SelectionMode==mode) return;
        updating=true;
        Rows.SelectedItem=null;
        Rows.SelectionMode=mode;
        Rows.ItemTemplate=(DataTemplate)FindResource(p.Classic?"TreeRow":"Row");
        Rows.ItemContainerStyle=p.Classic?(Style)FindResource("CompactRow"):null;
        updating=false;
    }

    List<RowView> TreeRows(string query, bool folders=false)
    {
        HashSet<Guid>? filter=null;
        if (query!="")
        {
            filter=[];
            foreach (var item in catalog.Search(query).Concat(catalog.Folders.Where(e=>
                e.Title.Contains(query,StringComparison.OrdinalIgnoreCase) || e.Badge.Contains(query,StringComparison.OrdinalIgnoreCase))))
                foreach (var id in catalog.Ancestors(item.Id)) if (!filter.Add(id)) break;
        }
        return catalog.Outline(filter==null?p.Expanded:null,folders,filter)
            .Select(r=>new RowView(r.Item,"",catalog.Active(r.Item),r.Depth,filter!=null||p.Expanded.Contains(r.Item.Id))).ToList();
    }

    void FolderPopup()
    {
        p.Expanded.UnionWith(catalog.Ancestors(CurrentFolder));
        var popup = new Popup { PlacementTarget=FolderTree, Placement=PlacementMode.Bottom, StaysOpen=false, VerticalOffset=4 };
        var tree = new ListBox { ItemTemplate=(DataTemplate)FindResource("TreeRow"), ItemContainerStyle=(Style)FindResource("CompactRow"),
            MaxHeight=Math.Max(200,ActualHeight*.56),AllowDrop=true };
        var all = Btn("Все разделы",()=>{popup.IsOpen=false; Switch(views[0]);},"Flat");
        all.HorizontalContentAlignment=HorizontalAlignment.Left;
        if (p.View==views[0]) all.Background=BrushOf("Selected");
        var create=Btn("Новая папка",()=>{popup.IsOpen=false; EditSection(null);},"Flat");
        popup.Child=new Border { Width=Math.Max(310,StandardNav.ActualWidth),Padding=new(6),BorderThickness=new(1),
            BorderBrush=BrushOf("Line"),Background=BrushOf("Panel"),Child=Stack(all,tree,create) };
        void Draw(Guid? focus)
        {
            var rows=TreeRows("",true);
            tree.ItemsSource=rows;
            tree.SelectedItem=rows.FirstOrDefault(e=>e.Item.Id==focus);
            if (tree.SelectedItem!=null) tree.ScrollIntoView(tree.SelectedItem);
        }
        void Toggle(RowView r)
        {
            if (r.Open) p.Expanded.Remove(r.Item.Id); else p.Expanded.Add(r.Item.Id);
            Draw(r.Item.Id);
        }
        void Select(RowView r) { popup.IsOpen=false; Switch(r.Item.Id.ToString()); }
        tree.PreviewMouseLeftButtonUp+=(_,a)=>
        {
            if (ItemsControl.ContainerFromElement(tree,a.OriginalSource as DependencyObject) is not ListBoxItem {Content:RowView r}) return;
            a.Handled=true;
            if (a.OriginalSource is Grid { Tag:"fold" }) Toggle(r); else Select(r);
        };
        tree.PreviewMouseRightButtonDown+=(_,a)=>
        {
            if (ItemsControl.ContainerFromElement(tree,a.OriginalSource as DependencyObject) is not ListBoxItem {Content:RowView r} row) return;
            a.Handled=true; popup.StaysOpen=true; SectionActions(row,r.Item,popup);
        };
        tree.PreviewKeyDown+=(_,a)=>
        {
            if (a.Key==Key.Escape) { popup.IsOpen=false; a.Handled=true; return; }
            if (tree.SelectedItem is not RowView r) return;
            if (a.Key==Key.Enter) Select(r);
            else if (a.Key==Key.Right && !r.Open || a.Key==Key.Left && r.Open) Toggle(r);
            else if (a.Key==Key.Left && r.Item.Parent is Guid id) Draw(id);
            else return;
            a.Handled=true;
        };
        Draw(CurrentFolder);
        popup.Opened+=(_,_)=>tree.Focus();
        popup.IsOpen=true;
    }

    void DropEntry(Entry source, Entry? target, double fraction)
    {
        if (source.Id==target?.Id || !Leave()) return;
        Guard(()=>
        {
            bool into=target?.Folder==true && fraction is >.22 and <.78;
            Guid? parent=into?target!.Id:target?.Parent;
            var next=Lib.Move(source.Id,parent,into?null:target?.Id,fraction>=.5);
            p.Sort=sorts[0];
            if (!p.Classic && CurrentFolder.HasValue && CurrentFolder!=parent) p.View=parent?.ToString()??views[0];
            Commit(next,source.Id);
        });
    }

    void DeleteFolder(Entry e)
    {
        if (!Leave()) return;
        int choice = Lib.Children(e.Id).Any() ?
            Decide(this,"Удалить папку «"+e.Title+"»?","Вложенные папки и шаблоны можно перенести на уровень выше.","Перенести","Удалить всё","Отмена") :
            Decide(this,"Удалить папку?",e.Title,"Удалить","Отмена")==0?1:-1;
        if (choice is 0 or 1) Commit(Lib.Delete([e.Id], choice==0),null,true);
    }
}
