using System.Text.Json.Nodes;

namespace Harness.Tools.Atlassian;

/// <summary>What happened to one applied action; <see cref="Error"/> is null when it worked.</summary>
internal sealed record SyncResult(SyncAction Action, string? Error);

/// <summary>
/// Carries out the create, push, pull and import actions of a plan, in order, and writes each record's markers
/// after it. The first error stops the run; what was done before it stays done, so a rerun goes on from there.
/// Every call is one the Phase 3 and 4b spikes verified (framework-matrix, "Atlassian Cloud").
/// </summary>
/// <param name="root">The project root, where imported records are written under docs/qa/.</param>
internal sealed class SyncApplier(AtlassianClient client, AtlassianSettings settings, string root)
{
    private const string CreateTest = "mutation($fields: JSON!, $steps: [CreateStepInput]) { createTest(testType: {name: \"Manual\"}, steps: $steps, jira: {fields: $fields}) { test { issueId jira(fields: [\"key\"]) } warnings } }";
    private const string RemoveSteps = "mutation($issueId: String!) { removeAllTestSteps(issueId: $issueId) }";
    private const string AddStep = "mutation($issueId: String!, $step: CreateStepInput!) { addTestStep(issueId: $issueId, step: $step) { id } }";

    private readonly JiraReader reader = new(client, settings);

    /// <param name="requirementKeys">REQ id → Jira key, from the REQ records.</param>
    public async Task<List<SyncResult>> ApplyAsync(string kind, IReadOnlyList<SyncAction> actions, IReadOnlyDictionary<string, string> requirementKeys)
    {
        var requirementIds = requirementKeys.ToDictionary(e => e.Value, e => e.Key, StringComparer.Ordinal);
        var results = new List<SyncResult>();
        foreach (var action in actions.Where(a => a.Kind is SyncActionKind.Create or SyncActionKind.Push or SyncActionKind.Pull or SyncActionKind.Import))
        {
            try
            {
                switch (action.Kind)
                {
                    case SyncActionKind.Create:
                        await CreateAsync(kind, action.Record!, action.Local!, requirementKeys).ConfigureAwait(false);
                        break;
                    case SyncActionKind.Push:
                        await PushAsync(kind, action.Record!, action.Local!, action.Item!, requirementKeys).ConfigureAwait(false);
                        break;
                    case SyncActionKind.Pull:
                        Write(action.Record!, action.Jira!, requirementKeys, requirementIds);
                        break;
                    default:
                        var path = Path.Combine(root, "docs", "qa", Folder(kind), action.Id + ".md");
                        Write(SyncRecord.New(kind, action.Id!, path, action.Key!), action.Jira!, requirementKeys, requirementIds);
                        break;
                }

                results.Add(new(action, null));
            }
            catch (AtlassianException ex)
            {
                // A push writes in several calls, so a failure can leave Jira half-updated, which the next plan reads as a conflict.
                results.Add(new(action, action.Kind == SyncActionKind.Push
                    ? $"{ex.Message}; if the next dry run shows {action.Id} as a conflict, rerun with --take {action.Id}=local to finish the push."
                    : ex.Message));
                break;
            }
        }

        return results;
    }

    private JsonObject WithLabels(JsonObject fields, string[] statusLabels)
    {
        string[] labels = [.. settings.Labels, .. statusLabels];
        if (labels.Length > 0)
        {
            fields["labels"] = new JsonArray([.. labels.Select(l => (JsonNode)l)]);
        }

        return fields;
    }

    private async Task CreateAsync(string kind, SyncRecord record, SyncFields local, IReadOnlyDictionary<string, string> requirementKeys)
    {
        string key;
        if (kind == "tc")
        {
            var data = await client.XrayGraphQlAsync(CreateTest, new JsonObject
            {
                ["fields"] = WithLabels(new JsonObject { ["summary"] = local.Title, ["project"] = new JsonObject { ["key"] = settings.JiraProject } }, []),
                ["steps"] = Steps(local.Steps),
            }).ConfigureAwait(false);
            key = data["createTest"]?["test"]?["jira"]?["key"]?.GetValue<string>() ?? throw new AtlassianException("createTest returned no key.");
        }
        else
        {
            var fields = Fields(kind, local);
            fields["project"] = new JsonObject { ["key"] = settings.JiraProject };
            fields["issuetype"] = new JsonObject { ["name"] = settings.IssueTypes[kind] };
            WithLabels(fields, settings.ToJira(kind, local.Status!).Label is { } label ? [label] : []);

            var (_, created) = await client.SiteAsync(HttpMethod.Post, "/rest/api/3/issue", new JsonObject { ["fields"] = fields }).ConfigureAwait(false);
            key = created?["key"]?.GetValue<string>() ?? throw new AtlassianException("POST /rest/api/3/issue returned no key.");
        }

        // Saved at once: if a later call fails, the next run finds the issue instead of creating a second one.
        record.Set("jira", key);
        record.Save();

        if (kind == "tc")
        {
            await client.SiteAsync(HttpMethod.Put, Issue(key), new JsonObject { ["fields"] = Fields(kind, local, summary: false) }).ConfigureAwait(false);
            await LinkAsync(key, local.Links, []).ConfigureAwait(false);
        }
        else
        {
            var current = await reader.ReadOneAsync(kind, key).ConfigureAwait(false);
            await TransitionAsync(key, current.Status, settings.ToJira(kind, local.Status!).Status).ConfigureAwait(false);
        }

        await MarkAsync(kind, record, key, requirementKeys).ConfigureAwait(false);
    }

    private async Task PushAsync(string kind, SyncRecord record, SyncFields local, JiraItem item, IReadOnlyDictionary<string, string> requirementKeys)
    {
        await client.SiteAsync(HttpMethod.Put, Issue(item.Key), new JsonObject { ["fields"] = Fields(kind, local) }).ConfigureAwait(false);
        if (kind == "tc")
        {
            if (!local.Steps.SequenceEqual(item.Steps.Select(s => new Step(s.Action, s.Result))) || item.Steps.Any(s => s.Data.Length > 0))
            {
                await client.XrayGraphQlAsync(RemoveSteps, new JsonObject { ["issueId"] = item.Id }).ConfigureAwait(false);
                foreach (var step in Steps(local.Steps))
                {
                    await client.XrayGraphQlAsync(AddStep, new JsonObject { ["issueId"] = item.Id, ["step"] = step!.DeepClone() }).ConfigureAwait(false);
                }
            }

            await LinkAsync(item.Key, local.Links, item.Links).ConfigureAwait(false);
        }
        else
        {
            var target = settings.ToJira(kind, local.Status!);
            var labels = new JsonArray();
            foreach (var label in settings.StatusLabels(kind))
            {
                if (label == target.Label && !item.Labels.Contains(label))
                {
                    labels.Add(new JsonObject { ["add"] = label });
                }
                else if (label != target.Label && item.Labels.Contains(label))
                {
                    labels.Add(new JsonObject { ["remove"] = label });
                }
            }

            if (labels.Count > 0)
            {
                await client.SiteAsync(HttpMethod.Put, Issue(item.Key), new JsonObject { ["update"] = new JsonObject { ["labels"] = labels } }).ConfigureAwait(false);
            }

            await TransitionAsync(item.Key, item.Status, target.Status).ConfigureAwait(false);
        }

        await MarkAsync(kind, record, item.Key, requirementKeys).ConfigureAwait(false);
    }

    /// <summary>Adds the <c>Test</c> links the record has and Jira lacks, then deletes the ones Jira has and the record lacks.</summary>
    private async Task LinkAsync(string testKey, IReadOnlyList<string> wanted, IReadOnlyList<JiraLink> existing)
    {
        foreach (var key in wanted.Where(k => existing.All(l => l.Key != k)))
        {
            await client.SiteAsync(HttpMethod.Post, "/rest/api/3/issueLink", new JsonObject
            {
                ["type"] = new JsonObject { ["name"] = "Test" },
                ["inwardIssue"] = new JsonObject { ["key"] = testKey },
                ["outwardIssue"] = new JsonObject { ["key"] = key },
            }).ConfigureAwait(false);
        }

        foreach (var link in existing.Where(l => !wanted.Contains(l.Key)))
        {
            await client.SiteAsync(HttpMethod.Delete, "/rest/api/3/issueLink/" + Uri.EscapeDataString(link.Id)).ConfigureAwait(false);
        }
    }

    private async Task TransitionAsync(string key, string current, string target)
    {
        if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var (_, body) = await client.SiteAsync(HttpMethod.Get, Issue(key) + "/transitions").ConfigureAwait(false);
        var id = (body?["transitions"] as JsonArray ?? []).OfType<JsonNode>()
            .FirstOrDefault(t => string.Equals(t["to"]?["name"]?.GetValue<string>(), target, StringComparison.OrdinalIgnoreCase))?["id"]?.GetValue<string>()
            ?? throw new AtlassianException($"{key} has no transition to \"{target}\" from \"{current}\".");
        await client.SiteAsync(HttpMethod.Post, Issue(key) + "/transitions", new JsonObject { ["transition"] = new JsonObject { ["id"] = id } }).ConfigureAwait(false);
    }

    /// <summary>Reads the item back and writes the record's <c>jira</c>, <c>synced-hash</c> and <c>jira-hash</c>.</summary>
    private async Task MarkAsync(string kind, SyncRecord record, string key, IReadOnlyDictionary<string, string> requirementKeys)
    {
        var item = await reader.ReadOneAsync(kind, key).ConfigureAwait(false);
        var jira = SyncPlanner.FromJira(kind, settings, item, out var problem)
            ?? throw new AtlassianException($"{record.Id}: {key} was written, but reading it back failed: {problem}");
        record.Set("jira", key);
        record.Set("synced-hash", record.Fields(requirementKeys).Hash());
        record.Set("jira-hash", jira.Hash());
        record.Save();
    }

    private static void Write(SyncRecord record, SyncFields jira, IReadOnlyDictionary<string, string> requirementKeys, IReadOnlyDictionary<string, string> requirementIds)
    {
        record.Apply(jira, requirementIds);
        record.Save();
        var saved = SyncRecord.Read(record.Kind, record.Path);
        saved.Set("synced-hash", saved.Fields(requirementKeys).Hash());
        saved.Set("jira-hash", jira.Hash());
        saved.Save();
    }

    private JsonObject Fields(string kind, SyncFields local, bool summary = true)
    {
        var fields = new JsonObject();
        if (summary)
        {
            fields["summary"] = local.Title;
        }

        fields["description"] = Adf.FromMarkdown(local.Body);
        if (kind != "req")
        {
            fields["priority"] = new JsonObject { ["name"] = settings.ToJiraPriority(kind, local.Priority ?? string.Empty) };
        }

        return fields;
    }

    private static JsonArray Steps(IReadOnlyList<Step> steps) =>
        [.. steps.Select(s => (JsonNode)new JsonObject { ["action"] = s.Action, ["data"] = string.Empty, ["result"] = s.Result })];

    private static string Issue(string key) => "/rest/api/3/issue/" + Uri.EscapeDataString(key);

    private static string Folder(string kind) => kind switch { "req" => "requirements", "bug" => "bug-reports", _ => "test-cases" };
}
