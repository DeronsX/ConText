using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ConText.Core;

public enum Trigger { Instant, Space, Enter, Tab, Custom, Hotkey }
public enum Paste { Auto, Clipboard, Unicode }
public enum ContentMode { Auto, Plain, Rich }
public enum Resolution { Skip, Replace, Copy, Cancel }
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
    public bool BodyEdited { get; init; }
    [JsonIgnore]
    public string Title
    {
        get
        {
            if (Name.Trim() is { Length: > 0 } name) return name;
            var text = Text.AsSpan().TrimStart();
            if (text.IsEmpty) return Keys.FirstOrDefault() ?? "Без названия";
            int end = text.IndexOfAny('\r', '\n');
            if (end < 0 && text.Length == Text.Length) return Text;
            return (end < 0 ? text : text[..end]).ToString();
        }
    }
    [JsonIgnore] public string Badge => Keys.FirstOrDefault() ?? Hotkey;
    [JsonIgnore] public string Preview => Regex.Replace(Text[..Math.Min(Text.Length, 180)], @"\s+", " ").Trim();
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
        void Add(Guid id) { if (set.Add(id)) foreach (var child in all[id]) Add(child.Id); }
        Add(root);
        return set;
    }
    public Library Subset(IEnumerable<Guid> selection, bool withParents = true)
    {
        var ids = selection.ToHashSet();
        foreach (var e in Items.Where(i => i.Folder && ids.Contains(i.Id))) ids.UnionWith(Branch(e.Id));
        if (withParents) foreach (var e in Items.Where(i => ids.Contains(i.Id)))
            for (var p = Get(e.Parent); p != null; p = Get(p.Parent)) ids.Add(p.Id);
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
        if (!keepChildren) foreach (var f in Items.Where(i => i.Folder && set.Contains(i.Id))) set.UnionWith(Branch(f.Id));
        var next = Items.Where(i => !set.Contains(i.Id)).Select(i =>
        {
            var p = i.Parent;
            while (p.HasValue && set.Contains(p.Value)) p = Get(p)?.Parent;
            return p == i.Parent ? i : i with { Parent = p };
        }).ToList();
        return this with { Items = next };
    }
    public Library Check()
    {
        if (Version != 1 || Items is null || Items.Count > 100000) throw new InvalidDataException("Недопустимая версия или размер библиотеки.");
        var ids = Items.ToDictionary(i => i.Id);
        foreach (var e in Items)
        {
            if (e.Id == Guid.Empty || e.Name == null || e.Text == null || e.Keys == null || e.Hotkey == null ||
                e.Keys.Length > 256 || e.Keys.Any(k => k == null || k.Length > 256) || e.Delimiter == null ||
                e.Text.Length > 4_000_000 || e.Html?.Length > 8_000_000 || e.Rtf?.Length > 16_000_000 ||
                !Enum.IsDefined(e.Trigger) || !Enum.IsDefined(e.Paste) || !Enum.IsDefined(e.Mode))
                throw new InvalidDataException("Некорректная запись или превышен лимит длины.");
            int depth = 0;
            for (var p = e.Parent; p.HasValue;)
            {
                if (++depth > 32 || !ids.TryGetValue(p.Value, out var parent) || !parent.Folder)
                    throw new InvalidDataException("Ошибка вложенности разделов.");
                p = parent.Parent;
            }
        }
        return this;
    }
    public Library Merge(Library incoming, Func<Entry, Resolution> resolve)
    {
        var dest = Items.ToDictionary(e => e.Id);
        var keys = Items.SelectMany(e => e.Keys).ToHashSet(StringComparer.Ordinal);
        var byParent = incoming.Items.ToLookup(e => e.Parent);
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
                        if (duplicate?.Folder == true && e.Folder) Walk(raw.Id, duplicate.Id);
                        continue;
                    }
                    if (action == Resolution.Copy) e = e.Duplicate(e.Order) with { Enabled = e.Folder || !conflict && e.Enabled };
                    else if (conflict && !e.Folder)
                    {
                        // Keep unrelated content, remove only the conflicting aliases.
                        foreach (var d in dest.Values.Where(i => i.Id != e.Id && i.Keys.Intersect(e.Keys, StringComparer.Ordinal).Any()).ToArray())
                            dest[d.Id] = d with { Keys = d.Keys.Except(e.Keys, StringComparer.Ordinal).ToArray() };
                    }
                }
                dest[e.Id] = e;
                keys.UnionWith(e.Keys);
                if (e.Folder) Walk(raw.Id, e.Id);
            }
        }
        Walk(null, null);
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
    readonly Dictionary<Guid, string> paths = new();
    readonly HashSet<Guid> disabled = [];
    readonly Dictionary<Guid, Entry[]> menus = new();
    public Entry[] Menu(Guid folder) => menus.GetValueOrDefault(folder, []);
    public Catalog(Library lib)
    {
        Library = lib.Check();
        ById = lib.Items.ToDictionary(i => i.Id);
        positions = new(lib.Items.Count);
        for (int i = 0; i < lib.Items.Count; i++) positions.Add(lib.Items[i].Id, i);
        foreach (var e in lib.Items)
        {
            if (!e.Enabled || Parents(e).Any(p => !p.Enabled)) disabled.Add(e.Id);
            if (e.Folder) paths[e.Id] = string.Join(" / ", Parents(e).Reverse().Append(e).Select(p => p.Title));
        }
        foreach (var group in lib.Items.Where(i => !i.Folder && i.Parent.HasValue && Active(i)).GroupBy(i => i.Parent!.Value))
            menus[group.Key] = group.OrderBy(i => i.Order).ToArray();
    }
    IEnumerable<Entry> Parents(Entry e) { while (e.Parent.HasValue) { e = ById[e.Parent.Value]; yield return e; } }
    public IEnumerable<Entry> Folders => paths.Keys.Select(id => ById[id]);
    public int FolderCount => paths.Count;
    public string PathOf(Guid? id) => id.HasValue ? paths.GetValueOrDefault(id.Value, "") : "Без раздела";
    public bool Active(Entry e) => !disabled.Contains(e.Id);
    public IEnumerable<Entry> Search(string query) => Library.Items.Where(i => !i.Folder && (query.Length == 0 ||
        i.Title.Contains(query, StringComparison.OrdinalIgnoreCase) || i.Keys.Any(k => k.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
        i.Text.Contains(query, StringComparison.OrdinalIgnoreCase) || PathOf(i.Parent).Contains(query, StringComparison.OrdinalIgnoreCase)));
    public IEnumerable<Entry> Conflicts(Entry e) => Library.Items.Where(i => i.Id != e.Id && Active(i) &&
        (e.Hotkey != "" && i.Hotkey.Equals(e.Hotkey, StringComparison.OrdinalIgnoreCase) ||
         e.Keys.Any(k => i.Keys.Any(j => k.StartsWith(j, StringComparison.Ordinal) || j.StartsWith(k, StringComparison.Ordinal)))));
}
