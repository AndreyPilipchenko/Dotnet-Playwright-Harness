using System.Net;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public sealed class AtlassianCheckCommandTests : IDisposable
{
    internal const string Statuses = """
        [{"id":"10004","name":"Story","statuses":[{"name":"To Do"},{"name":"In Review"},{"name":"Done"}]},
         {"id":"10012","name":"Bug","statuses":[{"name":"To Do"},{"name":"Done"}]},
         {"id":"10013","name":"Test","statuses":[{"name":"To Do"},{"name":"Done"}]}]
        """;

    private const string ProjectSettings = """{"data":{"getProjectSettings":{"testCoverageSettings":{"coverableIssueTypeIds":["10004","10012"]},"testTypeSettings":{"testTypes":[{"name":"Manual","kind":"Steps"}]}}}}""";

    internal static readonly Dictionary<string, string> Env = new()
    {
        ["ATLASSIAN_SITE"] = "https://acme-sandbox.atlassian.net",
        ["ATLASSIAN_EMAIL"] = "qa@example.com",
        ["ATLASSIAN_API_TOKEN"] = "secret-token-value",
        ["XRAY_CLIENT_ID"] = "xray-id-value",
        ["XRAY_CLIENT_SECRET"] = "xray-secret-value",
    };

    private readonly TempDir root = new();

    public AtlassianCheckCommandTests() =>
        root.Write(".harness/project.json", """{ "framework": "nunit", "atlassian": """ + AtlassianSettingsTests.Sample + "}");

    public void Dispose() => root.Dispose();

    private static FakeHandler AllGood(string statuses = Statuses, string settings = ProjectSettings, string pages = """{"results":[{"id":"7","title":"QA"}]}""") => new FakeHandler()
        .Reply(HttpStatusCode.OK, """{"accountId":"a"}""")
        .Reply(HttpStatusCode.OK, statuses)
        .Reply(HttpStatusCode.OK, "\"token\"")
        .Reply(HttpStatusCode.OK, settings)
        .Reply(HttpStatusCode.OK, """{"results":[{"id":"163843","key":"SCRUM"}]}""")
        .Reply(HttpStatusCode.OK, pages);

    private (int Code, string Out) Run(FakeHandler handler, Dictionary<string, string>? env = null)
    {
        var io = new Console3();
        var code = AtlassianCheckCommand.Run(["--root", root.Path], io.Out, io.Err, n => (env ?? Env).GetValueOrDefault(n), handler);
        return (code, io.Out.ToString() + io.Err);
    }

    [Fact]
    public void AllChecksPass()
    {
        using var handler = AllGood();

        var (code, output) = Run(handler);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.DoesNotContain("FAIL", output, StringComparison.Ordinal);
        Assert.Contains("ok    Jira: signed in", output, StringComparison.Ordinal);
        Assert.Contains("ok    Jira: issue type Story (req) has the statuses Done, To Do, In Review", output, StringComparison.Ordinal);
        Assert.Contains("ok    Xray: Story can be covered by tests", output, StringComparison.Ordinal);
        Assert.Contains("ok    Confluence: space SCRUM, parent page \"QA\"", output, StringComparison.Ordinal);
        Assert.Equal(
            [
                "/rest/api/3/myself",
                "/rest/api/3/project/SCRUM/statuses",
                "/api/v2/authenticate",
                "/api/v2/graphql",
                "/wiki/api/v2/spaces?keys=SCRUM",
                "/wiki/api/v2/pages?space-id=163843&title=QA",
            ],
            handler.Requests.Select(r => r.Uri.PathAndQuery));
    }

    [Fact]
    public void MissingStatusOrIssueType_Fails()
    {
        using var handler = AllGood(statuses: Statuses.Replace("{\"name\":\"In Review\"},", "", StringComparison.Ordinal).Replace("\"Test\"", "\"Task\"", StringComparison.Ordinal));

        var (code, output) = Run(handler);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("FAIL  Jira: issue type Story (req) has no status In Review (atlassian.status.req)", output, StringComparison.Ordinal);
        Assert.Contains("FAIL  Jira: project SCRUM has no issue type Test (tc)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void XraySettingsMissing_Fail()
    {
        using var handler = AllGood(settings: """{"data":{"getProjectSettings":{"testCoverageSettings":{"coverableIssueTypeIds":["10012"]},"testTypeSettings":{"testTypes":[{"name":"Generic"}]}}}}""");

        var (code, output) = Run(handler);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("FAIL  Xray: Story can't be covered by tests; pick it in the project's Xray settings, Test Coverage", output, StringComparison.Ordinal);
        Assert.Contains("FAIL  Xray: the project has no Manual test type", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingParentPage_Fails()
    {
        using var handler = AllGood(pages: """{"results":[]}""");

        var (code, output) = Run(handler);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("FAIL  Confluence: space SCRUM has no page titled \"QA\" (atlassian.confluence.parentPage)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void JiraError_IsAFailedCheck_AndTheRestStillRun()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.Unauthorized, """{"errorMessages":["Client must be authenticated"]}""")
            .Reply(HttpStatusCode.Unauthorized, """{"errorMessages":["Client must be authenticated"]}""")
            .Reply(HttpStatusCode.OK, "\"token\"")
            .Reply(HttpStatusCode.OK, ProjectSettings)
            .Reply(HttpStatusCode.OK, """{"results":[{"id":"163843","key":"SCRUM"}]}""")
            .Reply(HttpStatusCode.OK, """{"results":[{"id":"7","title":"QA"}]}""");

        var (code, output) = Run(handler);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("FAIL  Jira: GET /rest/api/3/myself returned 401: Client must be authenticated", output, StringComparison.Ordinal);
        Assert.Contains("ok    Confluence", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingXrayPair_FailsOnlyTheXrayChecks()
    {
        var env = new Dictionary<string, string>(Env);
        env.Remove("XRAY_CLIENT_SECRET");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, """{"accountId":"a"}""")
            .Reply(HttpStatusCode.OK, Statuses)
            .Reply(HttpStatusCode.OK, """{"results":[{"id":"163843","key":"SCRUM"}]}""")
            .Reply(HttpStatusCode.OK, """{"results":[{"id":"7","title":"QA"}]}""");

        var (code, output) = Run(handler, env);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("FAIL  Xray: XRAY_CLIENT_SECRET is not set", output, StringComparison.Ordinal);
        Assert.Contains("ok    Confluence", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingCredentials_NotChecked_NamesEach_AndPrintsNoValue()
    {
        var env = new Dictionary<string, string>(Env);
        env.Remove("ATLASSIAN_EMAIL");
        env.Remove("ATLASSIAN_API_TOKEN");
        using var handler = new FakeHandler();

        var (code, output) = Run(handler, env);

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("FAIL  ATLASSIAN_EMAIL is not set", output, StringComparison.Ordinal);
        Assert.Contains("FAIL  ATLASSIAN_API_TOKEN is not set", output, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
        Assert.All(env.Values, v => Assert.DoesNotContain(v, output, StringComparison.Ordinal));
    }

    [Fact]
    public void MissingSettings_NotChecked()
    {
        root.Write(".harness/project.json", """{ "framework": "nunit" }""");
        using var handler = new FakeHandler();

        var (code, output) = Run(handler);

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("FAIL  .harness/project.json has no \"atlassian\" section.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Output_HoldsNoCredential()
    {
        using var handler = AllGood();

        var (_, output) = Run(handler);

        Assert.All(Env.Values, v => Assert.DoesNotContain(v, output, StringComparison.Ordinal));
    }
}
