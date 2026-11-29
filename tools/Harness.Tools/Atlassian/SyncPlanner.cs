using System.Globalization;
using System.Text.Json.Nodes;

namespace Harness.Tools.Atlassian;

internal enum SyncActionKind { Nothing, Push, Pull, Conflict, Create, InJiraOnly, Import, DeletedInJira, Blocked }

/// <summary>
/// One line of a sync plan. <see cref="Id"/> is the record id (the new one for an import; null for an issue that is only
/// listed), <see cref="Key"/> the Jira key (null before a create). <see cref="Notes"/> holds a conflict's differences or
/// why the item is blocked.
/// </summary>
internal sealed record SyncAction(
    SyncActionKind Kind,
    string? Id,
    string? Key,
    SyncRecord? Record,
    JiraItem? Item,
    SyncFields? Local,
    SyncFields? Jira,
    IReadOnlyList<string> Notes);

/// <summary>
/// Decides what a sync run does, from both sides' hashes (docs: Phase 4b plan, S2). It reads and writes nothing:
/// a record changed when its fields' hash differs from <c>synced-hash</c>, Jira changed when the Jira fields' hash differs
/// from <c>jira-hash</c>. Deletions are only listed, and an issue with no record is imported only when asked.
/// </summary>
internal static class SyncPlanner
{
    /// <param name="requirementKeys">REQ id → Jira key, from the REQ records; used for a TC's links.</param>
    /// <param name="take">Record id → <c>local</c> or <c>jira</c>, to settle that record's conflict.</param>
    /// <param name="import">Keys of in-scope issues without a record to import as new records.</param>
    public static List<SyncAction> Plan(
        string kind,
        AtlassianSettings settings,
        IReadOnlyList<SyncRecord> records,
        IReadOnlyDictionary<string, JiraItem> items,
        IReadOnlySet<string> deleted,
        IReadOnlyDictionary<string, string> requirementKeys,
        IReadOnlyDictionary<string, string> take,
        IReadOnlySet<string> import)
    {
        var requirementIds = requirementKeys.ToDictionary(e => e.Value, e => e.Key, StringComparer.Ordinal);
        var actions = new List<SyncAction>();
        foreach (var record in records)
        {
            actions.Add(ForRecord(kind, settings, record, items, deleted, requirementKeys, requirementIds, take));
        }

        var linked = records.Select(r => r.Field("jira")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var next = records.Select(r => Number(r.Id)).DefaultIfEmpty(0).Max() + 1;
        var prefix = kind switch { "req" => "REQ", "bug" => "BUG", _ => "TC" };
        foreach (var item in items.Values.Where(i => !linked.Contains(i.Key)).OrderBy(i => i.Key.Length).ThenBy(i => i.Key, StringComparer.Ordinal))
        {
            if (!import.Contains(item.Key))
            {
                actions.Add(new(SyncActionKind.InJiraOnly, null, item.Key, null, item, null, null, []));
                continue;
            }

            var jira = FromJira(kind, settings, item, out var problem);
            problem ??= jira is null ? null : UnknownRequirement(jira, requirementIds);
            actions.Add(problem is null
                ? new(SyncActionKind.Import, prefix + "-" + (next++).ToString("D3", CultureInfo.InvariantCulture), item.Key, null, item, null, jira, [])
                : new(SyncActionKind.Blocked, null, item.Key, null, item, null, null, [problem]));
        }

        return actions;
    }

    /// <summary>The Jira side of an item as <see cref="SyncFields"/>, or null with the reason when a value has no mapping.</summary>
    public static SyncFields? FromJira(string kind, AtlassianSettings settings, JiraItem item, out string? problem)
    {
        problem = null;
        string? status = null;
        if (kind != "tc" && (status = settings.FromJira(kind, item.Status, item.Labels)) is null)
        {
            problem = $"Jira status \"{item.Status}\" isn't in atlassian.status.{kind}";
            return null;
        }

        string? priority = null;
        if (kind != "req" && (priority = item.Priority is null ? null : settings.FromPriority(kind, item.Priority)) is null)
        {
            problem = $"Jira priority \"{item.Priority}\" isn't in atlassian.{(kind == "tc" ? "priority" : "severity")}";
            return null;
        }

        var steps = new List<Step>();
        foreach (var (step, n) in item.Steps.Select((s, i) => (s, i + 1)))
        {
            if (step.Data.Length > 0)
            {
                problem = $"step {n} has data (\"{step.Data}\"), which the Steps table has no column for";
                return null;
            }

            if ((step.Action + step.Result).IndexOfAny(['|', '\n', '\r']) >= 0)
            {
                problem = $"step {n} holds a | or a line break, which the Steps table can't hold";
                return null;
            }

            steps.Add(new Step(step.Action, step.Result));
        }

        var body = Adf.ToMarkdown(item.Description ?? new JsonObject());
        return new SyncFields(item.Summary, status, priority, body, steps, [.. item.Links.Select(l => l.Key).Order(StringComparer.Ordinal)]);
    }

    private static SyncAction ForRecord(
        string kind,
        AtlassianSettings settings,
        SyncRecord record,
        IReadOnlyDictionary<string, JiraItem> items,
        IReadOnlySet<string> deleted,
        IReadOnlyDictionary<string, string> requirementKeys,
        IReadOnlyDictionary<string, string> requirementIds,
        IReadOnlyDictionary<string, string> take)
    {
        var key = record.Field("jira");
        SyncAction Blocked(string reason, JiraItem? item = null) => new(SyncActionKind.Blocked, record.Id, key, record, item, null, null, [reason]);

        SyncFields local;
        try
        {
            local = record.Fields(requirementKeys);

            // A value the maps can't send is reported here, before anything is written.
            if (kind != "tc")
            {
                settings.ToJira(kind, local.Status ?? string.Empty);
            }

            if (kind != "req")
            {
                settings.ToJiraPriority(kind, local.Priority ?? string.Empty);
            }
        }
        catch (AtlassianException ex)
        {
            return Blocked(ex.Message);
        }

        var unsynced = local.Links.FirstOrDefault(l => l.StartsWith('?'));
        if (key is null)
        {
            return unsynced is null
                ? new(SyncActionKind.Create, record.Id, null, record, null, local, null, [])
                : Blocked($"{unsynced[1..]} has no jira: key yet; sync req first");
        }

        if (deleted.Contains(key))
        {
            return new(SyncActionKind.DeletedInJira, record.Id, key, record, null, local, null, []);
        }

        if (!items.TryGetValue(key, out var item))
        {
            return Blocked($"{key} was not read from Jira");
        }

        var jira = FromJira(kind, settings, item, out var problem);
        if (jira is null)
        {
            return Blocked(problem!, item);
        }

        var localChanged = local.Hash() != record.Field("synced-hash");
        var jiraChanged = jira.Hash() != record.Field("jira-hash");
        var choice = (localChanged, jiraChanged) switch
        {
            (false, false) => SyncActionKind.Nothing,
            (true, false) => SyncActionKind.Push,
            (false, true) => SyncActionKind.Pull,
            _ when local.Hash() == jira.Hash() => SyncActionKind.Pull,
            _ => take.GetValueOrDefault(record.Id) switch
            {
                "local" => SyncActionKind.Push,
                "jira" => SyncActionKind.Pull,
                _ => SyncActionKind.Conflict,
            },
        };

        if (choice == SyncActionKind.Push && unsynced is not null)
        {
            return Blocked($"{unsynced[1..]} has no jira: key yet; sync req first", item);
        }

        if (choice == SyncActionKind.Pull && UnknownRequirement(jira, requirementIds) is { } unknown)
        {
            return Blocked(unknown, item);
        }

        return new(choice, record.Id, key, record, item, local, jira, choice == SyncActionKind.Conflict ? local.Differences(jira) : []);
    }

    private static string? UnknownRequirement(SyncFields jira, IReadOnlyDictionary<string, string> requirementIds) =>
        jira.Links.FirstOrDefault(k => !requirementIds.ContainsKey(k)) is { } key ? $"it covers {key}, which no REQ record has as jira:" : null;

    private static int Number(string id) =>
        int.TryParse(id[(id.LastIndexOf('-') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
