using System.Net;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public class JiraReaderTests
{
    private static readonly Dictionary<string, string> Env = new()
    {
        ["ATLASSIAN_SITE"] = "https://acme-sandbox.atlassian.net",
        ["ATLASSIAN_EMAIL"] = "qa@example.com",
        ["ATLASSIAN_API_TOKEN"] = "t",
        ["XRAY_CLIENT_ID"] = "id",
        ["XRAY_CLIENT_SECRET"] = "secret",
    };

    internal static AtlassianClient Client(FakeHandler handler) =>
        new(AtlassianCredentials.From(n => Env.GetValueOrDefault(n)), handler, _ => Task.CompletedTask);

    internal static AtlassianSettings Settings(string? jql = null) => AtlassianSettings.Parse(JsonNode.Parse(jql is null
        ? AtlassianSettingsTests.Sample
        : AtlassianSettingsTests.Sample.Replace("\"project\": \"SCRUM\",", $"\"project\": \"SCRUM\", \"jql\": \"{jql}\",", StringComparison.Ordinal))!);

    internal static string Issue(string key, string status = "Done", string extraFields = "") =>
        "{\"id\":\"1" + key[^1] + "\",\"key\":\"" + key + "\",\"fields\":{\"summary\":\"S " + key + "\",\"status\":{\"name\":\"" + status + "\"},"
        + "\"labels\":[\"a\"],\"priority\":{\"name\":\"High\"},"
        + "\"description\":{\"version\":1,\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"d\"}]}]}"
        + extraFields + "}}";

    private static JsonNode Body(SentRequest request) => JsonNode.Parse(request.Body!)!;

    [Fact]
    public async Task Read_PagesWithNextPageToken()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, $$"""{"issues":[{{Issue("SCRUM-1")}}],"isLast":false,"nextPageToken":"t2"}""")
            .Reply(HttpStatusCode.OK, $$"""{"issues":[{{Issue("SCRUM-2", "To Do")}}],"isLast":true}""");
        using var client = Client(handler);

        var (items, deleted) = await new JiraReader(client, Settings()).ReadAsync("req", []);

        Assert.Equal(["SCRUM-1", "SCRUM-2"], items.Keys);
        Assert.Empty(deleted);
        var item = items["SCRUM-2"];
        Assert.Equal(("S SCRUM-2", "To Do", "High", "12"), (item.Summary, item.Status, item.Priority, item.Id));
        Assert.Equal(["a"], item.Labels);
        Assert.Equal("d", Adf.ToMarkdown(item.Description!));
        Assert.All(handler.Requests, r => Assert.EndsWith("/rest/api/3/search/jql", r.Uri.AbsolutePath, StringComparison.Ordinal));
        Assert.Equal("project = \"SCRUM\" AND issuetype = \"Story\"", Body(handler.Requests[0])["jql"]!.GetValue<string>());
        Assert.Null(Body(handler.Requests[0])["nextPageToken"]);
        Assert.Equal("t2", Body(handler.Requests[1])["nextPageToken"]!.GetValue<string>());
    }

    [Fact]
    public async Task Read_AddsTheConfiguredJql()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, """{"issues":[],"isLast":true}""");
        using var client = Client(handler);

        await new JiraReader(client, Settings("labels = qa")).ReadAsync("bug", []);

        Assert.Equal("project = \"SCRUM\" AND issuetype = \"Bug\" AND (labels = qa)", Body(handler.Requests[0])["jql"]!.GetValue<string>());
    }

    [Fact]
    public async Task Read_FetchesARecordKeyTheSearchMissed_AndMarks404AsDeleted()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, $$"""{"issues":[{{Issue("SCRUM-1")}}],"isLast":true}""")
            .Reply(HttpStatusCode.OK, Issue("SCRUM-8"))
            .Reply(HttpStatusCode.NotFound, """{"errorMessages":["Issue does not exist or you do not have permission to see it."]}""");
        using var client = Client(handler);

        var (items, deleted) = await new JiraReader(client, Settings()).ReadAsync("req", ["SCRUM-1", "SCRUM-8", "SCRUM-9"]);

        Assert.Equal(["SCRUM-1", "SCRUM-8"], items.Keys);
        Assert.Equal(["SCRUM-9"], deleted);
        Assert.StartsWith("/rest/api/3/issue/SCRUM-8", handler.Requests[1].Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Read_Tc_ReadsStepsFromXray_AndTestLinks()
    {
        var links = ""","issuelinks":[{"id":"501","type":{"name":"Test"},"outwardIssue":{"key":"SCRUM-1"}},{"id":"502","type":{"name":"Relates"},"outwardIssue":{"key":"SCRUM-2"}},{"id":"503","type":{"name":"Test"},"inwardIssue":{"key":"SCRUM-3"}}]""";
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, $$"""{"issues":[{{Issue("SCRUM-4", extraFields: links)}}],"isLast":true}""")
            .Reply(HttpStatusCode.OK, "\"token\"")
            .Reply(HttpStatusCode.OK, """{"data":{"getTests":{"total":1,"results":[{"issueId":"14","jira":{"key":"SCRUM-4"},"steps":[{"action":"a1","data":"","result":"r1"},{"action":"a2","data":"x","result":"r2"}]}]}}}""");
        using var client = Client(handler);

        var (items, _) = await new JiraReader(client, Settings()).ReadAsync("tc", []);

        var item = items["SCRUM-4"];
        Assert.Equal([new XrayStep("a1", "", "r1"), new XrayStep("a2", "x", "r2")], item.Steps);
        Assert.Equal([new JiraLink("501", "SCRUM-1")], item.Links);
        Assert.Equal("project = \"SCRUM\" AND issuetype = \"Test\"", Body(handler.Requests[0])["jql"]!.GetValue<string>());
        Assert.Equal("key in (SCRUM-4)", Body(handler.Requests[2])["variables"]!["jql"]!.GetValue<string>());
    }

    [Fact]
    public async Task ReadOne_GetsTheIssue()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Issue("SCRUM-1"));
        using var client = Client(handler);

        var item = await new JiraReader(client, Settings()).ReadOneAsync("req", "SCRUM-1");

        Assert.Equal("S SCRUM-1", item.Summary);
        Assert.Single(handler.Requests);
    }
}
