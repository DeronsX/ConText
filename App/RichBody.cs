using System.Net;
using System.Text;
using System.Windows.Documents;
using System.Globalization;
using HtmlAgilityPack;

namespace ConText;

static class RichBody
{
    public static FlowDocument Load(string? html, string plain = "")
    {
        var doc = new FlowDocument { PagePadding = new(4), FontFamily = TemplateFace, FontWeight = FontWeights.Normal, FontSize = 15 };
        if (html == null)
        {
            doc.Blocks.Add(new Paragraph(new Run(plain)) { Margin = new(0) }); return doc;
        }
        var root = SafeMarkup.Parse(SafeMarkup.Clean(html));
        void Format(TextElement el, HtmlNode node)
        {
            var styles = SafeMarkup.Style(node);
            foreach (var (k, v) in styles) try
                {
                    switch (k)
                    {
                        case "font-size":
                            var unit = v.EndsWith("pt") ? 96d / 72 : 1;
                            if (double.TryParse(v.TrimEnd('p', 't', 'x'), NumberStyles.Float, CultureInfo.InvariantCulture, out double f)) el.FontSize = Math.Clamp(f * unit, 6, 150);
                            break;
                        case "font-family":
                            var name = v.Split(',')[0].Trim(' ', '\'');
                            if (name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_')) el.FontFamily = name == "Agency FB" ? TemplateFace : new(name);
                            break;
                        case "font-weight" when v is "bold" or "600" or "700" or "800" or "900": el.FontWeight = FontWeights.Bold; break;
                        case "font-style" when v == "italic": el.FontStyle = FontStyles.Italic; break;
                        case "background-color":
                        case "color":
                            Color c;
                            if (v.StartsWith("rgb("))
                            {
                                var rgb = v[4..^1].Split(',');
                                if (rgb.Length!=3 || !byte.TryParse(rgb[0],out var red) || !byte.TryParse(rgb[1],out var green) ||
                                    !byte.TryParse(rgb[2],out var blue)) continue;
                                c = Color.FromRgb(red, green, blue);
                            }
                            else c = ColorOf(v);
                            if (k == "color") el.Foreground = new SolidColorBrush(c); else el.Background = new SolidColorBrush(c); break;
                        case "text-align" when el is Paragraph p && Enum.TryParse<TextAlignment>(v, true, out var align): p.TextAlignment = align; break;
                        case "direction" when el is Paragraph p: p.FlowDirection = v == "rtl" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; break;
                        case "text-decoration" when el is Inline inline: inline.TextDecorations = v.Contains("line-through") ? TextDecorations.Strikethrough : TextDecorations.Underline; break;
                        case "margin-left" or "margin-right" when el is Paragraph p:
                            var width = Math.Clamp(double.Parse(v.TrimEnd('p', 'x'), CultureInfo.InvariantCulture), 0, 500);
                            p.Margin = k == "margin-left" ? new(width, 0, p.Margin.Right, 0) : new(p.Margin.Left, 0, width, 0); break;
                    }
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
                {
                    TraceLog.Fault("style",ex);
                }
        }
        void InlineNode(InlineCollection items, HtmlNode node)
        {
            if (node.NodeType == HtmlNodeType.Text) { items.Add(new Run(WebUtility.HtmlDecode(node.InnerText))); return; }
            if (node.Name == "br") { items.Add(new LineBreak()); return; }
            Span span = node.Name switch
            {
                "b" or "strong" => new Bold(),
                "i" or "em" => new Italic(),
                "u" => new Underline(),
                "s" or "del" or "strike" => new Span { TextDecorations = TextDecorations.Strikethrough },
                "a" when Uri.TryCreate(WebUtility.HtmlDecode(node.GetAttributeValue("href", "")), UriKind.Absolute, out var uri) => new Hyperlink { NavigateUri = uri },
                _ => new Span()
            };
            Format(span, node); items.Add(span);
            foreach (var child in node.ChildNodes) InlineNode(span.Inlines, child);
        }
        void Blocks(BlockCollection blocks, HtmlNode parent)
        {
            Paragraph? p = null;
            foreach (var node in parent.ChildNodes)
            {
                if (node.Name is "ul" or "ol")
                {
                    var list = new List { MarkerStyle = node.Name == "ol" ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new(0) };
                    blocks.Add(list);
                    foreach (var li in node.ChildNodes.Where(n => n.Name == "li"))
                    {
                        var item = new ListItem(); list.ListItems.Add(item); Blocks(item.Blocks, li);
                    }
                    p = null;
                }
                else if (node.Name is "p" or "div" or "blockquote" or "pre")
                {
                    if (node.ChildNodes.Any(n => n.Name is "p" or "ul" or "ol" or "div")) Blocks(blocks, node);
                    else
                    {
                        p = new Paragraph { Margin = new(0) }; Format(p, node); blocks.Add(p);
                        foreach (var sub in node.ChildNodes) InlineNode(p.Inlines, sub);
                    }
                    p = null;
                }
                else
                {
                    if (p == null && node.NodeType == HtmlNodeType.Text && string.IsNullOrWhiteSpace(node.InnerText)) continue;
                    if (p == null) { p = new Paragraph { Margin = new(0) }; blocks.Add(p); }
                    InlineNode(p.Inlines, node);
                }
            }
        }
        Blocks(doc.Blocks, root); if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph(new Run(plain))); return doc;
    }
    public static string ToRtf(string html) => Rtf(Load(html));
    public static string Rtf(FlowDocument doc)
    {
        using var mem = new MemoryStream();
        new TextRange(doc.ContentStart, doc.ContentEnd).Save(mem, DataFormats.Rtf);
        return Encoding.Latin1.GetString(mem.ToArray());
    }
    public static string Text(FlowDocument doc)
    {
        var t = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
        return t.EndsWith("\r\n") ? t[..^2] : t;
    }
    public static string Html(FlowDocument doc)
    {
        var b = new StringBuilder();
        void Write(TextElement e)
        {
            if (e is InlineUIContainer { Tag: Guid id })
            {
                b.Append("<span>{{ct:").Append(id.ToString("N")).Append("}}</span>");
                return;
            }
            if (e is LineBreak) { b.Append("<br>"); return; }
            string tag = e switch
            {
                Paragraph => "p",
                List l => l.MarkerStyle == TextMarkerStyle.Decimal ? "ol" : "ul",
                ListItem => "li",
                Hyperlink => "a",
                _ => "span"
            };
            b.Append('<').Append(tag);
            if (e is Hyperlink h && h.NavigateUri != null && SafeMarkup.Link(h.NavigateUri.ToString()))
                b.Append(" href=\"").Append(WebUtility.HtmlEncode(h.NavigateUri.ToString())).Append('"');
            b.Append(" style=\"");
            if (e is Paragraph p) b.Append($"text-align:{p.TextAlignment.ToString().ToLowerInvariant()};direction:{(p.FlowDirection == FlowDirection.RightToLeft ? "rtl" : "ltr")};");
            if (e is Inline i && i.TextDecorations != null)
            {
                if (i.TextDecorations.Any(t => t.Location == TextDecorationLocation.Strikethrough)) b.Append("text-decoration:line-through;");
                else if (i.TextDecorations.Any(t => t.Location == TextDecorationLocation.Underline)) b.Append("text-decoration:underline;");
            }
            if (e.FontStyle == FontStyles.Italic) b.Append("font-style:italic;");
            if (e.FontWeight.ToOpenTypeWeight() >= 600) b.Append("font-weight:bold;");
            if (e is Run) b.Append("font-family:").Append(WebUtility.HtmlEncode(e.FontFamily.Source == TemplateFace.Source ? "Agency FB" : e.FontFamily.Source)).Append(";font-size:").Append(e.FontSize.ToString("0.##", CultureInfo.InvariantCulture)).Append("px;");
            if (e.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue && e.Foreground is SolidColorBrush fg) b.Append($"color:#{fg.Color.R:X2}{fg.Color.G:X2}{fg.Color.B:X2};");
            if (e.Background is SolidColorBrush bg) b.Append($"background-color:#{bg.Color.R:X2}{bg.Color.G:X2}{bg.Color.B:X2};");
            b.Append("\">");
            switch (e)
            {
                case Run r: b.Append(WebUtility.HtmlEncode(r.Text).Replace("\r\n", "\n").Replace("\n", "<br>")); break;
                case Span span: foreach (var x in span.Inlines) Write(x); break;
                case Paragraph para: foreach (var x in para.Inlines) Write(x); break;
                case List l: foreach (var x in l.ListItems) Write(x); break;
                case ListItem li: foreach (var x in li.Blocks) Write(x); break;
            }
            b.Append("</").Append(tag).Append('>');
        }
        foreach (var block in doc.Blocks) Write(block);
        return SafeMarkup.Clean(b.ToString());
    }
}
