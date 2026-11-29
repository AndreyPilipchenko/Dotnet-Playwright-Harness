using Harness.Tools.Reports;

namespace Harness.Tools.Atlassian;

/// <summary>
/// Two-way sync of one QA record kind with Jira (and Xray for TC): prints the plan, and writes it only with
/// <c>--apply</c>. The pre-shell hook asks before an <c>--apply</c> run (rule <c>atlassian-write</c>).
/// </summary>
internal static class AtlassianSyncCommand
{
    public const string Usage = """
          atlassian-sync       Sync QA records with Jira: REQ↔Story, BUG↔Bug, TC↔Xray Test. Prints the plan;
                               writes only with --apply. Exit 1 when a conflict, a block or an error is left,
                               2 when Jira could not be read:
                                 --kind <req|bug|tc>               (required; sync req before tc)
                                 --root <dir>                      (default: current directory)
                                 --apply                           (write the plan)
                                 --take <ID>=local|jira            (settle a conflict; repeatable)
                                 --import <KEY>                    (make a record of an issue in Jira only; repeatable)
                                 --only <ID>                       (sync only this record, plus any --import; repeatable)
        """;

    private static readonly Dictionary<string, string> Folders = new(StringComparer.Ordinal)
    {
        ["req"] = "requirements",
        ["bug"] = "bug-reports",
        ["tc"] = "test-cases",
    };

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env)
    {
        using var handler = new HttpClientHandler();
        return Run(args, stdout, stderr, env, handler);
    }

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env, HttpMessageHandler handler)
    {
        if (!ReportOptions.TryParse(args, ["--kind", "--root", "--take", "--import", "--only"], ["--apply"], out var options, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        var kind = options.Single("--kind");
        if (kind is null || !Folders.TryGetValue(kind, out var folder))
        {
            stderr.WriteLine("atlassian-sync needs --kind req, bug or tc.");
            return ExitCodes.Usage;
        }

        var root = options.Single("--root") ?? Directory.GetCurrentDirectory();
        var records = new List<SyncRecord>();
        try
        {
            records = Read(root, kind);
        }
        catch (AtlassianException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.NotChecked;
        }

        var take = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in options.GetValueOrDefault("--take") ?? [])
        {
            var parts = value.Split('=', 2);
            if (parts.Length != 2 || parts[1] is not ("local" or "jira"))
            {
                stderr.WriteLine($"--take needs <ID>=local or <ID>=jira, not '{value}'.");
                return ExitCodes.Usage;
            }

            if (records.All(r => r.Id != parts[0]))
            {
                stderr.WriteLine($"--take {parts[0]}: there is no such record in docs/qa/{folder}.");
                return ExitCodes.Usage;
            }

            take[parts[0]] = parts[1];
        }

        var only = (options.GetValueOrDefault("--only") ?? []).ToHashSet(StringComparer.Ordinal);
        if (only.FirstOrDefault(id => records.All(r => r.Id != id)) is { } missing)
        {
            stderr.WriteLine($"--only {missing}: there is no such record in docs/qa/{folder}.");
            return ExitCodes.Usage;
        }

        var import = (options.GetValueOrDefault("--import") ?? []).ToHashSet(StringComparer.Ordinal);
        try
        {
            var settings = AtlassianSettings.Load(root);
            var requirementKeys = kind == "tc"
                ? Read(root, "req").Where(r => r.Field("jira") is not null).ToDictionary(r => r.Id, r => r.Field("jira")!, StringComparer.Ordinal)
                : [];
            using var client = new AtlassianClient(AtlassianCredentials.From(env), handler);
            var (items, deleted) = new JiraReader(client, settings).ReadAsync(kind, records.Select(r => r.Field("jira")).OfType<string>()).GetAwaiter().GetResult();
            var plan = SyncPlanner.Plan(kind, settings, records, items, deleted, requirementKeys, take, import);
            if (only.Count > 0)
            {
                plan = [.. plan.Where(a => a.Kind == SyncActionKind.Import || (a.Id is not null && only.Contains(a.Id)))];
            }
            Print(plan, stdout);

            var changes = plan.Count(a => a.Kind is SyncActionKind.Create or SyncActionKind.Push or SyncActionKind.Pull or SyncActionKind.Import);
            var unsettled = plan.Any(a => a.Kind is SyncActionKind.Conflict or SyncActionKind.Blocked);
            if (!options.ContainsKey("--apply"))
            {
                if (changes > 0)
                {
                    stdout.WriteLine($"Dry run: rerun with --apply to write {changes} change(s).");
                }

                return unsettled ? ExitCodes.Failed : ExitCodes.Ok;
            }

            var results = new SyncApplier(client, settings, root).ApplyAsync(kind, plan, requirementKeys).GetAwaiter().GetResult();
            foreach (var result in results)
            {
                var name = $"{result.Action.Kind} {result.Action.Id}";
                if (result.Error is null)
                {
                    stdout.WriteLine($"Done: {name} ({result.Action.Record?.Field("jira") ?? result.Action.Key})");
                }
                else
                {
                    stderr.WriteLine($"Failed: {name}: {result.Error}");
                    stderr.WriteLine("The changes before it are written; rerun to go on from here.");
                }
            }

            return unsettled || results.Any(r => r.Error is not null) ? ExitCodes.Failed : ExitCodes.Ok;
        }
        catch (AtlassianException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.NotChecked;
        }
    }

    private static List<SyncRecord> Read(string root, string kind)
    {
        var folder = Path.Combine(root, "docs", "qa", Folders[kind]);
        return Directory.Exists(folder)
            ? [.. Directory.GetFiles(folder, "*.md").Order(StringComparer.Ordinal).Select(f => SyncRecord.Read(kind, f))]
            : [];
    }

    private static void Print(List<SyncAction> plan, TextWriter stdout)
    {
        void Line(string label, string first, string rest) => stdout.WriteLine($"{label,-14}{first}  {rest}");

        foreach (var action in plan)
        {
            var id = action.Id ?? action.Key ?? string.Empty;
            switch (action.Kind)
            {
                case SyncActionKind.Create:
                    Line("Create", id, action.Local!.Title);
                    break;
                case SyncActionKind.Push:
                    Line("Push", id, action.Key!);
                    break;
                case SyncActionKind.Pull:
                    Line("Pull", id, action.Key!);
                    break;
                case SyncActionKind.Import:
                    Line("Import", action.Key!, "as " + action.Id);
                    break;
                case SyncActionKind.Conflict:
                    Line("Conflict", id, action.Key!);
                    foreach (var note in action.Notes)
                    {
                        stdout.WriteLine("    " + note);
                    }

                    stdout.WriteLine($"    settle it: --take {id}=local keeps this record, --take {id}=jira keeps Jira's");
                    break;
                case SyncActionKind.InJiraOnly:
                    Line("In Jira only", action.Key!, $"{action.Item!.Summary}: add --import {action.Key} to make it a record");
                    break;
                case SyncActionKind.DeletedInJira:
                    Line("Deleted", id, $"{action.Key} is gone from Jira; the record is kept. Delete it, or remove its jira: line to create the issue again");
                    break;
                case SyncActionKind.Blocked:
                    Line("Blocked", id, string.Join("; ", action.Notes));
                    break;
            }
        }

        var inSync = plan.Count(a => a.Kind == SyncActionKind.Nothing);
        if (inSync > 0)
        {
            stdout.WriteLine($"In sync: {inSync} record(s).");
        }
    }
}
