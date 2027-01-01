using System.Windows.Documents;
using System.Text;
using System.Text.RegularExpressions;

namespace ConText;

// Field identifiers live in the document and in the entry. The buttons are
// editor-only adornments, never WPF objects in the database or clipboard.
internal sealed class FieldEditor
{
    static readonly string[] kinds = ["Текст", "Многострочный текст", "Список", "Число", "Дата", "Время",
        "Текст из буфера обмена", "Текущая дата", "Текущее время"];
    readonly Window owner;
    readonly RichTextBox box;
    readonly Action changed;
    readonly Dictionary<Guid,FieldSpec> specs;

    internal static IEnumerable<T> Elements<T>(FlowDocument doc) where T : TextElement
    {
        for (var pos=doc.ContentStart;pos != null && pos.CompareTo(doc.ContentEnd)<0;
            pos=pos.GetNextContextPosition(LogicalDirection.Forward))
            if (pos.GetPointerContext(LogicalDirection.Forward)==TextPointerContext.ElementStart &&
                pos.GetAdjacentElement(LogicalDirection.Forward) is T element) yield return element;
    }
    IEnumerable<InlineUIContainer> Chips => Elements<InlineUIContainer>(box.Document).Where(c => c.Tag is Guid);
    public FieldSpec[] Used() => Chips.Select(c=>specs[(Guid)c.Tag]).DistinctBy(f=>f.Id).ToArray();
    public FieldEditor(Window owner, RichTextBox editor, Entry e, Action changed)
    {
        this.owner=owner; box=editor; this.changed=changed;
        specs=e.Fields.ToDictionary(f=>f.Id);
        box.IsDocumentEnabled = true;
        if (e.Fields.Length==0) return;
        // Restore the tokens inside their original paragraph or formatting span.
        if (FieldSpec.Tokens.Matches(RichBody.Text(box.Document)).Count != FieldSpec.Tokens.Matches(e.Text).Count)
            box.Document=RichBody.Load(null,e.Text);
        foreach (var run in Elements<Run>(box.Document).Where(r=>r.Text.Contains("{{ct:")).ToArray())
        {
            var list=run.SiblingInlines!;
            int start=0;
            foreach (Match m in FieldSpec.Tokens.Matches(run.Text))
            {
                if (!specs.TryGetValue(FieldSpec.Key(m),out var f)) continue;
                if (m.Index>start) list.InsertBefore(run,new Run(run.Text[start..m.Index]));
                list.InsertBefore(run, Chip(f)); start=m.Index+m.Length;
            }
            if (start>0) run.Text=run.Text[start..];
        }
    }
    public static string TextWithIds(FlowDocument doc)
    {
        var b = new StringBuilder();
        var last=doc.ContentStart;
        foreach (var c in Elements<InlineUIContainer>(doc))
        {
            if (c.Tag is not Guid id) continue;
            b.Append(new TextRange(last,c.ElementStart).Text);
            b.Append("{{ct:").Append(id.ToString("N")).Append("}}");
            last=c.ElementEnd;
        }
        b.Append(new TextRange(last,doc.ContentEnd).Text);
        var text=b.ToString();
        return text.EndsWith("\r\n") ? text[..^2] : text;
    }
    InlineUIContainer Chip(FieldSpec spec,TextPointer? at=null)
    {
        InlineUIContainer c = null!;
        var button = Btn(spec.Name,()=>Edit(specs[spec.Id],c));
        c = at == null ? new InlineUIContainer(button) : new InlineUIContainer(button, at);
        c.Tag=spec.Id;
        c.BaselineAlignment=BaselineAlignment.Center;
        // Detached inline controls may still be measured during deletion and undo.
        button.FontFamily=ListFace; button.MaxWidth=248;
        button.Padding=new(7,1,7,2); button.Margin=new(2,1,2,1); button.FontSize=13;
        button.FontWeight=FontWeights.SemiBold; button.Focusable=false;
        button.Ref(Control.ForegroundProperty,"Lilac").Ref(Control.BackgroundProperty,"Selected");
        button.ToolTip="Изменить поле или удалить его из текста";
        return c;
    }
    void Insert(FieldSpec f)
    {
        box.Focus();
        box.BeginChange();
        try
        {
            var at=box.Selection.Start;
            if (!box.Selection.IsEmpty) box.Selection.Text="";
            if (at.Paragraph==null) at=box.Document.ContentEnd.GetInsertionPosition(LogicalDirection.Backward)!;
            var inline = Chip(f,at);
            box.CaretPosition=inline.ElementEnd.GetInsertionPosition(LogicalDirection.Forward);
        }
        finally { box.EndChange(); }
        changed();
    }
    public void Add()
    {
        var used=Used();
        if (used.Length==0) { Edit(null,null); return; }
        var items=new List<(string,Action)> { ("Создать поле…",()=>Edit(null,null)) };
        foreach (var f in used) items.Add(("Повторить · "+f.Name,()=>Insert(f)));
        Menu(box,items.ToArray());
    }
    void Edit(FieldSpec? current,InlineUIContainer? occurrence)
    {
        var f=current ?? new FieldSpec();
        var w=Dialog(owner,current==null?"Добавить поле":"Изменить поле",480);
        var name=Box(f.Name); var initial=Box(current==null?box.Selection.Text.ReplaceLineEndings(" "):f.Default);
        var hint=Box(f.Hint); var required=Check("Обязательно для заполнения",f.Required);
        var type=Combo(kinds,kinds[(int)f.Kind]);
        var choices=Box(string.Join(Environment.NewLine,f.Choices));
        choices.AcceptsReturn=true; choices.Height=88; choices.VerticalContentAlignment=VerticalAlignment.Top;
        choices.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        var format=Box(f.Format);
        var formatRow=Field("Формат",format);
        var choicesRow=Field("Варианты по одному в строке",choices);
        var multiple=Check("Можно выбрать несколько вариантов",f.Multiple);
        var info=Label("Поле использует только текст последней пользовательской копии. Значение не записывается в шаблон.","Muted",13);
        var err=Label("","Gold",13);
        var defaultRow=Field("Значение по умолчанию",initial);
        var hintRow=Field("Подсказка",hint);
        void Draw()
        {
            var kind=(FieldKind)type.SelectedIndex;
            bool date=kind is FieldKind.Date or FieldKind.Today;
            formatRow.Visibility = date || kind is FieldKind.Time or FieldKind.Now ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)formatRow.Children[0]).Text=date?"Формат даты   ·   dd.MM.yyyy":"Формат времени   ·   HH:mm";
            multiple.Visibility=choicesRow.Visibility=kind==FieldKind.Choice?Visibility.Visible:Visibility.Collapsed;
            info.Visibility=kind==FieldKind.Clipboard?Visibility.Visible:Visibility.Collapsed;
            initial.AcceptsReturn=kind==FieldKind.Multiline;
            initial.Height=initial.AcceptsReturn?72:38;
            initial.TextWrapping=initial.AcceptsReturn?TextWrapping.Wrap:TextWrapping.NoWrap;
            if (kind==FieldKind.Text) initial.Text=initial.Text.ReplaceLineEndings(" ");
            initial.VerticalScrollBarVisibility=initial.AcceptsReturn?ScrollBarVisibility.Auto:ScrollBarVisibility.Hidden;
            hintRow.Visibility=kind<=FieldKind.Time?Visibility.Visible:Visibility.Collapsed;
            defaultRow.Visibility=required.Visibility=kind<=FieldKind.Clipboard?Visibility.Visible:Visibility.Collapsed;
        }
        type.SelectionChanged+=(_,_)=>{ format.Clear(); Draw(); }; Draw();
        var ok=Btn(current==null?"Добавить":"Сохранить",()=>
        {
            var kind=(FieldKind)type.SelectedIndex;
            var data=f with {Name=name.Text.Trim(), Kind=kind, Hint=hint.Text.Trim(), Required=required.IsChecked==true,
                Default=kind<=FieldKind.Clipboard?initial.Text:"", Format=format.Text.Trim(),
                Multiple=kind==FieldKind.Choice && multiple.IsChecked==true,
                Choices=kind==FieldKind.Choice?choices.Text.Split(['\n','\r'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries):[]};
            try
            {
                data.Check();
                if (Used().Any(v=>v.Id!=data.Id && v.Name.Equals(data.Name,StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Такое имя уже есть. Выберите повтор поля.");
                specs[data.Id]=data;
                if (current==null) Insert(data);
                else foreach (var c in Chips.Where(c=>(Guid)c.Tag==data.Id)) ((Button)c.Child).Content=data.Name;
                changed(); w.Close();
            }
            catch(Exception ex) { err.Text=ex.Message; }
        },"Primary");
        var actions=Wrap(ok,Btn("Отмена",w.Close).Gap(8));
        if (occurrence!=null) actions.Children.Add(Btn("Удалить здесь",()=>{
            occurrence.SiblingInlines?.Remove(occurrence); changed(); w.Close();
        },"Flat").Gap(8));
        w.Content=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=Stack(
            Field("Название поля",name),Field("Тип поля",type),choicesRow,multiple,formatRow,info,defaultRow,hintRow,required,
            err.Gap(top:5),actions.Gap(top:10)).Gap(20,18,20,20)};
        w.ContentRendered+=(_,_)=>name.Focus(); w.ShowDialog(); box.Focus();
    }
}
