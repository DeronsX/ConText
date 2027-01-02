using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

if (args is ["--benchmark"]) { Benchmark.Run(); return; }
int passed = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS " + label); passed++;
}
void Reject(Action read, string label)
{
    try { read(); } catch { Check(true, label); return; }
    Check(false, label);
}
var temp = Directory.CreateTempSubdirectory("ConText-tests-").FullName;
string db = Path.Combine(temp, "test.db");
try
{
    if (args.Length == 3 && args[0] == "--update-smoke")
    {
        UpdateTests.Package(temp, args[1], args[2], Check);
        if (OperatingSystem.IsWindows()) WindowsUpgrade.Verify(temp, args[1], args[2], Check);
        return;
    }
    if (args.Length == 2 && args[0] == "--import-check") { ImportTests.Verify(args[1],temp,Check); return; }
    ImportTests.Run(temp,Check);
    UpdateTests.Run(temp, Check).GetAwaiter().GetResult();
    FeatureTests.Run(temp, Check);
    using (var store = new Store(db, temp))
    {
        Check(store.Load().Items.Count == 0, "empty first run");
        if (args.Length > 0)
        {
            var file = File.ReadAllBytes(args[0]);
            var initial = AText.Unpack(file);
            var sw = Stopwatch.StartNew();
            var data = AText.Import(file);
            Console.WriteLine($"Import {sw.Elapsed.TotalMilliseconds:F2} ms");
            var folders = data.Items.Where(i => i.Folder).ToList();
            var snippets = data.Items.Where(i => !i.Folder).ToList();
            static IEnumerable<JsonObject> Nodes(JsonArray list)
            {
                foreach (var node in list)
                {
                    var o = node!.AsObject();
                    yield return o;
                    if ((int?)o["99"] == 1 && o["13"] is JsonArray kids)
                        foreach (var child in Nodes(kids)) yield return child;
                }
            }
            var source = Nodes(initial.Data).ToArray();
            var raw = source.Where(o => (int?)o["99"] != 1).ToArray();
            var menus = source.Where(o => (int?)o["99"] == 1 && o["14"] is JsonValue v &&
                v.TryGetValue<string>(out var value) && value.Length is > 0 and <= 256).ToArray();
            int aliases = raw.Sum(o => (o["1"] as JsonArray)?.Count ?? 0);
            Check(folders.Count(i => i.Keys.Length == 1) == menus.Length, "aText field 14 candidates");
            Check(data.Items.Count == source.Length && folders.Count == source.Length - raw.Length &&
                snippets.Count == raw.Length && data.Items.Count(e => e.Parent == null) == initial.Data.Count,
                "input and library have identical structure");
            Check(raw.Zip(snippets).All(pair =>
                pair.Second.Id == Guid.Parse((string)pair.First["0"]!) &&
                pair.Second.Html == (string?)pair.First["5"] &&
                pair.Second.Text == AText.Body((string?)pair.First["4"], (string?)pair.First["5"]) &&
                pair.Second.Keys.SequenceEqual((pair.First["1"] as JsonArray ?? []).Select(x => (string)x!))),
                "all aText bodies, HTML and shortcuts match source records");
            Console.WriteLine($"Folders {folders.Count}, templates {snippets.Count}, menu shortcuts {menus.Length}, template shortcuts {aliases}");
            var realCatalog = new Catalog(data);
            var realMatcher = new Matcher(realCatalog);
            int count = 0;
            foreach (var e in data.Items) foreach (var key in e.Keys)
            {
                realMatcher.Reset(); Hit? hit = null;
                foreach (var c in key) hit = realMatcher.Feed(c);
                if (hit?.Item.Id != e.Id || (e.Folder && realCatalog.Menu(e.Id).Length == 0)) throw new Exception("unreachable imported alias");
                count++;
            }
            Check(count == menus.Length + aliases, "every imported shortcut resolves to its UUID including overlaps");
            store.Save(data);
            var output = AText.Export(store.Load());
            var again = AText.Import(output);
            var after = AText.Unpack(output);
            Check(JsonNode.DeepEquals(initial.Header, after.Header) && JsonNode.DeepEquals(initial.Data, after.Data), "full JSON equality incl. UUID, metadata, HTML, emoji and order");
            Check(again.Items.Select(i => i.Id).SequenceEqual(data.Items.Select(i => i.Id)), "reimport order");
            Check(JsonNode.DeepEquals(AText.Unpack(AText.Export(new Library().Merge(data, _ => Resolution.Copy))).Data, initial.Data), "empty library merge");
            Reject(() => AText.Import(file[..^100]), "truncated frame");
            Reject(() => AText.Import(file[10..]), "invalid header");
        }
        store.Save(new());
    }
    Storage();
    RunMatcher();
    VerifyInput();
}
finally { Directory.Delete(temp, true); }
Console.WriteLine($"Passed {passed}");

void RunMatcher()
{
    var gate = new MenuGate(); gate.Show();
    Check(gate.Handle(40, true) == Command.Next && gate.Handle(40, false) == Command.Consume, "navigation isolated");
    foreach (int arrow in new[] {38,40})
    {
        Command expected = arrow == 38 ? Command.Previous : Command.Next;
        Check(Enumerable.Range(0, 128).All(_ => gate.Handle(arrow,true,true) == expected) &&
            gate.Handle(arrow,false,true) == Command.Consume && !gate.Held, "typematic navigation " + arrow);
        gate.Handle(arrow,true); gate.Close(); gate.Show();
        Check(gate.Handle(arrow,true) == Command.Consume && gate.Handle(arrow,false) == Command.Consume &&
            !gate.Held, "held arrow cannot repeat into a new menu " + arrow);
    }
    Check(gate.Handle(13, true) == Command.Commit && Enumerable.Range(1, 150).All(i => gate.Handle(13, true) == Command.Consume) && gate.Handle(13, false) == Command.Consume && gate.Handle(13, true) == Command.Pass, "Enter / keypad VK_RETURN held and released");
    gate.Show(); Check(gate.Handle(27, true) == Command.Cancel && gate.Handle(27, false) == Command.Consume && !gate.Open, "escape without insertion");
    var folder = new Entry { Folder = true, Keys = ["!grp"], Hotkey = "Ctrl+Alt+G" };
    var first = new Entry { Parent = folder.Id, Text = "First" }; var second = first.Duplicate(2) with { Enabled = false };
    var menuIndex = new Catalog(new Library().Put(folder, first, second));
    Check(menuIndex.Menu(folder.Id).Single() == first && menuIndex.Conflicts(new Entry { Keys = ["!gr"] }).Single() == folder, "active section index and prefix conflict");
    var instant = new Entry { Keys = ["!yes", "!да"], Text = "Ответ 👍🏽\r\nСпасибо" };
    var space = instant.Duplicate(1) with { Keys = ["pay"], Trigger = Trigger.Space, Boundary = true, Keep = true };
    var enter = instant.Duplicate(2) with { Keys = ["end"], Trigger = Trigger.Enter };
    var tab = enter.Duplicate(3) with { Keys = ["tab"], Trigger = Trigger.Tab };
    var layout = instant.Duplicate(4) with { Keys = ["hello"], AnyLayout = true };
    var exact = instant.Duplicate(5) with { Keys = ["Hi"], Exact = true };
    var cat = new Catalog(new Library().Put(instant, space, enter, tab, layout, exact));
    var m = new Matcher(cat);
    Hit? Type(string s) { m.Reset(); Hit? hit = null; foreach (var c in s) hit = m.Feed(c); return hit; }
    Check(Type("!YES") == null && Type("!yes") is { Delete: 4 } && Type("!да")?.Item == instant, "instant and multiple aliases");
    Check(Type("pay ")?.Suffix == " " && Type("prepay ") == null, "word boundary and delimiter");
    Check(Type("end\r")?.Item == enter && Type("tab\t")?.Item == tab, "Enter and Tab trigger detection");
    Check(Type("hi") == null && Type("Hi")?.Item == exact && Type("руддщ")?.Item == layout, "case and RU/EN");
    Type("!y"); m.Reset(); Check(m.Feed('e') == null && m.Feed('s') == null, "focus reset");
    Type("!yd"); m.Back(); Check(m.Feed('e') == null && m.Feed('s')?.Item == instant && m.Feed('s') == null, "backspace and no repeat");
    var word = new Entry { Keys = ["здр", "abc"], Boundary = false, AnyLayout = true, Text = "Привет" };
    var legacyGroup = new Entry { Keys = ["меню"], Folder = true, Boundary = false };
    m = new Matcher(new Catalog(new Library().Put(word, legacyGroup,
        new Entry { Keys = ["код"], Boundary = false, Trigger = Trigger.Space })));
    bool NoHit(string text)
    {
        m.Reset();
        foreach (char ch in text) if (m.Feed(ch) != null) return false;
        return true;
    }
    Check(NoHit("поздравляю") && NoHit("поздр") && NoHit("12здр") && NoHit("_здр") &&
        NoHit("а\u0301здр") && NoHit("wordabc") && NoHit("яabc") && NoHit("qplh") &&
        NoHit("подменю") && NoHit("штрихкод "), "never fire inside a word, including legacy menus and alternate layouts");
    Check(Type("здр") is { Delete: 3, MayContinue: false } && Type("я здр")?.Item == word &&
        Type("(здр")?.Item == word && Type("да,здр")?.Item == word && Type("…abc")?.Item == word && Type("plh")?.Item == word &&
        Type("Здр") == null && Type(" код ")?.Delete == 3 && Type(" меню")?.Item == legacyGroup,
        "instant last character at start, after punctuation or whitespace, case-sensitive");
    Check(NoHit(new string('а', 400) + "здр") && NoHit("по х"), "left context survives sliding window");
    m.Back(); m.Back();
    Check(m.Feed('з') == null && m.Feed('д') == null && m.Feed('р') == null, "backspace removes the boundary");
    Type("по"); m.Restart();
    Check(m.Feed('з') == null && m.Feed('д') == null && m.Feed('р') == null,
        "pause or layout switch inside a word is not a boundary");
    Type("по "); m.Restart();
    Check(m.Feed('з') == null && m.Feed('д') == null && m.Feed('р')?.Item == word,
        "preserve a space across a pause");
    m = new Matcher(new Catalog(AText.Import(AText.Export(new Library().Put(word)))));
    Check(NoHit("поздравляю") && Type("здр")?.Item.Id == word.Id, "same boundary rule after aText round trip");
    var donation = new Entry { Keys = ["дон"], Folder = true, Boundary = false };
    m = new Matcher(new Catalog(new Library().Put(donation, new Entry { Parent = donation.Id, Text = "A" })));
    Check(NoHit("поддон") && NoHit("контейнердон") && NoHit("а_дон") && NoHit("1дон") &&
        Type("дон")?.Item == donation && Type("мой дон")?.Item == donation, "menu only at a left word boundary");
    var dynamic = new Entry { Text = "{{var:x|A}}{{if:x|A|!|?}}{{clip}}{{cursor}}{{include:" + instant.Id + "}}" };
    var r = new Variables(cat, (_, _) => null).Render(dynamic);
    Check(r.Text == "A!" + instant.Text && r.Left > 0, "variables, nesting, multiline Unicode and caret");
    var legacy = new Entry { Name = "old", Text = "A{{clip}}B{{clip:legacy}}" };
    var parent = new Entry { Text = "[{{include:old}}]" };
    var nestedCatalog = new Catalog(new Library().Put(legacy, parent));
    Check(new Variables(nestedCatalog, (_, _) => null).Render(parent).Text == "[AB]", "legacy clipboard tokens ignored in nested templates");
    Check(new Variables(cat, (_, _) => null).Render(new Entry { Text = "{{clip}}" }).Text.Length == 0,
        "clipboard-only template yields no replacement");
    var cycle = new Entry { Name = "loop", Text = "{{include:loop}}" };
    Reject(() => new Variables(new(new Library().Put(cycle)), (_, _) => null).Render(cycle), "cyclic template rejected");
    var html = SafeMarkup.Clean("<p onclick='evil()'><img src='//x'><b>да</b><script>bad</script><a href='javascript:bad'>link</a></p>");
    Check(html == "<p><b>да</b><a>link</a></p>", "inactive HTML allowlist");
    var large = new Library { Items = Enumerable.Range(0, 10000).Select(i => new Entry { Keys = [$"!{i:D5}"], Text = "test" }).ToList() };
    var sw = Stopwatch.StartNew(); var ix = new Catalog(large); m = new Matcher(ix);
    Console.WriteLine($"Build index 10000: {sw.Elapsed.TotalMilliseconds:F2} ms");
    var timings = new double[100000];
    for (int i = 0; i < timings.Length; i++)
    {
        var start = Stopwatch.GetTimestamp(); var match = Type("!09999");
        timings[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        if (match?.Item != large.Items[^1]) throw new Exception("rapid typing");
    }
    Array.Sort(timings);
    Console.WriteLine($"100000 matches / 10000 entries, 6 characters, us: median {timings[50000]:F2}, p95 {timings[95000]:F2}, p99 {timings[99000]:F2}");
    Check(true, "rapid typing, 10000 entries");
}
void Storage()
{
    var tone = ConText.SoundBank.Synthesize(20);
    Check(Encoding.ASCII.GetString(tone, 0, 4) == "RIFF" && (tone.Length - 44) / 88200.0 is >= .08 and <= .09, "soft 85 ms PCM signal");
    Check(ConText.SoundBank.Synthesize(0).Skip(44).All(n => n == 0), "muted volume");
    using (var disabled = new ConText.SoundBank()) { disabled.Load(new ConText.Preferences { Sounds = false }); disabled.Play(); Check(true, "disabled audio path"); }
    var pref = Path.Combine(temp, "config.json"); Atomic.Json(pref, new ConText.Preferences { Look = new() { Mode = "Светлая", Colors = { { "Accent", "#7159FF" } } } });
    Check(ConText.Preferences.Read(pref).Look.Colors["Accent"] == "#7159FF", "palette persistence");
    Check(ConText.Preferences.Read(pref).Look is { Font: "Inter", Size: 15, Weight: 600 }, "new interface typography");
    Atomic.Json(pref, new { Look = new { Font = "Inter", Size = 15, Weight = 500 } });
    var previous = ConText.Preferences.Read(pref);
    Check(previous.Look.Weight == 600, "upgrade old default Inter medium");
    previous.Look.Weight = 500; Atomic.Json(pref,previous);
    Check(ConText.Preferences.Read(pref).Look.Weight == 500, "explicit medium persists");
    Check(ConText.Preferences.Read(pref).PostReadDelay == 0, "restore as soon as the recipient reads");
    Atomic.Json(pref, new { RestoreDelay = 320 });
    var legacyClipboard = ConText.Preferences.Read(pref);
    Check(legacyClipboard is { PostReadDelay: 0, RestoreDelay: null }, "upgrade 1.2.0 clipboard default");
    legacyClipboard.PostReadDelay = 320;
    Atomic.Json(pref, legacyClipboard);
    Check(ConText.Preferences.Read(pref).PostReadDelay == 320, "explicit post-read delay persists");
    Atomic.Json(pref, new { RestoreDelay = 600 });
    Check(ConText.Preferences.Read(pref).PostReadDelay == 600, "explicit legacy compatibility delay retained");
    Atomic.Json(pref, new { PostReadDelay = -500 });
    Check(ConText.Preferences.Read(pref).PostReadDelay == 0, "reject negative clipboard delay");
    Atomic.Json(pref, new { Look = new { Font = "Manrope", Size = 14, Weight = 500, Motion = true } });
    var migrated = ConText.Preferences.Read(pref);
    Check(migrated.Look is { Font: "Inter", Size: 15, Motion: null }, "upgrade old defaults");
    migrated.Look.Font = "Manrope"; migrated.Look.Size = 14;
    Atomic.Json(pref, migrated);
    Check(ConText.Preferences.Read(pref).Look.Font == "Manrope", "explicit font persists after upgrade");
    Atomic.Json(pref, new { Look = new { Font = "Manrope", Size = 16, Weight = 600, Motion = false } });
    Check(ConText.Preferences.Read(pref).Look is { Font: "Manrope", Size: 16, Weight: 600 }, "preserve custom typography");
    var longEntry = new Entry { Text = "  \nЗаголовок\r\n" + new string('я', 100_000) };
    Check(longEntry.Title == "Заголовок" && (longEntry with { Text = "   ", Keys = ["key"] }).Title == "key", "multiline and blank title");
    var g = new Entry { Folder = true, Name = "Почта", Keys = ["x-mail"], Hotkey = "Ctrl+Shift+M", Color = "#9010A0" };
    var child = new Entry { Folder = true, Name = "Отдел", Parent = g.Id };
    var one = new Entry { Parent = g.Id, Keys = ["one", "1"], Name = "Встреча, \"2026\"", Text = "Тест 👋🏼\r\nשלום", Html = "<p><b>Тест 👋🏼</b><br>שלום</p>", Rtf = "{\\rtf1 test}", Trigger = Trigger.Tab };
    var two = one.Duplicate(2) with { Keys = ["two"], Parent = child.Id, Enabled = false };
    var sample = new Library().Put(g, child, one, two);
    var folderCatalog = new Catalog(sample);
    Check(folderCatalog.FolderCount == 2 && folderCatalog.Folders.ToHashSet().SetEquals([g, child]), "indexed folders including nested sections");
    var id = one.Id;
    using (var s = new Store(db, temp))
    {
        s.Save(sample);
        var changed = sample.Put(child with { Name = "Изменение", Parent = null }, one with { Text = "new" });
        s.Save(changed, sample);
        Check(s.Load().Get(id)!.Text == "new" && s.Load().Get(child.Id)!.Parent == null, "edit and reparent");
        s.Save(sample);
        var image = s.Backup();
        s.Save(sample.Delete([g.Id], true));
        Check(s.Load().Items.Count == 3 && s.Load().Get(one.Id)!.Parent == null, "delete section and move content");
        s.Save(sample.Delete([g.Id]));
        Check(s.Load().Items.Count == 0, "delete subtree");
        s.Restore(image);
        Check(s.History().Length >= 2 && s.Load().Get(g.Id)!.Keys.Single() == "x-mail" && s.Load().Get(g.Id)!.Hotkey == g.Hotkey, "backup before restore, group key and hotkey");
        Reject(() => s.Save(new Library().Put(child with { Parent = child.Id })), "reject cyclic DB update");
        Check(s.Load().Items.Count == 4, "failed commit preserves data");
        Check(new Catalog(s.Load()).Menu(g.Id).Single().Id == one.Id, "restored group menu");
        s.Keep = 2; s.Backup(); s.Backup(); Check(s.History().Length == 2, "retention");
    }
    using (var s = new Store(db, temp)) Check(s.Load().Get(id)!.Text == one.Text, "SQLite restart");
    foreach (string ext in new[] { "json", "context", "xml", "csv", "tsv", "txt", "atext" })
    {
        var path = Path.Combine(temp, "synthetic." + ext);
        Exchange.Write(path, sample);
        var r = Exchange.Read(path);
        var e = r.Get(id)!;
        Check(e.Text.Replace("\r", "") == one.Text.Replace("\r", "") && e.Parent == g.Id && e.Keys.SequenceEqual(one.Keys) && r.Get(g.Id)!.Badge == g.Badge && (ext == "atext" || r.Get(g.Id)!.Hotkey == g.Hotkey), ext + " round trip");
        if (ext is "context" or "json" or "xml") Check(System.Text.Json.JsonSerializer.Serialize(sample) == System.Text.Json.JsonSerializer.Serialize(r), ext + " lossless");
    }
    var duplicate = sample.Merge(sample, _ => Resolution.Skip); Check(duplicate.Items.Count == 4, "merge skip");
    var copy = sample.Merge(sample, _ => Resolution.Copy); Check(copy.Items.Count == 8 && copy.Items.Count(i => i.Folder) == 4, "duplicate subtree");
    var replaced = sample.Merge(new Library().Put(one with { Parent = null, Name = "Test" }), _ => Resolution.Replace);
    Check(replaced.Get(id)!.Name == "Test", "merge replace");
    var conflict = new Library().Put(new Entry { Name = "another", Keys = ["one"] });
    Reject(() => sample.Merge(conflict, _ => Resolution.Cancel), "manual merge cancellation");
    var html = SafeMarkup.ClipboardHtml("<p>Привет 👨‍👩‍👦</p>");
    int offset(string key) => int.Parse(System.Text.RegularExpressions.Regex.Match(html, key + @":(\d+)").Groups[1].Value);
    Check(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(html)[offset("StartFragment")..offset("EndFragment")]) == "<p>Привет 👨‍👩‍👦</p>", "UTF-8 clipboard offsets");
    var huge = new Library();
    Guid? parent = null;
    for (int i = 0; i < 40; i++) { var f = new Entry { Folder = true, Parent = parent }; parent = f.Id; huge.Items.Add(f); }
    Check(new Catalog(huge).Outline().Last().Depth==39,"uncapped native depth");
    Reject(() => AText.Export(huge), "depth warning for limited export");
    var matcher = new Matcher(new Catalog(new Library().Put(g, one, two, child)));
    Hit? groupHit = null;
    foreach (char c in "x-mail") groupHit = matcher.Feed(c);
    Check(groupHit?.Item.Id == g.Id && groupHit.Delete == 6, "group trigger");
    var prefix = new Entry { Keys = ["pay"] }; var longer = new Entry { Keys = ["payment"] };
    matcher = new Matcher(new Catalog(new Library().Put(prefix, longer)));
    Hit? shortHit = null; foreach (char c in "pay") shortHit = matcher.Feed(c);
    Check(shortHit?.MayContinue == true, "only defer ambiguous match");
    Hit? longHit = null; foreach (char c in "ment") longHit = matcher.Feed(c);
    Check(longHit?.Item == longer && !longHit.MayContinue, "long alias after prefix");
    var menu = new MenuGate();
    for (int i = 0; i < 1000; i++)
    {
        menu.Show(); if (menu.Handle(13, true) != Command.Commit || menu.Handle(13, true) != Command.Consume || menu.Handle(13, false) != Command.Consume) throw new Exception();
    }
    Check(true, "1000 menu cycles");
}

void VerifyInput()
{
    var reserved = new ConText.Native.Input[ConText.Native.PasteCapacity];
    foreach (int n in new[] { 256, 0, 9, 1 })
    {
        var packet = ConText.Native.BuildBatch(n, null, 0, 77, reserved, out int count);
        Check(ReferenceEquals(packet, reserved) && count == 2*n + 4 &&
            packet.Take(count).SequenceEqual(ConText.Native.Batch(n, null, 0, 77)),
            $"bounded paste batch {n}, no stale tail");
    }
    var pace = new ConText.Preferences();
    Check(pace.ContinuationDelay(25) == 120 && pace.ContinuationDelay(185) > 240 &&
        pace.ContinuationDelay(400) == 400 && pace.ContinuationDelay(1000) == 120, "adaptive delay respects typing cadence and idle gap");
    pace.AdaptivePrefix = false;
    Check(pace.ContinuationDelay(220) == pace.PrefixDelay, "explicit fixed prefix delay");
    ConText.Native.CheckAbi();
    foreach (string name in new[] { "Edit", "RichEditD2DPT", "RICHEDITD2D", "RichEdit50W", "WindowsForms10.EDIT.app.0" })
        Check(ConText.Native.NativeEdit(name, 0x50000004, out var known) && known &&
            !ConText.Native.NativeEdit(name, 0x50000024, out _) && !ConText.Native.NativeEdit(name, 0x50000804, out _),
            $"edit class {name} permits normal input and rejects password/read-only");
    Check(ConText.Native.NativeEdit("CustomRichEditD2DPT", 4, out var custom) && !custom,
        "unknown controls still require UI Automation");
    Check(true, "Win64 offsets INPUT, KEYBDINPUT, KBDLLHOOKSTRUCT and GUITHREADINFO");
    var gate = new MenuGate();
    for (int i = 0; i < 1000; i++)
    {
        bool extended = (i & 1) != 0;
        gate.Show();
        if (gate.Handle(13, true, extended) != Command.Commit) throw new Exception("choice");
        gate.Close();
        for (int j = 0; j < 20; j++) if (gate.Handle(13, true, extended) != Command.Consume) throw new Exception("repeat");
        if (gate.Handle(13, true, !extended) != Command.Consume ||
            gate.Handle(13, false, extended) != Command.Consume || !gate.Held ||
            gate.Handle(13, true, !extended) != Command.Consume ||
            gate.Handle(13, false, !extended) != Command.Consume || gate.Held ||
            gate.Handle(13, true, extended) != Command.Pass) throw new Exception("latch");
    }
    Check(true, "1000 overlapping Enter and NumPad Enter choices, release after dismissal");
    var source = "Привет A👋";
    var batch = ConText.Native.Batch(3, source, 1);
    Check(batch.Length == (3 + source.Length + 1) * 2 && batch.All(k => k.type == 1 && k.key.extra == ConText.Native.OwnInput && k.key.vk != 13) &&
        new string(batch.Where(k => k.key.flags == 4).Select(k => (char)k.key.scan).ToArray()) == source, "UTF-16 SendInput including surrogate pair, own tag, no Enter");
    Check(ConText.Native.CanType("Тест 👋") && ConText.Native.CanType(new string('x',8000)) &&
        !ConText.Native.CanType(new string('x',8001)) &&
        new[] {"", "a\tb", "a\nb", "a\rb", "a\0b"}.All(x => ConText.Native.Batch(3,x,0).Length == 0),
        "clipboard fallback rejects unsafe packets before deletion");
    var paste = ConText.Native.Batch(2, null, 0);
    Check(paste.Select(k => (int)k.key.vk).SequenceEqual([8,8,8,8,17,86,86,17]) &&
        paste.Select(k => (int)k.key.flags).SequenceEqual([0,2,0,2,0,0,2,2]), "Ctrl+V batch in one call");
    Check(ConText.Native.Batch(0, "a\r\nb", 0).Length == 0 && ConText.Native.Batch(257,"x",0).Length == 0, "reject multiline virtual typing and excessive deletion");
    var library = ConText.Lab.Samples();
    var catalog = new Catalog(library);
    var matcher = new Matcher(catalog);
    int expansions = 0;
    for (int i = 0; i < 1000; i++)
    {
        var alias = (i & 1) == 0 ? "zzx" : "яяч";
        Hit? hit = null;
        foreach (var c in alias) hit = matcher.Feed(c);
        if (hit is not { Delete: 3, Item.Text: "OK" }) throw new Exception("missed");
        var builder = new StringBuilder(alias);
        foreach (var input in ConText.Native.Batch(hit.Delete, hit.Item.Text, 0))
        {
            if (input.key.vk == 8 && input.key.flags == 0) builder.Length--;
            if (input.key.flags == 4) builder.Append((char)input.key.scan);
        }
        if (builder.ToString() == hit.Item.Text) expansions++;
    }
    Check(library.Items.Count == 10000 && expansions == 1000, "1000 synthetic substitutions in memory, EN/RU aliases, 10000 entries");
    Hit? Type(string keys)
    {
        matcher.Reset();
        Hit? last = null;
        foreach (char c in keys) last = matcher.Feed(c, last is { Item.Folder: false, MayContinue: true } ? last : null);
        return last;
    }
    var vpn = Type("VPN")!;
    Check(vpn is { Delete: 3, MayContinue: false, Item.Text: "Tunnel" } &&
        Type("vpn") == null && Type("Vpn") == null && Type("VpN") == null && Type("vpn ") == null &&
        Type("впн") == null && Type("Впн") == null && Type("ВПН")?.Item.Id == vpn.Item.Id &&
        Type("vps")?.Item.Id == vpn.Item.Id && Type("VPS") == null, "exact VPN and Cyrillic aliases after aText round trip");
    var slot = new ConText.InstantSlot();
    slot.Offer(vpn);
    var job = slot.Start(vpn, 1);
    var follow = ConText.InstantSlot.WithSpace(slot.Take());
    Check(follow is { Delete: 4, Suffix: " " } && slot.Suppress(job.Tag, 2) &&
        slot.Suppress(job.Tag, 2) && !job.Started.Task.Result && slot.Take() == null,
        "space before first injected event cancels old batch, including key-ups");
    Check(ConText.InstantSlot.WithSpace(follow) == null &&
        ConText.InstantSlot.WithSpace(vpn with { Delete = 256 }) == null &&
        ConText.InstantSlot.WithSpace(vpn with { MayContinue = true }) == null,
        "no repeated space, unsafe deletion or ambiguous continuation");
    slot.Offer(vpn);
    job = slot.Start(vpn, 3);
    Check(!slot.Suppress(job.Tag, 3) && job.Started.Task.Result && !slot.Suppress(job.Tag, 4) &&
        slot.Take() == null, "committed batch cannot be replayed on later space");
    slot.Offer(vpn);
    job = slot.Start(vpn, 5);
    slot.Offer(vpn with { });
    Check(slot.Suppress(job.Tag, 5) && !job.Started.Task.Result && slot.Take() != null,
        "old batch cannot consume another hit of the same alias");
    slot.Offer(vpn);
    job = slot.Start(vpn, 6);
    Check(slot.Suppress(job.Tag, 7) && !job.Started.Task.Result, "changed target revision cancels queued batch");
    slot.Take();
    var languages = new[] { "VPN", "ВПН" };
    var durations = new[] { new double[100], new double[100] };
    for (int round = -10; round < 100; ++round)
    {
        for (int j = 0; j < 2; ++j)
        {
            int index = (round & 1) ^ j;
            long t0 = Stopwatch.GetTimestamp();
            for (int k = 0; k < 1000; ++k)
                if (Type(languages[index])?.Item.Id != vpn.Item.Id) throw new Exception("alias mismatch");
            if (round >= 0) durations[index][round] = Stopwatch.GetElapsedTime(t0).TotalMicroseconds / 1000;
        }
    }
    foreach (var (values, locale) in durations.Zip(new[] { "EN", "RU" }))
    {
        Array.Sort(values);
        Console.WriteLine($"Matcher {locale} 100x1000 median_us={values[50]:F3} p95_us={values[94]:F3}");
    }
    Check(Type("промо") is { Item.Folder: true, MayContinue: true }, "aText Cyrillic section prefix");
    Check(Type("промо1") is { Item.Text: "Promo", Delete: 6, MayContinue: false }, "aText Cyrillic digit with menu prefix");
    Check(Type("ПРОМО20") == null && Type("промо20") is { Item.Text: "Long", Delete: 7, MayContinue: false }, "aText longer digit alias wins");
    Check(Type("промо2 ") is { Item.Text: "Short", Delete: 7, Suffix: " ", MayContinue: false }, "space commits and survives short alias");
    Check(Type("промо2x") == null, "different word cancels deferred alias");
    matcher = new Matcher(new Catalog(new Library().Put(new Entry { Keys = ["акт"], Text = "A" },
        new Entry { Keys = ["акт 1"], Text = "B" })));
    Check(Type("акт ") == null && Type("акт 1")?.Item.Text == "B", "space inside longer alias");
    var upper = new Entry { Keys = ["VPN", "Привет"], AnyLayout = true, Text = "Upper", Exact = false };
    var lower = new Entry { Keys = ["vpn", "привет"], Text = "Lower" };
    var variants = new Library().Put(upper).Merge(new Library().Put(lower), _ => Resolution.Cancel);
    Check(!new Catalog(variants).Conflicts(lower).Any(), "different case does not conflict on merge or edit");
    matcher = new Matcher(new Catalog(variants));
    Check(Type("VPN")?.Item.Id == upper.Id && Type("vpn")?.Item.Id == lower.Id &&
        Type("Vpn") == null && Type("Привет")?.Item.Id == upper.Id && Type("привет")?.Item.Id == lower.Id &&
        Type("ПРИВЕТ") == null, "distinct upper and lower keys, even for legacy Exact=false");
    Check(Type("МЗТ")?.Item.Id == upper.Id && Type("мзт") == null &&
        Type("Ghbdtn")?.Item.Id == upper.Id && Type("ghbdtn") == null, "RU/EN alternate layout preserves case");
    var merged = variants.Merge(new Library().Put(new Entry { Keys = ["vpn"], Text = "Replacement" }), _ => Resolution.Replace);
    Check(merged.Get(upper.Id)!.Keys.Contains("VPN") && !merged.Get(lower.Id)!.Keys.Contains("vpn"),
        "replace collision keeps other cases intact");
    matcher = new Matcher(new Catalog(new Library().Put(upper,
        new Entry { Keys = ["vpn1"] }, new Entry { Keys = ["Ab"], Trigger = Trigger.Space, Exact = false },
        new Entry { Keys = ["Отдел"], Folder = true, Exact = false })));
    Check(Type("VPN") is { MayContinue: false } && Type("vpn1")?.Delete == 4, "wrong case cannot create prefix delay");
    Check(Type("ab ") == null && Type("Ab ")?.Delete == 2 && Type("отдел") == null &&
        Type("Отдел") is { Item.Folder: true }, "case-sensitive delimiter and folder aliases");
    var blank = new Entry { Keys = ["тест2"], Text = "", Html = "<p>Кириллица</p>" };
    var packed = AText.Export(new Library().Put(blank));
    var decoded = AText.Import(packed);
    Check(decoded.Items.Single().Text == "Кириллица" && JsonNode.DeepEquals(AText.Unpack(AText.Export(decoded)).Data, AText.Unpack(packed).Data), "aText empty plain body uses HTML, lossless roundtrip");
    using (var db2 = new Store(Path.Combine(temp, "usage.db"), temp))
    {
        db2.Save(new Library().Put(blank with { Source = decoded.Items.Single().Source }));
        var x = new Catalog(db2.Load());
        Check(x.Library.Items.Single().Text == "Кириллица", "old aText import repaired on load");
        x.RecordUse(blank.Id);
        var latest = x.RecordUse(blank.Id)!;
        db2.UpdateUsage([latest]);
        Check(db2.Load().Items.Single().Uses == 2 && x.ById[blank.Id] == x.Library.Items.Single(), "coalesced usage counters");
    }
    var log = Path.Combine(temp, "safe.log");
    ConText.TraceLog.Start(log);
    try { throw new InvalidOperationException("private-test-value"); }
    catch (Exception ex) { ConText.TraceLog.Fault("test", ex); }
    ConText.TraceLog.Stop();
    string content = File.ReadAllText(log);
    Check(!content.Contains("private-test-value") && content.Contains("InvalidOperationException") && content.Contains("tid="), "diagnostic stack without exception text");
}
