namespace Harness.Tools.Atlassian;

/// <summary>
/// A QA record file as the sync sees it. Writing changes only the lines it owns (the synced fields and the tool's
/// <c>jira</c>, <c>synced-hash</c> and <c>jira-hash</c>) and the body; every other front-matter line keeps its place.
/// </summary>
internal sealed class SyncRecord
{
    private const string StepsHeading = "## Steps";
    private const string StepsHeader = "| # | Action | Expected result |\n|---|---|---|";

    private readonly List<string> frontMatter;
    private string body;

    /// <summary>For a TC: the heading that followed <c>## Steps</c>, so a pull can put the steps back there.</summary>
    private readonly string? afterSteps;

    private SyncRecord(string kind, string path, List<string> frontMatter, string body)
    {
        Kind = kind;
        Path = path;
        this.frontMatter = frontMatter;
        this.body = body;
        Id = Field("id") ?? System.IO.Path.GetFileNameWithoutExtension(path);
        var lines = body.Split('\n');
        var (start, end) = StepsSection(lines);
        afterSteps = start >= 0 && end < lines.Length ? lines[end] : null;
    }

    /// <summary><c>req</c>, <c>bug</c> or <c>tc</c>.</summary>
    public string Kind { get; }

    public string Id { get; }

    public string Path { get; }

    public static SyncRecord Read(string kind, string path)
    {
        var lines = File.ReadAllText(path).ReplaceLineEndings("\n").Split('\n');
        var end = lines.Length > 0 && lines[0].Trim() == "---" ? Array.FindIndex(lines, 1, l => l.Trim() == "---") : -1;
        if (end < 0)
        {
            throw new AtlassianException($"{System.IO.Path.GetFileName(path)} has no front matter between --- lines.");
        }

        return new SyncRecord(kind, path, [.. lines[1..end]], SyncFields.Normalize(string.Join('\n', lines[(end + 1)..])));
    }

    /// <summary>A record for a Jira issue being imported; <see cref="Apply"/> fills it.</summary>
    public static SyncRecord New(string kind, string id, string path, string jiraKey)
    {
        List<string> lines = kind switch
        {
            "req" => ["id: " + id, "title:", "source: Jira " + jiraKey, "status:"],
            "bug" => ["id: " + id, "title:", "status:", "severity:", "cases:", "issue:"],
            _ => ["id: " + id, "title:", "requirements:", "priority:", "automation: planned"],
        };
        lines.Add("jira: " + jiraKey);
        return new SyncRecord(kind, path, lines, string.Empty);
    }

    /// <summary>A front-matter value; null when the field is absent or empty.</summary>
    public string? Field(string name)
    {
        var line = frontMatter.FindIndex(l => Key(l) == name);
        var value = line < 0 ? string.Empty : frontMatter[line][(frontMatter[line].IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>Sets a front-matter value in place, or adds the field at the end of the front matter.</summary>
    public void Set(string name, string value)
    {
        var text = value.Length == 0 ? name + ":" : name + ": " + value;
        var line = frontMatter.FindIndex(l => Key(l) == name);
        if (line < 0)
        {
            frontMatter.Add(text);
        }
        else
        {
            frontMatter[line] = text;
        }
    }

    /// <param name="requirementKeys">REQ id → Jira key; a requirement without one becomes <c>?REQ-…</c>.</param>
    public SyncFields Fields(IReadOnlyDictionary<string, string> requirementKeys)
    {
        var title = Field("title") ?? string.Empty;
        return Kind switch
        {
            "req" => new SyncFields(title, Field("status"), null, body, [], []),
            "bug" => new SyncFields(title, Field("status"), Field("severity"), body, [], []),
            _ => TestCaseFields(title, requirementKeys),
        };
    }

    /// <param name="requirementIds">Jira key → REQ id, for a TC's links. Every link must have one.</param>
    public void Apply(SyncFields fields, IReadOnlyDictionary<string, string> requirementIds)
    {
        Set("title", fields.Title);
        switch (Kind)
        {
            case "req":
                Set("status", fields.Status ?? string.Empty);
                body = SyncFields.Normalize(fields.Body);
                break;
            case "bug":
                Set("status", fields.Status ?? string.Empty);
                Set("severity", fields.Priority ?? string.Empty);
                body = SyncFields.Normalize(fields.Body);
                break;
            default:
                Set("priority", fields.Priority ?? string.Empty);
                Set("requirements", string.Join(", ", fields.Links.Select(k => requirementIds.TryGetValue(k, out var id)
                    ? id
                    : throw new AtlassianException($"{Id}: no REQ record has jira: {k}."))));
                body = WithSteps(SyncFields.Normalize(fields.Body), fields.Steps);
                break;
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, "---\n" + string.Join('\n', frontMatter) + "\n---\n" + (body.Length == 0 ? string.Empty : "\n" + body + "\n"));
    }

    private SyncFields TestCaseFields(string title, IReadOnlyDictionary<string, string> requirementKeys)
    {
        var lines = body.Split('\n');
        var (start, end) = StepsSection(lines);
        var steps = new List<Step>();
        var rest = body;
        if (start >= 0)
        {
            foreach (var row in lines[(start + 1)..end].Where(l => l.TrimStart().StartsWith('|')).Skip(2))
            {
                var cells = row.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                steps.Add(cells.Length == 3
                    ? new Step(cells[1], cells[2])
                    : throw new AtlassianException($"{Id}: a row of the Steps table must have 3 cells (#, Action, Expected result): {row.Trim()}"));
            }

            rest = SyncFields.Normalize(string.Join('\n', lines[..start].Concat(lines[end..])));
        }

        var links = (Field("requirements") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => requirementKeys.TryGetValue(id, out var key) ? key : "?" + id)
            .Order(StringComparer.Ordinal)
            .ToList();
        return new SyncFields(title, null, Field("priority"), rest, steps, links);
    }

    private string WithSteps(string description, IReadOnlyList<Step> steps)
    {
        var section = StepsHeading + "\n\n" + StepsHeader + string.Concat(steps.Select((s, i) => $"\n| {i + 1} | {s.Action} | {s.Result} |"));
        var lines = description.Length == 0 ? [] : description.Split('\n').ToList();
        var at = afterSteps is null ? -1 : lines.IndexOf(afterSteps);
        if (at < 0)
        {
            return description.Length == 0 ? section : description + "\n\n" + section;
        }

        lines.Insert(at, section + "\n");
        return string.Join('\n', lines);
    }

    /// <summary>The <c>## Steps</c> line and the line that ends its section (the next <c>## </c> heading, or the end); Start is -1 when there is none.</summary>
    private static (int Start, int End) StepsSection(string[] lines)
    {
        var start = Array.FindIndex(lines, l => l.Trim() == StepsHeading);
        var end = start < 0 ? -1 : Array.FindIndex(lines, start + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
        return (start, start >= 0 && end < 0 ? lines.Length : end);
    }

    private static string Key(string line)
    {
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? line[..colon].Trim() : string.Empty;
    }
}
