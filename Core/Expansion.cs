using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ConText.Core;

public record Hit(Entry Item, int Delete, string Suffix, bool MayContinue = false)
{
    // Reference to a precompiled shortcut, including alternate layouts.
    public string? Alias { get; init; }
    public string? Expected => Alias == null ? null : Delete > StringInfo.ParseCombiningCharacters(Alias).Length ? Alias + Suffix : Alias;
    public Entry? Section { get; init; }
    public Entry[]? Alternatives { get; init; }
    public char? ConfirmedBy { get; init; }
    public Hit Pick(Entry selected)
    {
        var key = Alternatives == null || !Alternatives.Any(e=>e.Id==selected.Id) ? Item : selected;
        string suffix = ConfirmedBy is char c ? Kept(key,c) : Suffix;
        return new(selected,Delete,suffix) { Alias=Alias, Section=key };
    }
    internal static string Kept(Entry e,char c) => !e.Keep ? "" : c=='\r' ? "\r\n" : c.ToString();
}
public sealed class Matcher
{
    sealed class Node
    {
        // Most suffixes have exactly one continuation. Allocate a map only at forks.
        char first;
        Node? child;
        Dictionary<char,Node>? more;
        public bool Branch => child!=null;
        public Node? Get(char c) => c==first ? child : more?.GetValueOrDefault(c);
        public Node Add(char c)
        {
            if (child==null) { first=c; return child=new Node(); }
            if (first==c) return child;
            more ??= [];
            if (!more.TryGetValue(c,out var next)) more[c]=next=new Node();
            return next;
        }
        public List<(Entry Item, int Delete, string Key)>? Matches;
        public Dictionary<int,Entry[]>? Options;
    }
    static int Activation(Entry item) => item.Trigger switch
    {
        Trigger.Instant => -1, Trigger.Space => ' ', Trigger.Enter => '\r', Trigger.Tab => '\t',
        Trigger.Custom when item.Delimiter.Length==1 => item.Delimiter[0], _ => -2
    };
    readonly Node root = new(), forward = new();
    readonly char[] buffer = new char[258];
    int length, capacity;
    bool atBoundary = true;
    public Matcher(Catalog? catalog)
    {
        if (catalog==null) return;
        List<Node> collisions = [];
        foreach (var e in catalog.Library.Items.Where(e => catalog.Active(e) && e.Trigger != Trigger.Hotkey))
            foreach (var k in e.Keys.Where(k => k.Length > 0))
            {
                Add(k, e, collisions);
                if (e.AnyLayout)
                {
                    const string en = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>?";
                    const string ru = "ёйцукенгшщзхъфывапролджэячсмитьбю.ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ,";
                    foreach (var (from, to) in new[] { (en, ru), (ru, en) })
                    {
                        var alias = new string(k.Select(c => from.IndexOf(c) is int ix && ix >= 0 ? to[ix] : c).ToArray());
                        if (alias != k) Add(alias, e, collisions);
                    }
                }
            }
        // Prepare menus once. The input callback only looks up the shared array.
        foreach (var node in collisions)
            foreach (var group in node.Matches!.GroupBy(x=>Activation(x.Item)))
            {
                var choices=group.Select(x=>x.Item).DistinctBy(e=>e.Id).ToArray();
                if (choices.Length>1) (node.Options ??= [])[group.Key]=choices;
            }
    }
    // Both indexes use the original UTF-16 units. A different case must
    // neither expand an entry nor delay one by creating a false prefix.
    void Add(string key, Entry e, List<Node> collisions)
    {
        capacity = Math.Max(capacity, key.Length + 1);
        var next = forward;
        foreach (var c in key) next=next.Add(c);
        var at=root;
        for(int i=key.Length-1;i>=0;i--) at=at.Add(key[i]);
        if (at.Matches?.Count==1) collisions.Add(at);
        (at.Matches ??= []).Add((e, StringInfo.ParseCombiningCharacters(key).Length, key));
    }
    public void Reset() { Array.Clear(buffer, 0, length); length = 0; atBoundary = true; }
    // A pause or layout switch discards the partial alias, but is not a space.
    // Retain just the boundary bit, never the previous text.
    public void Restart()
    {
        bool boundary = StartsWord(length);
        Reset();
        atBoundary = boundary;
    }
    public void Back()
    {
        if (length > 0) buffer[--length] = '\0';
        else atBoundary = true;
    }
    // This applies to every alias, including old Boundary=false records,
    // menu keys, custom delimiters and aliases in the other layout.
    bool StartsWord(int offset)
    {
        if (offset == 0) return atBoundary;
        return !WordCharacter(buffer[offset - 1]);
    }
    public static bool WordCharacter(char c) =>
        char.IsLetterOrDigit(c) || c is '_' or '\u200c' or '\u200d' ||
        char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or
            UnicodeCategory.ConnectorPunctuation;
    bool CanGrow(int start)
    {
        for (int j = 0; j <= start; j++)
        {
            if (!StartsWord(j)) continue;
            var n = forward;
            for (int i = j; i < length; i++)
            {
                if (n.Get(buffer[i]) is not Node following) break;
                n=following;
                if (i == length - 1 && n.Branch) return true;
            }
        }
        return false;
    }
    Hit? Find(char? delimiter)
    {
        var n = root;
        Hit? hit = null;
        for (int j = length - 1; j >= 0; j--)
        {
            if (n.Get(buffer[j]) is not Node following) break;
            n=following;
            if (n.Matches == null || !StartsWord(j)) continue;
            foreach (var (item, delete, key) in n.Matches)
            {
                int activation = delimiter is char ch ? ch : -1;
                if (Activation(item)!=activation) continue;
                string suffix = delimiter is char confirmed ? Hit.Kept(item,confirmed) : "";
                hit = new(item,delete,suffix,delimiter == null && CanGrow(j))
                {
                    Alias=key, ConfirmedBy=delimiter, Alternatives=n.Options?.GetValueOrDefault(activation)
                };
                break;
            }
        }
        return hit;
    }
    // A physical space confirms a pending short key unless it starts a longer phrase.
    // Let the space reach the target and replace it in the same batch, without swallowing input.
    public Hit? Feed(char c, Hit? pending = null)
    {
        if (capacity == 0) return null;
        var hit = Find(c);
        if (hit == null && !char.IsControl(c))
        {
            if (length == capacity)
            {
                atBoundary = StartsWord(1);
                Array.Copy(buffer, 1, buffer, 0, --length);
            }
            buffer[length++] = c;
            hit = Find(null);
            if (hit == null && c == ' ' && pending is { MayContinue: true, Delete: < 256 } && !CanGrow(length - 1))
                hit = pending with { Delete=pending.Delete + 1, Suffix=" ", MayContinue=false };
        }
        if (hit is { MayContinue: false } || char.IsControl(c)) Reset();
        return hit;
    }
}
public record Rendered(string Text, int Left);
public sealed class Variables(Catalog catalog, Func<string, string[], string?> prompt, Func<FieldSpec,string>? resolve = null)
{
    static readonly Regex Field = new(@"\{\{(date|time|clip|cursor|field|list|var|if|include|ct)(?::([^{}]*))?\}\}", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
    readonly Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<Guid> chain = [];
    int cursor = -1;
    int budget = 1000;
    readonly StringBuilder result = new();
    public static bool Dynamic(string text) => text.Contains("{{") && Field.IsMatch(text);
    public Rendered Render(Entry item)
    {
        Expand(item);
        var text = result.ToString();
        return new(text, cursor < 0 ? 0 : StringInfo.ParseCombiningCharacters(text[cursor..].Replace("\r\n", "\n")).Length);
    }
    void Append(string text)
    {
        if (text.Length + result.Length > 4_000_000) throw new InvalidDataException("Слишком длинный результат.");
        result.Append(text);
    }
    void Expand(Entry e)
    {
        if (chain.Count >= 16 || !chain.Add(e.Id) || --budget < 0) throw new InvalidDataException("Цикл или слишком много вложений.");
        var src = e.Text;
        int index = 0;
        foreach (Match m in Field.Matches(src))
        {
            Append(src[index..m.Index]); index = m.Index + m.Length;
            var arg = m.Groups[2].Value;
            var parts = arg.Split('|');
            string name = parts[0], kind = m.Groups[1].Value;
            switch (kind)
            {
                case "ct":
                    if (Guid.TryParseExact(arg,"N", out var id) && e.Fields.FirstOrDefault(f => f.Id == id) is { } spec)
                        Append(resolve?.Invoke(spec) ?? throw new InvalidDataException("Требуется заполнить поля."));
                    else Append(m.Value);
                    break;
                case "date":
                case "time":
                    if (arg.Length > 128) throw new InvalidDataException("Слишком длинный формат даты.");
                    Append(DateTime.Now.ToString(arg.Length > 0 ? arg : kind == "date" ? "d" : "t")); break;
                // Older libraries may contain this token. Never consult the
                // clipboard for expansion, including nested and imported entries.
                case "clip": break;
                case "cursor": cursor = result.Length; break;
                case "include":
                    var nested = catalog.Library.Items.FirstOrDefault(x => !x.Folder && (x.Id.ToString() == arg || x.Title == arg));
                    if (nested == null || !catalog.Active(nested)) throw new InvalidDataException("Вложенный шаблон недоступен.");
                    Expand(nested); break;
                case "if": Append(values.GetValueOrDefault(name) == parts.ElementAtOrDefault(1) ? parts.ElementAtOrDefault(2) ?? "" : parts.ElementAtOrDefault(3) ?? ""); break;
                default:
                    if (!values.TryGetValue(name, out var value))
                    {
                        value = kind == "var" && parts.Length > 1 ? parts[1] : prompt(name, kind == "list" ? parts[1..] : []) ?? throw new OperationCanceledException();
                        values[name] = value;
                    }
                    Append(value); break;
            }
        }
        Append(src[index..]); chain.Remove(e.Id);
    }
}
