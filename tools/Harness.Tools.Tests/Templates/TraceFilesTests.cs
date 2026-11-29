using HarnessTemplates.Framework.Utils;

namespace Harness.Tools.Tests.Templates;

/// <summary>
/// Runs the skeleton's real TraceFiles.cs. Parallel tests save traces at the same time, so two
/// different tests (or data rows) must never get the same file: a shared file once left a trace
/// that could be neither masked nor deleted.
/// </summary>
public class TraceFilesTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "harness-trace-files-tests");

    private static string PathFor(string testName)
    {
        // Only TraceFiles reads TRACE_DIR in this assembly, and every test sets the same value.
        Environment.SetEnvironmentVariable("TRACE_DIR", Folder);
        return TraceFiles.PathFor(testName);
    }

    [Fact]
    public void PathFor_DataRowsThatDifferOnlyInPunctuation_GetDifferentFiles() =>
        Assert.NotEqual(PathFor("Acme.Ui.Par1Tests.RowsAsync(\"a b\")"), PathFor("Acme.Ui.Par1Tests.RowsAsync(\"a_b\")"));

    [Fact]
    public void PathFor_TheSameTest_GetsTheSameFileEveryRun() =>
        Assert.Equal(PathFor("Acme.Ui.LoginTests.ShowsErrorAsync"), PathFor("Acme.Ui.LoginTests.ShowsErrorAsync"));

    [Fact]
    public void PathFor_KeepsTheReadableName_ThenAShortFingerprint()
    {
        var file = Path.GetFileName(PathFor("Acme.Ui.Par1Tests.RowsAsync(\"a b\")"));

        Assert.Matches(@"^Acme\.Ui\.Par1Tests\.RowsAsync__a_b__-[0-9a-f]{8}\.zip$", file);
        Assert.Equal(Folder, Path.GetDirectoryName(PathFor("x")));
    }

    [Fact]
    public void PathFor_ALongDataRow_IsShortened_AndStaysUnique()
    {
        var first = PathFor("Acme.Ui.ImportTests.ImportsAsync(\"" + new string('a', 400) + "1\")");
        var second = PathFor("Acme.Ui.ImportTests.ImportsAsync(\"" + new string('a', 400) + "2\")");

        Assert.NotEqual(first, second);
        Assert.True(Path.GetFileName(first).Length <= 120, Path.GetFileName(first));
    }
}
