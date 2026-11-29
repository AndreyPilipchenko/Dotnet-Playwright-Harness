using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public sealed class SyncPlannerTests : IDisposable
{
    private static readonly AtlassianSettings Settings = AtlassianSettings.Parse(JsonNode.Parse(AtlassianSettingsTests.Sample)!);
    private static readonly Dictionary<string, string> NoKeys = [];

    private readonly TempDir root = new();

    public void Dispose() => root.Dispose();

    private SyncRecord Record(string id, string status = "accepted", string body = "Body", string? extra = null)
    {
        root.Write($"docs/qa/requirements/{id}.md", $"---\nid: {id}\ntitle: Sign in\nsource: s\nstatus: {status}\n{extra}---\n\n{body}\n");
        return SyncRecord.Read("req", root.Combine("docs", "qa", "requirements", id + ".md"));
    }

    /// <summary>A REQ record that was synced with the given Jira item: both hashes match.</summary>
    private SyncRecord Synced(string id, JiraItem item, string? localBody = null)
    {
        var jira = SyncPlanner.FromJira("req", Settings, item, out _)!;
        var record = Record(id, body: "Body");
        record.Set("jira", item.Key);
        record.Set("synced-hash", record.Fields(NoKeys).Hash());
        record.Set("jira-hash", jira.Hash());
        record.Save();
        if (localBody is not null)
        {
            File.WriteAllText(record.Path, File.ReadAllText(record.Path).Replace("\nBody\n", "\n" + localBody + "\n", StringComparison.Ordinal));
        }

        return SyncRecord.Read("req", record.Path);
    }

    private static JiraItem Story(string key, string status = "Done", string text = "Body", string[]? labels = null) =>
        new(key, "100" + key[^1], "Sign in", status, labels ?? [], null, Adf.FromMarkdown(text), [], []);

    private static List<SyncAction> Plan(
        IEnumerable<SyncRecord> records,
        IEnumerable<JiraItem> items,
        string kind = "req",
        IEnumerable<string>? deleted = null,
        Dictionary<string, string>? take = null,
        IEnumerable<string>? import = null,
        Dictionary<string, string>? requirementKeys = null) =>
        SyncPlanner.Plan(kind, Settings, [.. records], items.ToDictionary(i => i.Key), (deleted ?? []).ToHashSet(), requirementKeys ?? NoKeys, take ?? [], (import ?? []).ToHashSet());

    // ── one record against one issue ─────────────────────────────────────

    [Fact]
    public void BothUnchanged_IsNothing()
    {
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item)], [item]));

        Assert.Equal(SyncActionKind.Nothing, action.Kind);
    }

    [Fact]
    public void OnlyLocalChanged_IsPush()
    {
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item, localBody: "Edited here")], [item]));

        Assert.Equal(SyncActionKind.Push, action.Kind);
        Assert.Equal("REQ-001", action.Id);
        Assert.Equal("SCRUM-1", action.Key);
    }

    [Fact]
    public void OnlyJiraChanged_IsPull()
    {
        var item = Story("SCRUM-1");
        var record = Synced("REQ-001", item);

        var action = Assert.Single(Plan([record], [item with { Description = Adf.FromMarkdown("Edited in Jira") }]));

        Assert.Equal(SyncActionKind.Pull, action.Kind);
        Assert.Equal("Edited in Jira", action.Jira!.Body);
    }

    [Fact]
    public void JiraNoiseThatIsNotAField_IsNothing()
    {
        // A comment or another link changes Jira's updated, but none of the synced fields.
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item)], [item with { Labels = ["triaged"] }]));

        Assert.Equal(SyncActionKind.Nothing, action.Kind);
    }

    [Fact]
    public void BothChanged_IsAConflictWithItsDifferences()
    {
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item, localBody: "Mine")], [item with { Status = "To Do", Description = Adf.FromMarkdown("Theirs") }]));

        Assert.Equal(SyncActionKind.Conflict, action.Kind);
        Assert.Equal(["status: \"accepted\" here, \"proposed\" in Jira", "body: line 1 is \"Mine\" here, \"Theirs\" in Jira"], action.Notes);
    }

    [Fact]
    public void BothChangedToTheSameValues_IsPull()
    {
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item, localBody: "Same")], [item with { Description = Adf.FromMarkdown("Same") }]));

        Assert.Equal(SyncActionKind.Pull, action.Kind);
    }

    [Theory]
    [InlineData("local", "Push")]
    [InlineData("jira", "Pull")]
    public void Take_ResolvesAConflict(string side, string kind)
    {
        var expected = Enum.Parse<SyncActionKind>(kind);
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item, localBody: "Mine")], [item with { Description = Adf.FromMarkdown("Theirs") }], take: new() { ["REQ-001"] = side }));

        Assert.Equal(expected, action.Kind);
    }

    [Fact]
    public void LinkedByHandWithoutHashes_IsAConflictUntilTaken()
    {
        var action = Assert.Single(Plan([Record("REQ-001", body: "Mine", extra: "jira: SCRUM-1\n")], [Story("SCRUM-1", text: "Theirs")]));

        Assert.Equal(SyncActionKind.Conflict, action.Kind);
    }

    [Fact]
    public void RecordWithoutJira_IsCreate()
    {
        var action = Assert.Single(Plan([Record("REQ-001")], []));

        Assert.Equal(SyncActionKind.Create, action.Kind);
        Assert.Null(action.Key);
        Assert.Equal("accepted", action.Local!.Status);
    }

    [Fact]
    public void DeletedIssue_IsListed()
    {
        var action = Assert.Single(Plan([Record("REQ-001", extra: "jira: SCRUM-1\n")], [], deleted: ["SCRUM-1"]));

        Assert.Equal(SyncActionKind.DeletedInJira, action.Kind);
    }

    [Fact]
    public void UnmappedJiraStatus_IsBlocked()
    {
        var item = Story("SCRUM-1");

        var action = Assert.Single(Plan([Synced("REQ-001", item)], [item with { Status = "QA" }]));

        Assert.Equal(SyncActionKind.Blocked, action.Kind);
        Assert.Equal(["Jira status \"QA\" isn't in atlassian.status.req"], action.Notes);
    }

    [Fact]
    public void LocalValueTheMapsCantSend_IsBlocked()
    {
        var action = Assert.Single(Plan([Record("REQ-001", status: "approved")], []));

        Assert.Equal(SyncActionKind.Blocked, action.Kind);
        Assert.Equal(["status \"approved\" isn't in atlassian.status.req"], action.Notes);
    }

    [Fact]
    public void BadLocalRecord_IsBlockedWithItsMessage()
    {
        root.Write("docs/qa/test-cases/TC-001.md", "---\nid: TC-001\ntitle: T\nrequirements:\npriority: high\nautomation: planned\n---\n\n## Steps\n\n| # | Action | Expected result |\n|---|---|---|\n| 1 | only two |\n");
        var record = SyncRecord.Read("tc", root.Combine("docs", "qa", "test-cases", "TC-001.md"));

        var action = Assert.Single(Plan([record], [], kind: "tc"));

        Assert.Equal(SyncActionKind.Blocked, action.Kind);
        Assert.StartsWith("TC-001: a row of the Steps table", action.Notes[0], StringComparison.Ordinal);
    }

    // ── issues without a record ──────────────────────────────────────────

    [Fact]
    public void IssueWithoutARecord_IsOnlyListed()
    {
        var action = Assert.Single(Plan([], [Story("SCRUM-5")]));

        Assert.Equal(SyncActionKind.InJiraOnly, action.Kind);
        Assert.Equal("SCRUM-5", action.Key);
        Assert.Null(action.Id);
    }

    [Fact]
    public void ImportedIssues_GetTheNextIds()
    {
        var actions = Plan([Record("REQ-004"), Record("REQ-002")], [Story("SCRUM-5"), Story("SCRUM-6"), Story("SCRUM-7")], import: ["SCRUM-7", "SCRUM-5"]);

        var imports = actions.Where(a => a.Kind == SyncActionKind.Import).ToList();
        Assert.Equal([("REQ-005", "SCRUM-5"), ("REQ-006", "SCRUM-7")], imports.Select(a => (a.Id!, a.Key!)));
        Assert.Equal(SyncActionKind.InJiraOnly, actions.Single(a => a.Key == "SCRUM-6").Kind);
    }

    // ── BUG and TC specifics ─────────────────────────────────────────────

    [Theory]
    [InlineData(new[] { "wont-fix" }, "wont-fix")]
    [InlineData(new string[0], "fixed")]
    public void Bug_DoneWithTheLabel_IsWontFix(string[] labels, string expected)
    {
        var item = new JiraItem("SCRUM-3", "1003", "Total", "Done", labels, "High", null, [], []);

        Assert.Equal(expected, SyncPlanner.FromJira("bug", Settings, item, out _)!.Status);
    }

    [Fact]
    public void Bug_UnmappedPriority_IsAProblem()
    {
        var item = new JiraItem("SCRUM-3", "1003", "Total", "Done", [], "Lowest", null, [], []);

        Assert.Null(SyncPlanner.FromJira("bug", Settings, item, out var problem));
        Assert.Equal("Jira priority \"Lowest\" isn't in atlassian.severity", problem);
    }

    [Theory]
    [InlineData("Open", "some data", "Shown", "step 1 has data (\"some data\"), which the Steps table has no column for")]
    [InlineData("Open | close", "", "Shown", "step 1 holds a | or a line break, which the Steps table can't hold")]
    [InlineData("Open", "", "Line\nbreak", "step 1 holds a | or a line break, which the Steps table can't hold")]
    public void Tc_StepThatTheTableCantHold_IsAProblem(string action, string data, string result, string expected)
    {
        var item = new JiraItem("SCRUM-4", "1004", "T", "To Do", [], "High", null, [new XrayStep(action, data, result)], []);

        Assert.Null(SyncPlanner.FromJira("tc", Settings, item, out var problem));
        Assert.Equal(expected, problem);
    }

    [Fact]
    public void Tc_RequirementNotInJiraYet_BlocksTheCreate()
    {
        root.Write("docs/qa/test-cases/TC-001.md", "---\nid: TC-001\ntitle: T\nrequirements: REQ-001\npriority: high\nautomation: planned\n---\n\nBody\n");
        var record = SyncRecord.Read("tc", root.Combine("docs", "qa", "test-cases", "TC-001.md"));

        var action = Assert.Single(Plan([record], [], kind: "tc"));

        Assert.Equal(SyncActionKind.Blocked, action.Kind);
        Assert.Equal(["REQ-001 has no jira: key yet; sync req first"], action.Notes);
    }

    [Fact]
    public void Tc_PullOfALinkToAnUnknownStory_IsBlocked()
    {
        var item = new JiraItem("SCRUM-4", "1004", "T", "To Do", [], "High", null, [], [new JiraLink("10004", "SCRUM-99")]);

        var action = Assert.Single(Plan([], [item], kind: "tc", import: ["SCRUM-4"]));

        Assert.Equal(SyncActionKind.Blocked, action.Kind);
        Assert.Equal(["it covers SCRUM-99, which no REQ record has as jira:"], action.Notes);
    }
}
