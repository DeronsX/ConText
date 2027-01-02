using Microsoft.Data.Sqlite;
using System.Text.Json;
using ConText;

internal static class FeatureTests
{
    internal static void Run(string temp, Action<bool,string> check)
    {
        void Reject(Action action, string label)
        {
            try { action(); } catch (InvalidDataException) { check(true,label); return; }
            check(false,label);
        }
        var root=new Entry { Name="Обращения", Folder=true, Keys=["дон"] };
        var sub=new Entry { Name="Запрос", Folder=true, Parent=root.Id };
        var leaf=new Entry { Parent=sub.Id, Text="Текст", Keys=["абв"] };
        var other=new Entry { Parent=root.Id, Text="Рядом", Order=1 };
        var lib=new Library().Put(root,sub,leaf,other);
        var c=new Catalog(lib);
        check(c.Outline(new HashSet<Guid>()).Count()==1 && c.Outline(new HashSet<Guid>{root.Id}).Count()==3 &&
            c.Outline(null,true).Select(r=>r.Item).SequenceEqual([root,sub]),"folder expansion and order");
        check(c.Menu(root.Id).First()==sub && c.Menu(sub.Id).Single()==leaf,"nested aliases");
        var disabled=new Catalog(lib.Put(sub with { Enabled=false }));
        check(!disabled.Active(leaf) && disabled.Menu(root.Id).Single()==other && disabled.Menu(sub.Id).Length==0,"disabled subtree");
        var moved=lib.Move(other.Id,sub.Id,leaf.Id);
        check(moved.Children(sub.Id).First().Id==other.Id && moved.Move(other.Id,sub.Id,leaf.Id,true).Children(sub.Id).Last().Id==other.Id,"drop before and after");
        check(lib.Move(sub.Id,null).Get(leaf.Id)!.Parent==sub.Id && lib.Get(sub.Id)!.Parent==root.Id,"move branch to root");
        var down=lib.Move(sub.Id,root.Id,other.Id,true);
        check(new Catalog(down).Outline().Select(r=>r.Item.Id).SequenceEqual([root.Id,other.Id,sub.Id,leaf.Id]) &&
            new Catalog(down).Menu(root.Id).First().Id==other.Id,"reorder folder down keeps descendants and menu order");
        check(down.Move(sub.Id,root.Id,other.Id).Children(root.Id).First().Id==sub.Id &&
            down.Move(other.Id,root.Id,sub.Id,true).Children(root.Id).Last().Id==other.Id,"reorder folder up and template down");
        Reject(()=>lib.Move(root.Id,sub.Id),"reject cyclic move");
        Reject(()=>lib.Move(root.Id,root.Id),"reject self drop");
        Reject(()=>lib.Move(other.Id,leaf.Id),"reject invalid container");
        check(lib.Delete([sub.Id],true).Get(leaf.Id)!.Parent==root.Id && lib.Delete([sub.Id]).Items.Count==2,"promote or remove nested contents");
        var deep=new Library().Put(root);
        Guid parent=root.Id;
        for(int i=1;i<=2000;i++)
        {
            var f=new Entry { Parent=parent, Folder=true, Name="Этап "+i };
            deep.Items.Add(f); parent=f.Id;
        }
        deep.Items.Add(leaf with { Parent=parent });
        deep.Items.Reverse();
        var index=new Catalog(deep);
        check(index.Outline().Last().Depth==2001 && index.Menu(root.Id).Length==1 &&
            deep.Branch(root.Id).Count==2002 && deep.Subset([root.Id]).Items.Count==2002 &&
            new Library().Merge(deep,_=>Resolution.Cancel).Items.Count==2002,"2001 levels in reverse storage order");

        Hit? Match(string text)
        {
            var matcher=new Matcher(c);
            Hit? hit=null;
            foreach(char symbol in text) hit=matcher.Feed(symbol);
            return hit;
        }
        check(Match("поддон")==null && Match("под дон")?.Item==root && Match("Дон")==null,"instant Cyrillic boundary and exact case");
        var wheel=new MenuScroll();
        check(wheel.Offset(3,10,7,120,3)==0 && wheel.Offset(3,10,7,-240,3)==9,"wheel lines and direction");
        check(wheel.Offset(0,0,7,-120,3)==0 && wheel.Offset(2,10,7,-120,0)==2,"no overflow and disabled wheel");
        check(wheel.Offset(0,10,7,-120,-1)==7 && wheel.Offset(9,10,7,-240,3)==10,"page wheel and clamping");
        check(wheel.Offset(1,10,7,-30,3)==1 && wheel.Offset(1,10,7,-60,3)==1 &&
            wheel.Offset(1,10,7,-30,3)==4,"precision wheel accumulation");
        wheel.Offset(0,10,7,-100,1); wheel.Reset();
        check(wheel.Offset(0,10,7,-20,1)==0 && wheel.Offset(1,10,7,60,1)==1 &&
            wheel.Offset(1,10,7,60,1)==0,"precision wheel restarts on folder or direction change");
        var gate=new MenuGate(); gate.Show();
        foreach (var (vk,expected) in new[] { (39,Command.Forward),(37,Command.Back),(13,Command.Commit) })
            check(gate.Handle(vk,true,true,true)==expected && gate.Handle(vk,true,true,true)==Command.Consume &&
                gate.Handle(vk,false,true)==Command.Consume && gate.Open,"open menu key "+vk);
        check(gate.Handle(27,true)==Command.Cancel && !gate.Open && gate.Handle(27,false)==Command.Consume,"escape menu");
        var prefs=Path.Combine(temp,"view.json");
        Atomic.Json(prefs,new Preferences { Classic=true, Expanded=[root.Id,sub.Id], Ratio=.45, Look=new(){Mode="Системная"} });
        var pr=Preferences.Read(prefs);
        check(pr.Classic && pr.Ratio==.45 && pr.Expanded.SetEquals([root.Id,sub.Id]) && pr.Look.Mode=="Системная","tree, width, theme restart");
        Atomic.Json(prefs,new { Hook=true });
        check(Preferences.Read(prefs) is { Classic:false, Expanded.Count:0 },"legacy appearance defaults");

        var user=new FieldSpec { Name="Клиент", Required=true, Hint="Имя" };
        var memo=new FieldSpec { Kind=FieldKind.Multiline, Name="Комментарий" };
        var pick=new FieldSpec { Kind=FieldKind.Choice, Name="Статус", Choices=["Да","Нет"], Default="Да" };
        var number=new FieldSpec { Kind=FieldKind.Number, Name="Сумма" };
        var date=new FieldSpec { Kind=FieldKind.Date, Name="Дата", Format="yyyy-MM-dd" };
        var time=new FieldSpec { Kind=FieldKind.Time, Name="Время", Format="HH'-'mm" };
        var clip=new FieldSpec { Kind=FieldKind.Clipboard, Name="Буфер" };
        var today=new FieldSpec { Kind=FieldKind.Today, Name="Сегодня", Format="yyyyMMdd" };
        var now=new FieldSpec { Kind=FieldKind.Now, Name="Сейчас", Format="HHmm" };
        FieldSpec[] specs=[user,memo,pick,number,date,time,clip,today,now];
        var item=leaf with { Fields=specs, Text=string.Join("|",specs.Select(f=>f.Token))+"|"+user.Token+"|"+clip.Token };
        int reads=0;
        var stamp=new DateTime(2026,6,9,13,35,0);
        var session=new FieldSession(new Catalog(lib.Put(item)),item,()=>{ reads++; return "Лично"; },stamp);
        check(session.Manual.Count()==6 && session.Parts.Count(v=>v.Field?.Id==user.Id)==2 && reads==1,"one prompt per identifier, single clipboard snapshot");
        var values=new Dictionary<Guid,string> { [user.Id]="Лев 🐯", [memo.Id]="{{date}}\r\nПривет", [number.Id]="12,3", [date.Id]="2026-03-19", [time.Id]="08:30" };
        check(session.Complete(values).Text=="Лев 🐯|{{date}}\r\nПривет|Да|12,3|2026-03-19|08-30|Лично|20260609|1335|Лев 🐯|Лично" && reads==1,"all nine field types including literal multiline input");
        Reject(()=>session.Complete(new Dictionary<Guid,string>()),"mandatory input");
        Reject(()=>date.Normalize("2026-02-31"),"date validation");
        Reject(()=>time.Normalize("25:74"),"time validation");
        Reject(()=>number.Normalize("a"),"numeric validation");
        Reject(()=>pick.Normalize("Другой"),"choice validation");
        Reject(()=>lib.Put(item with { Fields=specs.Skip(1).ToArray() }).Check(),"missing field settings");
        Reject(()=>lib.Put(item with { Fields=[user with {Kind=(FieldKind)203}] }).Check(),"unknown type warning");
        var renamed=item with { Fields=[user with {Name="Имя"},..specs[1..]] };
        check(renamed.DisplayText.Split("‹Имя›").Length==3 && !renamed.DisplayText.Contains("ct:"),"rename preserves repeats");
        check((renamed with {Name=""}).Title.StartsWith("‹Имя›",StringComparison.Ordinal) &&
            new Entry{Text=new string('x',179)+"👋"}.Preview.Length==179, "field title and complete Unicode preview");
        var simple=new Entry {Parent=sub.Id,Text="Ввод "+user.Token+" "+user.Token,Fields=[user]};
        var plainCatalog=new Catalog(lib.Put(simple));
        var basic=new FieldSession(plainCatalog,simple,()=>throw new Exception());
        check(basic.Manual.Count()==1 && basic.Complete(new Dictionary<Guid,string>{{user.Id,"{{cursor}} 🧩"}})==
            new Rendered("Ввод {{cursor}} 🧩 {{cursor}} 🧩",0),"fast fields are literal, unique and Unicode");
        check(plainCatalog.Search("КЛИЕНТ").Single().Id==simple.Id &&
            plainCatalog.Search("обращения").Count()==3,"indexed path and rendered field search");
        using (var testStore=new Store(Path.Combine(temp,"delta.db"),temp))
        {
            testStore.Save(plainCatalog.Library);
            var revised=new Catalog(plainCatalog.Library.Put(simple with {Name="Исправлено"}).Delete([other.Id]));
            testStore.SaveChanges(revised,plainCatalog);
            var checkData=testStore.Load();
            check(checkData.Get(simple.Id)?.Name=="Исправлено" && checkData.Get(other.Id)==null &&
                checkData.Get(leaf.Id)?.Text==leaf.Text,"catalog persistence edits and deletes only changed rows");
        }
        var outer=new Entry{ Text="{{include:"+renamed.Id+"}}" };
        var stored=lib.Put(renamed,outer);
        check(new FieldSession(new Catalog(stored),outer,()=>"Лично",stamp).Complete(values)==session.Complete(values),"included dynamic template");
        var auto=new Entry{ Text=today.Token+"{{clip}}", Fields=[today] };
        var direct=new FieldSession(c,auto,()=>throw new Exception(),stamp);
        check(!direct.Manual.Any() && direct.Complete(values).Text=="20260609" && !Variables.Dynamic("Привет"),"automatic and static paths never request clipboard implicitly");
        foreach (var ext in new[]{"context","json","xml","csv","tsv","txt"})
        {
            var file=Path.Combine(temp,"fields."+ext);
            Exchange.Write(file,stored);
            var result=Exchange.Read(file).Get(item.Id)!;
            check(result.Parent==sub.Id && result.Text==item.Text && JsonSerializer.Serialize(renamed.Fields)==JsonSerializer.Serialize(result.Fields),"fields roundtrip "+ext);
            check(!File.ReadAllText(file).Contains("2026-03-19"),"entered values never serialized "+ext);
        }
        Reject(()=>AText.Export(stored),"incompatible export blocked");
        var dir=Path.Combine(temp,"transition");
        Directory.CreateDirectory(dir);
        var db=Path.Combine(dir,"library.db");
        using(var sql=new SqliteConnection("Data Source="+db+";Pooling=False"))
        {
            sql.Open();
            using var cmd=sql.CreateCommand();
            cmd.CommandText="CREATE TABLE entries(id TEXT PRIMARY KEY,data TEXT NOT NULL); CREATE TABLE meta(header TEXT); PRAGMA user_version=1; INSERT INTO entries VALUES($id,$row)";
            cmd.Parameters.AddWithValue("$id",leaf.Id.ToString());
            cmd.Parameters.AddWithValue("$row",JsonSerializer.Serialize(new{leaf.Id,leaf.Text,leaf.Keys}));
            cmd.ExecuteNonQuery();
        }
        using(var s=new Store(db,dir))
        {
            check(s.Load().Get(leaf.Id)!.Text=="Текст" && s.History().Length==1,"migration v1 with preserved snapshot");
            s.Save(stored);
            s.Keep=1; s.Backup(); s.Backup();
        }
        using(var s=new Store(db,dir))
        {
            var before=s.History().Single(f=>Path.GetFileName(f).StartsWith("ConText-pre-"));
            check(s.Load().Get(leaf.Id) is { Fields.Length:9 } e && e.Parent==sub.Id && s.History().Length==2,"idempotent restart and protected migration backup");
            check(s.Restore(before).Get(leaf.Id) is { Fields.Length:0, Text:"Текст" },"read v1 snapshot");
        }
    }
}
