using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace ConText;

static class Ui
{
    // Keep digits and Cyrillic in the same bundled face, regardless of editor fonts.
    public static readonly FontFamily ListFace = new(new Uri("pack://application:,,,/"),
        "./Assets/#Manrope, ./Assets/#ConText UI, Segoe UI, Segoe UI Symbol, Segoe UI Emoji, ./Assets/#Noto Emoji");
    public static readonly FontFamily TemplateFace = new(new Uri("pack://application:,,,/"),
        "Agency FB, ./Assets/#Manrope, ./Assets/#ConText UI, Segoe UI, Segoe UI Symbol, Segoe UI Emoji, ./Assets/#Noto Emoji");
    static readonly Lazy<GlyphTypeface> EmojiFont = new(() => new GlyphTypeface(new Uri("pack://application:,,,/Assets/NotoEmoji.ttf")));
    public static void EmojiGlyph(Button b, string value)
    {
        b.FontFamily = new(new Uri("pack://application:,,,/"), "Segoe UI Emoji, ./Assets/#Noto Emoji, ./Assets/#Manrope");
        b.FontSize = 21;
        if (System.IO.File.Exists(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf"))) return;
        try
        {
            var typeface = EmojiFont.Value;
            if (typeface.CharacterToGlyphMap.TryGetValue(char.ConvertToUtf32(value, 0), out var glyph))
            {
                var icon = new Path { Data = typeface.GetGlyphOutline(glyph, 21, 21), Width = 21, Height = 21, Stretch = Stretch.Uniform };
                b.Content = icon.Ref(Path.FillProperty, "Ink");
            }
        }
        catch (Exception ex) { TraceLog.Fault("glyph",ex); }
    }
    public static readonly string[] Names = "Bg Deep Panel Field Accent Bright Lilac Selected Editor Ink Muted Line Live OnAccent Gold".Split();
    static readonly string[] Dark = "000000 000000 101010 191919 9067F3 7142DE C7B2FF 242424 101010 FFFFFF B5B5B5 292929 6BCFA2 FFFFFF FFCE45".Split();
    static readonly string[] Light = "F5F3FA F1EFF8 FFFFFF EDE9F5 7952DD 6436CB 6741AC E8DDFB FAF9FD 242131 645E76 DCD5E8 1A9F73 FFFFFF B67B04".Split();
    public static ResourceDictionary R => Application.Current.Resources;
    public static Color ColorOf(string value) => (Color)ColorConverter.ConvertFromString(value);
    public static bool TryColor(string value,out Color color)
    {
        color=default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        try { color=ColorOf(value); return true; }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException or NotSupportedException)
        { return false; }
    }
    public static Brush BrushOf(string key) => (Brush)R[key];
    internal static bool Painted { get; set; }
    public static void Theme(Look l)
    {
        if (Painted) l = new Look { Font=l.Font, Size=l.Size, Weight=l.Weight, Radius=l.Radius, Density=l.Density,
            Colors=new() { ["Accent"]="#557986", ["Bright"]="#354854", ["Lilac"]="#D8F3FF", ["Selected"]="#24323A", ["Deep"]="#091116" } };
        bool system = l.Mode == "Системная" && (int?)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) == 1;
        bool light = l.Mode == "Светлая" || system;
        foreach (Window window in Application.Current.Windows) Caption(window, !light);
        static void SetBrush(string key, Brush brush)
        {
            brush.Freeze();
            R[key] = brush;
        }
        for (int i = 0; i < Names.Length; i++)
        {
            var c = ColorOf("#" + (light ? Light : Dark)[i]);
            if (l.Colors.TryGetValue(Names[i],out var custom) && TryColor(custom,out var parsed)) c=parsed;
            SetBrush(Names[i], new SolidColorBrush(c));
        }
        Color C(string key) => ((SolidColorBrush)R[key]).Color;
        Color Alpha(string key, byte a) { var c = C(key); c.A = a; return c; }
        SetBrush("PrimaryFill", new LinearGradientBrush(C("Accent"), C("Bright"), 18));
        SetBrush("ButtonFill", new LinearGradientBrush(C("Panel"), C("Bg"), 90));
        SetBrush("Header", new LinearGradientBrush(C("Bg"), C("Deep"), 90));
        SetBrush("Folder", new LinearGradientBrush(C("Selected"), C("Bright"), 75));
        SetBrush("Halo", new RadialGradientBrush(Alpha("Bright", 60), Alpha("Bright", 0)));
        var family = l.Font == "Inter" ? "ConText UI" : l.Font;
        R["Face"] = l.Font is "Inter" or "Manrope" ? new FontFamily(new Uri("pack://application:,,,/"), $"./Assets/#{family}, Segoe UI, Segoe UI Emoji, ./Assets/#Noto Emoji") : new FontFamily(l.Font ?? "Segoe UI");
        R["ListFace"] = ListFace;
        R["TemplateFace"] = TemplateFace;
        l.Typography = 1;
        R["Size"] = Math.Clamp(l.Size, 11, 19);
        R["FieldHeight"] = Math.Max(36d, Math.Ceiling((double)R["Size"] * 1.5 + 14));
        R["Weight"] = FontWeight.FromOpenTypeWeight(Math.Clamp(l.Weight, 300, 800));
        R["DetailSize"] = Math.Clamp(l.Size - 1, 12, 17);
        R["Corner"] = new CornerRadius(Math.Clamp(l.Radius, 0, 20)); R["Pad"] = new Thickness(12, Math.Clamp(l.Density, .6, 1.5) * 8, 12, Math.Clamp(l.Density, .6, 1.5) * 8);
    }
    public static T Ref<T>(this T obj, DependencyProperty dp, string key) where T : FrameworkElement { obj.SetResourceReference(dp, key); return obj; }
    public static T Gap<T>(this T obj, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement { obj.Margin = new(left, top, right, bottom); return obj; }
    public static StackPanel Stack(params UIElement[] items) { var p = new StackPanel(); foreach (var el in items) p.Children.Add(el); return p; }
    public static StackPanel Line(params UIElement[] items) { var p = Stack(items); p.Orientation = Orientation.Horizontal; return p; }
    public static WrapPanel Wrap(params UIElement[] items) { var p = new WrapPanel(); foreach (var el in items) p.Children.Add(el); return p; }
    public static TextBlock Label(string s, string key = "Ink", double size = 0)
    {
        var el = new TextBlock { Text = s, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }.Ref(TextBlock.ForegroundProperty, key);
        if (size > 0) el.FontSize = size; return el;
    }
    public static TextBlock Heading(string s) => new TextBlock { Text = s, FontSize = 19, FontWeight = FontWeights.Bold }.Gap(bottom: 12);
    public static Button Btn(string s, Action click, string? style = null)
    {
        var b = new Button { Content = s }; if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style);
        b.Click += (_, _) => click(); return b;
    }
    public static StackPanel Field(string label, FrameworkElement el) => Stack(Label(label, "Muted", 13).Gap(bottom: 4), el).Gap(bottom: 8);
    public static TextBox Box(string s = "") => new() { Text = s };
    public static CheckBox Check(string s, bool value, Action<bool>? update = null)
    {
        var c = new CheckBox { Content = s, IsChecked = value };
        c.Click += (_, _) => update?.Invoke(c.IsChecked == true); return c;
    }
    public static ComboBox Combo(IEnumerable<string> values, string selected, Action<string>? action = null)
    {
        var c = new ComboBox { ItemsSource = values.ToArray(), SelectedItem = selected };
        if (c.SelectedIndex < 0 && c.Items.Count > 0) c.SelectedIndex = 0;
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is string v) action?.Invoke(v); }; return c;
    }
    public static Grid Pair(FrameworkElement a, FrameworkElement b, double ratio = 1)
    {
        var g = new Grid(); g.ColumnDefinitions.Add(new() { Width = new(ratio, GridUnitType.Star) }); g.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        a.Margin = new(0, a.Margin.Top, 6, a.Margin.Bottom); b.Margin = new(6, b.Margin.Top, 0, b.Margin.Bottom);
        Grid.SetColumn(b, 1); g.Children.Add(a); g.Children.Add(b); return g;
    }
    public static DockPanel Fill(UIElement? top, UIElement? bottom, UIElement middle)
    {
        var dock = new DockPanel();
        if (top != null) { DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top); }
        if (bottom != null) { DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom); }
        dock.Children.Add(middle); return dock;
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
    static void Caption(Window window, bool dark)
    {
        if (window.WindowStyle == WindowStyle.None) return;
        int on = dark ? 1 : 0;
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (handle != 0 && OperatingSystem.IsWindowsVersionAtLeast(10,0,19041))
            DwmSetWindowAttribute(handle,20,ref on,4);
    }
    public static Window Dialog(Window? owner, string title, double width = 445, double height = 0)
    {
        var w = new Window
        {
            Title = title,
            Width = width,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            MaxHeight = Math.Max(430, SystemParameters.WorkArea.Height - 30),
            SizeToContent = height == 0 ? SizeToContent.Height : SizeToContent.Manual,
            ResizeMode = height == 0 ? ResizeMode.NoResize : ResizeMode.CanResize
        };
        if (owner?.IsVisible == true) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        if (height != 0) w.Height = height;
        w.SetResourceReference(FrameworkElement.StyleProperty, "Frame");
        w.SourceInitialized += (_, _) => Caption(w, ((SolidColorBrush)BrushOf("Bg")).Color.R < 128);
        w.PreviewKeyDown += (_, a) => { if (a.Key == Key.Escape && !a.Handled) { a.Handled = true; w.Close(); } };
        return w;
    }
    public static string? Ask(Window? owner, string title, string initial = "", string[]? choices = null)
    {
        var w = Dialog(owner, title);
        Control c = choices is { Length: > 0 } ? Combo(choices, choices[0]) : Box(initial);
        string? answer = null;
        var ok = Btn("Готово", () => { answer = c is TextBox t ? t.Text : (string)((ComboBox)c).SelectedItem; w.Close(); }, "Primary");
        ok.IsDefault = true;
        w.Content = Stack(Heading(title), c, Line(ok, Btn("Отмена", w.Close).Gap(8)).Gap(top: 14)).Gap(20, 20, 20, 20);
        w.ContentRendered += (_, _) => { c.Focus(); if (c is TextBox t) t.SelectAll(); }; w.ShowDialog(); return answer;
    }
    public static void NoticeDialog(Window? owner, string message, string title="ConText") =>
        Decide(owner,title,message,"Закрыть");
    public static int Decide(Window? owner, string title, string message, params string[] options)
    {
        var w = Dialog(owner, title, 525); int choice = -1;
        var buttons = new WrapPanel();
        for (int i = 0; i < options.Length; i++) { int j = i; buttons.Children.Add(Btn(options[i], () => { choice = j; w.Close(); }, j == 0 ? "Primary" : null).Gap(0, 8, 8)); }
        w.Content = Stack(Heading(title), new ScrollViewer { Content=Label(message,"Muted"), MaxHeight=w.MaxHeight*.55,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled }.Gap(bottom:10), buttons).Gap(22,22,22,22);
        w.ShowDialog(); return choice;
    }
    public static string? PickColor(string hex)
    {
        using var d = new System.Windows.Forms.ColorDialog { FullOpen = true };
        if (TryColor(hex,out var color)) d.Color=System.Drawing.Color.FromArgb(color.R,color.G,color.B);
        return d.ShowDialog() == System.Windows.Forms.DialogResult.OK ? $"#{d.Color.R:X2}{d.Color.G:X2}{d.Color.B:X2}" : null;
    }
    public static void Menu(FrameworkElement anchor, params (string, Action)[] commands)
    {
        var pop = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var (s, action) in commands)
        {
            if (s == "") { pop.Items.Add(new Separator()); continue; }
            var m = new MenuItem { Header = s }; m.Click += (_, _) => action(); pop.Items.Add(m);
        }
        pop.IsOpen = true;
    }
    public static T? Child<T>(DependencyObject? p) where T : DependencyObject
    {
        if (p is T match) return match; if (p == null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(p); i++) if (Child<T>(VisualTreeHelper.GetChild(p, i)) is T child) return child;
        return null;
    }
    public static StackPanel IconText(string kind, string label = "", string key = "Ink")
    {
        var d = kind switch
        {
            "new" => "M10,1 V19 M1,10 H19",
            "in" => "M10,1 V13 M4,8 L10,14 16,8 M1,13 V19 H19 V13",
            "out" => "M10,14 V1 M4,7 L10,1 16,7 M1,13 V19 H19 V13",
            "star" => "M10,1 L13,7 20,8 15,13 16,20 10,17 4,20 5,13 0,8 7,7 Z",
            "recent" => "M10,1 A9,9 0 1 1 9.99,1 M10,5 V10 L15,13",
            "off" => "M1,10 Q10,-4 20,10 Q10,24 1,10 M3,19 L18,1 M7,10 A3,3 0 1 0 13,10",
            "settings" => "M8,1 H12 L13,4 16,5 19,4 21,8 19,10 V12 L21,15 18,18 15,17 13,18 12,21 H8 L7,18 4,17 1,18 -1,14 1,12 V10 L-1,7 2,4 5,5 7,4 Z M7,11 A3,3 0 1 1 13,11 A3,3 0 1 1 7,11",
            "folder+" => "M1,17 V3 H8 L10,5 H19 V11 M1,17 H11 M16,11 V20 M12,16 H21",
            _ => "M1,17 V3 H8 L10,5 H19 V17 Z"
        };
        var path = new Path { StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, Data = Geometry.Parse(d), VerticalAlignment = VerticalAlignment.Center, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }.Ref(Path.StrokeProperty, key);
        return label == "" ? Line(path) : Line(path, Label(label, key).Gap(10));
    }
}
