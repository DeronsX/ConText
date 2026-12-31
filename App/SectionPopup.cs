using System.Windows.Interop;
using System.Runtime.InteropServices;

namespace ConText;

// An unowned tool window never participates in WPF's main-window activation chain.
internal sealed class SectionPopup
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    readonly ListBox list = new() { DisplayMemberPath = nameof(Entry.Title), Focusable = false };
    readonly HwndSource host;
    System.Drawing.Rectangle bounds;
    public Action<Entry?> Finish = null!;
    public bool ContainsPoint(System.Drawing.Point pt) => bounds.Contains(pt);
    public SectionPopup()
    {
        var parameters = new HwndSourceParameters("ConText.Menu", 294, 43)
        {
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP, initially hidden
            ExtendedWindowStyle = 0x08000088, // NOACTIVATE | TOOLWINDOW | TOPMOST
            HwndSourceHook = IgnoreActivation
        };
        host = new HwndSource(parameters) { SizeToContent = SizeToContent.Manual };
        var shell = new Border { Padding = new Thickness(3), BorderThickness = new Thickness(1), Child = list, UseLayoutRounding = true };
        shell.SetResourceReference(Border.BackgroundProperty, "Panel");
        shell.SetResourceReference(Border.BorderBrushProperty, "Line");
        list.SetResourceReference(Control.FontFamilyProperty, "Face");
        list.SetResourceReference(Control.FontSizeProperty, "Size");
        list.SetResourceReference(Control.FontWeightProperty, "Weight");
        var style = new Style(typeof(ListBoxItem), (Style)Application.Current.FindResource(typeof(ListBoxItem)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(9, 4, 9, 4)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 33d));
        style.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        list.ItemContainerStyle = style;
        list.PreviewMouseMove += (_, a) =>
        {
            if (ItemsControl.ContainerFromElement(list, a.OriginalSource as DependencyObject) is ListBoxItem row)
                list.SelectedItem = row.Content;
        };
        list.PreviewMouseLeftButtonDown += (_, a) =>
        {
            if (ItemsControl.ContainerFromElement(list, a.OriginalSource as DependencyObject) is ListBoxItem row)
            {
                a.Handled = true; Finish((Entry)row.Content);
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
        list.Measure(new Size(294, 43));
        list.Arrange(new Rect(0, 0, 294, 43));
        list.ItemsSource = null;
    }
    public void Open(Native.Target target, Entry[] items)
    {
        list.ItemsSource = items; list.SelectedIndex = 0; list.ScrollIntoView(items[0]);
        var pt = Native.Caret(target);
        var area = System.Windows.Forms.Screen.FromPoint(pt).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(list).DpiScaleX;
        int h = (int)Math.Ceiling((Math.Min(7, items.Length) * Math.Max(36, Math.Ceiling(list.FontSize * 1.55) + 13) + 8) * scale);
        int width = (int)Math.Round(294 * scale);
        int x = Math.Max(area.Left, Math.Min(area.Right - width, pt.X));
        int y = pt.Y + h + 6 > area.Bottom ? Math.Max(area.Top, pt.Y - h - 20) : pt.Y + 6;
        bounds = new(x, y, width, h);
        if (!SetWindowPos(host.Handle, -1, x, y, width, h, 0x50)) Finish(null); // SHOWWINDOW | NOACTIVATE
    }
    public void Hide()
    {
        bounds = default;
        SetWindowPos(host.Handle, 0, 0, 0, 0, 0, 0x97); // HIDEWINDOW | NOACTIVATE | NOZORDER | NOMOVE | NOSIZE
    }
    public void Close() => host.Dispose();
    public void Move(int delta)
    {
        if (list.Items.Count == 0) return;
        list.SelectedIndex = (list.SelectedIndex + delta + list.Items.Count) % list.Items.Count;
        list.ScrollIntoView(list.SelectedItem);
    }
    public void Commit() => Finish(list.SelectedItem as Entry);
}
