using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ConText.Core;

public enum Trigger { Instant, Space, Enter, Tab, Custom, Hotkey }
public enum Paste { Auto, Clipboard, Unicode }
public enum ContentMode { Auto, Plain, Rich }
public enum Resolution { Skip, Replace, Copy, Cancel, KeepAll }
public sealed record Entry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? Parent { get; init; }
    public int Order { get; init; }
    public bool Folder { get; init; }
    public string Name { get; init; } = "";
    public string Icon { get; init; } = "";
    public string Color { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public bool Favorite { get; init; }
    public string[] Keys { get; init; } = [];
    public string Hotkey { get; init; } = "";
    public string Text { get; init; } = "";
    public FieldSpec[] Fields { get; init; } = [];
    public string? Html { get; init; }
    public string? Rtf { get; init; }
    public Trigger Trigger { get; init; }
    public Paste Paste { get; init; }
    public ContentMode Mode { get; init; }
    // Legacy serialization field. All expansion keys now match ordinally.
    public bool Exact { get; init; } = true;
    public bool Boundary { get; init; } = true; // Legacy field. The matcher always checks the left boundary.
    public bool Keep { get; init; }
    public bool AnyLayout { get; init; }
    public string Delimiter { get; init; } = ";";
    public DateTime Created { get; init; } = DateTime.UtcNow;
    public DateTime Modified { get; init; } = DateTime.UtcNow;
    public DateTime? LastUse { get; init; }
    public int Uses { get; init; }
    // Original aText node without the child array. The absence of fields is meaningful.
    public string? Source { get; init; }
    public bool ChildrenArray { get; init; }
    public bool ArchiveAdapted { get; init; }
    public bool ReviewFields { get; init; }
    public bool BodyEdited { get; init; }
    [JsonIgnore]
    public string Title
    {
        get
        {
            if (Name.Trim() is { Length: > 0 } name) return name;
            var text = DisplayText.AsSpan().TrimStart();
            if (text.IsEmpty) return Keys.FirstOrDefault() ?? "Без названия";
            int end = text.IndexOfAny('\r', '\n');
            if (end < 0 && text.Length == Text.Length && Fields.Length == 0) return Text;
            return (end < 0 ? text : text[..end]).ToString();
        }
    }
    [JsonIgnore] public string Badge => Keys.FirstOrDefault() ?? Hotkey;
    [JsonIgnore] public string DisplayText => Fields.Length == 0 ? Text : FieldSpec.Display(this);
    [JsonIgnore] public string MenuTitle => Folder ? "›  " + Title : Title;
    [JsonIgnore] public string Preview
    {
        get
        {
            var text=DisplayText;
            int length=Math.Min(text.Length,180);
            if (length>0 && char.IsHighSurrogate(text[length-1])) length--;
            return Regex.Replace(text[..length], @"\s+", " ").Trim();
        }
    }
    public Entry Duplicate(int order) => this with { Id = Guid.NewGuid(), Order = order, Hotkey = "", Created = DateTime.UtcNow, Modified = DateTime.UtcNow, LastUse = null, Uses = 0 };
}

public sealed record Library
{
    public int Version { get; init; } = 1;
    public string? Header { get; init; }
    public List<Entry> Items { get; init; } = [];
    public Entry? Get(Guid? id) => id == null ? null : Items.Find(i => i.Id == id);
    public IEnumerable<Entry> Children(Guid? parent) => Items.Where(e => e.Parent == parent).OrderBy(e => e.Order);
    public HashSet<Guid> Branch(Guid root)
    {
        var all = Items.Where(i => i.Parent.HasValue).ToLookup(i => i.Parent!.Value);
        var set = new HashSet<Guid>();
        var queue = new Stack<Guid>();
        queue.Push(root);
        while (queue.TryPop(out var id))
            if (set.Add(id)) foreach (var child in all[id]) queue.Push(child.Id);
        return set;
    }
    public Library Subset(IEnumerable<Guid> selection, bool withParents = true)
    {
        var ids = selection.ToHashSet();
        var byParent = Items.ToLookup(e => e.Parent);
        var queue = new Queue<Guid>(ids);
        while (queue.TryDequeue(out var id))
            foreach (var child in byParent[id]) if (ids.Add(child.Id)) queue.Enqueue(child.Id);
        if (withParents)
        {
            var lookup = Items.ToDictionary(e => e.Id);
            foreach (var id in ids.ToArray())
                for (var parent = lookup.GetValueOrDefault(id)?.Parent; parent.HasValue && ids.Add(parent.Value);)
                    parent = lookup[parent.Value].Parent;
        }
        return this with { Items = Items.Where(i => ids.Contains(i.Id)).Select(i => i.Parent is Guid p && !ids.Contains(p) ? i with { Parent = null } : i).ToList() };
    }
    public Library Put(params IEnumerable<Entry> entries)
    {
        var changes = entries.ToDictionary(i => i.Id);
        var next = Items.Select(i => changes.Remove(i.Id, out var e) ? e : i).ToList();
        next.AddRange(changes.Values);
        return this with { Items = next };
    }
    public Library Delete(IEnumerable<Guid> ids, bool keepChildren = false)
    {
        var set = ids.ToHashSet();
        if (!keepChildren) foreach (var f in Items.Where(i => i.Folder && set.Contains(i.Id)).ToList()) set.UnionWith(Branch(f.Id));
        var next = Items.Where(i => !set.Contains(i.Id)).Select(i =>
        {
            var p = i.Parent;
            while (p.HasValue && set.Contains(p.Value)) p = Get(p)?.Parent;
            return p == i.Parent ? i : i with { Parent = p };
        }).ToList();
        return this with { Items = next };
    }
    [JsonIgnore] public int ReassignedIds { get; init; }
    internal Library PrepareImport()
    {
        // Flat files refer to parents by ID. Preserve the first folder as the target.
        var used = new HashSet<Guid>();
        int repaired = 0;
        if (Items.All(i=>used.Add(i.Id)))
        {
            for(int i=0;i<Items.Count;i++) Items[i]=ArchiveFields.Adapt(Items[i]);
            return Check();
        }
        used.Clear();
        var result = Items.ToArray();
        foreach (int i in Enumerable.Range(0,result.Length).OrderByDescending(i=>result[i].Folder))
        {
            var e = result[i];
            if (!used.Add(e.Id))
            {
                Guid id;
                do id = Guid.NewGuid(); while (!used.Add(id));
                e = e with { Id = id };
                repaired++;
            }
            result[i] = ArchiveFields.Adapt(e);
        }
        return (this with { Items = result.ToList(), ReassignedIds = repaired }).Check();
    }
    public Library Check()
    {
        ValidateIndex();
        return this;
    }
    internal Dictionary<Guid,Entry> ValidateIndex()
    {
        if (Version != 1 || Items is null || Items.Count > 100000) throw new InvalidDataException("Недопустимая версия или размер библиотеки.");
        var ids = Items.ToDictionary(i => i.Id);
        var validated = new HashSet<Guid>();
        var checking = new HashSet<Guid>();
        foreach (var e in Items)
        {
            if (e.Id == Guid.Empty || e.Name == null || e.Text == null || e.Keys == null || e.Hotkey == null ||
                e.Keys.Length > 256 || e.Keys.Any(k => k == null || k.Length > 256) || e.Delimiter == null ||
                e.Text.Length > 4_000_000 || e.Html?.Length > 8_000_000 || e.Rtf?.Length > 16_000_000 ||
                !Enum.IsDefined(e.Trigger) || !Enum.IsDefined(e.Paste) || !Enum.IsDefined(e.Mode))
                throw new InvalidDataException("Некорректная запись или превышен лимит длины.");
            FieldSpec.Validate(e);
            if (validated.Contains(e.Id)) continue;
            checking.Clear();
            for (var node = e; !validated.Contains(node.Id);)
            {
                if (!checking.Add(node.Id)) throw new InvalidDataException("Папка не может содержать саму себя.");
                if (node.Parent is not Guid parent) break;
                if (!ids.TryGetValue(parent, out node!) || !node.Folder)
                    throw new InvalidDataException("Родительская папка не найдена.");
            }
            validated.UnionWith(checking);
        }
        return ids;
    }
    public Library Move(Guid id, Guid? parent, Guid? sibling = null, bool after = false)
    {
        var item = Get(id) ?? throw new InvalidDataException("Элемент не найден.");
        if (parent.HasValue && (Get(parent)?.Folder != true || item.Folder && Branch(id).Contains(parent.Value)))
            throw new InvalidDataException("Нельзя переместить папку в себя или во вложенную папку.");
        if (sibling == id) return this;
        var list = Children(parent).Where(e => e.Id != id).ToList();
        int slot = sibling.HasValue ? list.FindIndex(e => e.Id == sibling.Value) : list.Count;
        if (slot < 0) throw new InvalidDataException("Место перемещения больше недоступно.");
        list.Insert(slot + (sibling.HasValue && after ? 1 : 0),item with { Parent = parent, Modified = DateTime.UtcNow });
        return Put(list.Select((e, n) => e.Order == n ? e : e with { Order = n })).Check();
    }
    public Library Merge(Library incoming, Func<Entry, Resolution> resolve)
    {
        var dest = Items.ToDictionary(e => e.Id);
        var keys = Items.SelectMany(e => e.Keys).ToHashSet(StringComparer.Ordinal);
        var byParent = incoming.Check().Items.ToLookup(e => e.Parent);
        var pending = new Queue<(Guid?,Guid?)>();
        void Walk(Guid? oldParent, Guid? parent)
        {
            foreach (var raw in byParent[oldParent].OrderBy(i => i.Order))
            {
                var e = raw with { Parent = parent };
                var duplicate = dest.GetValueOrDefault(e.Id);
                var conflict = e.Keys.Any(keys.Contains);
                if (duplicate != null || conflict)
                {
                    var action = resolve(e);
                    if (action == Resolution.Cancel) throw new OperationCanceledException();
                    if (action == Resolution.Skip)
                    {
                        if (duplicate?.Folder == true && e.Folder) pending.Enqueue((raw.Id, duplicate.Id));
                        continue;
                    }
                    if (action == Resolution.KeepAll)
                    {
                        if (duplicate != null) e = e with { Id = Guid.NewGuid() };
                    }
                    else if (action == Resolution.Copy) e = e.Duplicate(e.Order) with { Enabled = e.Folder || !conflict && e.Enabled };
                    else if (conflict && !e.Folder)
                    {
                        // Keep unrelated content, remove only the conflicting aliases.
                        foreach (var d in dest.Values.Where(i => i.Id != e.Id && i.Keys.Intersect(e.Keys, StringComparer.Ordinal).Any()).ToArray())
                            dest[d.Id] = d with { Keys = d.Keys.Except(e.Keys, StringComparer.Ordinal).ToArray() };
                    }
                }
                dest[e.Id] = e;
                keys.UnionWith(e.Keys);
                if (e.Folder) pending.Enqueue((raw.Id, e.Id));
            }
        }
        Walk(null, null);
        while (pending.TryDequeue(out var pair)) Walk(pair.Item1, pair.Item2);
        return (this with { Header = Header ?? incoming.Header, Items = dest.Values.ToList() }).Check();
    }
}
public sealed class Catalog
{
    public Library Library { get; }
    public readonly Dictionary<Guid, Entry> ById;
    readonly Dictionary<Guid, int> positions;
    public Entry? RecordUse(Guid id)
    {
        if (!positions.TryGetValue(id, out int index)) return null;
        var item = Library.Items[index];
        return ById[id] = Library.Items[index] = item with { Uses = item.Uses + 1, LastUse = DateTime.UtcNow };
    }
    readonly Dictionary<Guid,Entry[]> children;
    readonly Entry[] folders;
    public Entry[] Children(Guid? id) => children.GetValueOrDefault(id ?? Guid.Empty, []);
    public IEnumerable<(Entry Item, int Depth)> Outline(ISet<Guid>? expanded = null, bool onlyFolders = false, ISet<Guid>? filter = null)
    {
        var stack = new Stack<(Entry, int)>();
        void Push(Guid? parent, int level)
        {
            var items = Children(parent);
            for (int j=items.Length-1;j>=0;j--)
                if ((!onlyFolders || items[j].Folder) && (filter == null || filter.Contains(items[j].Id)))
                    stack.Push((items[j],level));
        }
        Push(null,0);
        while (stack.TryPop(out var row))
        {
            yield return row;
            if (row.Item1.Folder && (expanded == null || expanded.Contains(row.Item1.Id))) Push(row.Item1.Id,row.Item2+1);
        }
    }
    readonly HashSet<Guid> disabled = [];
    readonly Dictionary<Guid, Entry[]> menus = new();
    public Entry[] Menu(Guid folder) => menus.GetValueOrDefault(folder, []);
    public Catalog(Library lib)
    {
        ById = lib.ValidateIndex();
        Library = lib;
        positions = new(lib.Items.Count);
        for (int i = 0; i < lib.Items.Count; i++) positions.Add(lib.Items[i].Id, i);
        children = lib.Items.GroupBy(i => i.Parent ?? Guid.Empty)
            .ToDictionary(g => g.Key,g => g.OrderBy(i => i.Order).ToArray());
        var ordered = new List<Entry>();
        foreach (var (e, _) in Outline())
        {
            if (!e.Enabled || e.Parent.HasValue && disabled.Contains(e.Parent.Value)) disabled.Add(e.Id);
            if (e.Folder) ordered.Add(e);
        }
        folders = ordered.ToArray();
        for (int i = folders.Length - 1; i >= 0; --i)
        {
            var folder = folders[i];
            if (!Active(folder)) continue;
            menus[folder.Id] = Children(folder.Id).Where(e => Active(e) && (!e.Folder || Menu(e.Id).Length != 0)).ToArray();
        }
    }
    public IEnumerable<Entry> Folders => folders;
    public int FolderCount => folders.Length;
    public IEnumerable<Guid> Ancestors(Guid? id)
    {
        while (id.HasValue && ById.TryGetValue(id.Value, out var item))
        {
            yield return item.Id;
            id = item.Parent;
        }
    }
    readonly Dictionary<Guid,string> paths = new();
    readonly Dictionary<Guid,string> displays = new();
    public string PathOf(Guid? id)
    {
        if (!id.HasValue) return "Без раздела";
        if (paths.TryGetValue(id.Value,out var cached)) return cached;
        var parts = Ancestors(id).Take(13).Select(g => ById[g].Title).ToArray();
        return paths[id.Value] = (parts.Length > 12 ? "… / " : "") + string.Join(" / ", parts.Take(12).Reverse());
    }
    public bool Active(Entry e) => !disabled.Contains(e.Id);
    public IEnumerable<Entry> Search(string query)
    {
        const StringComparison comparison=StringComparison.OrdinalIgnoreCase;
        foreach (var item in Library.Items)
        {
            if (item.Folder) continue;
            if (query.Length==0 || item.Name.Contains(query,comparison) || PathOf(item.Parent).Contains(query,comparison))
            { yield return item; continue; }
            bool key=false;
            foreach (var alias in item.Keys)
                if (alias.Contains(query,comparison)) { key=true; break; }
            if (key) { yield return item; continue; }
            var body=item.Text;
            if (item.Fields.Length>0 && !displays.TryGetValue(item.Id,out body))
                displays[item.Id]=body=item.DisplayText;
            if (body.Contains(query,comparison)) yield return item;
        }
    }
    public IEnumerable<Entry> Conflicts(Entry e) => Library.Items.Where(i => i.Id != e.Id && Active(i) &&
        (e.Hotkey != "" && i.Hotkey.Equals(e.Hotkey, StringComparison.OrdinalIgnoreCase) ||
         e.Keys.Any(k => i.Keys.Any(j => k.StartsWith(j, StringComparison.Ordinal) || j.StartsWith(k, StringComparison.Ordinal)))));
}
