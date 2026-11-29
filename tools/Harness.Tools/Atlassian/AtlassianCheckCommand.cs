using System.Text.Json.Nodes;
using Harness.Tools.Reports;

namespace Harness.Tools.Atlassian;

/// <summary>
/// Read-only readiness check for the Atlassian commands: credentials, the project.json section, and what the
/// sandbox spike showed must be set up by hand (issue types, workflow statuses, Xray coverage, the Confluence
/// space and parent page). Prints one line per check and never a credential.
/// </summary>
internal static class AtlassianCheckCommand
{
    public const string Usage = """
          atlassian check      Check the Atlassian setup: credentials, the atlassian section of project.json,
                               Jira issue types and statuses, Xray coverage, the Confluence space and parent page.
                               Read-only. Exit 1 when a check fails, 2 when nothing could be checked:
                                 --root <dir>                      (default: current directory)
        """;

    private static readonly string[] Required = ["ATLASSIAN_SITE", "ATLASSIAN_EMAIL", "ATLASSIAN_API_TOKEN"];

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env)
    {
        using var handler = new HttpClientHandler();
        return Run(args, stdout, stderr, env, handler);
    }

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env, HttpMessageHandler handler)
    {
        if (!ReportOptions.TryParse(args, ["--root"], [], out var options, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        var root = options.Single("--root") ?? Directory.GetCurrentDirectory();
        var failed = false;
        void Line(bool ok, string text)
        {
            stdout.WriteLine((ok ? "ok    " : "FAIL  ") + text);
            failed |= !ok;
        }

        var missing = Required.Where(n => string.IsNullOrEmpty(env(n))).ToList();
        foreach (var name in missing)
        {
            Line(false, name + " is not set");
        }

        AtlassianSettings settings;
        AtlassianCredentials credentials;
        try
        {
            settings = AtlassianSettings.Load(root);
            if (missing.Count > 0)
            {
                return ExitCodes.NotChecked;
            }

            credentials = AtlassianCredentials.From(env);
        }
        catch (AtlassianException ex)
        {
            Line(false, ex.Message);
            return ExitCodes.NotChecked;
        }

        Line(true, "project.json: atlassian section");
        using var client = new AtlassianClient(credentials, handler);
        var types = CheckJira(client, settings, Line);
        CheckXray(client, credentials, settings, types, Line);
        CheckConfluence(client, settings, Line);
        return failed ? ExitCodes.Failed : ExitCodes.Ok;
    }

    /// <summary>Returns the project's issue types (name → id), empty when they couldn't be read.</summary>
    private static Dictionary<string, string> CheckJira(AtlassianClient client, AtlassianSettings settings, Action<bool, string> line)
    {
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Try(line, "Jira", () =>
        {
            client.SiteAsync(HttpMethod.Get, "/rest/api/3/myself").GetAwaiter().GetResult();
            line(true, "Jira: signed in");
        });
        Try(line, "Jira", () =>
        {
            var (_, body) = client.SiteAsync(HttpMethod.Get, $"/rest/api/3/project/{Uri.EscapeDataString(settings.JiraProject)}/statuses").GetAwaiter().GetResult();
            var byType = (body as JsonArray ?? []).OfType<JsonNode>().ToList();
            foreach (var type in byType)
            {
                types[Text(type["name"])] = Text(type["id"]);
            }

            foreach (var (kind, name) in settings.IssueTypes)
            {
                var type = byType.FirstOrDefault(t => string.Equals(Text(t["name"]), name, StringComparison.OrdinalIgnoreCase));
                if (type is null)
                {
                    line(false, $"Jira: project {settings.JiraProject} has no issue type {name} ({kind})");
                    continue;
                }

                if (kind == "tc")
                {
                    line(true, $"Jira: issue type {name} (tc)");
                    continue;
                }

                var present = (type["statuses"] as JsonArray ?? []).Select(s => Text(s?["name"])).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var wanted = settings.JiraStatuses(kind);
                foreach (var status in wanted.Where(s => !present.Contains(s)))
                {
                    line(false, $"Jira: issue type {name} ({kind}) has no status {status} (atlassian.status.{kind})");
                }

                if (wanted.All(present.Contains))
                {
                    line(true, $"Jira: issue type {name} ({kind}) has the statuses {string.Join(", ", wanted)}");
                }
            }
        });
        return types;
    }

    private static void CheckXray(AtlassianClient client, AtlassianCredentials credentials, AtlassianSettings settings, Dictionary<string, string> types, Action<bool, string> line)
    {
        if (credentials.XrayClientId is null)
        {
            line(false, "Xray: XRAY_CLIENT_ID is not set");
        }

        if (credentials.XrayClientSecret is null)
        {
            line(false, "Xray: XRAY_CLIENT_SECRET is not set");
        }

        if (credentials.XrayClientId is null || credentials.XrayClientSecret is null)
        {
            return;
        }

        Try(line, "Xray", () =>
        {
            const string query = "query($key: String!) { getProjectSettings(projectIdOrKey: $key) { testCoverageSettings { coverableIssueTypeIds } testTypeSettings { testTypes { name kind } } } }";
            var data = client.XrayGraphQlAsync(query, new JsonObject { ["key"] = settings.JiraProject }).GetAwaiter().GetResult()["getProjectSettings"];
            var requirement = settings.IssueTypes["req"];
            var coverable = (data?["testCoverageSettings"]?["coverableIssueTypeIds"] as JsonArray ?? []).Select(Text).ToHashSet(StringComparer.Ordinal);
            var covered = types.TryGetValue(requirement, out var id) && coverable.Contains(id);
            line(covered, covered
                ? $"Xray: {requirement} can be covered by tests"
                : $"Xray: {requirement} can't be covered by tests; pick it in the project's Xray settings, Test Coverage");
            var manual = (data?["testTypeSettings"]?["testTypes"] as JsonArray ?? []).Any(t => Text(t?["name"]) == "Manual");
            line(manual, manual ? "Xray: Manual test type" : "Xray: the project has no Manual test type");
        });
    }

    private static void CheckConfluence(AtlassianClient client, AtlassianSettings settings, Action<bool, string> line)
    {
        Try(line, "Confluence", () =>
        {
            var (_, spaces) = client.SiteAsync(HttpMethod.Get, "/wiki/api/v2/spaces?keys=" + Uri.EscapeDataString(settings.ConfluenceSpace)).GetAwaiter().GetResult();
            var space = (spaces?["results"] as JsonArray ?? []).FirstOrDefault();
            if (space is null)
            {
                line(false, $"Confluence: no space has the key {settings.ConfluenceSpace} (atlassian.confluence.space)");
                return;
            }

            var path = $"/wiki/api/v2/pages?space-id={Uri.EscapeDataString(Text(space["id"]))}&title={Uri.EscapeDataString(settings.ConfluenceParentPage)}";
            var (_, pages) = client.SiteAsync(HttpMethod.Get, path).GetAwaiter().GetResult();
            var found = (pages?["results"] as JsonArray ?? []).Count > 0;
            line(found, found
                ? $"Confluence: space {settings.ConfluenceSpace}, parent page \"{settings.ConfluenceParentPage}\""
                : $"Confluence: space {settings.ConfluenceSpace} has no page titled \"{settings.ConfluenceParentPage}\" (atlassian.confluence.parentPage)");
        });
    }

    private static void Try(Action<bool, string> line, string area, Action check)
    {
        try
        {
            check();
        }
        catch (AtlassianException ex)
        {
            line(false, area + ": " + ex.Message);
        }
    }

    private static string Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : string.Empty;
}
