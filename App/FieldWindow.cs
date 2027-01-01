using System.Windows.Documents;
using System.Windows.Interop;

namespace ConText;

internal static class FieldWindow
{
    internal static Rendered Resolve(Window? owner, Catalog catalog, Entry item, Func<string> clipboard,
        Action? beforePrompt=null, Native.Target? origin=null)
    {
        var session = new FieldSession(catalog,item,clipboard);
        var values=session.Manual.ToDictionary(f=>f.Id,f=>f.Default);
        if (values.Count==0) return session.Complete(values);
        beforePrompt?.Invoke();
        var w=Dialog(owner,"Заполнить шаблон",Math.Clamp(410+Math.Sqrt(item.Text.Length)*13,470,740));
        w.ShowInTaskbar=false;
        w.Topmost=owner==null;
        var body=new TextBlock { TextWrapping=TextWrapping.Wrap, FontSize=16, FontWeight=FontWeights.Normal,
            FontFamily=ListFace, Padding=new(3,5,9,7) };
        var inputs=new List<(FieldSpec Field, Control Control)>();
        var caption=Label("","Muted",13);
        var error=Label("","Gold",13);
        var seen=new Dictionary<Guid,List<Run>>();
        foreach (var part in session.Parts)
        {
            if (part.Field is not { } f) { body.Inlines.Add(new Run(part.Literal)); continue; }
            if (seen.TryGetValue(f.Id,out var repeat))
            {
                var output = new Run(values[f.Id].Length==0?"‹"+f.Name+"›":values[f.Id]) { FontWeight=FontWeights.SemiBold };
                output.SetResourceReference(TextElement.ForegroundProperty,"Lilac");
                repeat.Add(output); body.Inlines.Add(output); continue;
            }
            seen[f.Id]=[];
            void Set(string value)
            {
                values[f.Id]=value; error.Text="";
                foreach (var run in seen[f.Id]) run.Text=value.Length==0?"‹"+f.Name+"›":value;
            }
            Control control;
            if (f.Kind==FieldKind.Choice && f.Multiple)
            {
                var list=new ListBox { SelectionMode=SelectionMode.Multiple, ItemsSource=f.Choices, MaxHeight=136 };
                foreach (var value in f.Default.Split(f.Separator,StringSplitOptions.RemoveEmptyEntries))
                    if (f.Choices.Contains(value)) list.SelectedItems.Add(value);
                list.SelectionChanged+=(_,_)=>Set(string.Join(f.Separator,list.SelectedItems.Cast<string>()));
                control=list;
            }
            else if (f.Kind==FieldKind.Choice)
            {
                var combo=Combo(f.Choices.Prepend(""),f.Default,Set);
                control=combo;
            }
            else
            {
                var text=Box(f.Default);
                if (f.Kind==FieldKind.Multiline)
                {
                    text.AcceptsReturn=true; text.TextWrapping=TextWrapping.Wrap;
                    text.VerticalContentAlignment=VerticalAlignment.Top;
                    text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto; text.Height=85;
                }
                else
                {
                    text.AcceptsReturn=false; text.TextWrapping=TextWrapping.NoWrap;
                    text.MinLines=text.MaxLines=1;
                    text.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
                    text.Height=35;
                }
                text.TextChanged+=(_,_)=>
                {
                    if (!text.AcceptsReturn && text.Text.IndexOfAny(['\r','\n'])>=0)
                    {
                        text.Text=text.Text.ReplaceLineEndings(" ");
                        text.CaretIndex=text.Text.Length;
                    }
                    Set(text.Text);
                };
                control=text;
            }
            string hint=f.Name+(f.Required?" *":"")+(f.Hint.Length==0?"":"  ·  "+f.Hint);
            if (f.Kind is FieldKind.Date or FieldKind.Time) hint+="  ·  "+f.Pattern;
            control.ToolTip=hint;
            System.Windows.Automation.AutomationProperties.SetName(control,hint);
            control.Width=f.Kind==FieldKind.Multiline?330:Math.Clamp(55+f.Name.Length*9,155,250);
            control.FontSize=15; control.Padding=new(8,4,8,4);
            var border=new Border { BorderThickness=new(1),CornerRadius=new(8),Margin=new(3,4,3,4) };
            var group=new Grid();
            group.Children.Add(control); border.Child=group;
            if (control is TextBox input)
            {
                var label=Label(f.Name+(f.Required?" *":""),"Muted",13).Gap(10,0,10);
                label.IsHitTestVisible=false; label.VerticalAlignment=VerticalAlignment.Center;
                label.TextWrapping=TextWrapping.NoWrap; label.TextTrimming=TextTrimming.CharacterEllipsis;
                void Placeholder() => label.Visibility=input.Text.Length==0 && !input.IsKeyboardFocusWithin
                    ? Visibility.Visible : Visibility.Collapsed;
                input.TextChanged+=(_,_)=>Placeholder();
                input.IsKeyboardFocusWithinChanged+=(_,_)=>Placeholder();
                group.Children.Add(label); Placeholder();
            }
            void Focus(bool active)
            {
                border.SetResourceReference(Border.BorderBrushProperty,active?"Accent":"Line");
                if (active) { caption.Text=hint; border.BringIntoView(); }
            }
            Focus(false);
            control.GotKeyboardFocus+=(_,_)=>Focus(true);
            control.LostKeyboardFocus+=(_,_)=>Focus(false);
            inputs.Add((f,control));
            body.Inlines.Add(new InlineUIContainer(border) { BaselineAlignment=BaselineAlignment.Center });
        }
        Rendered? final=null;
        void Confirm()
        {
            foreach (var (field,c) in inputs)
                try { field.Normalize(values[field.Id]); }
                catch (InvalidDataException ex) { c.Focus(); error.Text=ex.Message; return; }
            try { final=session.Complete(values); w.Close(); }
            catch (Exception ex) when (ex is InvalidDataException or FormatException) { error.Text=ex.Message; }
        }
        var accept=Btn("Вставить",Confirm,"Primary");
        var cancel=Btn("Отмена",w.Close);
        var scroller=new ScrollViewer { Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,MaxHeight=w.MaxHeight*.62 };
        w.Content=Stack(Heading("Заполнить шаблон"),scroller,caption.Gap(top:7),error,
            Line(accept,cancel.Gap(8)).Gap(top:10)).Gap(18,16,18,16);

        // A hardware Enter may repeat. Close only on key-up so the originating
        // chat cannot receive either the repeat or the matching release.
        bool confirmKey=false, cancelKey=false;
        w.PreviewKeyDown+=(_,a)=>
        {
            int i=inputs.FindIndex(x=>x.Control.IsKeyboardFocusWithin);
            if (a.Key==Key.Tab)
            {
                a.Handled=true;
                int next=(i+inputs.Count+(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?-1:1))%inputs.Count;
                inputs[next].Control.Focus();
            }
            else if (a.Key==Key.Enter)
            {
                if (i>=0 && inputs[i].Control is TextBox { AcceptsReturn:true } &&
                    !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
                if (i>=0 && inputs[i].Control is ComboBox { IsDropDownOpen:true } open)
                    open.IsDropDownOpen=false;
                a.Handled=true;
                if (!a.IsRepeat) { confirmKey=true; cancelKey=cancel.IsKeyboardFocusWithin; }
            }
        };
        w.PreviewKeyUp+=(_,a)=>
        {
            if (a.Key!=Key.Enter || !confirmKey) return;
            a.Handled=true; confirmKey=false;
            if (cancelKey) w.Close(); else Confirm();
        };
        if (origin is { } target)
        {
            // Return activation while the prompt is still foreground. Never pull
            // focus away from a different app the user switched to in the meantime.
            w.Closing+=(_,_)=>
            {
                if (Native.GetForegroundWindow()==new WindowInteropHelper(w).Handle &&
                    Native.GetWindowThreadProcessId(target.Hwnd,out var pid)==target.Thread && pid==target.Pid)
                    Native.SetForegroundWindow(target.Hwnd);
            };
            var area=System.Windows.Forms.Screen.FromHandle(target.Hwnd).WorkingArea;
            w.WindowStartupLocation=WindowStartupLocation.Manual;
            w.SourceInitialized+=(_,_) =>
            {
                var hwnd=new WindowInteropHelper(w).Handle;
                Native.Center(hwnd,area);
                var dpi=VisualTreeHelper.GetDpi(w);
                w.MaxWidth=Math.Max(300,area.Width/dpi.DpiScaleX-24);
                w.MaxHeight=Math.Max(250,area.Height/dpi.DpiScaleY-24);
                scroller.MaxHeight=Math.Max(80,w.MaxHeight-210);
            };
            w.ContentRendered+=(_,_)=>Native.Center(new WindowInteropHelper(w).Handle,area);
        }
        w.ContentRendered+=(_,_)=>{ w.Activate(); inputs[0].Control.Focus(); };
        w.ShowDialog();
        return final ?? throw new OperationCanceledException();
    }
}
