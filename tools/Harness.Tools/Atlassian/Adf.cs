using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Harness.Tools.Atlassian;

/// <summary>
/// Markdown ↔ Atlassian Document Format for the subset the Phase 3 spike round-tripped (framework-matrix,
/// "Atlassian Cloud"): ATX headings, paragraphs, bold, italic, code, links, one-level <c>-</c> and <c>1.</c>
/// lists, fenced code, pipe tables with a header row, and one-level quotes of paragraphs (Phase 4b spike). Nothing is dropped: Markdown outside the subset
/// becomes a code block holding the original lines, and an ADF block outside it a <c>json</c> code block.
/// </summary>
internal static partial class Adf
{
    private enum Line { Blank, Heading, Fence, Bullet, Ordered, Table, Quote, Plain, Other }

    // ── Markdown → ADF ───────────────────────────────────────────────────

    public static JsonObject FromMarkdown(string markdown)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        var blocks = new JsonArray();
        for (var i = 0; i < lines.Length;)
        {
            switch (Classify(lines[i]))
            {
                case Line.Blank:
                    i++;
                    break;
                case Line.Heading:
                    var heading = HeadingLine().Match(lines[i++]);
                    blocks.Add(Node("heading", Inline(heading.Groups[2].Value), new JsonObject { ["level"] = heading.Groups[1].Length }));
                    break;
                case Line.Fence when FenceEnd(lines, i) is var end and > 0:
                    var language = lines[i][3..].Trim();
                    blocks.Add(CodeBlock(string.Join('\n', lines[(i + 1)..end]), language.Length > 0 ? language : null));
                    i = end + 1;
                    break;
                case Line.Bullet:
                    blocks.Add(List("bulletList", Take(lines, ref i, Line.Bullet).Select(l => l[2..]), null));
                    break;
                case Line.Ordered:
                    var items = Take(lines, ref i, Line.Ordered);
                    var order = int.Parse(OrderedLine().Match(items[0]).Groups[1].Value, CultureInfo.InvariantCulture);
                    blocks.Add(List("orderedList", items.Select(l => OrderedLine().Match(l).Groups[2].Value), order));
                    break;
                case Line.Table:
                    var rows = Take(lines, ref i, Line.Table);
                    blocks.Add(Table(rows) ?? CodeBlock(string.Join('\n', rows), null));
                    break;
                case Line.Quote:
                    var quoted = Take(lines, ref i, Line.Quote);
                    blocks.Add(Quote(quoted) ?? CodeBlock(string.Join('\n', quoted), null));
                    break;
                case Line.Plain:
                    blocks.Add(Node("paragraph", Inline(string.Join(' ', Take(lines, ref i, Line.Plain)))));
                    break;
                default:
                    // Outside the subset (or an unclosed fence): keep the lines up to the next blank one, as they are.
                    var start = i;
                    while (i < lines.Length && Classify(lines[i]) != Line.Blank)
                    {
                        i++;
                    }

                    blocks.Add(CodeBlock(string.Join('\n', lines[start..i]), null));
                    break;
            }
        }

        return new JsonObject { ["version"] = 1, ["type"] = "doc", ["content"] = blocks };
    }

    private static Line Classify(string line) => line switch
    {
        _ when string.IsNullOrWhiteSpace(line) => Line.Blank,
        _ when HeadingLine().IsMatch(line) => Line.Heading,
        _ when line.StartsWith("```", StringComparison.Ordinal) => Line.Fence,
        _ when line.StartsWith("- ", StringComparison.Ordinal) => Line.Bullet,
        _ when OrderedLine().IsMatch(line) => Line.Ordered,
        _ when line.StartsWith('|') => Line.Table,
        _ when line.StartsWith('>') => Line.Quote,
        _ when char.IsWhiteSpace(line[0]) || line[0] == '<' || line.StartsWith("![", StringComparison.Ordinal)
            || line.StartsWith("* ", StringComparison.Ordinal) || line.StartsWith("+ ", StringComparison.Ordinal) => Line.Other,
        _ => Line.Plain,
    };

    private static List<string> Take(string[] lines, ref int i, Line kind)
    {
        var taken = new List<string>();
        while (i < lines.Length && Classify(lines[i]) == kind)
        {
            taken.Add(lines[i++]);
        }

        return taken;
    }

    private static int FenceEnd(string[] lines, int open)
    {
        for (var j = open + 1; j < lines.Length; j++)
        {
            if (lines[j].TrimEnd() == "```")
            {
                return j;
            }
        }

        return -1;
    }

    private static JsonObject List(string type, IEnumerable<string> items, int? order) =>
        Node(type, new JsonArray([.. items.Select(item => (JsonNode)Node("listItem", new JsonArray(Node("paragraph", Inline(item)))))]),
            order is null ? null : new JsonObject { ["order"] = order });

    private static JsonObject? Table(List<string> rows)
    {
        if (rows.Count < 2 || !SeparatorRow().IsMatch(rows[1]))
        {
            return null;
        }

        var cells = rows.Where((_, n) => n != 1).Select(Cells).ToList();
        if (cells.Any(c => c.Count != cells[0].Count))
        {
            return null;
        }

        return Node("table", new JsonArray([.. cells.Select((row, n) => (JsonNode)Node("tableRow", new JsonArray([..
            row.Select(cell => (JsonNode)Node(n == 0 ? "tableHeader" : "tableCell", new JsonArray(Node("paragraph", Inline(cell)))))])))]));
    }

    /// <summary>A one-level quote of paragraphs (a bare <c>&gt;</c> line separates them), or null when it holds anything else.</summary>
    private static JsonObject? Quote(List<string> quoted)
    {
        var inner = quoted.Select(l => l.Length > 1 && l[1] == ' ' ? l[2..] : l[1..]).ToList();
        if (inner.Any(l => Classify(l) is not (Line.Plain or Line.Blank)))
        {
            return null;
        }

        var paragraphs = new JsonArray();
        for (var i = 0; i < inner.Count;)
        {
            if (Classify(inner[i]) == Line.Blank)
            {
                i++;
                continue;
            }

            paragraphs.Add(Node("paragraph", Inline(string.Join(' ', Take([.. inner], ref i, Line.Plain)))));
        }

        return paragraphs.Count == 0 ? null : Node("blockquote", paragraphs);
    }

    // shortcut: an escaped \| inside a cell splits it; handle escapes if records start using them.
    private static List<string> Cells(string row) => [.. row.Trim().Trim('|').Split('|').Select(c => c.Trim())];

    private static JsonObject CodeBlock(string text, string? language) =>
        Node("codeBlock", text.Length == 0 ? [] : new JsonArray(Text(text, null)), language is null ? null : new JsonObject { ["language"] = language });

    private static JsonArray Inline(string text)
    {
        var nodes = new JsonArray();
        var at = 0;
        foreach (Match m in InlineSpan().Matches(text))
        {
            if (m.Index > at)
            {
                nodes.Add(Text(text[at..m.Index], null));
            }

            nodes.Add(
                m.Groups["code"].Success ? Text(m.Groups["code"].Value, Mark("code")) :
                m.Groups["strong"].Success ? Text(m.Groups["strong"].Value, Mark("strong")) :
                m.Groups["em"].Success ? Text(m.Groups["em"].Value, Mark("em")) :
                Text(m.Groups["label"].Value, Mark("link", new JsonObject { ["href"] = m.Groups["href"].Value })));
            at = m.Index + m.Length;
        }

        if (at < text.Length)
        {
            nodes.Add(Text(text[at..], null));
        }

        return nodes;
    }

    private static JsonObject Node(string type, JsonArray content, JsonObject? attrs = null)
    {
        var node = new JsonObject { ["type"] = type };
        if (attrs is not null)
        {
            node["attrs"] = attrs;
        }

        node["content"] = content;
        return node;
    }

    private static JsonObject Text(string text, JsonObject? mark)
    {
        var node = new JsonObject { ["type"] = "text", ["text"] = text };
        if (mark is not null)
        {
            node["marks"] = new JsonArray(mark);
        }

        return node;
    }

    private static JsonObject Mark(string type, JsonObject? attrs = null)
    {
        var mark = new JsonObject { ["type"] = type };
        if (attrs is not null)
        {
            mark["attrs"] = attrs;
        }

        return mark;
    }

    // ── ADF → Markdown ───────────────────────────────────────────────────

    public static string ToMarkdown(JsonNode doc) =>
        string.Join("\n\n", (doc["content"] as JsonArray ?? []).Select(b => Block(b) ?? Fence("json", b?.ToJsonString() ?? "null")));

    /// <summary>The Markdown of one block, or null when it is outside the subset.</summary>
    private static string? Block(JsonNode? node)
    {
        switch (Type(node))
        {
            case "heading" when HasOnlyAttrs(node, "level"):
                var level = node!["attrs"]?["level"] is JsonValue l && l.TryGetValue<int>(out var n) ? n : 0;
                var heading = Inline(node);
                return heading is null || level is < 1 or > 6 ? null : new string('#', level) + " " + heading;
            case "paragraph" when HasOnlyAttrs(node):
                return Inline(node);
            case "bulletList" when HasOnlyAttrs(node):
                return ListItems(node, _ => "- ");
            case "orderedList" when HasOnlyAttrs(node, "order"):
                var first = node!["attrs"]?["order"]?.GetValue<int>() ?? 1;
                return ListItems(node, n => (first + n).ToString(CultureInfo.InvariantCulture) + ". ");
            case "codeBlock" when HasOnlyAttrs(node, "language"):
                var parts = Children(node);
                return parts.All(p => Type(p) == "text" && p!["marks"] is null && p["text"] is JsonValue)
                    ? Fence(node!["attrs"]?["language"]?.GetValue<string>() ?? string.Empty, string.Concat(parts.Select(p => p!["text"]!.GetValue<string>())))
                    : null;
            case "table" when HasOnlyAttrs(node):
                return TableMarkdown(node!);
            case "blockquote" when HasOnlyAttrs(node):
                var paragraphs = Children(node).Select(p => Type(p) == "paragraph" && HasOnlyAttrs(p) ? Inline(p) : null).ToList();
                return paragraphs.Count == 0 || paragraphs.Any(p => string.IsNullOrEmpty(p)) ? null : string.Join("\n>\n", paragraphs.Select(p => "> " + p));
            default:
                return null;
        }
    }

    private static string? ListItems(JsonNode? list, Func<int, string> marker)
    {
        var lines = new List<string>();
        foreach (var item in Children(list))
        {
            if (Type(item) != "listItem" || !HasOnlyAttrs(item) || Children(item) is not [var paragraph] || Type(paragraph) != "paragraph"
                || !HasOnlyAttrs(paragraph) || Inline(paragraph) is not { } text)
            {
                return null;
            }

            lines.Add(marker(lines.Count) + text);
        }

        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    private static string? TableMarkdown(JsonNode table)
    {
        var rows = new List<List<string>>();
        foreach (var row in Children(table))
        {
            if (Type(row) != "tableRow" || !HasOnlyAttrs(row))
            {
                return null;
            }

            var cells = new List<string>();
            foreach (var cell in Children(row))
            {
                var text = Type(cell) == (rows.Count == 0 ? "tableHeader" : "tableCell") && HasOnlyAttrs(cell) ? Children(cell) switch
                {
                    [] => string.Empty,
                    [var p] when Type(p) == "paragraph" && HasOnlyAttrs(p) => Inline(p),
                    _ => null,
                } : null;
                if (text is null || text.Contains('|', StringComparison.Ordinal))
                {
                    return null;
                }

                cells.Add(text);
            }

            rows.Add(cells);
        }

        if (rows.Count == 0 || rows.Any(r => r.Count != rows[0].Count || r.Count == 0))
        {
            return null;
        }

        static string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |";
        return string.Join('\n', rows.Take(1).Select(Row).Append(Row(rows[0].Select(_ => "---"))).Concat(rows.Skip(1).Select(Row)));
    }

    /// <summary>The Markdown of a block's inline content, or null when a node or mark is outside the subset or a line would break.</summary>
    private static string? Inline(JsonNode? block)
    {
        var text = new StringBuilder();
        foreach (var node in Children(block))
        {
            if (Type(node) != "text" || node!["text"] is not JsonValue value || !value.TryGetValue<string>(out var part) || part.Contains('\n', StringComparison.Ordinal))
            {
                return null;
            }

            foreach (var mark in node["marks"] as JsonArray ?? [])
            {
                part = Type(mark) switch
                {
                    "strong" when HasOnlyAttrs(mark) => "**" + part + "**",
                    "em" when HasOnlyAttrs(mark) => "*" + part + "*",
                    "code" when HasOnlyAttrs(mark) => "`" + part + "`",
                    "link" when HasOnlyAttrs(mark, "href") && mark!["attrs"]?["href"] is JsonValue href => "[" + part + "](" + href.GetValue<string>() + ")",
                    _ => null,
                };
                if (part is null)
                {
                    return null;
                }
            }

            text.Append(part);
        }

        return text.ToString();
    }

    private static string Fence(string language, string text) => "```" + language + "\n" + text + "\n```";

    private static string? Type(JsonNode? node) => node is JsonObject o && o["type"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;

    internal static List<JsonNode?> Children(JsonNode? node) => [.. node?["content"] as JsonArray ?? []];

    /// <summary>True when the node's attrs are absent, empty (Jira adds <c>"attrs": {}</c>) or only the given keys.</summary>
    private static bool HasOnlyAttrs(JsonNode? node, params string[] allowed) =>
        node?["attrs"] is null || (node["attrs"] is JsonObject attrs && attrs.All(a => allowed.Contains(a.Key)));

    [GeneratedRegex(@"^(#{1,6}) +(\S.*)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^([0-9]{1,9})\. (.*)$")]
    private static partial Regex OrderedLine();

    [GeneratedRegex(@"^\|( *:?-+:? *\|)+ *$")]
    private static partial Regex SeparatorRow();

    [GeneratedRegex(@"`(?<code>[^`]+)`|\*\*(?<strong>.+?)\*\*|\*(?<em>[^*]+)\*|\[(?<label>[^\]]+)\]\((?<href>[^)\s]+)\)")]
    private static partial Regex InlineSpan();
}
