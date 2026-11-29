using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;
using Harness.Tools.Installing;

namespace Harness.Tools.Tests.Atlassian;

public class AtlassianSettingsTests
{
    /// <summary>The example section from the Phase 4a plan.</summary>
    internal const string Sample = """
        {
          "jira": { "project": "SCRUM", "issueTypes": { "req": "Story", "bug": "Bug", "tc": "Test" } },
          "status": {
            "req": { "accepted": "Done", "proposed": "To Do", "needs-decision": "In Review" },
            "bug": { "open": "To Do", "fixed": "Done", "wont-fix": { "status": "Done", "label": "wont-fix" } }
          },
          "priority": { "high": "High", "medium": "Medium", "low": "Low" },
          "severity": { "critical": "Highest", "high": "High", "medium": "Medium", "low": "Low" },
          "confluence": { "space": "SCRUM", "parentPage": "QA" }
        }
        """;

    private static AtlassianSettings Parse(string json) => AtlassianSettings.Parse(JsonNode.Parse(json)!);

    private static string Without(string path)
    {
        var node = JsonNode.Parse(Sample)!;
        var parts = path.Split('.');
        var parent = parts[..^1].Aggregate(node, (n, p) => n[p]!);
        parent.AsObject().Remove(parts[^1]);
        return node.ToJsonString();
    }

    [Fact]
    public void Sample_Loads()
    {
        var settings = Parse(Sample);

        Assert.Equal("SCRUM", settings.JiraProject);
        Assert.Equal("Story", settings.IssueTypes["req"]);
        Assert.Equal("Test", settings.IssueTypes["tc"]);
        Assert.Equal("Highest", settings.Severity["critical"]);
        Assert.Equal("Medium", settings.Priority["medium"]);
        Assert.Equal("SCRUM", settings.ConfluenceSpace);
        Assert.Equal("QA", settings.ConfluenceParentPage);
    }

    [Fact]
    public void Labels_AreOptional_AndRead()
    {
        Assert.Empty(Parse(Sample).Labels);
        var json = Sample.Replace("\"project\": \"SCRUM\",", "\"project\": \"SCRUM\", \"labels\": [\"team-a\", \"web\"],", StringComparison.Ordinal);

        Assert.Equal(["team-a", "web"], Parse(json).Labels);
    }

    [Theory]
    [InlineData("\"team-a\"")]
    [InlineData("[\"\"]")]
    [InlineData("[\"two words\"]")]
    [InlineData("[1]")]
    public void Labels_NotAListOfLabels_Fail(string value)
    {
        var json = Sample.Replace("\"project\": \"SCRUM\",", $"\"project\": \"SCRUM\", \"labels\": {value},", StringComparison.Ordinal);

        var ex = Assert.Throws<AtlassianException>(() => Parse(json));

        Assert.Equal("atlassian.jira.labels must be a list of labels without spaces", ex.Message);
    }

    [Fact]
    public void Load_ReadsTheSectionFromProjectJson()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "nunit", "atlassian": """ + Sample + "}");

        Assert.Equal("SCRUM", AtlassianSettings.Load(root.Path).JiraProject);
    }

    [Fact]
    public void Load_WithoutTheSection_FailsClearly()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "nunit" }""");

        var ex = Assert.Throws<AtlassianException>(() => AtlassianSettings.Load(root.Path));

        Assert.Contains("\"atlassian\"", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("status.req.accepted", "atlassian.status.req is missing \"accepted\"")]
    [InlineData("status.req.proposed", "atlassian.status.req is missing \"proposed\"")]
    [InlineData("status.req.needs-decision", "atlassian.status.req is missing \"needs-decision\"")]
    [InlineData("status.bug.open", "atlassian.status.bug is missing \"open\"")]
    [InlineData("status.bug.fixed", "atlassian.status.bug is missing \"fixed\"")]
    [InlineData("status.bug.wont-fix", "atlassian.status.bug is missing \"wont-fix\"")]
    [InlineData("priority.high", "atlassian.priority is missing \"high\"")]
    [InlineData("priority.medium", "atlassian.priority is missing \"medium\"")]
    [InlineData("priority.low", "atlassian.priority is missing \"low\"")]
    [InlineData("severity.critical", "atlassian.severity is missing \"critical\"")]
    [InlineData("severity.high", "atlassian.severity is missing \"high\"")]
    [InlineData("severity.medium", "atlassian.severity is missing \"medium\"")]
    [InlineData("severity.low", "atlassian.severity is missing \"low\"")]
    [InlineData("jira.project", "atlassian.jira is missing \"project\"")]
    [InlineData("jira.issueTypes.req", "atlassian.jira.issueTypes is missing \"req\"")]
    [InlineData("jira.issueTypes.bug", "atlassian.jira.issueTypes is missing \"bug\"")]
    [InlineData("jira.issueTypes.tc", "atlassian.jira.issueTypes is missing \"tc\"")]
    [InlineData("confluence.space", "atlassian.confluence is missing \"space\"")]
    [InlineData("confluence.parentPage", "atlassian.confluence is missing \"parentPage\"")]
    [InlineData("status", "atlassian is missing \"status\"")]
    public void MissingValue_FailsNamingIt(string path, string message)
    {
        var ex = Assert.Throws<AtlassianException>(() => Parse(Without(path)));

        Assert.Equal(message, ex.Message);
    }

    [Fact]
    public void UnknownVocabularyValue_Fails()
    {
        var json = Sample.Replace("\"open\": \"To Do\"", "\"open\": \"To Do\", \"closed\": \"Done\"", StringComparison.Ordinal);

        var ex = Assert.Throws<AtlassianException>(() => Parse(json));

        Assert.Equal("atlassian.status.bug has \"closed\", which is not one of: open, fixed, wont-fix", ex.Message);
    }

    [Fact]
    public void EntryWithoutStatus_Fails()
    {
        var json = Sample.Replace("{ \"status\": \"Done\", \"label\": \"wont-fix\" }", "{ \"label\": \"wont-fix\" }", StringComparison.Ordinal);

        var ex = Assert.Throws<AtlassianException>(() => Parse(json));

        Assert.Equal("atlassian.status.bug.wont-fix must be a status name or { \"status\": ..., \"label\": ... }", ex.Message);
    }

    [Fact]
    public void AmbiguousMap_Fails()
    {
        var json = Sample.Replace("{ \"status\": \"Done\", \"label\": \"wont-fix\" }", "\"done\"", StringComparison.Ordinal);

        var ex = Assert.Throws<AtlassianException>(() => Parse(json));

        Assert.Equal("atlassian.status.bug maps \"fixed\" and \"wont-fix\" to the same Jira status (Done) with no label to tell them apart", ex.Message);
    }

    [Fact]
    public void ToJira_GivesStatusAndLabel()
    {
        var settings = Parse(Sample);

        Assert.Equal(new JiraStatus("Done", "wont-fix"), settings.ToJira("bug", "wont-fix"));
        Assert.Equal(new JiraStatus("Done", null), settings.ToJira("bug", "fixed"));
        Assert.Equal(new JiraStatus("In Review", null), settings.ToJira("req", "needs-decision"));
    }

    [Theory]
    [InlineData("bug", "Done", new[] { "wont-fix" }, "wont-fix")]
    [InlineData("bug", "Done", new[] { "regression", "wont-fix" }, "wont-fix")]
    [InlineData("bug", "Done", new string[0], "fixed")]
    [InlineData("bug", "done", new string[0], "fixed")]
    [InlineData("bug", "To Do", new[] { "wont-fix" }, "open")]
    [InlineData("req", "In Review", new string[0], "needs-decision")]
    [InlineData("req", "QA", new string[0], null)]
    public void FromJira_PrefersTheEntryWithAMatchingLabel(string kind, string status, string[] labels, string? expected)
    {
        Assert.Equal(expected, Parse(Sample).FromJira(kind, status, labels));
    }

    [Fact]
    public void Jql_IsOptional_AndKeptWhenSet()
    {
        Assert.Null(Parse(Sample).Jql);

        var json = Sample.Replace("\"project\": \"SCRUM\",", "\"project\": \"SCRUM\", \"jql\": \"labels = qa\",", StringComparison.Ordinal);

        Assert.Equal("labels = qa", Parse(json).Jql);
    }

    [Fact]
    public void EmptyJql_Fails()
    {
        var json = Sample.Replace("\"project\": \"SCRUM\",", "\"project\": \"SCRUM\", \"jql\": \"\",", StringComparison.Ordinal);

        var ex = Assert.Throws<AtlassianException>(() => Parse(json));

        Assert.Equal("atlassian.jira.jql must be a non-empty string", ex.Message);
    }

    [Theory]
    [InlineData("tc", "Medium", "medium")]
    [InlineData("bug", "highest", "critical")]
    [InlineData("tc", "Lowest", null)]
    [InlineData("req", "High", null)]
    public void FromPriority_ReversesThePriorityOrSeverityMap(string kind, string jira, string? expected)
    {
        Assert.Equal(expected, Parse(Sample).FromPriority(kind, jira));
    }

    [Fact]
    public void PriorityMapThatCantBeReversed_Fails()
    {
        var json = Sample.Replace("\"critical\": \"Highest\"", "\"critical\": \"high\"", StringComparison.Ordinal);

        var ex = Assert.Throws<AtlassianException>(() => Parse(json));

        Assert.Equal("atlassian.severity maps \"critical\" and \"high\" to the same Jira priority (high)", ex.Message);
    }

    [Fact]
    public void Install_KeepsTheSection()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "nunit", "name": "Acme.Shop", "atlassian": """ + Sample + "}");

        Installer.Run(new InstallOptions(root.Path, "nunit", null, null, Path.Combine(RepoPaths.Templates, "settings.harness.json")));

        Assert.Equal("SCRUM", AtlassianSettings.Load(root.Path).JiraProject);
    }
}
