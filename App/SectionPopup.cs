using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace ConText;

// An unowned tool window never participates in WPF's main-window activation chain.
internal sealed class SectionPopup
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    readonly ListBox list = new() { DisplayMemberPath = nameof(Entry.MenuTitle), Focusable = false };
    readonly HwndSource host;
    readonly MenuScroll scroll = new();
    ScrollViewer? viewer;
    double? queuedOffset;
    void ResetScroll()
    {
        queuedOffset=null;
        scroll.Reset();
    }
    public bool ContainsPoint(System.Drawing.Point point) => Volatile.Read(ref visibleBounds)?.Area.Contains(point)==true;
    sealed record Visible(System.Drawing.Rectangle Area);
    Visible? visibleBounds;
    readonly Stack<(Entry[] Items, int Index)> history = new();
    Func<Guid, Entry[]>? children;
    Native.Target target;
    MenuPosition position;
    System.Drawing.Point anchorPoint;
    public Action<Entry?> Finish = null!;
    public SectionPopup()
    {
        var parameters = new HwndSourceParameters("ConText.Menu", 350, 37)
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, initially hidden
            ExtendedWindowStyle = 0x08000088, // NOACTIVATE | TOOLWINDOW | TOPMOST
            HwndSourceHook = IgnoreActivation
        };
        host = new HwndSource(parameters) { SizeToContent = SizeToContent.Manual };
        var shell = new Border { Padding = new Thickness(2), BorderThickness = new Thickness(1), Child = list, UseLayoutRounding = true };
        shell.SetResourceReference(Border.BackgroundProperty, "Panel");
        shell.SetResourceReference(Border.BorderBrushProperty, "Line");
        list.SetResourceReference(Control.FontFamilyProperty, "ListFace");
        list.FontSize = 13;
        list.FontWeight = FontWeights.SemiBold;
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.FindResource(typeof(ListBoxItem)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 2, 9, 2)));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 27d));
        style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        list.ItemContainerStyle = style;
        list.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Auto);
        // ScrollViewer processes absolute offsets on layout. Combine wheel
        // messages that arrive in the same frame before that layout runs.
        list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler((_,_)=>queuedOffset=null));
        list.PreviewMouseWheel+=(_,a)=>{ a.Handled=true; Wheel(a.Delta); };
        list.PreviewMouseLeftButtonDown += (_, a) =>
        {
            ResetScroll();
            if (ItemsControl.ContainerFromElement(list, a.OriginalSource as DependencyObject) is ListBoxItem row)
            {
                a.Handled = true; list.SelectedItem = row.Content; Commit();
            }
        };
        host.RootVisual = shell;
    }
    static nint IgnoreActivation(nint h, int m, nint w, nint l, ref bool handled)
    {
        if (m == 0x21) { handled = true; return 3; } // MA_NOACTIVATE
        return 0;
    }
    public void Prepare()
    {
        // Initialize templates and font caches while the tool window is still hidden.
        list.ItemsSource = new[] { new Entry { Name = "ConText" } };
        list.Measure(new Size(350, 37));
        list.Arrange(new Rect(0, 0, 350, 37));
        list.ItemsSource = null;
    }
    public void Open(Native.Target anchor, Entry[] items, Func<Guid, Entry[]> nested, MenuPosition placement)
    {
        history.Clear(); target = anchor; children = nested;
        position=placement;
        anchorPoint=position==MenuPosition.Mouse ? System.Windows.Forms.Cursor.Position : Native.Caret(target);
        ShowLevel(items, 0);
    }
    public void EnterFolder()
    {
        if (list.SelectedItem is Entry { Folder: true } parent && children?.Invoke(parent.Id) is { Length: > 0 } rows)
        {
            history.Push(((Entry[])list.ItemsSource, list.SelectedIndex));
            ShowLevel(rows, 0);
        }
    }
    public void Back()
    {
        if (history.TryPop(out var previous)) ShowLevel(previous.Items, previous.Index);
    }
    public void Wheel(int delta)
    {
        if (visibleBounds==null) return;
        viewer ??= Child<ScrollViewer>(list);
        if (viewer==null || viewer.ScrollableHeight<=0) return;
        double current=queuedOffset ?? viewer.VerticalOffset;
        var offset=scroll.Offset(current,viewer.ScrollableHeight,
            viewer.ViewportHeight,delta,SystemParameters.WheelScrollLines);
        if (offset!=current) { queuedOffset=offset; viewer.ScrollToVerticalOffset(offset); }
    }
    void ShowLevel(Entry[] items, int index)
    {
        ResetScroll();
        list.FontSize = Math.Clamp((double)Application.Current.FindResource("Size") - 2, 12, 14);
        // The same folder can open many times between library changes. Reuse
        // its recycled containers, but always restore the requested selection.
        if (!ReferenceEquals(list.ItemsSource,items)) list.ItemsSource = items;
        list.SelectedIndex = index;
        viewer ??= Child<ScrollViewer>(list);
        if (index!=0) list.ScrollIntoView(items[index]);
        else if (viewer?.VerticalOffset>0) viewer.ScrollToTop();
        var area = (position==MenuPosition.Center ? System.Windows.Forms.Screen.FromHandle(target.Hwnd)
            : System.Windows.Forms.Screen.FromPoint(anchorPoint)).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(list).DpiScaleX;
        int row = (int)Math.Ceiling(27 * scale) + 2 * (int)Math.Round(scale);
        int h = Math.Min(area.Height, Math.Min(7, items.Length) * row + (int)Math.Ceiling(7 * scale));
        int width = Math.Min(area.Width, (int)Math.Round(350 * scale));
        var bounds = MenuLayout.Place(position,area,anchorPoint,width,h,scale);
        Volatile.Write(ref visibleBounds,new Visible(bounds));
        int x=bounds.X, y=bounds.Y;
        if (!SetWindowPos(host.Handle, -1, x, y, width, h, 0x50)) Finish(null); // SHOWWINDOW | NOACTIVATE
    }
    public void Hide(bool clearRows=false)
    {
        Volatile.Write(ref visibleBounds,null); ResetScroll(); history.Clear(); children = null;
        if (clearRows) list.ItemsSource = null;
        SetWindowPos(host.Handle, 0, 0, 0, 0, 0, 0x97); // HIDEWINDOW | NOACTIVATE | NOZORDER | NOMOVE | NOSIZE
    }
    public void Close() => host.Dispose();
    public void Move(int delta)
    {
        if (list.Items.Count == 0) return;
        ResetScroll();
        list.SelectedIndex = (list.SelectedIndex + delta + list.Items.Count) % list.Items.Count;
        list.ScrollIntoView(list.SelectedItem);
    }
    public void Commit()
    {
        if (list.SelectedItem is Entry { Folder: true }) EnterFolder();
        else Finish(list.SelectedItem as Entry);
    }
}
