using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace ConText.Core;

public static class SafeMarkup
{
    static readonly HashSet<string> Allowed = new("p div br span b i em strong u s strike del a ul ol li sub sup blockquote code pre".Split());
    static readonly HashSet<string> Css = new("color background-color margin-left margin-right font-size font-family font-weight font-style text-decoration text-align direction".Split());
    public static bool Link(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" or "mailto";
    public static Dictionary<string, string> Style(HtmlNode n)
    {
        var result = new Dictionary<string, string>();
        foreach (var kv in n.GetAttributeValue("style", "").Split(';'))
        {
            var a = kv.Split(':', 2);
            if (a.Length != 2) continue;
            string key = a[0].Trim().ToLowerInvariant(), value = WebUtility.HtmlDecode(a[1]).Trim();
            if (Css.Contains(key) && Regex.IsMatch(value, @"^[\w ,.'#%\-]{1,120}$|^rgba?\([0-9., %]{1,50}\)$"))
                result[key] = value;
        }
        return result;
    }
    public static HtmlNode Parse(string html)
    {
        if (html.Length > 8_000_000) throw new InvalidDataException("Слишком большой HTML.");
        var doc = new HtmlDocument { OptionMaxNestedChildNodes = 80, OptionAutoCloseOnEnd = true };
        doc.LoadHtml(html);
        return doc.DocumentNode;
    }
    public static string Plain(string html) => Filter(html, false).TrimEnd('\n');
    public static string Clean(string html) => Filter(html, true);
    static string Filter(string html, bool markup)
    {
        var sb = new StringBuilder();
        void Visit(HtmlNode n, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Слишком глубокий HTML.");
            if (n.NodeType == HtmlNodeType.Text)
            {
                var text = WebUtility.HtmlDecode(n.InnerText);
                sb.Append(markup ? WebUtility.HtmlEncode(text) : text); return;
            }
            var tag = n.Name;
            if (tag is "script" or "style" or "iframe" or "svg" or "object" or "head" or "template") return;
            bool show = markup && Allowed.Contains(tag);
            if (show)
            {
                sb.Append('<').Append(tag);
                if (tag == "a" && WebUtility.HtmlDecode(n.GetAttributeValue("href", "")) is string url && Link(url))
                    sb.Append(" href=\"").Append(WebUtility.HtmlEncode(url)).Append('"');
                var css = Style(n);
                if (css.Count > 0) sb.Append(" style=\"").Append(WebUtility.HtmlEncode(string.Join(";", css.Select(x => x.Key + ":" + x.Value)))).Append('"');
                sb.Append('>');
            }
            foreach (var child in n.ChildNodes) Visit(child, depth + 1);
            if (show && tag != "br") sb.Append("</").Append(tag).Append('>');
            if (!markup && tag is "br" or "p" or "div" or "li") sb.Append('\n');
        }
        Visit(Parse(html), 0); return sb.ToString();
    }
    public static string ClipboardHtml(string fragment)
    {
        const string fmt = "Version:1.0\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string before = "<html><body><!--StartFragment-->", after = "<!--EndFragment--></body></html>";
        int start = string.Format(fmt, 0, 0, 0, 0).Length, first = start + before.Length, last = first + Encoding.UTF8.GetByteCount(fragment);
        return string.Format(fmt, start, last + after.Length, first, last) + before + fragment + after;
    }
}
