using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ConText.Core;

// Preserve original markup for untouched archives. Only re-encode new or edited
// bodies, and compare their logical fields after re-importing the final bytes.
static class PortableFields
{
    static readonly Regex Tokens = new(@"\{\{(field|list|ct):([^{}]+)\}\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    static string Element(FieldSpec f)
    {
        f.Check();
        var tag = new StringBuilder("<atext contenteditable=\"false\" flags=\"4\" type=\"field\"");
        void Attr(string key, string value)
        {
            if (value != "") tag.Append(' ').Append(key).Append("=\"").Append(WebUtility.HtmlEncode(value)).Append('"');
        }
        Attr("name", f.Name);
        Attr("description", f.Hint);
        Attr("value", f.Default);
        if (f.Required) Attr("mandatory", "1");
        switch (f.Kind)
        {
            case FieldKind.Text: break;
            case FieldKind.Multiline: Attr("lines", "3"); break;
            case FieldKind.Number: Attr("fieldtype2", "1"); break;
            case FieldKind.Choice:
                Attr("fieldtype2", f.Multiple ? "3" : "2");
                if (f.Multiple) Attr("separator", f.Separator);
                for (int i = 0; i < f.Choices.Length; ++i) Attr("item" + i, f.Choices[i]);
                break;
            default: throw new NotSupportedException();
        }
        return tag.Append(">✎").Append(WebUtility.HtmlEncode(f.Name)).Append("</atext>").ToString();
    }

    public static Entry Encode(Entry e)
    {
        if (e.Folder || !e.BodyEdited && e.Source != null && e.ArchiveAdapted) return e;
        var map = e.Fields.ToDictionary(x => x.Id);
        if (e.Text.Contains("<atext", StringComparison.OrdinalIgnoreCase)) throw new NotSupportedException();
        var text = Tokens.Replace(e.Text, m =>
        {
            var value = m.Groups[2].Value;
            var parts = value.Split('|');
            var f = m.Groups[1].Value switch
            {
                "ct" => map[Guid.ParseExact(value, "N")],
                "field" => new FieldSpec { Name = parts[0] },
                _ => new FieldSpec { Kind = FieldKind.Choice, Name = parts[0], Choices = parts[1..] }
            };
            return Element(f);
        });
        if (Variables.Dynamic(text)) throw new NotSupportedException();
        if (text == e.Text) return e;
        return e with { Text = text, Fields = [], Html = null, Rtf = null, BodyEdited = true };
    }

    public static bool SameBody(Entry before, Entry after)
    {
        if (!before.BodyEdited && before.Source != null && before.ArchiveAdapted)
            return before.Text == after.Text && before.Fields.Length == after.Fields.Length;
        return Encode(before).Text == Encode(after with { BodyEdited = true }).Text;
    }
}
