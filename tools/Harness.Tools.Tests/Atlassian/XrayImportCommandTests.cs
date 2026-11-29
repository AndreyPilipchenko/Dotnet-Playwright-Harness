using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;
using Harness.Tools.Tests.Reports;

namespace Harness.Tools.Tests.Atlassian;

public sealed class XrayImportCommandTests : IDisposable
{
    private const string Class = "Acme.Tests.Ui.TodosTests";

    private readonly TempDir root = new();

    public XrayImportCommandTests()
    {
        root.Write(".harness/project.json", """{ "framework": "nunit", "atlassian": """ + AtlassianSettingsTests.Sample + "}");
        Tc("TC-001", "SCRUM-5");
        Tc("TC-002", "SCRUM-6");
        Tc("TC-003", null);
    }

    public void Dispose() => root.Dispose();

    private void Tc(string id, string? key) =>
        root.Write($"docs/qa/test-cases/{id}.md", $"---\nid: {id}\ntitle: t\nrequirements: REQ-001\npriority: high\nautomation: automated\n{(key is null ? "" : "jira: " + key + "\n")}---\n\nBody\n");

    private void Results(params TrxCase[] tests) => root.Write("results/run.trx", TrxFixture.Run(tests));

    private static TrxCase Case(string method, string outcome, string tc, string? message = null) =>
        new(method, outcome, message, Categories: tc.Length == 0 ? [] : ["tc:" + tc]);

    private (int Code, string Out, string Err) Run(FakeHandler handler, params string[] args)
    {
        var io = new Console3();
        var code = XrayImportCommand.Run([.. args, "--root", root.Path], io.Out, io.Err, n => AtlassianCheckCommandTests.Env.GetValueOrDefault(n), handler);
        return (code, io.Out.ToString(), io.Err.ToString());
    }

    private static JsonNode Sent(FakeHandler handler) =>
        JsonNode.Parse(handler.Requests.Single(r => r.Uri.AbsolutePath == "/api/v2/import/execution").Body!)!;

    [Fact]
    public void DryRun_MapsStatuses_WorstWins_AndListsTheSkipped()
    {
        Results(
            Case("A", "Passed", "TC-001"),
            Case("B", "Failed", "TC-001", "boom"),
            Case("C", "NotExecuted", "TC-002"),
            Case("D", "Passed", ""),
            Case("E", "Passed", "TC-003"),
            Case("F", "Passed", "TC-009"));
        using var handler = new FakeHandler();

        var (code, output, _) = Run(handler, "--results", root.Combine("results"));

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Empty(handler.Requests);
        Assert.Contains($"SCRUM-5  FAILED  TC-001: {Class}.A, {Class}.B", output, StringComparison.Ordinal);
        Assert.Contains($"SCRUM-6  TO DO  TC-002: {Class}.C", output, StringComparison.Ordinal);
        Assert.Contains($"Skipped  {Class}.D: no tc: category", output, StringComparison.Ordinal);
        Assert.Contains($"Skipped  {Class}.E: TC-003 has no jira: key; run atlassian-sync --kind tc first", output, StringComparison.Ordinal);
        Assert.Contains($"Skipped  {Class}.F: TC-009 has no record in docs/qa/test-cases", output, StringComparison.Ordinal);
        Assert.Contains("Dry run: rerun with --apply to import 2 test(s).", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_PostsANewExecution_AndPrintsItsKey()
    {
        Results(Case("A", "Passed", "TC-001"), Case("B", "Failed", "TC-001", "boom"), Case("C", "Passed", "TC-002"));
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, "\"token\"").Reply(HttpStatusCode.OK, """{"id":"1","key":"SCRUM-30"}""");

        var (code, output, _) = Run(handler, "--results", root.Combine("results", "run.trx"), "--summary", "Nightly", "--apply");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Imported: Test Execution SCRUM-30", output, StringComparison.Ordinal);
        var sent = Sent(handler);
        Assert.Null(sent["testExecutionKey"]);
        Assert.Equal("SCRUM", (string?)sent["info"]!["project"]);
        Assert.Equal("Nightly", (string?)sent["info"]!["summary"]);
        Assert.Equal("2026-11-08T10:00:00+00:00", (string?)sent["info"]!["startDate"]);
        Assert.Equal("2026-11-08T10:01:05+00:00", (string?)sent["info"]!["finishDate"]);
        var first = sent["tests"]![0]!;
        Assert.Equal("SCRUM-5", (string?)first["testKey"]);
        Assert.Equal("FAILED", (string?)first["status"]);
        Assert.Equal($"{Class}.A: Passed\n{Class}.B: Failed\nboom", (string?)first["comment"]);
        Assert.Null(first["evidence"]);
        Assert.Equal("PASSED", (string?)sent["tests"]![1]!["status"]);
    }

    [Fact]
    public void Apply_WithExecution_AddsToIt()
    {
        Results(Case("A", "Passed", "TC-001"));
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, "\"token\"").Reply(HttpStatusCode.OK, """{"id":"1","key":"SCRUM-31"}""");

        var (code, _, _) = Run(handler, "--results", root.Combine("results"), "--execution", "SCRUM-31", "--apply");

        Assert.Equal(ExitCodes.Ok, code);
        var sent = Sent(handler);
        Assert.Equal("SCRUM-31", (string?)sent["testExecutionKey"]);
        Assert.Null(sent["info"]);
    }

    [Fact]
    public void SecretInAComment_StopsTheRun_WithoutTheValue()
    {
        Results(Case("B", "Failed", "TC-001", "login failed with secret-token-value"));
        using var handler = new FakeHandler();

        var (code, output, error) = Run(handler, "--results", root.Combine("results"), "--apply");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Empty(handler.Requests);
        Assert.Contains("SCRUM-5 (TC-001): the comment holds env:ATLASSIAN_API_TOKEN", error, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token-value", output + error, StringComparison.Ordinal);
    }

    [Fact]
    public void Evidence_AttachesTheFailedTestsTrace_AfterACleanScan()
    {
        Results(Case("A", "Passed", "TC-001"), Case("B", "Failed", "TC-002", "boom"));
        var trace = Trace($"{Class}.B-{XrayImportCommand.TraceFingerprint(Class + ".B")}.zip", "clean");
        Trace($"{Class}.A-{XrayImportCommand.TraceFingerprint(Class + ".A")}.zip", "clean");
        using var handler = new FakeHandler().Reply(HttpStatusCode.OK, "\"token\"").Reply(HttpStatusCode.OK, """{"key":"SCRUM-32"}""");

        var (code, output, _) = Run(handler, "--results", root.Combine("results"), "--evidence", root.Combine("traces"), "--apply");

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("No secrets found", output, StringComparison.Ordinal);
        var tests = Sent(handler)["tests"]!.AsArray();
        Assert.Null(tests[0]!["evidence"]);
        var evidence = tests[1]!["evidence"]![0]!;
        Assert.Equal(Path.GetFileName(trace), (string?)evidence["filename"]);
        Assert.Equal("application/zip", (string?)evidence["contentType"]);
        Assert.Equal(Convert.ToBase64String(File.ReadAllBytes(trace)), (string?)evidence["data"]);
    }

    [Fact]
    public void Evidence_WithASecret_StopsTheRun()
    {
        Results(Case("B", "Failed", "TC-002", "boom"));
        Trace($"{Class}.B-{XrayImportCommand.TraceFingerprint(Class + ".B")}.zip", "Authorization: secret-token-value");
        using var handler = new FakeHandler();

        var (code, _, error) = Run(handler, "--results", root.Combine("results"), "--evidence", root.Combine("traces"), "--apply");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Empty(handler.Requests);
        Assert.Contains("env:ATLASSIAN_API_TOKEN", error, StringComparison.Ordinal);
    }

    // The TRX names and trace fingerprints recorded in docs/framework-matrix.md, "Phase 4c spike". xUnit's TRX name already holds the class.
    [Theory]
    [InlineData("PlainAsync", "Probe.nunit.Tests.Ui.ProbeTests", "02399e44")]
    [InlineData("Probe.xunit.Tests.Ui.ProbeTests.RowsAsync(v: \"a b\")", "Probe.xunit.Tests.Ui.ProbeTests", "7f3a50cb")]
    [InlineData("RowsAsync (\"a b\")", "Probe.mstest.Tests.Ui.ProbeTests", "23025187")]
    public void TraceFingerprint_OfTheTrxName_MatchesTraceFilesPathFor(string testName, string className, string expected)
    {
        root.Write("spike.trx", TrxFixture.Run(new TrxCase("RowsAsync", TestName: testName, ClassName: className)));

        var name = Harness.Tools.Reports.TrxReader.Read([root.Combine("spike.trx")]).Tests.Single().Name;

        Assert.Equal(expected, XrayImportCommand.TraceFingerprint(name));
    }

    [Theory]
    [InlineData("Passed", true)]
    [InlineData("Failed", false)]
    public void RunProblem_IsWarnedOnlyWhenNoTestFailed(string outcome, bool warned)
    {
        root.Write("results/run.trx", TrxFixture.CrashedRun("host crashed", Case("A", outcome, "TC-001", outcome == "Failed" ? "boom" : null)));
        using var handler = new FakeHandler();

        var (_, _, error) = Run(handler, "--results", root.Combine("results"));

        Assert.Equal(warned, error.Contains("Warning: the run itself reported a failure", StringComparison.Ordinal));
    }

    [Fact]
    public void UsageAndInputErrors()
    {
        using var handler = new FakeHandler();

        Assert.Equal(ExitCodes.Usage, Run(handler).Code);
        Assert.Equal(ExitCodes.NotChecked, Run(handler, "--results", root.Combine("missing")).Code);

        Results(Case("D", "Passed", ""));
        var (code, _, error) = Run(handler, "--results", root.Combine("results"));
        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("Nothing to import", error, StringComparison.Ordinal);
    }

    private string Trace(string name, string text)
    {
        var path = root.Combine("traces", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("trace.trace").Open());
        writer.Write(text);
        return path;
    }
}
