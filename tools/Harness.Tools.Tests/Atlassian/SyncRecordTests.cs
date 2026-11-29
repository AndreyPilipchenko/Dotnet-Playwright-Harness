using Harness.Tools.Atlassian;
using Harness.Tools.Traceability;

namespace Harness.Tools.Tests.Atlassian;

public class SyncRecordTests
{
    internal const string Req = """
        ---
        id: REQ-001
        title: Sign in
        source: story.md
        status: accepted
        owner: qa-team
        ---

        ## Statement

        > Users sign in.
        """;

    internal const string Tc = """
        ---
        id: TC-001
        title: Sign in works
        requirements: REQ-001, REQ-002
        priority: high
        automation: automated
        ---

        ## Type

        Functional, Positive

        ## Steps

        | # | Action | Expected result |
        |---|---|---|
        | 1 | Open the page | The form shows |
        | 2 | Sign in | The home page shows |

        ## Coverage

        - REQ-001 AC-1
        """;

    internal const string Bug = """
        ---
        id: BUG-001
        title: Total ignores discount
        status: wont-fix
        severity: high
        cases: TC-001
        issue:
        ---

        ## Actual

        The total is 10.
        """;

    private static readonly Dictionary<string, string> Keys = new() { ["REQ-001"] = "SCRUM-1" };

    private static SyncRecord Write(TempDir root, string kind, string id, string text)
    {
        var folder = kind switch { "req" => "requirements", "tc" => "test-cases", _ => "bug-reports" };
        root.Write($"docs/qa/{folder}/{id}.md", text);
        return SyncRecord.Read(kind, root.Combine("docs", "qa", folder, id + ".md"));
    }

    // ── reading ──────────────────────────────────────────────────────────

    [Fact]
    public void Req_Fields()
    {
        using var root = new TempDir();

        var fields = Write(root, "req", "REQ-001", Req).Fields(Keys);

        Assert.Equal("Sign in", fields.Title);
        Assert.Equal("accepted", fields.Status);
        Assert.Null(fields.Priority);
        Assert.Equal("## Statement\n\n> Users sign in.", fields.Body);
        Assert.Empty(fields.Steps);
        Assert.Empty(fields.Links);
    }

    [Fact]
    public void Bug_SeverityIsThePriority()
    {
        using var root = new TempDir();

        var fields = Write(root, "bug", "BUG-001", Bug).Fields(Keys);

        Assert.Equal("wont-fix", fields.Status);
        Assert.Equal("high", fields.Priority);
    }

    [Fact]
    public void Tc_StepsComeFromTheTable_AndAreLeftOutOfTheBody()
    {
        using var root = new TempDir();

        var fields = Write(root, "tc", "TC-001", Tc).Fields(Keys);

        Assert.Null(fields.Status);
        Assert.Equal("high", fields.Priority);
        Assert.Equal([new Step("Open the page", "The form shows"), new Step("Sign in", "The home page shows")], fields.Steps);
        Assert.Equal("## Type\n\nFunctional, Positive\n\n## Coverage\n\n- REQ-001 AC-1", fields.Body);
    }

    [Fact]
    public void Tc_RequirementWithoutAJiraKey_IsMarked()
    {
        using var root = new TempDir();

        Assert.Equal(["?REQ-002", "SCRUM-1"], Write(root, "tc", "TC-001", Tc).Fields(Keys).Links);
    }

    [Fact]
    public void Tc_MalformedStepRow_Fails()
    {
        using var root = new TempDir();
        var record = Write(root, "tc", "TC-001", Tc.Replace("| 2 | Sign in | The home page shows |", "| 2 | Sign in |", StringComparison.Ordinal));

        var ex = Assert.Throws<AtlassianException>(() => record.Fields(Keys));

        Assert.Equal("TC-001: a row of the Steps table must have 3 cells (#, Action, Expected result): | 2 | Sign in |", ex.Message);
    }

    [Fact]
    public void ToolFields_AreReadAndEmptyIsNull()
    {
        using var root = new TempDir();
        var record = Write(root, "bug", "BUG-001", Bug);

        Assert.Equal("BUG-001", record.Id);
        Assert.Null(record.Field("jira"));
        Assert.Null(record.Field("issue"));
        Assert.Equal("TC-001", record.Field("cases"));
    }

    // ── writing ──────────────────────────────────────────────────────────

    [Fact]
    public void Apply_UpdatesOwnedLinesInPlace_AndAppendsToolFields()
    {
        using var root = new TempDir();
        var record = Write(root, "req", "REQ-001", Req);

        record.Apply(new SyncFields("Sign in fast", "proposed", null, "## Statement\n\n> Users sign in quickly.", [], []), Keys);
        record.Set("jira", "SCRUM-1");
        record.Set("synced-hash", "abc");
        record.Save();

        Assert.Equal("""
            ---
            id: REQ-001
            title: Sign in fast
            source: story.md
            status: proposed
            owner: qa-team
            jira: SCRUM-1
            synced-hash: abc
            ---

            ## Statement

            > Users sign in quickly.

            """.ReplaceLineEndings("\n"), File.ReadAllText(record.Path));
    }

    [Fact]
    public void Apply_Tc_PutsTheStepsBackBeforeTheHeadingThatFollowedThem()
    {
        using var root = new TempDir();
        var record = Write(root, "tc", "TC-001", Tc);
        var ids = new Dictionary<string, string> { ["SCRUM-1"] = "REQ-001" };

        record.Apply(new SyncFields("Sign in works", null, "low", "## Type\n\nFunctional\n\n## Coverage\n\n- REQ-001 AC-1", [new Step("Open it", "It opens")], ["SCRUM-1"]), ids);
        record.Save();

        var text = File.ReadAllText(record.Path);
        Assert.Contains("requirements: REQ-001\npriority: low\n", text, StringComparison.Ordinal);
        Assert.EndsWith("""
            ## Type

            Functional

            ## Steps

            | # | Action | Expected result |
            |---|---|---|
            | 1 | Open it | It opens |

            ## Coverage

            - REQ-001 AC-1

            """.ReplaceLineEndings("\n"), text, StringComparison.Ordinal);
        Assert.Equal([new Step("Open it", "It opens")], SyncRecord.Read("tc", record.Path).Fields(Keys).Steps);
    }

    [Fact]
    public void Apply_Tc_WithoutTheFollowingHeading_AppendsTheSteps()
    {
        using var root = new TempDir();
        var record = Write(root, "tc", "TC-001", Tc);

        record.Apply(new SyncFields("T", null, "high", "Just text.", [new Step("a", "r")], []), new Dictionary<string, string>());
        record.Save();

        Assert.EndsWith("---\n\nJust text.\n\n## Steps\n\n| # | Action | Expected result |\n|---|---|---|\n| 1 | a | r |\n", File.ReadAllText(record.Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("req", "REQ-007")]
    [InlineData("bug", "BUG-007")]
    [InlineData("tc", "TC-007")]
    public void New_ImportedRecord_IsAValidRecord(string kind, string id)
    {
        using var root = new TempDir();
        var folder = kind switch { "req" => "requirements", "tc" => "test-cases", _ => "bug-reports" };
        var record = SyncRecord.New(kind, id, root.Combine("docs", "qa", folder, id + ".md"), "SCRUM-9");

        record.Apply(new SyncFields("From Jira", kind == "tc" ? null : kind == "req" ? "proposed" : "open", kind == "req" ? null : "low", "Body", kind == "tc" ? [new Step("a", "r")] : [], []), new Dictionary<string, string>());
        record.Save();

        var (records, findings) = RecordReader.Read(root.Path);
        Assert.Empty(findings);
        var read = Assert.Single(records);
        Assert.Equal(id, read.Id);
        Assert.Equal("SCRUM-9", read.Field("jira"));
        if (kind == "req")
        {
            Assert.Equal("Jira SCRUM-9", read.Field("source"));
        }
    }

    // ── hashing and differences ──────────────────────────────────────────

    [Fact]
    public void Hash_IgnoresLineEndingsAndTrailingWhitespace()
    {
        var a = new SyncFields("T", "open", "low", "line one\nline two", [], []);
        var b = a with { Body = "\r\nline one  \r\nline two\r\n\r\n" };

        Assert.Equal(a.Hash(), b.Hash());
        Assert.Equal(16, a.Hash().Length);
        Assert.NotEqual(a.Hash(), (a with { Title = "U" }).Hash());
        Assert.NotEqual(a.Hash(), (a with { Steps = [new Step("x", "y")] }).Hash());
        Assert.NotEqual(a.Hash(), (a with { Links = ["SCRUM-1"] }).Hash());
    }

    [Fact]
    public void Differences_NameEachFieldWithBothValues()
    {
        var local = new SyncFields("Sign in", "accepted", null, "same\nmine", [], ["SCRUM-1"]);
        var jira = new SyncFields("Log in", "accepted", null, "same\ntheirs", [new Step("a", "r")], []);

        Assert.Equal(
            [
                "title: \"Sign in\" here, \"Log in\" in Jira",
                "body: line 2 is \"mine\" here, \"theirs\" in Jira",
                "steps: 0 here, 1 in Jira",
                "requirements: SCRUM-1 here, (none) in Jira",
            ],
            local.Differences(jira));
    }
}
