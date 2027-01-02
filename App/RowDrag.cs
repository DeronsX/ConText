using System.Windows.Documents;
using System.Windows.Threading;

namespace ConText;

public partial class MainWindow
{
    sealed class DropMark(ListBox list) : Adorner(list)
    {
        public Rect Bounds;
        public bool Inside;
        protected override void OnRender(DrawingContext dc)
        {
            if (Bounds.IsEmpty) return;
            var brush = BrushOf("Lilac");
            if (Inside) dc.DrawRoundedRectangle(null, new Pen(brush, 2), Bounds, 6, 6);
            else
            {
                dc.DrawLine(new Pen(brush, 2.5), Bounds.TopLeft, Bounds.TopRight);
                dc.DrawEllipse(brush, null, Bounds.TopLeft, 3, 3);
            }
        }
    }

    // Capture only after the system drag threshold. A normal click still edits
    // a template or opens a group, and no library contents enter the OLE clipboard.
    void BindReorder()
    {
        Entry? source = null, target = null;
        Point start = default;
        bool active = false;
        double slot = 0;
        DropMark? mark = null;
        AdornerLayer? layer = null;
        var scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(65) };
        ListBoxItem? Row(Point point) => Rows.InputHitTest(point) is DependencyObject hit
            ? ItemsControl.ContainerFromElement(Rows,hit) as ListBoxItem : null;
        void Reset()
        {
            source = target = null;
            scroll.Stop();
            if (!active) return;
            active = false;
            if (mark != null) layer?.Remove(mark);
            layer = null; mark = null;
            Rows.ClearValue(CursorProperty);
            if (Rows.IsMouseCaptured) Rows.ReleaseMouseCapture();
        }
        void Update(Point point)
        {
            if (mark == null || source == null) return;
            target = null;
            mark.Bounds = Rect.Empty;
            mark.InvalidateVisual();
            if (point.X < 0 || point.X > Rows.ActualWidth || point.Y < 0 || point.Y > Rows.ActualHeight) return;
            var row = Row(point);
            if (row == null && Rows.Items.Count > 0 &&
                Rows.ItemContainerGenerator.ContainerFromIndex(Rows.Items.Count-1) is ListBoxItem last &&
                last.TranslatePoint(new Point(0,last.ActualHeight),Rows).Y <= point.Y) row = last;
            if (row?.Content is not RowView view || source.Id == view.Item.Id ||
                source.Folder && catalog.Ancestors(view.Item.Parent).Contains(source.Id)) return;
            target = view.Item;
            var pos = row.TranslatePoint(new Point(), Rows);
            double ratio = (point.Y - pos.Y) / Math.Max(1, row.ActualHeight);
            bool into = target.Folder && point.X - start.X > 32 && ratio is > .2 and < .8;
            // The whole lower row is a valid target for a downward move and
            // the upper row for an upward move, even with compact row heights.
            bool after = source.Parent == target.Parent && source.Order != target.Order
                ? source.Order < target.Order : ratio >= .5;
            slot = into ? .5 : after ? 1 : 0;
            mark.Inside = into;
            double x = pos.X + Math.Min(130, view.Depth * 15) + 8;
            double y = into ? pos.Y + 1 : Math.Clamp(pos.Y + slot * row.ActualHeight, 2, Math.Max(2,Rows.ActualHeight - 2));
            mark.Bounds = new Rect(x,y,Math.Max(1,row.ActualWidth - x + pos.X - 8),into ? Math.Max(1,row.ActualHeight - 2) : 0);
        }
        Rows.PreviewMouseLeftButtonDown += (_, a) =>
        {
            Reset();
            start = a.GetPosition(Rows);
            if (Keyboard.Modifiers == ModifierKeys.None && Row(start)?.Content is RowView row) source = row.Item;
        };
        Rows.PreviewMouseMove += (_, a) =>
        {
            if (source == null) return;
            if (a.LeftButton != MouseButtonState.Pressed) { Reset(); return; }
            var point = a.GetPosition(Rows);
            if (!active)
            {
                if (Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                layer = AdornerLayer.GetAdornerLayer(Rows);
                if (layer == null || !Rows.CaptureMouse()) { Reset(); return; }
                active = true;
                mark = new DropMark(Rows) { IsHitTestVisible = false };
                layer.Add(mark);
                Rows.Cursor = Cursors.SizeNS;
                scroll.Start();
            }
            Update(point);
            a.Handled = true;
        };
        scroll.Tick += (_, _) =>
        {
            if (!active || Mouse.LeftButton != MouseButtonState.Pressed) { Reset(); return; }
            var point = Mouse.GetPosition(Rows);
            if (point.X < 0 || point.X > Rows.ActualWidth || point.Y < 0 || point.Y > Rows.ActualHeight ||
                point.Y >= 24 && point.Y <= Rows.ActualHeight - 24) return;
            if (Child<ScrollViewer>(Rows) is not { } viewer) return;
            if (point.Y < 24) viewer.LineUp(); else viewer.LineDown();
            Update(point);
        };
        Rows.PreviewMouseLeftButtonUp += (_, a) =>
        {
            if (!active) { source = null; return; }
            a.Handled = true;
            Update(a.GetPosition(Rows));
            var from = source; var to = target;
            Reset();
            if (from != null && to != null) DropEntry(from, to, slot);
        };
        Rows.LostMouseCapture += (_, _) => { if (active && !Rows.IsMouseCaptured) Reset(); };
        Deactivated += (_, _) => Reset();
        PreviewKeyDown += (_, a) =>
        {
            if (active && a.Key == Key.Escape) { Reset(); a.Handled = true; }
        };
    }
}
