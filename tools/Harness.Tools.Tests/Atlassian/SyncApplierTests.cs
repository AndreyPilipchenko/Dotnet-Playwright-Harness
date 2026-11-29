using System.Net;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public sealed class SyncApplierTests : IDisposable
{
    private const string Transitions = """{"transitions":[{"id":"11","to":{"name":"To Do"}},{"id":"31","to":{"name":"In Review"}},{"id":"51","to":{"name":"Done"}}]}""";
    private static readonly AtlassianSettings Settings = JiraReaderTests.Settings();
    private static readonly Dictionary<string, string> NoKeys = [];

    private readonly TempDir root = new();

    public void Dispose() => root.Dispose();

    private SyncRecord Write(string kind, string id, string text)
    {
        var folder = kind switch { "req" => "requirements", "tc" => "test-cases", _ => "bug-reports" };
        root.Write($"docs/qa/{folder}/{id}.md", text);
        return SyncRecord.Read(kind, root.Combine("docs", "qa", folder, id + ".md"));
    }

    private static JsonNode Body(SentRequest r) => JsonNode.Parse(r.Body!)!;

    private static string Requests(FakeHandler handler) =>
        string.Join("\n", handler.Requests.Select(r => r.Method + " " + r.Uri.PathAndQuery));

    private static async Task<List<SyncResult>> Apply(FakeHandler handler, string kind, IReadOnlyList<SyncAction> actions, Dictionary<string, string>? requirementKeys = null)
    {
        using var client = JiraReaderTests.Client(handler);
        return await new SyncApplier(client, Settings, root: "unused").ApplyAsync(kind, actions, requirementKeys ?? NoKeys);
    }

    private static SyncAction Action(SyncActionKind kind, SyncRecord? record, JiraItem? item = null, string? id = null, SyncFields? jira = null) =>
        new(kind, id ?? record?.Id, item?.Key ?? record?.Field("jira"), record, item, record?.Fields(NoKeys), jira, []);

    // ── create ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_Req_PostsTransitionsAndWritesTheMarkers()
    {
        var record = Write("req", "REQ-001", "---\nid: REQ-001\ntitle: Sign in\nsource: s\nstatus: needs-decision\n---\n\nBody\n");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.Created, """{"id":"10001","key":"SCRUM-1"}""")
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-1", "To Do"))
            .Reply(HttpStatusCode.OK, Transitions)
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-1", "In Review"));

        var results = await Apply(handler, "req", [Action(SyncActionKind.Create, record)]);

        Assert.Null(Assert.Single(results).Error);
        Assert.Equal("""
            POST /rest/api/3/issue
            GET /rest/api/3/issue/SCRUM-1?fields=summary,status,labels,priority,description,issuelinks
            GET /rest/api/3/issue/SCRUM-1/transitions
            POST /rest/api/3/issue/SCRUM-1/transitions
            GET /rest/api/3/issue/SCRUM-1?fields=summary,status,labels,priority,description,issuelinks
            """.ReplaceLineEndings("\n"), Requests(handler));
        var fields = Body(handler.Requests[0])["fields"]!;
        Assert.Equal("SCRUM", fields["project"]!["key"]!.GetValue<string>());
        Assert.Equal("Story", fields["issuetype"]!["name"]!.GetValue<string>());
        Assert.Equal("Sign in", fields["summary"]!.GetValue<string>());
        Assert.Equal("Body", Adf.ToMarkdown(fields["description"]!));
        Assert.Null(fields["priority"]);
        Assert.Equal("31", Body(handler.Requests[3])["transition"]!["id"]!.GetValue<string>());

        var saved = SyncRecord.Read("req", record.Path);
        Assert.Equal("SCRUM-1", saved.Field("jira"));
        Assert.Equal(saved.Fields(NoKeys).Hash(), saved.Field("synced-hash"));
        var readBack = SyncPlanner.FromJira("req", Settings, Item("SCRUM-1", "In Review"), out _)!;
        Assert.Equal(readBack.Hash(), saved.Field("jira-hash"));
    }

    [Fact]
    public async Task Create_WontFixBug_SendsTheLabelAndSeverity_AndSkipsAnUnneededTransition()
    {
        var record = Write("bug", "BUG-001", "---\nid: BUG-001\ntitle: Total\nstatus: wont-fix\nseverity: critical\ncases:\nissue:\n---\n\nBody\n");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.Created, """{"id":"10003","key":"SCRUM-3"}""")
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-3", "Done"))
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-3", "Done"));

        await Apply(handler, "bug", [Action(SyncActionKind.Create, record)]);

        var fields = Body(handler.Requests[0])["fields"]!;
        Assert.Equal("Bug", fields["issuetype"]!["name"]!.GetValue<string>());
        Assert.Equal("Highest", fields["priority"]!["name"]!.GetValue<string>());
        Assert.Equal(["wont-fix"], fields["labels"]!.AsArray().Select(l => l!.GetValue<string>()));
        Assert.DoesNotContain("transitions", Requests(handler), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_Tc_GoesThroughXray_ThenSetsDescriptionPriorityAndLinks()
    {
        var record = Write("tc", "TC-001", "---\nid: TC-001\ntitle: T\nrequirements: REQ-001\npriority: low\nautomation: planned\n---\n\nIntro\n\n## Steps\n\n| # | Action | Expected result |\n|---|---|---|\n| 1 | a | r |\n");
        var keys = new Dictionary<string, string> { ["REQ-001"] = "SCRUM-1" };
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, "\"token\"")
            .Reply(HttpStatusCode.OK, """{"data":{"createTest":{"test":{"issueId":"10004","jira":{"key":"SCRUM-4"}},"warnings":[]}}}""")
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.Created)
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-4", "To Do"))
            .Reply(HttpStatusCode.OK, """{"data":{"getTests":{"results":[]}}}""");
        var action = new SyncAction(SyncActionKind.Create, "TC-001", null, record, null, record.Fields(keys), null, []);

        var results = await Apply(handler, "tc", [action], keys);

        Assert.Null(Assert.Single(results).Error);
        var create = Body(handler.Requests[1]);
        Assert.Contains("createTest", create["query"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("""[{"action":"a","data":"","result":"r"}]""", create["variables"]!["steps"]!.ToJsonString());
        Assert.Equal("""{"summary":"T","project":{"key":"SCRUM"}}""", create["variables"]!["fields"]!.ToJsonString());
        Assert.Equal("PUT /rest/api/3/issue/SCRUM-4", handler.Requests[2].Method + " " + handler.Requests[2].Uri.AbsolutePath);
        var put = Body(handler.Requests[2])["fields"]!;
        Assert.Equal("Intro", Adf.ToMarkdown(put["description"]!));
        Assert.Equal("Low", put["priority"]!["name"]!.GetValue<string>());
        Assert.Equal("""{"type":{"name":"Test"},"inwardIssue":{"key":"SCRUM-4"},"outwardIssue":{"key":"SCRUM-1"}}""", handler.Requests[3].Body);
        Assert.Equal("SCRUM-4", SyncRecord.Read("tc", record.Path).Field("jira"));
    }

    [Fact]
    public async Task Create_AddsTheProjectLabels_ToEveryKind()
    {
        var settings = AtlassianSettings.Parse(JsonNode.Parse(AtlassianSettingsTests.Sample.Replace(
            "\"project\": \"SCRUM\",", "\"project\": \"SCRUM\", \"labels\": [\"team-a\"],", StringComparison.Ordinal))!);
        var bug = Write("bug", "BUG-001", "---\nid: BUG-001\ntitle: Total\nstatus: wont-fix\nseverity: critical\ncases:\nissue:\n---\n\nBody\n");
        var tc = Write("tc", "TC-001", "---\nid: TC-001\ntitle: T\nrequirements:\npriority: low\nautomation: planned\n---\n\nIntro\n");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.Created, """{"id":"10003","key":"SCRUM-3"}""")
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-3", "Done"))
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-3", "Done"))
            .Reply(HttpStatusCode.OK, "\"token\"")
            .Reply(HttpStatusCode.OK, """{"data":{"createTest":{"test":{"issueId":"10004","jira":{"key":"SCRUM-4"}},"warnings":[]}}}""")
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-4", "To Do"))
            .Reply(HttpStatusCode.OK, """{"data":{"getTests":{"results":[]}}}""");
        using var client = JiraReaderTests.Client(handler);
        var applier = new SyncApplier(client, settings, root: "unused");

        await applier.ApplyAsync("bug", [Action(SyncActionKind.Create, bug)], NoKeys);
        var results = await applier.ApplyAsync("tc", [Action(SyncActionKind.Create, tc)], NoKeys);

        Assert.Null(Assert.Single(results).Error);
        Assert.Equal("""["team-a","wont-fix"]""", Body(handler.Requests[0])["fields"]!["labels"]!.ToJsonString());
        Assert.Equal("""["team-a"]""", Body(handler.Requests[4])["variables"]!["fields"]!["labels"]!.ToJsonString());
    }

    // ── push ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Push_Bug_PutsFieldsSwapsTheLabelAndTransitions()
    {
        var record = Write("bug", "BUG-001", "---\nid: BUG-001\ntitle: Total\nstatus: open\nseverity: high\ncases:\nissue:\njira: SCRUM-3\n---\n\nNew body\n");
        var item = Item("SCRUM-3", "Done", ["wont-fix", "keep-me"]);
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, Transitions)
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-3", "To Do"));

        await Apply(handler, "bug", [Action(SyncActionKind.Push, record, item)]);

        Assert.Equal("""
            PUT /rest/api/3/issue/SCRUM-3
            PUT /rest/api/3/issue/SCRUM-3
            GET /rest/api/3/issue/SCRUM-3/transitions
            POST /rest/api/3/issue/SCRUM-3/transitions
            GET /rest/api/3/issue/SCRUM-3?fields=summary,status,labels,priority,description,issuelinks
            """.ReplaceLineEndings("\n"), Requests(handler));
        var fields = Body(handler.Requests[0])["fields"]!;
        Assert.Equal("Total", fields["summary"]!.GetValue<string>());
        Assert.Equal("High", fields["priority"]!["name"]!.GetValue<string>());
        Assert.Equal("New body", Adf.ToMarkdown(fields["description"]!));
        Assert.Equal("""{"update":{"labels":[{"remove":"wont-fix"}]}}""", handler.Requests[1].Body);
        Assert.Equal("11", Body(handler.Requests[3])["transition"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Push_Tc_ReplacesTheStepsAndMatchesTheLinks()
    {
        var record = Write("tc", "TC-001", "---\nid: TC-001\ntitle: T\nrequirements: REQ-001\npriority: high\nautomation: planned\njira: SCRUM-4\n---\n\n## Steps\n\n| # | Action | Expected result |\n|---|---|---|\n| 1 | a | r |\n| 2 | b | s |\n");
        var keys = new Dictionary<string, string> { ["REQ-001"] = "SCRUM-1" };
        var item = Item("SCRUM-4", "To Do", links: [new JiraLink("777", "SCRUM-2")]) with { Id = "10004", Priority = "High" };
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, "\"token\"")
            .Reply(HttpStatusCode.OK, """{"data":{"removeAllTestSteps":"ok"}}""")
            .Reply(HttpStatusCode.OK, """{"data":{"addTestStep":{"id":"s1"}}}""")
            .Reply(HttpStatusCode.OK, """{"data":{"addTestStep":{"id":"s2"}}}""")
            .Reply(HttpStatusCode.Created)
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-4", "To Do"))
            .Reply(HttpStatusCode.OK, """{"data":{"getTests":{"results":[]}}}""");
        var action = new SyncAction(SyncActionKind.Push, "TC-001", "SCRUM-4", record, item, record.Fields(keys), null, []);

        var results = await Apply(handler, "tc", [action], keys);

        Assert.Null(Assert.Single(results).Error);
        Assert.Equal("""{"issueId":"10004"}""", Body(handler.Requests[2])["variables"]!.ToJsonString());
        Assert.Equal("""{"issueId":"10004","step":{"action":"b","data":"","result":"s"}}""", Body(handler.Requests[4])["variables"]!.ToJsonString());
        Assert.Equal("""{"type":{"name":"Test"},"inwardIssue":{"key":"SCRUM-4"},"outwardIssue":{"key":"SCRUM-1"}}""", handler.Requests[5].Body);
        Assert.Equal("DELETE /rest/api/3/issueLink/777", handler.Requests[6].Method + " " + handler.Requests[6].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Push_FailingHalfWay_SaysHowToFinishIt()
    {
        var record = Write("tc", "TC-001", "---\nid: TC-001\ntitle: T\nrequirements: REQ-001\npriority: high\nautomation: planned\njira: SCRUM-4\n---\n\n## Steps\n\n| # | Action | Expected result |\n|---|---|---|\n| 1 | a | r |\n| 2 | b | s |\n");
        var keys = new Dictionary<string, string> { ["REQ-001"] = "SCRUM-1" };
        var item = Item("SCRUM-4", "To Do") with { Id = "10004", Priority = "High" };
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.NoContent)
            .Reply(HttpStatusCode.OK, "\"token\"")
            .Reply(HttpStatusCode.OK, """{"data":{"removeAllTestSteps":"ok"}}""")
            .Reply(HttpStatusCode.OK, """{"data":{"addTestStep":{"id":"s1"}}}""")
            .Reply(HttpStatusCode.BadGateway);
        var action = new SyncAction(SyncActionKind.Push, "TC-001", "SCRUM-4", record, item, record.Fields(keys), null, []);

        var error = Assert.Single(await Apply(handler, "tc", [action], keys)).Error;

        Assert.Contains("returned 502", error, StringComparison.Ordinal);
        Assert.EndsWith("if the next dry run shows TC-001 as a conflict, rerun with --take TC-001=local to finish the push.", error, StringComparison.Ordinal);
    }

    // ── pull and import ──────────────────────────────────────────────────

    [Fact]
    public async Task Pull_RewritesTheRecordAndItsMarkers()
    {
        var record = Write("req", "REQ-001", "---\nid: REQ-001\ntitle: Old\nsource: s\nstatus: accepted\nowner: me\njira: SCRUM-1\n---\n\nOld body\n");
        var item = Item("SCRUM-1", "To Do") with { Summary = "New", Description = Adf.FromMarkdown("New body") };
        var jira = SyncPlanner.FromJira("req", Settings, item, out _)!;
        using var handler = new FakeHandler();

        var results = await Apply(handler, "req", [Action(SyncActionKind.Pull, record, item, jira: jira)]);

        Assert.Null(Assert.Single(results).Error);
        Assert.Empty(handler.Requests);
        var saved = SyncRecord.Read("req", record.Path);
        Assert.Equal(("New", "proposed", "me"), (saved.Field("title"), saved.Field("status"), saved.Field("owner")));
        Assert.Equal("New body", saved.Fields(NoKeys).Body);
        Assert.Equal(saved.Fields(NoKeys).Hash(), saved.Field("synced-hash"));
        Assert.Equal(jira.Hash(), saved.Field("jira-hash"));
    }

    [Fact]
    public async Task Import_WritesANewRecordFile()
    {
        var item = Item("SCRUM-9", "Done") with { Summary = "From Jira" };
        var jira = SyncPlanner.FromJira("req", Settings, item, out _)!;
        using var handler = new FakeHandler();
        var applier = new SyncApplier(JiraReaderTests.Client(handler), Settings, root.Path);

        var results = await applier.ApplyAsync("req", [new SyncAction(SyncActionKind.Import, "REQ-007", "SCRUM-9", null, item, null, jira, [])], NoKeys);

        Assert.Null(Assert.Single(results).Error);
        var saved = SyncRecord.Read("req", root.Combine("docs", "qa", "requirements", "REQ-007.md"));
        Assert.Equal(("From Jira", "accepted", "SCRUM-9", "Jira SCRUM-9"), (saved.Field("title"), saved.Field("status"), saved.Field("jira"), saved.Field("source")));
        Assert.Equal(jira.Hash(), saved.Field("jira-hash"));
    }

    // ── failures ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Failure_StopsTheRun_AndKeepsWhatWasDone()
    {
        var first = Write("req", "REQ-001", "---\nid: REQ-001\ntitle: A\nsource: s\nstatus: proposed\n---\n\nA\n");
        var second = Write("req", "REQ-002", "---\nid: REQ-002\ntitle: B\nsource: s\nstatus: proposed\n---\n\nB\n");
        var third = Write("req", "REQ-003", "---\nid: REQ-003\ntitle: C\nsource: s\nstatus: proposed\n---\n\nC\n");
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.Created, """{"id":"10001","key":"SCRUM-1"}""")
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-1", "To Do"))
            .Reply(HttpStatusCode.OK, JiraReaderTests.Issue("SCRUM-1", "To Do"))
            .Reply(HttpStatusCode.BadRequest, """{"errors":{"summary":"Summary is required."}}""");

        var results = await Apply(handler, "req", [Action(SyncActionKind.Create, first), Action(SyncActionKind.Create, second), Action(SyncActionKind.Create, third)]);

        Assert.Equal(2, results.Count);
        Assert.Null(results[0].Error);
        Assert.Equal("POST /rest/api/3/issue returned 400: summary: Summary is required.", results[1].Error);
        Assert.Equal("SCRUM-1", SyncRecord.Read("req", first.Path).Field("jira"));
        Assert.Null(SyncRecord.Read("req", second.Path).Field("jira"));
    }

    [Fact]
    public async Task ListedActions_DoNothing()
    {
        using var handler = new FakeHandler();

        var results = await Apply(handler, "req", [
            new SyncAction(SyncActionKind.Nothing, "REQ-001", "SCRUM-1", null, null, null, null, []),
            new SyncAction(SyncActionKind.Conflict, "REQ-002", "SCRUM-2", null, null, null, null, []),
            new SyncAction(SyncActionKind.InJiraOnly, null, "SCRUM-3", null, null, null, null, []),
            new SyncAction(SyncActionKind.DeletedInJira, "REQ-004", "SCRUM-4", null, null, null, null, []),
            new SyncAction(SyncActionKind.Blocked, "REQ-005", "SCRUM-5", null, null, null, null, ["why"]),
        ]);

        Assert.Empty(results);
        Assert.Empty(handler.Requests);
    }

    private static JiraItem Item(string key, string status, string[]? labels = null, JiraLink[]? links = null) =>
        new(key, "1" + key[^1], "S " + key, status, labels ?? ["a"], "High", Adf.FromMarkdown("d"), [], links ?? []);
}
