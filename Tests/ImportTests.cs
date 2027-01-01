using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;
using ConText;

internal static class ImportTests
{
    internal static void Run(string temp, Action<bool,string> check)
    {
        const string first = """<atext name="Клиент" description="Имя" contenteditable="false" flags="4" type="field" value="Анна">✎Клиент</atext>""";
        const string plain = """<atext contenteditable="false" flags="4" type="field">✎</atext>""";
        const string pick = """<atext type="field" fieldtype2="2" item1="75" item0="55" name="Сумма">✎≡Сумма</atext>""";
        var one = new Entry { Name="Заказ 24", Keys=["рег1"], Text=$"{first} {pick} {first} {plain} {plain}" };
        one=one with { Html="<p>"+one.Text+"</p>" };
        var archive=AText.Export(new Library().Put(one));
        var lib=AText.Import(archive);
        var e=lib.Get(one.Id)!;
        check(e.Name==one.Name && e.Badge=="рег1" && (string?)JsonNode.Parse(e.Source!)!["10"]==one.Name,"archive title and independent shortcut");
        check(e.Fields.Length==4 && FieldSpec.Tokens.Matches(e.Text).Count==5 && e.Html=="<p>"+e.Text+"</p>","shared named fields, unique anonymous fields, HTML parity");
        check(e.Fields[0] is { Name:"Клиент", Hint:"Имя", Default:"Анна" } &&
              e.Fields[1] is { Kind:FieldKind.Choice, Choices:["55","75"] },"field labels, defaults and ordered choices");
        var session=new FieldSession(new Catalog(lib),e,()=>throw new Exception());
        var values=new Dictionary<Guid,string>{{e.Fields[1].Id,"75"},{e.Fields[2].Id,"A"},{e.Fields[3].Id,"B"}};
        check(session.Complete(values).Text=="Анна 75 Анна A B","fill imported fields without clipboard or newlines");
        check(JsonNode.DeepEquals(AText.Unpack(AText.Export(lib)).Data,AText.Unpack(archive).Data),"untouched archive roundtrip with fields");
        var two = new Entry { Text=pick.Replace("fieldtype2=\"2\"","fieldtype2=\"3\" separator=\"&#xD;&#xA;\"") };
        var multi=AText.Import(AText.Export(new Library().Put(two))).Items.Single().Fields.Single();
        check(multi.Multiple && multi.Normalize("55\r\n75")=="55\r\n75","multiple choice separator");
        var rich = new Entry { Html="<p>"+first+"</p>" };
        var other=AText.Import(AText.Export(new Library().Put(rich))).Items.Single();
        check(other.Text==other.Fields.Single().Token,"fields in HTML-only content");
        var folder=new Entry { Folder=true, Name="Группа" };
        var nest=AText.Unpack(AText.Export(new Library().Put(folder,one with {Parent=folder.Id})));
        nest.Data.Add(nest.Data[0]!.DeepClone());
        using var repeated=new MemoryStream();
        repeated.Write(JsonSerializer.SerializeToUtf8Bytes(nest.Header));
        repeated.WriteByte(0);
        using(var stream=K4os.Compression.LZ4.Streams.LZ4Stream.Encode(repeated,leaveOpen:true))
            JsonSerializer.Serialize(stream,nest.Data);
        var tree=AText.Import(repeated.ToArray());
        check(tree is { ReassignedIds:2, Items.Count:4 } && tree.Items.Where(i=>i.Folder)
            .All(f=>tree.Children(f.Id).Single().Fields.Length==4),"nested duplicate IDs keep each child under its own folder");
        var path=Path.Combine(temp,"duplicate.context");
        Atomic.Json(path,new Library{Items=[one,one,one with {Text="Отличие"}]});
        var incoming=Exchange.Read(path);
        check(incoming.ReassignedIds==2 && incoming.Items.Select(i=>i.Id).Distinct().Count()==3 &&
              incoming.Items.Last().Text=="Отличие","duplicate IDs never discard content");
        var m=new Matcher(new Catalog(incoming));
        Hit? hit=null;
        foreach(char ch in "рег1") hit=m.Feed(ch,hit);
        check(hit?.Alternatives?.Length==3 && hit.Pick(incoming.Items.Last()).Expected=="рег1","all matching templates with exact case and same trigger");
        var longer=new Entry { Keys=["рег12"],Text="Длинный" };
        m=new Matcher(new Catalog(incoming.Put(longer)));
        foreach(char ch in "рег1") hit=m.Feed(ch,hit);
        check(hit is { MayContinue:true, Alternatives.Length:3 } && m.Feed(' ',hit) is { Delete:5, Alternatives.Length:3 },"shared prefix on space preserves selection and deletion length");
        foreach(char ch in "рег12") hit=m.Feed(ch,hit);
        check(hit?.Item.Id==longer.Id && hit.Alternatives==null,"unambiguous continuation has no menu");
        var merge=incoming.Merge(incoming,_=>Resolution.KeepAll);
        check(merge.Items.Count==6 && merge.Items.All(i=>i.Enabled && i.Keys.SequenceEqual(one.Keys)),"keep all preserves aliases and activation");
        string db=Path.Combine(temp,"archive.db");
        using(var store=new Store(db,temp))
        {
            var old=one with {Name="",Source=e.Source};
            store.Save(new Library().Put(old));
            var migrated=store.Load().Items.Single();
            check(migrated.Name==one.Name && migrated.Text==e.Text && migrated.Fields.Length==4,"upgrade previous import in place");
            store.Save(new Library().Put(migrated with { Name="" }));
            check(store.Load().Items.Single().Name=="","explicit empty name stays empty");
            store.Save(new Library().Put(old with { Text="Правка",Name="Мой заголовок",BodyEdited=true }));
            check(store.Load().Items.Single() is {Name:"Мой заголовок",Text:"Правка",Fields.Length:0},"migration preserves manual edits");
        }
        var area=new Rectangle(-1920,-240,1920,1080);
        var mouse=new Point(-610,44);
        check(MenuLayout.Place(MenuPosition.Center,area,mouse,350,210,1)==new Rectangle(-1135,195,350,210),"center on monitor with negative origin");
        check(MenuLayout.Place(MenuPosition.Mouse,area,mouse,350,210,1.5).Location==new Point(-586,68),"mouse offset scales with display DPI");
        check(MenuLayout.Place(MenuPosition.Caret,area,mouse,350,210,1).Location==new Point(-610,50),"default caret position");
        check(Enum.GetValues<MenuPosition>().All(mode=>new[]{new Point(-1920,-240),new Point(-1,839),new Point(-1910,840),new Point(0,-240)}
            .All(anchor=>area.Contains(MenuLayout.Place(mode,area,anchor,525,315,1.5)))),"menu remains in work area in every corner");
        var p=new Preferences { MenuPosition=MenuPosition.Center };
        p.Look.Colors["Accent"]="#EE7722";
        p.Themes["Закат"]=p.Look.Snapshot();
        p.Look.Colors["Accent"]="#AA00EE";
        var config=Path.Combine(temp,"themes.json");
        Atomic.Json(config,p);
        var saved=Preferences.Read(config);
        check(saved.MenuPosition==MenuPosition.Center,"saved menu placement");
        Atomic.Json(config,new {MenuPosition=999});
        check(Preferences.Read(config).MenuPosition==MenuPosition.Caret,"unknown menu setting safely defaults to caret");
        check(saved.Themes["Закат"].Colors["Accent"]=="#EE7722" && saved.Look.Colors["Accent"]=="#AA00EE","independent named theme after restart");
    }

    // Optional local verification. Never print template bodies, titles or shortcuts.
    internal static void Verify(string path,string temp, Action<bool,string> check)
    {
        var raw=File.ReadAllBytes(path);
        var lib=AText.Import(raw);
        var entries=lib.Items.Where(e=>!e.Folder).ToArray();
        var dynamic=entries.Where(e=>e.Fields.Length!=0).ToArray();
        var cat=new Catalog(lib);
        int count=0, matches=0;
        var matcher=new Matcher(cat);
        foreach (var e in dynamic)
        {
            var session=new FieldSession(cat,e,()=>throw new InvalidDataException());
            var values=session.Manual.ToDictionary(f=>f.Id,f=>f.Choices.FirstOrDefault() ?? "TEST");
            count+=session.Parts.Count(part=>part.Field!=null);
            var result=session.Complete(values).Text;
            if (!result.Contains("TEST") || result.Contains("<atext") || result.Contains("{{ct:") ||
                e.Html!=null && (e.Html.Contains("<atext") || FieldSpec.Tokens.Matches(e.Html).Count!=FieldSpec.Tokens.Matches(e.Text).Count))
                throw new InvalidDataException("Field conversion");
            foreach (var key in e.Keys)
            {
                matcher.Reset(); Hit? hit=null;
                foreach(char ch in key) hit=matcher.Feed(ch,hit);
                if (hit?.Item.Id==e.Id || hit?.Alternatives?.Any(choice=>choice.Id==e.Id)==true) matches++;
            }
        }
        Console.WriteLine($"templates={entries.Length} folders={lib.Items.Count-entries.Length} names={entries.Count(e=>e.Name.Length>0)} repaired={lib.ReassignedIds} dynamic={dynamic.Length} fields={count} aliases={dynamic.Sum(e=>e.Keys.Length)} matched={matches} review={dynamic.Count(e=>e.ReviewFields)}");
        check(entries.All(e=>JsonNode.Parse(e.Source!)!["10"] is not JsonValue v || e.Name==v.GetValue<string>()),"every stored title");
        check(lib.Items.Select(e=>e.Id).Distinct().Count()==lib.Items.Count,"unique library identifiers");
        var before=AText.Unpack(raw);
        var after=AText.Unpack(AText.Export(lib));
        int changed=0;
        void Ids(JsonArray a,JsonArray b)
        {
            if(a.Count!=b.Count) throw new InvalidDataException();
            for(int i=0;i<a.Count;i++)
            {
                var x=a[i]!.AsObject(); var y=b[i]!.AsObject();
                if (!JsonNode.DeepEquals(x["0"],y["0"])) { changed++; x["0"]=y["0"]!.DeepClone(); }
                if(x["13"] is JsonArray sub) Ids(sub,y["13"]!.AsArray());
            }
        }
        Ids(before.Data,after.Data);
        check(changed==lib.ReassignedIds && JsonNode.DeepEquals(before.Header,after.Header) &&
            JsonNode.DeepEquals(before.Data,after.Data),"archive all nodes preserved except repaired IDs");
        using var store=new Store(Path.Combine(temp,"validation.db"),temp);
        store.Save(lib);
        check(JsonSerializer.Serialize(lib)==JsonSerializer.Serialize(store.Load()),"database roundtrip");
        check(matches==dynamic.Sum(e=>e.Keys.Length),"direct and shared shortcuts to dynamic entries");
    }
}
