using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ConText.Core;

public enum FieldKind { Text, Multiline, Choice, Number, Date, Time, Clipboard, Today, Now }
public sealed record FieldSpec
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public FieldKind Kind { get; init; }
    public string Default { get; init; } = "";
    public string Hint { get; init; } = "";
    public bool Required { get; init; }
    public string[] Choices { get; init; } = [];
    public bool Multiple { get; init; }
    public string Separator { get; init; } = ", ";
    public string Format { get; init; } = "";
    [JsonIgnore] public bool Manual => Kind <= FieldKind.Time;
    [JsonIgnore] public string Token => "{{ct:" + Id.ToString("N") + "}}";
    [JsonIgnore] public string Pattern => Format.Trim().Length != 0 ? Format.Trim() :
        Kind is FieldKind.Date or FieldKind.Today ? "dd.MM.yyyy" : "HH:mm";
    public static readonly Regex Tokens = new(@"\{\{ct:([a-fA-F0-9]{32})\}\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static Guid Key(Match m) => Guid.ParseExact(m.Groups[1].Value, "N");
    public static string Display(Entry item)
    {
        if (item.Fields.Length==1) return item.Text.Replace(item.Fields[0].Token,"‹"+item.Fields[0].Name+"›",StringComparison.OrdinalIgnoreCase);
        var labels=item.Fields.ToDictionary(f=>f.Id,f=>"‹"+f.Name+"›");
        return Tokens.Replace(item.Text,m=>labels.GetValueOrDefault(Key(m),"‹Поле›"));
    }

    public void Check()
    {
        if (!Enum.IsDefined(Kind)) throw new InvalidDataException("Неизвестный тип поля. Обновите ConText перед импортом.");
        if (Id == Guid.Empty || string.IsNullOrWhiteSpace(Name) || Name.Length > 120 || Name.IndexOfAny(['\n','\r']) >= 0 ||
            Hint == null || Default == null || Choices == null || Format == null || Format.Length > 96 ||
            Choices.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("Проверьте название и параметры поля.");
        if (Multiple && (Kind != FieldKind.Choice || string.IsNullOrEmpty(Separator)))
            throw new InvalidDataException("Проверьте разделитель вариантов.");
        if (Kind == FieldKind.Choice && (Choices.Length == 0 || Choices.Distinct().Count() != Choices.Length))
            throw new InvalidDataException("Укажите разные варианты выбора по одному в строке.");
        if (Kind is FieldKind.Date or FieldKind.Time or FieldKind.Today or FieldKind.Now)
        {
            try { _ = DateTime.Now.ToString(Pattern, CultureInfo.CurrentCulture); }
            catch (FormatException) { throw new InvalidDataException("Проверьте формат даты или времени."); }
        }
        if (Default.Length != 0 && Manual) _ = Normalize(Default);
    }
    public static void Validate(Entry item)
    {
        if (item.Fields == null || item.Fields.Length > 1000 || item.Fields.Any(f => f == null))
            throw new InvalidDataException("Некорректный набор полей.");
        if (item.Fields.Length == 0 && !item.Text.Contains("{{ct:",StringComparison.Ordinal)) return;
        var ids = new HashSet<Guid>();
        foreach (var f in item.Fields)
        {
            f.Check();
            if (!ids.Add(f.Id)) throw new InvalidDataException("Повторяется идентификатор поля.");
        }
        foreach (Match m in Tokens.Matches(item.Text))
            if (!ids.Contains(Key(m))) throw new InvalidDataException("У поля отсутствуют параметры. Импорт отменён.");
    }
    public string Normalize(string? raw)
    {
        string value = raw ?? "";
        if (string.IsNullOrWhiteSpace(value))
        {
            if (Required) throw new InvalidDataException($"Заполните поле «{Name}».");
            return "";
        }
        var culture = CultureInfo.CurrentCulture;
        switch (Kind)
        {
            case FieldKind.Text when value.IndexOfAny(['\r','\n']) >= 0:
                throw new InvalidDataException($"В поле «{Name}» нужна одна строка.");
            case FieldKind.Number:
                if (!Regex.IsMatch(value.Trim(), @"^[+-]?[0-9]+([.,][0-9]+)?$")) throw new InvalidDataException($"Введите число в поле «{Name}».");
                break;
            case FieldKind.Choice when !Choices.Contains(value) && (!Multiple || !value.Split(Separator).All(Choices.Contains)):
                throw new InvalidDataException($"Выберите вариант для поля «{Name}».");
            case FieldKind.Date:
                if (DateTime.TryParseExact(value.Trim(), new[] { Pattern, "dd.MM.yyyy", "yyyy-MM-dd" }, culture,
                    DateTimeStyles.AllowWhiteSpaces, out var date)) return date.ToString(Pattern, culture);
                throw new InvalidDataException($"Укажите дату в поле «{Name}», например 25.04.2027.");
            case FieldKind.Time:
                if (DateTime.TryParseExact(value.Trim(), new[] { Pattern, "H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss" }, culture,
                    DateTimeStyles.AllowWhiteSpaces, out var time)) return time.ToString(Pattern, culture);
                throw new InvalidDataException($"Укажите время в поле «{Name}», например 17:30.");
        }
        return value;
    }
}

public record FieldPart(string Literal, FieldSpec? Field = null);

// One short-lived invocation. Only field definitions are ever stored.
public sealed class FieldSession
{
    readonly Dictionary<Guid,FieldSpec> specs = [];
    readonly Dictionary<Guid,string> automatic = [];
    readonly bool direct;
    readonly Dictionary<string,FieldSpec> legacy = new(StringComparer.OrdinalIgnoreCase);
    readonly Catalog catalog;
    readonly Entry entry;
    readonly DateTime now;
    readonly Func<string> clipboard;
    string? copied;
    public List<FieldPart> Parts { get; } = [];
    public IEnumerable<FieldSpec> Manual => specs.Values.Where(f => f.Manual);
    public FieldSession(Catalog source, Entry item, Func<string> readClipboard, DateTime? timestamp = null)
    {
        catalog = source; entry = item; clipboard = readClipboard; now = timestamp ?? DateTime.Now;
        // The common case contains only explicit manual fields. Parse exactly
        // once, and never interpret text supplied by the user as another token.
        if (item.Fields.Length!=0 && item.Fields.All(f=>f.Manual))
        {
            int offset=0;
            foreach (Match token in FieldSpec.Tokens.Matches(item.Text))
            {
                string literal=item.Text[offset..token.Index];
                var key=FieldSpec.Key(token);
                if (literal.Contains("{{") || item.Fields.FirstOrDefault(x=>x.Id==key) is not { } field) break;
                if (literal.Length>0) Parts.Add(new(literal));
                Parts.Add(new("",field)); specs.TryAdd(field.Id,field);
                offset=token.Index+token.Length;
            }
            if (offset!=0 && !item.Text.AsSpan(offset).Contains("{{",StringComparison.Ordinal))
            {
                if (offset<item.Text.Length) Parts.Add(new(item.Text[offset..]));
                direct=true; return;
            }
            Parts.Clear(); specs.Clear();
        }
        // A random temporary delimiter never appears in the stored template.
        var marker = Guid.NewGuid().ToString("N");
        string Collect(FieldSpec field)
        {
            specs.TryAdd(field.Id,field);
            if (field.Manual) return marker + field.Id.ToString("N") + marker;
            if (!automatic.TryGetValue(field.Id, out var value))
            {
                value = field.Kind switch
                {
                    FieldKind.Today or FieldKind.Now => now.ToString(field.Pattern),
                    FieldKind.Clipboard => copied ??= clipboard(),
                    _ => throw new InvalidDataException("Неизвестный тип поля.")
                };
                if (string.IsNullOrEmpty(value)) value = field.Default;
                automatic[field.Id] = field.Normalize(value);
            }
            return automatic[field.Id];
        }
        var preview = new Variables(source,(name,choices) =>
        {
            if (!legacy.TryGetValue(name,out var f))
                legacy[name] = f = new FieldSpec { Name = name, Kind = choices.Length == 0 ? FieldKind.Text : FieldKind.Choice, Choices = choices };
            return Collect(f);
        }, Collect).Render(item);
        var pieces = preview.Text.Split(marker,StringSplitOptions.None);
        for (int i=0;i<pieces.Length;i++)
            if ((i & 1) != 0) Parts.Add(new("",specs[Guid.ParseExact(pieces[i],"N")]));
            else if (pieces[i].Length != 0) Parts.Add(new(pieces[i]));
    }
    public Rendered Complete(IReadOnlyDictionary<Guid,string> entered)
    {
        var normalized = new Dictionary<Guid,string>(automatic);
        foreach (var field in Manual)
            normalized[field.Id] = field.Normalize(entered.GetValueOrDefault(field.Id,field.Default));
        if (direct)
        {
            var output=new System.Text.StringBuilder(entry.Text.Length);
            foreach(var part in Parts)
            {
                var chunk=part.Field==null?part.Literal:normalized[part.Field.Id];
                if (chunk.Length>4_000_000-output.Length) throw new InvalidDataException("Слишком длинный результат.");
                output.Append(chunk);
            }
            return new(output.ToString(),0);
        }
        return new Variables(catalog,(name,_)=>normalized[legacy[name].Id],f => normalized[f.Id]).Render(entry);
    }
}
