using System.Net;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;

namespace Harness.Tools.Tests.Atlassian;

public sealed class ConfluencePublishCommandTests : IDisposable
{
    private const string Space = """{"results":[{"id":"163843","key":"SCRUM","homepageId":"1"}]}""";
    private const string NoPage = """{"results":[]}""";
    private const string Existing = """{"results":[{"id":"42","title":"Run","status":"current","version":{"number":3}}]}""";

    private readonly TempDir root = new();

    public ConfluencePublishCommandTests()
    {
        root.Write(".harness/project.json", """{ "framework": "nunit", "atlassian": """ + AtlassianSettingsTests.Sample + "}");
        root.Write("report.md", "---\nid: PLAN-001\ntitle: hidden\n---\n\n# Report\n\nAll green.\n");
    }

    public void Dispose() => root.Dispose();

    private (int Code, string Out, string Err) Run(FakeHandler handler, params string[] args)
    {
        var io = new Console3();
        var code = ConfluencePublishCommand.Run([.. args, "--root", root.Path], io.Out, io.Err, n => AtlassianCheckCommandTests.Env.GetValueOrDefault(n), handler);
        return (code, io.Out.ToString(), io.Err.ToString());
    }

    private string[] Args(string title = "Run", bool apply = true) =>
        apply ? ["--source", root.Combine("report.md"), "--title", title, "--apply"] : ["--source", root.Combine("report.md"), "--title", title];

    [Fact]
    public void Apply_CreatesTheNewPageUnderTheParent_WithoutTheFrontMatter()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, Space)
            .Reply(HttpStatusCode.OK, NoPage)
            .Reply(HttpStatusCode.OK, """{"results":[{"id":"7","title":"QA"}]}""")
            .Reply(HttpStatusCode.OK, """{"id":"99"}""");

        var (code, output, _) = Run(handler, Args());

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Created page 99", output, StringComparison.Ordinal);
        Assert.Contains("Create \"Run\" under \"QA\" in space SCRUM", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Would", output, StringComparison.Ordinal);
        Assert.Equal(
            ["GET /wiki/api/v2/spaces?keys=SCRUM", "GET /wiki/api/v2/pages?space-id=163843&title=Run", "GET /wiki/api/v2/pages?space-id=163843&title=QA", "POST /wiki/api/v2/pages"],
            handler.Requests.Select(r => r.Method + " " + r.Uri.PathAndQuery));
        var sent = JsonNode.Parse(handler.Requests[^1].Body!)!;
        Assert.Equal("163843", (string?)sent["spaceId"]);
        Assert.Equal("7", (string?)sent["parentId"]);
        Assert.Equal("Run", (string?)sent["title"]);
        Assert.Equal("current", (string?)sent["status"]);
        Assert.Equal("storage", (string?)sent["body"]!["representation"]);
        Assert.Equal(Storage.FromMarkdown("# Report\n\nAll green.\n"), (string?)sent["body"]!["value"]);
    }

    [Fact]
    public void Apply_UpdatesThePageFoundByTitle_WithTheNextVersion()
    {
        using var handler = new FakeHandler()
            .Reply(HttpStatusCode.OK, Space)
            .Reply(HttpStatusCode.OK, Existing)
            .Reply(HttpStatusCode.OK, """{"id":"42","version":{"number":4}}""");

        var (code, output, _) = Run(handler, Args());

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Updated page 42 to version 4", output, StringComparison.Ordinal);
        Assert.Contains("Update \"Run\" (page 42, version 3 → 4, ", output, StringComparison.Ordinal);
        var put = handler.Requests[^1];
        Assert.Equal("PUT /wiki/api/v2/pages/42", put.Method + " " + put.Uri.PathAndQuery);
        var sent = JsonNode.Parse(put.Body!)!;
        Assert.Equal("42", (string?)sent["id"]);
        Assert.Equal(4, (int?)sent["version"]!["number"]);
        Assert.Equal("Run", (string?)sent["title"]);
    }

    [Fact]
    public void DryRun_SaysWhatItWouldDo_AndWritesNothing()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Space).Reply(HttpStatusCode.OK, Existing);

        var (code, output, _) = Run(handler, Args(apply: false));

        Assert.Equal(ExitCodes.Ok, code);
        Assert.All(handler.Requests, r => Assert.Equal("GET", r.Method));
        Assert.Contains("Would update \"Run\" (page 42, version 3 → 4, ", output, StringComparison.Ordinal);
        Assert.Contains("Dry run: rerun with --apply to publish it.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingParentPage_IsNotChecked()
    {
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, Space).Reply(HttpStatusCode.OK, NoPage).Reply(HttpStatusCode.OK, NoPage);

        var (code, _, error) = Run(handler, Args());

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("no page titled \"QA\" (atlassian.confluence.parentPage)", error, StringComparison.Ordinal);
        Assert.DoesNotContain(handler.Requests, r => r.Method == "POST");
    }

    [Fact]
    public void SecretInTheSource_StopsTheRun()
    {
        root.Write("report.md", "# Report\n\nToken secret-token-value\n");
        using var handler = new FakeHandler();

        var (code, output, error) = Run(handler, Args());

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Empty(handler.Requests);
        Assert.Contains("env:ATLASSIAN_API_TOKEN", error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token-value", output + error, StringComparison.Ordinal);
    }

    [Fact]
    public void UsageAndInputErrors()
    {
        using var handler = new FakeHandler();

        Assert.Equal(ExitCodes.Usage, Run(handler, "--source", root.Combine("report.md")).Code);
        Assert.Equal(ExitCodes.Usage, Run(handler, "--title", "Run").Code);
        Assert.Equal(ExitCodes.NotChecked, Run(handler, "--source", root.Combine("missing.md"), "--title", "Run").Code);
    }
}
