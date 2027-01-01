using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace ConText.Core;

public static class Exchange
{
    static string Ext(string path) => Path.GetExtension(path).ToLowerInvariant();
    static readonly string[] columns = ["Id", "Parent", "Folder", "Order", "Name", "Keys", "Hotkey", "Text", "Enabled", "Favorite", "Fields"];
    public static void Write(string path, Library data)
    {
        data.Check();
        var ext = Ext(path);
        if (ext == ".atext") { Atomic.Write(path, AText.Export(data)); return; }
        if (ext is ".json" or ".context") { Atomic.Json(path, data); return; }
        if (ext == ".xml")
        {
            var root = new XElement("ConText", new XAttribute("version", 1), new XElement("Header", data.Header),
                data.Items.Select(e => new XElement("Entry", JsonSerializer.Serialize(e))));
            Atomic.Write(path, Encoding.UTF8.GetBytes(root.ToString())); return;
        }
        char separator = ext == ".csv" ? ',' : '\t';
        var sb = new StringBuilder();
        void Row(params string[] cells) => sb.AppendLine(string.Join(separator, cells.Select(v => "\"" + v.Replace("\"", "\"\"") + "\"")));
        Row(columns);
        foreach (var e in data.Items) Row(e.Id.ToString(), e.Parent?.ToString() ?? "", e.Folder.ToString(), e.Order.ToString(), e.Name, JsonSerializer.Serialize(e.Keys), e.Hotkey, e.Text, e.Enabled.ToString(), e.Favorite.ToString(),JsonSerializer.Serialize(e.Fields));
        Atomic.Write(path, [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(sb.ToString())]);
    }
    public static Library Read(string path)
    {
        if (new FileInfo(path).Length > AText.Limit) throw new InvalidDataException("Максимальный размер 64 МиБ.");
        var ext = Ext(path);
        if (ext == ".atext") return AText.Import(File.ReadAllBytes(path));
        if (ext is ".json" or ".context")
        {
            var bytes=File.ReadAllBytes(path);
            ReadOnlySpan<byte> data=bytes;
            if (data.StartsWith(Encoding.UTF8.Preamble)) data=data[3..];
            if (data.StartsWith(Encoding.Unicode.Preamble) || data.StartsWith(Encoding.BigEndianUnicode.Preamble) ||
                data.StartsWith((ReadOnlySpan<byte>)[0,0,254,255]))
                return JsonSerializer.Deserialize<Library>(File.ReadAllText(path))!.PrepareImport();
            return JsonSerializer.Deserialize<Library>(data)!.PrepareImport();
        }
        if (ext == ".xml")
        {
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = AText.Limit });
            var root = XElement.Load(reader);
            if (root.Name != "ConText" || (string?)root.Attribute("version") != "1") throw new InvalidDataException("Ожидается XML ConText 1.");
            return new Library { Header = (string?)root.Element("Header") is { Length: > 0 } h ? h : null, Items = root.Elements("Entry").Select(x => JsonSerializer.Deserialize<Entry>(x.Value)!).ToList() }.PrepareImport();
        }
        if (ext == ".txt" && !File.ReadLines(path).FirstOrDefault()!.StartsWith("\"Id\"\t", StringComparison.Ordinal))
            return new Library().Put(new Entry { Name = Path.GetFileNameWithoutExtension(path), Text = File.ReadAllText(path) }).Check();
        using var parser = new TextFieldParser(path, Encoding.UTF8, true) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(ext == ".csv" ? "," : "\t");
        var lib = new Library(); bool full = false; int n = 0;
        while (!parser.EndOfData)
        {
            var a = parser.ReadFields()!;
            if (n++ == 0)
            {
                if (a.SequenceEqual(columns) || a.SequenceEqual(columns[..^1])) { full = true; continue; }
                if (a[0] is "Название" or "Name") continue;
            }
            if (full && a.Length is 10 or 11) lib.Items.Add(new Entry
            {
                Id = Guid.Parse(a[0]),
                Parent = a[1] == "" ? null : Guid.Parse(a[1]),
                Folder = bool.Parse(a[2]),
                Order = int.Parse(a[3]),
                Name = a[4],
                Keys = JsonSerializer.Deserialize<string[]>(a[5])!,
                Hotkey = a[6],
                Text = a[7],
                Enabled = bool.Parse(a[8]),
                Favorite = bool.Parse(a[9]),
                Fields = a.Length == 11 ? JsonSerializer.Deserialize<FieldSpec[]>(a[10])! : []
            });
            else if (!full && a.Length == 3) lib.Items.Add(new Entry { Name = a[0], Keys = a[1].Split(';', StringSplitOptions.RemoveEmptyEntries), Text = a[2], Order = n });
            else throw new InvalidDataException("Нужны столбцы Название, Сокращение, Текст.");
        }
        return lib.PrepareImport();
    }
}
