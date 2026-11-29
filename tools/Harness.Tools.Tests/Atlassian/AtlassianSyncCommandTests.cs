using System.Net;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public sealed class AtlassianSyncCommandTests : IDisposable
{
    private const string Empty = """{"issues":[],"isLast":true}""";
    private static readonly Dictionary<string, string> NoKeys = [];

    private readonly TempDir root = new();

    public AtlassianSyncCommandTests() =>
        root.Write(".harness/project.json", """{ "framework": "nunit", "atlassian": """ + AtlassianSettingsTests.Sample + "}");

    public void Dispose() => root.Dispose();

    private string Req(string id, string status = "proposed", string body = "Body", string? extra = null)
    {
        root.Write($"docs/qa/requirements/{id}.md", $"---\nid: {id}\ntitle: Sign in\nsource: s\nstatus: {status}\n{extra}---\n\n{body}\n");
        return root.Combine("docs", "qa", "requirements", id + ".md");
    }

    private static string Page(params string[] issues) => "{\"issues\":[" + string.Join(',', issues) + "],\"isLast\":true}";

    private (int Code, string Out, string Err) Run(FakeHandler handler, params string[] args)
    {
        var io = new Console3();
        var code = AtlassianSyncCommand.Run([.. args, "--root", root.Path], io.Out, io.Err, n => AtlassianCheckCommandTests.Env.GetValueOrDefault(n), handler);
        return (code, io.Out.ToString(), io.Err.ToString());
    }

    // ── dry run ──────────────────────────────────────────────────────────

    [Fact]
    public void DryRun_ListsThePlan_AndWritesNothing()
    {
        var path = Req("REQ-001");
        var before = File.ReadAllText(path);
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Page(JiraReaderTests.Issue("SCRUM-5")));

        var (code, output, _) = Run(handler, "--kind", "req");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Create        REQ-001  Sign in", output, StringComparison.Ordinal);
        Assert.Contains("In Jira only  SCRUM-5  S SCRUM-5: add --import SCRUM-5 to make it a record", output, StringComparison.Ordinal);
        Assert.Contains("Dry run: rerun with --apply to write 1 change(s).", output, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void Conflict_ListsTheDifferencesAndHowToSettleIt_AndFails()
    {
        var path = Req("REQ-001", status: "accepted", body: "Mine", extra: "jira: SCRUM-1\nsynced-hash: 0000000000000000\njira-hash: 0000000000000000\n");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Page(JiraReaderTests.Issue("SCRUM-1")));

        var (code, output, _) = Run(handler, "--kind", "req");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("Conflict      REQ-001  SCRUM-1", output, StringComparison.Ordinal);
        Assert.Contains("    title: \"Sign in\" here, \"S SCRUM-1\" in Jira", output, StringComparison.Ordinal);
        Assert.Contains("    settle it: --take REQ-001=local keeps this record, --take REQ-001=jira keeps Jira's", output, StringComparison.Ordinal);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void NothingToDo_IsCounted()
    {
        var item = SyncPlanner.FromJira("req", AtlassianSettings.Parse(JsonNode.Parse(AtlassianSettingsTests.Sample)!),
            new JiraItem("SCRUM-1", "11", "Sign in", "To Do", [], null, Adf.FromMarkdown("Body"), [], []), out _)!;
        var path = Req("REQ-001", extra: "jira: SCRUM-1\n");
        var record = SyncRecord.Read("req", path);
        record.Set("synced-hash", record.Fields(NoKeys).Hash());
        record.Set("jira-hash", item.Hash());
        record.Save();
        var issue = JiraReaderTests.Issue("SCRUM-1", "To Do").Replace("\"S SCRUM-1\"", "\"Sign in\"", StringComparison.Ordinal)
            .Replace("\"text\":\"d\"", "\"text\":\"Body\"", StringComparison.Ordinal);
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Page(issue));

        var (code, output, _) = Run(handler, "--kind", "req");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("In sync: 1 record(s).", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Dry run", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Blocked_IsListedWithItsReason_AndFails()
    {
        Req("REQ-001", status: "approved");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Empty);

        var (code, output, _) = Run(handler, "--kind", "req");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("Blocked       REQ-001  status \"approved\" isn't in atlassian.status.req", output, StringComparison.Ordinal);
    }

    [Fact]
    public void DeletedInJira_IsListed()
    {
        Req("REQ-001", extra: "jira: SCRUM-9\n");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Empty).Reply(HttpStatusCode.NotFound, "{}");

        var (code, output, _) = Run(handler, "--kind", "req");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Deleted       REQ-001  SCRUM-9 is gone from Jira; the record is kept. Delete it, or remove its jira: line to create the issue again", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Tc_UsesTheRequirementKeys()
    {
        Req("REQ-001", extra: "jira: SCRUM-1\n");
        root.Write("docs/qa/test-cases/TC-001.md", "---\nid: TC-001\ntitle: T\nrequirements: REQ-001\npriority: high\nautomation: planned\n---\n\nBody\n");
        root.Write("docs/qa/test-cases/TC-002.md", "---\nid: TC-002\ntitle: U\nrequirements: REQ-002\npriority: high\nautomation: planned\n---\n\nBody\n");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Empty);

        var (_, output, _) = Run(handler, "--kind", "tc");

        Assert.Contains("Create        TC-001  T", output, StringComparison.Ordinal);
        Assert.Contains("Blocked       TC-002  REQ-002 has no jira: key yet; sync req first", output, StringComparison.Ordinal);
    }

    // ── apply ────────────────────────────────────────────────────────────

    [Fact]
    public void Apply_WritesAndReportsEachChange()
    {
        var path = Req("REQ-001");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, Empty)
            .Reply(HttpStatusCode.Created, """{"id":"10001","key":"SCRUM-1"}""")
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-1", "To Do"))
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-1", "To Do"));

        var (code, output, _) = Run(handler, "--kind", "req", "--apply");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Done: Create REQ-001 (SCRUM-1)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Dry run", output, StringComparison.Ordinal);
        Assert.Equal("SCRUM-1", SyncRecord.Read("req", path).Field("jira"));
    }

    [Fact]
    public void Apply_Error_StopsAndFails()
    {
        Req("REQ-001");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, Empty)
            .Reply(HttpStatusCode.BadRequest, """{"errors":{"summary":"Summary is required."}}""");

        var (code, _, error) = Run(handler, "--kind", "req", "--apply");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("Failed: Create REQ-001: POST /rest/api/3/issue returned 400: summary: Summary is required.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_LostConnection_StopsWithTheRerunHint()
    {
        Req("REQ-001");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, Empty)
            .Fail(new HttpRequestException("The SSL connection could not be established."));

        var (code, _, error) = Run(handler, "--kind", "req", "--apply");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("Failed: Create REQ-001: POST /rest/api/3/issue could not reach the site", error, StringComparison.Ordinal);
        Assert.Contains("rerun to go on from here", error, StringComparison.Ordinal);
    }

    [Fact]
    public void TakeAndImport_ReachThePlanner()
    {
        Req("REQ-001", status: "accepted", body: "Mine", extra: "jira: SCRUM-1\n");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Page(JiraReaderTests.Issue("SCRUM-1"), JiraReaderTests.Issue("SCRUM-5")));

        var (_, output, _) = Run(handler, "--kind", "req", "--take", "REQ-001=local", "--import", "SCRUM-5");

        Assert.Contains("Push          REQ-001  SCRUM-1", output, StringComparison.Ordinal);
        Assert.Contains("Import        SCRUM-5  as REQ-002", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_KeepsTheNamedRecords_AndImports()
    {
        Req("REQ-001", extra: "jira: SCRUM-1\nsynced-hash: 0000000000000000\njira-hash: 0000000000000000\n");
        Req("REQ-002");
        Req("REQ-003");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Page(JiraReaderTests.Issue("SCRUM-1"), JiraReaderTests.Issue("SCRUM-5"), JiraReaderTests.Issue("SCRUM-6")));

        var (_, output, _) = Run(handler, "--kind", "req", "--only", "REQ-002", "--import", "SCRUM-5");

        Assert.Equal("""
            Create        REQ-002  Sign in
            Import        SCRUM-5  as REQ-004
            Dry run: rerun with --apply to write 2 change(s).

            """.ReplaceLineEndings("\n"), output.ReplaceLineEndings("\n"));
    }

    // ── failures to run ──────────────────────────────────────────────────

    [Fact]
    public void JiraUnreachable_IsNotChecked()
    {
        Req("REQ-001");
        using var handler = new FakeHandler().Reply(HttpStatusCode.Unauthorized, """{"errorMessages":["Client must be authenticated"]}""");

        var (code, _, error) = Run(handler, "--kind", "req");

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("POST /rest/api/3/search/jql returned 401: Client must be authenticated", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new string[0], "atlassian-sync needs --kind req, bug or tc.")]
    [InlineData(new[] { "--kind", "story" }, "atlassian-sync needs --kind req, bug or tc.")]
    [InlineData(new[] { "--kind", "req", "--take", "REQ-001" }, "--take needs <ID>=local or <ID>=jira, not 'REQ-001'.")]
    [InlineData(new[] { "--kind", "req", "--take", "REQ-009=local" }, "--take REQ-009: there is no such record in docs/qa/requirements.")]
    [InlineData(new[] { "--kind", "req", "--only", "REQ-009" }, "--only REQ-009: there is no such record in docs/qa/requirements.")]
    [InlineData(new[] { "--kind", "req", "--bogus" }, "Unknown option '--bogus'.")]
    public void UsageErrors(string[] args, string message)
    {
        Req("REQ-001");
        using var handler = new FakeHandler();

        var (code, _, error) = Run(handler, args);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains(message, error, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }
}
