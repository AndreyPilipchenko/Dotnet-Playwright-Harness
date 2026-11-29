using System.Text.Json.Nodes;

namespace Harness.Tools.Atlassian;

/// <summary>An Xray manual step as Xray stores it.</summary>
internal sealed record XrayStep(string Action, string Data, string Result);

/// <summary>A <c>Test</c> link from a Test to the issue it covers, with the link id (to delete it).</summary>
internal sealed record JiraLink(string Id, string Key);

/// <summary>A Jira issue as the sync reads it. <see cref="Steps"/> and <see cref="Links"/> are read for TC only.</summary>
internal sealed record JiraItem(
    string Key,
    string Id,
    string Summary,
    string Status,
    IReadOnlyList<string> Labels,
    string? Priority,
    JsonNode? Description,
    IReadOnlyList<XrayStep> Steps,
    IReadOnlyList<JiraLink> Links);

/// <summary>Reads the issues of one record kind: a paged JQL search, a GET for record keys it missed, and Xray steps for TC.</summary>
internal sealed class JiraReader(AtlassianClient client, AtlassianSettings settings)
{
    private const int XrayChunk = 100;
    private static readonly string[] Fields = ["summary", "status", "labels", "priority", "description", "issuelinks"];

    /// <param name="recordKeys">The <c>jira:</c> keys of the records; one the search didn't return is fetched, and a 404 is deleted.</param>
    public async Task<(Dictionary<string, JiraItem> Items, HashSet<string> Deleted)> ReadAsync(string kind, IEnumerable<string> recordKeys)
    {
        var jql = $"project = {Quote(settings.JiraProject)} AND issuetype = {Quote(settings.IssueTypes[kind])}" + (settings.Jql is null ? "" : $" AND ({settings.Jql})");
        var issues = new List<JsonNode>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["jql"] = jql, ["fields"] = new JsonArray([.. Fields.Select(f => (JsonNode)f)]), ["maxResults"] = 100 };
            if (token is not null)
            {
                request["nextPageToken"] = token;
            }

            var (_, page) = await client.SiteAsync(HttpMethod.Post, "/rest/api/3/search/jql", request).ConfigureAwait(false);
            issues.AddRange((page?["issues"] as JsonArray ?? []).OfType<JsonNode>());
            token = page?["isLast"]?.GetValue<bool>() == false ? page["nextPageToken"]?.GetValue<string>() : null;
        }
        while (token is not null);

        var deleted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in recordKeys.Where(k => !issues.Any(i => Key(i) == k)).Distinct().ToList())
        {
            try
            {
                issues.Add(await GetAsync(key).ConfigureAwait(false));
            }
            catch (AtlassianException ex) when (ex.Status == 404)
            {
                deleted.Add(key);
            }
        }

        var steps = kind == "tc" ? await StepsAsync(issues.Select(Key)).ConfigureAwait(false) : [];
        var items = new Dictionary<string, JiraItem>(StringComparer.Ordinal);
        foreach (var issue in issues)
        {
            items[Key(issue)] = Item(kind, issue, steps);
        }

        return (items, deleted);
    }

    /// <summary>One issue, as read back after a write.</summary>
    public async Task<JiraItem> ReadOneAsync(string kind, string key)
    {
        var issue = await GetAsync(key).ConfigureAwait(false);
        return Item(kind, issue, kind == "tc" ? await StepsAsync([key]).ConfigureAwait(false) : []);
    }

    private async Task<JsonNode> GetAsync(string key) =>
        (await client.SiteAsync(HttpMethod.Get, $"/rest/api/3/issue/{Uri.EscapeDataString(key)}?fields={string.Join(',', Fields)}").ConfigureAwait(false)).Body
        ?? throw new AtlassianException($"GET /rest/api/3/issue/{key} returned no body.");

    private async Task<Dictionary<string, List<XrayStep>>> StepsAsync(IEnumerable<string> keys)
    {
        const string query = "query($jql: String, $limit: Int!) { getTests(jql: $jql, limit: $limit) { results { jira(fields: [\"key\"]) steps { action data result } } } }";
        var steps = new Dictionary<string, List<XrayStep>>(StringComparer.Ordinal);
        foreach (var chunk in keys.Chunk(XrayChunk))
        {
            var data = await client.XrayGraphQlAsync(query, new JsonObject { ["jql"] = $"key in ({string.Join(',', chunk)})", ["limit"] = XrayChunk }).ConfigureAwait(false);
            foreach (var test in (data["getTests"]?["results"] as JsonArray ?? []).OfType<JsonNode>())
            {
                steps[test["jira"]?["key"]?.GetValue<string>() ?? string.Empty] = [.. (test["steps"] as JsonArray ?? []).OfType<JsonNode>()
                    .Select(s => new XrayStep(Text(s["action"]), Text(s["data"]), Text(s["result"])))];
            }
        }

        return steps;
    }

    private static JiraItem Item(string kind, JsonNode issue, Dictionary<string, List<XrayStep>> steps)
    {
        var fields = issue["fields"];
        var key = Key(issue);
        var links = kind != "tc" ? [] : (fields?["issuelinks"] as JsonArray ?? []).OfType<JsonNode>()
            .Where(l => l["type"]?["name"]?.GetValue<string>() == "Test" && l["outwardIssue"] is not null)
            .Select(l => new JiraLink(Text(l["id"]), Text(l["outwardIssue"]!["key"])))
            .ToList();
        return new JiraItem(
            key,
            Text(issue["id"]),
            Text(fields?["summary"]),
            Text(fields?["status"]?["name"]),
            [.. (fields?["labels"] as JsonArray ?? []).Select(Text)],
            fields?["priority"]?["name"]?.GetValue<string>(),
            fields?["description"],
            steps.GetValueOrDefault(key) ?? [],
            links);
    }

    private static string Key(JsonNode issue) => Text(issue["key"]);

    private static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty;

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}
