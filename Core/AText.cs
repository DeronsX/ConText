using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using K4os.Compression.LZ4.Streams;

namespace ConText.Core;

public static class AText
{
    static readonly byte[] Magic = [4, 34, 77, 24];
    static readonly JsonDocumentOptions Options = new() { MaxDepth = 80 };
    public const int Limit = 64 * 1024 * 1024;
    public static (JsonObject Header, JsonArray Data, int Length) Unpack(byte[] file)
    {
        ReadOnlySpan<byte> span = file;
        if (file.Length > Limit) throw new InvalidDataException("Файл превышает 64 МиБ.");
        if (span.StartsWith(Encoding.UTF8.Preamble)) span = span[3..];
        int end = span.IndexOf((byte)0);
        if (end <= 0 || end > 65536 || !span[(end + 1)..].StartsWith(Magic)) throw new InvalidDataException("Не найден заголовок библиотеки или блок LZ4.");
        var header = JsonNode.Parse(span[..end])!.AsObject();
        int offset = file.Length - span.Length + end + 1;
        using var input = new MemoryStream(file, offset, file.Length - offset, false);
        using var stream = LZ4Stream.Decode(input);
        using var data = new MemoryStream();
        var buf = new byte[65536];
        int n;
        while ((n = stream.Read(buf)) > 0)
        {
            if (data.Length + n > Limit) throw new InvalidDataException("Размер данных библиотеки превышает 64 МиБ.");
            data.Write(buf, 0, n);
        }
        return (header, JsonNode.Parse(data.GetBuffer().AsSpan(0, (int)data.Length), null, Options)!.AsArray(), (int)data.Length);
    }
    public static string Body(string? text, string? html) =>
        string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(html) ? SafeMarkup.Plain(html) : text ?? "";

    public static Library Import(byte[] bytes)
    {
        var (header, root, _) = Unpack(bytes);
        var lib = new Library { Header = header.ToJsonString() };
        var used = new HashSet<Guid>();
        int repaired = 0;
        void Visit(JsonArray children, Guid? parent, int level)
        {
            if (level > 32 && children.Count != 0) throw new InvalidDataException("Слишком глубокая вложенность.");
            int order = 0;
            foreach (var child in children)
            {
                var obj = child!.AsObject();
                bool folder = obj["99"]?.GetValue<int>() == 1;
                var sub = folder ? obj["13"]?.AsArray() : null;
                if (sub != null) obj.Remove("13");
                var html = folder ? null : (string?)obj["5"];
                var text = folder ? "" : Body((string?)obj["4"], html);
                var id = Guid.Parse((string)obj["0"]!);
                if (!used.Add(id))
                {
                    do id = Guid.NewGuid(); while (!used.Add(id));
                    repaired++;
                }
                var e = new Entry
                {
                    Id = id,
                    Parent = parent,
                    Order = order++,
                    Folder = folder,
                    Name = !folder && ArchiveFields.Value(obj,"10") is { Length: > 0 } title ? title : ArchiveFields.Value(obj,"2"),
                    Keys = folder ? (obj["14"] is JsonValue value && value.TryGetValue<string>(out var alias) && alias.Length is > 0 and <= 256 ? [alias] : []) : obj["1"]?.Deserialize<string[]>() ?? [],
                    Text = text,
                    Html = html,
                    Source = obj.ToJsonString(),
                    ChildrenArray = sub != null
                };
                lib.Items.Add(ArchiveFields.Adapt(e,obj));
                if (sub != null) Visit(sub, e.Id, level + 1);
            }
        }
        Visit(root, null, 0);
        return (lib with { ReassignedIds = repaired }).Check();
    }
    public static byte[] Export(Library lib)
    {
        if (lib.Items.Any(e => e.Folder && e.Keys.Length>1))
            throw new InvalidDataException("Для этого формата у папки допустимо одно сокращение. Выберите .context или JSON.");
        if (lib.Items.Any(e => e.Fields.Length != 0 && (e.BodyEdited || !e.ArchiveAdapted || e.Source == null)))
            throw new InvalidDataException("Новые и изменённые поля сохраняются только в собственных форматах. Выберите .context или JSON.");
        if (new Catalog(lib).Outline().Any(r => r.Depth > 32))
            throw new InvalidDataException("Слишком много уровней для этого формата. Выберите .context или JSON.");
        var header = lib.Header is null ? new JsonObject { ["0"] = Guid.NewGuid().ToString(), ["1"] = true } : JsonNode.Parse(lib.Header)!.AsObject();
        var groups = lib.Check().Items.ToLookup(i => i.Parent);
        JsonArray Visit(Guid? parent)
        {
            var arr = new JsonArray();
            foreach (var e in groups[parent].OrderBy(i => i.Order))
            {
                var o = e.Source == null ? new JsonObject() : JsonNode.Parse(e.Source)!.AsObject();
                if (!Guid.TryParse((string?)o["0"], out var old) || old != e.Id) o["0"] = e.Id.ToString();
                string nameKey = e.Folder || o.ContainsKey("2") && !o.ContainsKey("10") ? "2" : "10";
                if (e.Folder || e.Name != ArchiveFields.Value(o,nameKey)) o[nameKey] = e.Name;
                if (e.Folder)
                {
                    o["99"] = 1;
                    if (e.Keys.Length > 0) o["14"] = e.Keys[0]; else if (o["14"] is JsonValue value && value.TryGetValue<string>(out var oldAlias) && oldAlias.Length is > 0 and <= 256) o.Remove("14");
                    var children = Visit(e.Id);
                    if (children.Count > 0 || e.Source == null || e.ChildrenArray) o["13"] = children;
                }
                else
                {
                    if (e.Keys.Length > 0 || o.ContainsKey("1")) o["1"] = JsonSerializer.SerializeToNode(e.Keys);
                    if (e.Source == null || e.BodyEdited)
                    {
                        o["3"] = e.Html == null ? "t" : "r"; o["4"] = e.Text;
                        if (e.Html == null) o.Remove("5"); else o["5"] = e.Html;
                    }
                }
                arr.Add(o);
            }
            return arr;
        }
        using var buffer = new MemoryStream();
        buffer.Write(Encoding.UTF8.Preamble); buffer.Write(JsonSerializer.SerializeToUtf8Bytes(header)); buffer.WriteByte(0);
        using (var encoder = LZ4Stream.Encode(buffer, new LZ4EncoderSettings { BlockSize = 65536, ChainBlocks = true }, true))
            JsonSerializer.Serialize(encoder, Visit(null), new JsonSerializerOptions { MaxDepth = 80 });
        return buffer.ToArray();
    }
    public static int Unsupported(Library lib) => lib.Items.Count(e =>
    {
        if (e.Source == null) return false;
        var o = JsonNode.Parse(e.Source)!.AsObject();
        var known = e.Folder ? new[] { "0", "2", "13", "14", "99" } : new[] { "0", "1", "2", "3", "4", "5", "10" };
        return o.Any(k => !known.Contains(k.Key)) || !e.Folder && (string?)o["3"] is not ("r" or "t");
    });
}
