using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ConText.Core;

// Convert only explicit field elements. Keep the source node verbatim for export.
// The two projections share field IDs even if attributes are reordered in HTML.
internal static class ArchiveFields
{
    static readonly Regex Tag = new(@"<atext\b[^>]*>.*?</atext\s*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(2));

    internal static string Value(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static Entry Adapt(Entry item, JsonObject? source = null)
    {
        if (item.ArchiveAdapted || item.Folder || item.Source == null) return item;
        var o = source ?? JsonNode.Parse(item.Source)!.AsObject();
        string title = Value(o,"10");
        var result = item with { ArchiveAdapted = true,
            Name = item.Name.Length == 0 && title.Length != 0 ? title : item.Name };
        if (item.BodyEdited || item.Fields.Length > 0) return result;
        string plain = Value(o,"4");
        string? html = item.Html;
        if (!plain.Contains("<atext",StringComparison.OrdinalIgnoreCase) &&
            html?.Contains("<atext",StringComparison.OrdinalIgnoreCase) != true) return result;
        var fields = new List<FieldSpec>();
        var named = new Dictionary<string,FieldSpec>(StringComparer.Ordinal);
        var tokens = new List<string>();
        bool review = false;
        int anonymous = 0;
        string Convert(string input, bool reuse)
        {
            int index = 0;
            string output = Tag.Replace(input, m =>
            {
                var n = SafeMarkup.Parse(m.Value).FirstChild;
                if (n == null || !Attr(n,"type").Equals("field",StringComparison.OrdinalIgnoreCase)) return m.Value;
                if (reuse)
                {
                    if (index >= tokens.Count) { index++; return ""; }
                    return tokens[index++];
                }
                string name = Attr(n,"name").Trim();
                if (name.Length != 0 && named.TryGetValue(name,out var existing))
                {
                    tokens.Add(existing.Token);
                    return existing.Token;
                }
                if (fields.Count >= 1000) throw new InvalidDataException("Слишком много полей в шаблоне.");
                // IDs must stay stable on repeated reads of a pre-migration database.
                byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{item.Id:N}/field/{fields.Count}"));
                var spec = Read(n,new Guid(hash.AsSpan(0,16)),name,ref anonymous,ref review);
                if (name.Length != 0) named.Add(name,spec);
                fields.Add(spec);
                tokens.Add(spec.Token);
                return spec.Token;
            });
            if (reuse && index != tokens.Count) { review = true; return ""; }
            return output;
        }

        string text = Convert(plain,false);
        bool fromHtml = fields.Count == 0;
        if (html != null)
        {
            html = Convert(html,!fromHtml);
            if (html.Length == 0) html = null;
        }
        if (fields.Count == 0) return result;
        if (fromHtml) text = SafeMarkup.Plain(html!);
        return result with { Text = text, Html = html, Fields = fields.ToArray(), ReviewFields = review };
    }

    static string Attr(HtmlNode node,string name) => WebUtility.HtmlDecode(node.GetAttributeValue(name,""));
    static FieldSpec Read(HtmlNode n, Guid id, string name, ref int anonymous, ref bool review)
    {
        string type = Attr(n,"fieldtype2");
        string value = Attr(n,"value");
        string hint = Attr(n,"description");
        if (name.Length == 0)
        {
            string label = WebUtility.HtmlDecode(n.InnerText).Trim().TrimStart('✎','≡','☰').Trim();
            if (label.StartsWith("🗎",StringComparison.Ordinal)) label = label["🗎".Length..].Trim();
            name = label.Length == 0 ? $"Поле {++anonymous}" : label;
        }
        name = name.ReplaceLineEndings(" ");
        if (name.Length > 120) name = name[..(char.IsHighSurrogate(name[119]) ? 119 : 120)];
        var kind = FieldKind.Text;
        string[] choices = [];
        if (type is "2" or "3")
        {
            var items = n.Attributes.Where(a=>a.Name.StartsWith("item",StringComparison.Ordinal) &&
                int.TryParse(a.Name.AsSpan(4),out _)).OrderBy(a=>int.Parse(a.Name.AsSpan(4)))
                .Select(a=>WebUtility.HtmlDecode(a.Value)).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
            choices = items.Where(s=>!s.StartsWith("snippet:",StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("group:",StringComparison.OrdinalIgnoreCase)).ToArray();
            if (choices.Length != items.Length || choices.Length == 0) review = true;
            if (choices.Length > 0)
            {
                kind = FieldKind.Choice;
                if (value != "" && !choices.Contains(value)) { review = true; value = ""; }
            }
        }
        else if (type == "1" && (value == "" || Regex.IsMatch(value,@"^[+-]?[0-9]+([.,][0-9]+)?$")))
            kind = FieldKind.Number;
        else if (type is not ("" or "0"))
        {
            // An unresolved external reference is editable. Never expand its label as content.
            review = true;
            if (hint == "") hint = "Проверьте значение перед вставкой";
        }
        if (kind == FieldKind.Text)
        {
            if (int.TryParse(Attr(n,"lines"),out int lines) && lines > 1 ||
                int.TryParse(Attr(n,"rows"),out int rows) && rows > 1) kind = FieldKind.Multiline;
            else value = value.ReplaceLineEndings(" ");
        }
        string separator = Attr(n,"separator");
        return new FieldSpec { Id=id, Name=name, Kind=kind, Default=value, Hint=hint,
            Required=Attr(n,"mandatory") is "1" or "true" || Attr(n,"required") is "1" or "true",
            Choices=choices, Multiple=kind==FieldKind.Choice && type=="3", Separator=separator==""?", ":separator };
    }
}
