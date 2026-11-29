using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Harness.Tools.Atlassian;

/// <summary>
/// Markdown → Confluence storage format, through <see cref="Adf.FromMarkdown"/>, so both formats share one
/// parser and its subset. The tags are the ones the Phase 3 spike round-tripped; code is the <c>code</c> macro.
/// </summary>
internal static class Storage
{
    public static string FromMarkdown(string markdown)
    {
        var html = new StringBuilder();
        foreach (var block in Adf.Children(Adf.FromMarkdown(markdown)))
        {
            Block(html, block!);
        }

        return html.ToString();
    }

    private static void Block(StringBuilder html, JsonNode block)
    {
        switch (block["type"]!.GetValue<string>())
        {
            case "heading":
                Wrap(html, "h" + block["attrs"]!["level"]!.GetValue<int>(), block);
                break;
            case "paragraph":
                Wrap(html, "p", block);
                break;
            case "bulletList" or "orderedList":
                var list = block["type"]!.GetValue<string>() == "bulletList" ? "ul" : "ol";
                html.Append('<').Append(list).Append('>');
                foreach (var item in Adf.Children(block))
                {
                    Wrap(html, "li", Adf.Children(item)[0]!);
                }

                html.Append("</").Append(list).Append('>');
                break;
            case "blockquote":
                html.Append("<blockquote>");
                foreach (var paragraph in Adf.Children(block))
                {
                    Wrap(html, "p", paragraph!);
                }

                html.Append("</blockquote>");
                break;
            case "codeBlock":
                html.Append("<ac:structured-macro ac:name=\"code\">");
                if (block["attrs"]?["language"]?.GetValue<string>() is { } language)
                {
                    html.Append("<ac:parameter ac:name=\"language\">").Append(WebUtility.HtmlEncode(language)).Append("</ac:parameter>");
                }

                var code = string.Concat(Adf.Children(block).Select(t => t!["text"]!.GetValue<string>()));
                html.Append("<ac:plain-text-body><![CDATA[")
                    .Append(code.Replace("]]>", "]]]]><![CDATA[>", StringComparison.Ordinal))
                    .Append("]]></ac:plain-text-body></ac:structured-macro>");
                break;
            case "table":
                html.Append("<table><tbody>");
                foreach (var row in Adf.Children(block))
                {
                    html.Append("<tr>");
                    foreach (var cell in Adf.Children(row))
                    {
                        Wrap(html, cell!["type"]!.GetValue<string>() == "tableHeader" ? "th" : "td", Adf.Children(cell)[0]!);
                    }

                    html.Append("</tr>");
                }

                html.Append("</tbody></table>");
                break;
            default:
                throw new InvalidOperationException("Adf.FromMarkdown made a block Storage can't write: " + block["type"]);
        }
    }

    private static void Wrap(StringBuilder html, string tag, JsonNode paragraph)
    {
        html.Append('<').Append(tag).Append('>');
        Inline(html, paragraph);
        html.Append("</").Append(tag).Append('>');
    }

    private static void Inline(StringBuilder html, JsonNode block)
    {
        foreach (var node in Adf.Children(block))
        {
            var text = Escape(node!["text"]!.GetValue<string>());
            if (node["marks"]?[0] is { } mark)
            {
                text = mark["type"]!.GetValue<string>() switch
                {
                    "strong" => "<strong>" + text + "</strong>",
                    "em" => "<em>" + text + "</em>",
                    "code" => "<code>" + text + "</code>",
                    _ => "<a href=\"" + Escape(mark["attrs"]!["href"]!.GetValue<string>()).Replace("\"", "&quot;", StringComparison.Ordinal) + "\">" + text + "</a>",
                };
            }

            html.Append(text);
        }
    }

    // Quotes stay as they are in text, as Confluence stored them in the spike.
    private static string Escape(string text) => text
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);
}
