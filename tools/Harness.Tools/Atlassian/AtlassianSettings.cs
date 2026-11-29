using System.Text.Json;
using System.Text.Json.Nodes;
using Harness.Tools.Traceability;

namespace Harness.Tools.Atlassian;

/// <summary>A Jira status, and the label that tells apart two record values that share it.</summary>
internal sealed record JiraStatus(string Status, string? Label);

/// <summary>
/// The <c>atlassian</c> section of <c>.harness/project.json</c>: the Jira project and issue types, and how the
/// QA record vocabularies (<see cref="RecordKind"/>) map to Jira statuses, priorities and severities.
/// </summary>
internal sealed class AtlassianSettings
{
    /// <summary>The record kinds that carry a status, keyed as in <c>atlassian.status</c>.</summary>
    private static readonly Dictionary<string, string[]> StatusVocabularies = new(StringComparer.Ordinal)
    {
        ["req"] = RecordKind.Requirement.Fields["status"]!,
        ["bug"] = RecordKind.BugReport.Fields["status"]!,
    };

    private readonly Dictionary<string, Dictionary<string, JiraStatus>> statuses;

    private AtlassianSettings(JsonObject section)
    {
        var jira = Object(section, "jira", "atlassian");
        JiraProject = Text(jira, "project", "atlassian.jira");
        Jql = jira.ContainsKey("jql") ? Text(jira, "jql", "atlassian.jira") : null;
        IssueTypes = Map(Object(jira, "issueTypes", "atlassian.jira"), "atlassian.jira.issueTypes", ["req", "bug", "tc"]);
        Labels = jira["labels"] switch
        {
            null => [],
            JsonArray a when a.All(l => l is JsonValue v && v.TryGetValue<string>(out var t) && t.Length > 0 && !t.Any(char.IsWhiteSpace)) => [.. a.Select(l => l!.GetValue<string>())],
            _ => throw new AtlassianException("atlassian.jira.labels must be a list of labels without spaces"),
        };

        var status = Object(section, "status", "atlassian");
        statuses = StatusVocabularies.ToDictionary(
            k => k.Key,
            k => StatusMap(Object(status, k.Key, "atlassian.status"), "atlassian.status." + k.Key, k.Value),
            StringComparer.Ordinal);

        Priority = Reversible(Map(Object(section, "priority", "atlassian"), "atlassian.priority", RecordKind.TestCase.Fields["priority"]!), "atlassian.priority");
        Severity = Reversible(Map(Object(section, "severity", "atlassian"), "atlassian.severity", RecordKind.BugReport.Fields["severity"]!), "atlassian.severity");

        var confluence = Object(section, "confluence", "atlassian");
        ConfluenceSpace = Text(confluence, "space", "atlassian.confluence");
        ConfluenceParentPage = Text(confluence, "parentPage", "atlassian.confluence");
    }

    public string JiraProject { get; }

    /// <summary>Optional JQL that narrows which issues are in scope; null when not set.</summary>
    public string? Jql { get; }

    /// <summary>Jira issue type per record kind: <c>req</c>, <c>bug</c>, <c>tc</c>.</summary>
    public IReadOnlyDictionary<string, string> IssueTypes { get; }

    /// <summary>The labels every issue a sync creates gets, so the team's filters find it (<c>atlassian.jira.labels</c>).</summary>
    public IReadOnlyList<string> Labels { get; }

    /// <summary>Jira priority per TC priority.</summary>
    public IReadOnlyDictionary<string, string> Priority { get; }

    /// <summary>Jira priority per BUG severity.</summary>
    public IReadOnlyDictionary<string, string> Severity { get; }

    public string ConfluenceSpace { get; }

    public string ConfluenceParentPage { get; }

    public static AtlassianSettings Load(string root)
    {
        var path = Path.Combine(root, ".harness", "project.json");
        JsonNode? project;
        try
        {
            project = JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            throw new AtlassianException(".harness/project.json can't be read: " + ex.Message);
        }

        return Parse(project?["atlassian"] ?? throw new AtlassianException(".harness/project.json has no \"atlassian\" section."));
    }

    public static AtlassianSettings Parse(JsonNode section) =>
        new(section as JsonObject ?? throw new AtlassianException("atlassian must be an object."));

    /// <param name="kind"><c>req</c> or <c>bug</c>.</param>
    public JiraStatus ToJira(string kind, string value) =>
        statuses[kind].TryGetValue(value, out var status) ? status : throw new AtlassianException($"status \"{value}\" isn't in atlassian.status.{kind}");

    /// <summary>The Jira priority for a TC priority (<c>tc</c>) or a BUG severity (<c>bug</c>).</summary>
    public string ToJiraPriority(string kind, string value)
    {
        var (map, name) = kind == "tc" ? (Priority, "priority") : (Severity, "severity");
        return map.TryGetValue(value, out var priority) ? priority : throw new AtlassianException($"{name} \"{value}\" isn't in atlassian.{name}");
    }

    /// <summary>The record value for a Jira status, or null when none maps to it. An entry whose label the issue has wins over one without a label.</summary>
    public string? FromJira(string kind, string status, IReadOnlyCollection<string> labels)
    {
        var matches = statuses[kind].Where(e => string.Equals(e.Value.Status, status, StringComparison.OrdinalIgnoreCase)).ToList();
        var labelled = matches.Where(e => e.Value.Label is not null && labels.Contains(e.Value.Label)).ToList();
        if (labelled.Count > 1)
        {
            throw new AtlassianException($"The issue has the labels of both \"{labelled[0].Key}\" and \"{labelled[1].Key}\" (atlassian.status.{kind}).");
        }

        return labelled.Count == 1 ? labelled[0].Key : matches.FirstOrDefault(e => e.Value.Label is null).Key;
    }

    /// <summary>The Jira statuses the status map of a kind names, each once, in the vocabulary's order.</summary>
    public IReadOnlyList<string> JiraStatuses(string kind) =>
        [.. statuses[kind].Values.Select(s => s.Status).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The labels the status map of a kind uses (such as <c>wont-fix</c>), which a push adds or removes.</summary>
    public IReadOnlyList<string> StatusLabels(string kind) =>
        [.. statuses[kind].Values.Select(s => s.Label).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>The TC priority (<c>tc</c>) or BUG severity (<c>bug</c>) for a Jira priority, or null when none maps to it.</summary>
    public string? FromPriority(string kind, string jiraPriority)
    {
        var map = kind switch { "tc" => Priority, "bug" => Severity, _ => null };
        return map?.FirstOrDefault(e => string.Equals(e.Value, jiraPriority, StringComparison.OrdinalIgnoreCase)).Key;
    }

    private static Dictionary<string, string> Reversible(Dictionary<string, string> map, string where)
    {
        foreach (var (a, b) in map.SelectMany((x, i) => map.Skip(i + 1).Select(y => (x, y))))
        {
            if (string.Equals(a.Value, b.Value, StringComparison.OrdinalIgnoreCase))
            {
                throw new AtlassianException($"{where} maps \"{a.Key}\" and \"{b.Key}\" to the same Jira priority ({a.Value})");
            }
        }

        return map;
    }

    private static Dictionary<string, JiraStatus> StatusMap(JsonObject map, string where, string[] vocabulary)
    {
        var result = new Dictionary<string, JiraStatus>(StringComparer.Ordinal);
        foreach (var value in Values(map, where, vocabulary))
        {
            var entry = map[value];
            result[value] = entry switch
            {
                JsonValue => new JiraStatus(Text(map, value, where), null),
                JsonObject o when o["status"] is JsonValue => new JiraStatus(Text(o, "status", where + "." + value), o["label"] is null ? null : Text(o, "label", where + "." + value)),
                _ => throw new AtlassianException($"{where}.{value} must be a status name or {{ \"status\": ..., \"label\": ... }}"),
            };
        }

        foreach (var (a, b) in result.SelectMany((x, i) => result.Skip(i + 1).Select(y => (x, y))))
        {
            if (string.Equals(a.Value.Status, b.Value.Status, StringComparison.OrdinalIgnoreCase) && a.Value.Label == b.Value.Label)
            {
                throw new AtlassianException($"{where} maps \"{a.Key}\" and \"{b.Key}\" to the same Jira status ({a.Value.Status}) with no label to tell them apart");
            }
        }

        return result;
    }

    private static Dictionary<string, string> Map(JsonObject map, string where, string[] vocabulary) =>
        Values(map, where, vocabulary).ToDictionary(v => v, v => Text(map, v, where), StringComparer.Ordinal);

    /// <summary>The vocabulary, after checking that the map has every value of it and nothing else.</summary>
    private static string[] Values(JsonObject map, string where, string[] vocabulary)
    {
        var unknown = map.Select(e => e.Key).FirstOrDefault(k => !vocabulary.Contains(k));
        if (unknown is not null)
        {
            throw new AtlassianException($"{where} has \"{unknown}\", which is not one of: {string.Join(", ", vocabulary)}");
        }

        var missing = vocabulary.FirstOrDefault(v => !map.ContainsKey(v));
        return missing is null ? vocabulary : throw new AtlassianException($"{where} is missing \"{missing}\"");
    }

    private static JsonObject Object(JsonObject parent, string name, string where) =>
        parent[name] as JsonObject ?? throw new AtlassianException(parent.ContainsKey(name)
            ? $"{where}.{name} must be an object"
            : $"{where} is missing \"{name}\"");

    private static string Text(JsonObject parent, string name, string where) =>
        parent[name] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0
            ? text
            : throw new AtlassianException(parent.ContainsKey(name)
                ? $"{where}.{name} must be a non-empty string"
                : $"{where} is missing \"{name}\"");
}
