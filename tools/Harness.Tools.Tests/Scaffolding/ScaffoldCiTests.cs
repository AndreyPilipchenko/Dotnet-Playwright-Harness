using System.Text.RegularExpressions;

namespace Harness.Tools.Tests.Scaffolding;

/// <summary>
/// <c>scaffold-ci</c> renders the GitHub Actions templates into a project, only when asked, because
/// a workflow starts running and using minutes as soon as it is pushed.
/// </summary>
public partial class ScaffoldCiTests
{
    private static readonly string[] Files =
    [
        ".github/actions/run-tests/action.yml",
        ".github/actions/setup-harness/action.yml",
        ".github/workflows/nightly.yml",
        ".github/workflows/smoke.yml",
        ".github/workflows/static-checks.yml",
    ];

    private const string Xray = ".github/workflows/xray.yml";

    private static string Templates => Path.Combine(RepoPaths.Root, "templates");

    private static TempDir Project(string framework = "nunit")
    {
        var dir = new TempDir();
        dir.Write(".harness/project.json", $$"""{ "framework": "{{framework}}", "name": "Acme.Shop", "targetFramework": "net10.0" }""");
        return dir;
    }

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var io = new Console3();
        var code = Cli.Run(["scaffold-ci", .. args], io.In, io.Out, io.Err);
        return (code, io.Out.ToString(), io.Err.ToString());
    }

    private static (int Code, string Out, string Err) Scaffold(TempDir dir) => Run("--root", dir.Path, "--templates", Templates);

    /// <summary>Every rendered file, the optional xray.yml included.</summary>
    private static string[] Rendered(TempDir dir) => [.. Files, .. File.Exists(dir.Combine(Xray)) ? [Xray] : Array.Empty<string>()];

    private static string AllText(TempDir dir) => string.Concat(Rendered(dir).Select(f => File.ReadAllText(dir.Combine(f))));

    private static void ScaffoldWithXray(TempDir dir)
    {
        Scaffold(dir);
        var (code, _, err) = Run("--root", dir.Path, "--templates", Templates, "--xray");
        Assert.True(code == ExitCodes.Ok, err);
    }

    [Fact]
    public void UnknownOption_IsAUsageError()
    {
        Assert.Equal(ExitCodes.Usage, Run("--nope", "x").Code);
    }

    [Fact]
    public void WithoutAnInstalledHarness_ItSaysSo_AndWritesNothing()
    {
        using var dir = new TempDir();

        var (code, _, err) = Scaffold(dir);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("setup", err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dir.Combine(".github")));
    }

    [Theory]
    [InlineData("{ nope")]
    [InlineData("""{ "name": "Acme.Shop" }""")]
    public void ABrokenProjectFile_IsSaid(string content)
    {
        using var dir = new TempDir();
        dir.Write(".harness/project.json", content);

        Assert.Equal(ExitCodes.Failed, Scaffold(dir).Code);
    }

    [Theory]
    [InlineData("nunit")]
    [InlineData("xunit")]
    [InlineData("mstest")]
    public void WritesEveryFile_NamingThem(string framework)
    {
        using var dir = Project(framework);

        var (code, output, err) = Scaffold(dir);

        Assert.True(code == ExitCodes.Ok, err);
        Assert.All(Files, f =>
        {
            Assert.True(File.Exists(dir.Combine(f)), f);
            Assert.Contains(f, output, StringComparison.Ordinal);
        });
        Assert.False(File.Exists(dir.Combine(Xray)));
    }

    [Theory]
    [InlineData("nunit", "filter-option: --filter", "filter-value: TestCategory=smoke")]
    [InlineData("mstest", "filter-option: --filter", "filter-value: TestCategory=smoke")]
    [InlineData("xunit", "filter-option: --filter-trait", "filter-value: Category=smoke")]
    public void TheSmokeFilter_FitsTheFramework(string framework, string option, string value)
    {
        using var dir = Project(framework);
        Scaffold(dir);

        var smoke = File.ReadAllText(dir.Combine(".github/workflows/smoke.yml"));

        Assert.Contains(option + "\n", smoke.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains(value, smoke, StringComparison.Ordinal);
    }

    [Fact]
    public void ProjectValues_AreFilledIn_AndGitHubExpressionsAreKept()
    {
        using var dir = Project();
        ScaffoldWithXray(dir);

        var text = AllText(dir);

        Assert.Contains("tests/Acme.Shop.Tests/Acme.Shop.Tests.csproj", text, StringComparison.Ordinal);
        Assert.Contains("tests/Acme.Shop.Tests/bin/Release/net10.0/playwright.ps1", text, StringComparison.Ordinal);
        Assert.Contains("${{ inputs.label }}", text, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?<!\$)\{\{", text);
    }

    [Fact]
    public void ExistingFiles_AreNeverOverwritten()
    {
        using var dir = Project();
        dir.Write(".github/workflows/smoke.yml", "mine");

        var (code, _, err) = Scaffold(dir);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("smoke.yml", err, StringComparison.Ordinal);
        Assert.Equal("mine", File.ReadAllText(dir.Combine(".github/workflows/smoke.yml")));
        Assert.False(File.Exists(dir.Combine(".github/workflows/nightly.yml")));
    }

    [Fact]
    public void Actions_ArePinned_AndComeOnlyFromGitHub()
    {
        using var dir = Project();
        ScaffoldWithXray(dir);

        var uses = UsesLine().Matches(AllText(dir)).Select(m => m.Groups[1].Value).ToList();

        Assert.NotEmpty(uses);
        Assert.All(uses, u => Assert.Matches(@"^(\./\.github/actions/[a-z-]+|actions/[a-z/-]+@v\d+)$", u));
    }

    [Fact]
    public void EveryWorkflow_HasLeastPrivilege_AndATimeout()
    {
        using var dir = Project();
        ScaffoldWithXray(dir);

        Assert.All(Rendered(dir).Where(f => f.Contains("workflows", StringComparison.Ordinal)), f =>
        {
            var text = File.ReadAllText(dir.Combine(f));
            Assert.Contains("permissions:", text, StringComparison.Ordinal);
            Assert.Contains("contents: read", text, StringComparison.Ordinal);
            Assert.Contains("timeout-minutes:", text, StringComparison.Ordinal);
            Assert.Contains("runs-on: ubuntu-latest", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Inputs_ReachShellsThroughTheEnvironment_NeverInline()
    {
        using var dir = Project();
        ScaffoldWithXray(dir);

        foreach (var file in Rendered(dir))
        {
            var inRun = false;
            var indent = 0;
            foreach (var line in File.ReadAllLines(dir.Combine(file)))
            {
                var trimmed = line.TrimStart();
                var current = line.Length - trimmed.Length;
                if (inRun && trimmed.Length > 0 && current <= indent)
                {
                    inRun = false;
                }

                if (inRun || trimmed.StartsWith("run:", StringComparison.Ordinal) || trimmed.StartsWith("- run:", StringComparison.Ordinal))
                {
                    Assert.False(line.Contains("${{", StringComparison.Ordinal), $"{file}: {line}");
                }

                if (trimmed.StartsWith("run: |", StringComparison.Ordinal))
                {
                    inRun = true;
                    indent = current;
                }
            }
        }
    }

    [Fact]
    public void TheTestRun_ChecksForSecretsBeforeUploading_AndStillReportsTheExitCode()
    {
        using var dir = Project();
        Scaffold(dir);

        var action = File.ReadAllText(dir.Combine(".github/actions/run-tests/action.yml"));
        var scan = action.IndexOf("secret-scan", StringComparison.Ordinal);
        var upload = action.IndexOf("actions/upload-artifact", StringComparison.Ordinal);
        var verdict = action.LastIndexOf("exit \"$TEST_EXIT\"", StringComparison.Ordinal);

        Assert.True(scan > 0 && scan < upload && upload < verdict, action);
        Assert.Contains("--report-trx", action, StringComparison.Ordinal);
        Assert.Contains("TRACE_DIR", action, StringComparison.Ordinal);
        Assert.Contains("ci-summary", action, StringComparison.Ordinal);
    }

    private static string Nightly(TempDir dir) => File.ReadAllText(dir.Combine(".github/workflows/nightly.yml"));

    private static string Smoke(TempDir dir) => File.ReadAllText(dir.Combine(".github/workflows/smoke.yml"));

    [Fact]
    public void Default_RendersAChromiumOnlyNightlyMatrix()
    {
        using var dir = Project();

        var (code, _, err) = Scaffold(dir);

        Assert.True(code == ExitCodes.Ok, err);
        Assert.Contains("browser: [chromium]", Nightly(dir), StringComparison.Ordinal);
        Assert.Contains("BROWSER: chromium", Smoke(dir), StringComparison.Ordinal);
    }

    [Fact]
    public void Browsers_RenderTheMatrixInOrder()
    {
        using var dir = Project();

        var (code, _, err) = Run("--root", dir.Path, "--templates", Templates, "--browsers", "webkit,firefox");

        Assert.True(code == ExitCodes.Ok, err);
        Assert.Contains("browser: [webkit, firefox]", Nightly(dir), StringComparison.Ordinal);
    }

    [Fact]
    public void Browsers_AreTrimmedAndLowerCased()
    {
        using var dir = Project();

        var (code, _, err) = Run("--root", dir.Path, "--templates", Templates, "--browsers", " Firefox , WEBKIT ");

        Assert.True(code == ExitCodes.Ok, err);
        Assert.Contains("browser: [firefox, webkit]", Nightly(dir), StringComparison.Ordinal);
    }

    [Fact]
    public void Smoke_RunsOnTheFirstBrowser()
    {
        using var dir = Project();

        Run("--root", dir.Path, "--templates", Templates, "--browsers", "firefox,chromium");

        var smoke = Smoke(dir);
        Assert.Contains("BROWSER: firefox", smoke, StringComparison.Ordinal);
        Assert.Contains("browser: firefox", smoke, StringComparison.Ordinal);
        Assert.DoesNotContain("chromium", smoke, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("edge")]
    [InlineData("chromium,chromium")]
    [InlineData("Chromium, chromium")]
    [InlineData("")]
    [InlineData(",")]
    [InlineData("chromium,,firefox")]
    public void BadBrowsers_AreAUsageError_AndWriteNothing(string browsers)
    {
        using var dir = Project();

        var (code, _, err) = Run("--root", dir.Path, "--templates", Templates, "--browsers", browsers);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("chromium, firefox, webkit", err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dir.Combine(".github")));
    }

    [Fact]
    public void Nightly_IsAFailSlowMatrix_WithOneArtifactPerBrowser()
    {
        using var dir = Project();
        Run("--root", dir.Path, "--templates", Templates, "--browsers", "chromium,firefox,webkit");

        var nightly = Nightly(dir);

        Assert.Contains("fail-fast: false", nightly, StringComparison.Ordinal);
        Assert.Contains("BROWSER: ${{ matrix.browser }}", nightly, StringComparison.Ordinal);
        Assert.Contains("browser: ${{ matrix.browser }}", nightly, StringComparison.Ordinal);
        Assert.Contains("label: regression-${{ matrix.browser }}", nightly, StringComparison.Ordinal);
    }

    // Proof run 46264655233: download-artifact put a lone matching artifact straight into artifacts/, so a
    // one-browser nightly found no results. gh run download -p always makes a folder per artifact.
    [Fact]
    public void Reports_PassOneRunPerChosenBrowser_EvenOneWithoutResults()
    {
        // Review finding: looping over the downloaded folders dropped a browser whose job failed before uploading.
        // Looping over the chosen browsers keeps it, and the dashboard says "No results from: regression-<browser>".
        using var dir = Project();
        Run("--root", dir.Path, "--templates", Templates, "--browsers", "chromium,webkit");

        var nightly = Nightly(dir).ReplaceLineEndings("\n");

        Assert.Contains("gh run download \"$GITHUB_RUN_ID\" -R \"$GITHUB_REPOSITORY\" -p 'results-regression-*' -D artifacts", nightly, StringComparison.Ordinal);
        Assert.Contains("actions: read", nightly, StringComparison.Ordinal);
        Assert.DoesNotContain("download-artifact", nightly, StringComparison.Ordinal);
        Assert.Contains("for browser in chromium webkit; do", nightly, StringComparison.Ordinal);
        Assert.Contains("runs+=(--run \"regression-$browser=artifacts/results-regression-$browser\")", nightly, StringComparison.Ordinal);
        Assert.DoesNotContain("artifacts/results-regression-*/", nightly, StringComparison.Ordinal);
        Assert.Contains("dashboard \"${runs[@]}\" --out site/index.html", nightly, StringComparison.Ordinal);
        Assert.Contains("tracker --results artifacts --out site/tracker.html", nightly, StringComparison.Ordinal);
        Assert.DoesNotContain("name: results-regression\n", nightly, StringComparison.Ordinal);
    }

    [Fact]
    public void Install_KeepsWithDeps()
    {
        using var dir = Project();
        Scaffold(dir);

        var setup = File.ReadAllText(dir.Combine(".github/actions/setup-harness/action.yml"));

        Assert.Contains("playwright.ps1 install --with-deps $env:PLAYWRIGHT_BROWSER", setup, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticChecks_CancelASupersededRunOfTheSamePullRequest()
    {
        using var dir = Project();
        Scaffold(dir);

        var checks = File.ReadAllText(dir.Combine(".github/workflows/static-checks.yml")).ReplaceLineEndings("\n");

        Assert.Contains("concurrency:\n  group: ${{ github.workflow }}-${{ github.ref }}\n  cancel-in-progress: true\n", checks, StringComparison.Ordinal);
    }

    [Fact]
    public void Xray_AddsOnlyTheImportWorkflow_ToAProjectWithCi()
    {
        using var dir = Project();
        Scaffold(dir);

        var (code, output, err) = Run("--root", dir.Path, "--templates", Templates, "--xray");

        Assert.True(code == ExitCodes.Ok, err);
        Assert.Contains(Xray, output, StringComparison.Ordinal);
        Assert.DoesNotContain("nightly.yml", output, StringComparison.Ordinal);
        var xray = File.ReadAllText(dir.Combine(Xray));
        var nightlyName = File.ReadAllLines(dir.Combine(".github/workflows/nightly.yml")).Single(l => l.StartsWith("name: ", StringComparison.Ordinal))["name: ".Length..];
        Assert.Contains($"workflows: [{nightlyName}]", xray, StringComparison.Ordinal);
        Assert.Contains("NIGHTLY_RUN_ID: ${{ github.event.workflow_run.id }}", xray, StringComparison.Ordinal);
        Assert.Contains("actions: read", xray, StringComparison.Ordinal);
        Assert.Contains("gh run download \"$NIGHTLY_RUN_ID\" -R \"$GITHUB_REPOSITORY\" -p 'results-regression-*' -D artifacts", xray, StringComparison.Ordinal);
        Assert.DoesNotContain("download-artifact", xray, StringComparison.Ordinal);
        Assert.Contains("secret-scan --path artifacts --forbid-env ATLASSIAN_API_TOKEN,XRAY_CLIENT_SECRET", xray, StringComparison.Ordinal);
        Assert.Contains("xray-import --results", xray, StringComparison.Ordinal);
        Assert.True(xray.IndexOf("secret-scan", StringComparison.Ordinal) < xray.IndexOf("xray-import --results", StringComparison.Ordinal), "the scan runs before the import");
        foreach (var name in new[] { "ATLASSIAN_SITE", "ATLASSIAN_EMAIL", "ATLASSIAN_API_TOKEN", "XRAY_CLIENT_ID", "XRAY_CLIENT_SECRET" })
        {
            Assert.Contains($"{name}: ${{{{ secrets.{name} }}}}", xray, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Xray_WithoutTheNightlyWorkflow_IsRefused_AndWritesNothing()
    {
        using var dir = Project();

        var (code, _, err) = Run("--root", dir.Path, "--templates", Templates, "--xray");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("nightly.yml", err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dir.Combine(".github")));
    }

    [Fact]
    public void Xray_WithBrowsers_IsAUsageError()
    {
        Assert.Equal(ExitCodes.Usage, Run("--xray", "--browsers", "chromium").Code);
    }

    [GeneratedRegex(@"(?m)^\s*(?:- )?uses:\s*(\S+)")]
    private static partial Regex UsesLine();
}
