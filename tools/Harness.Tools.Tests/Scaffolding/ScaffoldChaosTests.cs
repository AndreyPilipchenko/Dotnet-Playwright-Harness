using System.Text.RegularExpressions;

namespace Harness.Tools.Tests.Scaffolding;

/// <summary>
/// <c>scaffold-chaos</c> renders the optional chaos layer: Chaos Toolkit experiments for the targets
/// the user chose, the control that fails a run whose tests failed before any fault, and a workflow
/// that runs only by hand. It is never part of <c>scaffold</c>, because a run breaks an environment.
/// </summary>
public partial class ScaffoldChaosTests
{
    private static readonly string[] Common =
    [
        ".github/workflows/chaos.yml",
        "chaos/.gitignore",
        "chaos/controls/baseline_gate.py",
        "chaos/requirements.txt",
    ];

    private static readonly Dictionary<string, string[]> Experiments = new()
    {
        ["docker"] = ["chaos/experiments/docker-stop.yaml"],
        ["kubernetes"] = ["chaos/experiments/kubernetes-pods.yaml"],
        ["toxiproxy"] = ["chaos/experiments/toxiproxy-latency.yaml", "chaos/experiments/toxiproxy-timeout.yaml"],
    };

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
        var code = Cli.Run(["scaffold-chaos", .. args], io.In, io.Out, io.Err);
        return (code, io.Out.ToString(), io.Err.ToString());
    }

    private static (int Code, string Out, string Err) Scaffold(TempDir dir, string targets = "docker,kubernetes,toxiproxy") =>
        Run("--root", dir.Path, "--templates", Templates, "--targets", targets);

    private static string Read(TempDir dir, string file) => File.ReadAllText(dir.Combine(file)).ReplaceLineEndings("\n");

    private static IEnumerable<string> AllExperiments => Experiments.Values.SelectMany(e => e);

    private static string Workflow(TempDir dir) => Read(dir, ".github/workflows/chaos.yml");

    [Fact]
    public void UnknownOption_IsAUsageError() =>
        Assert.Equal(ExitCodes.Usage, Run("--nope", "x").Code);

    [Fact]
    public void WithoutTargets_ItIsAUsageError_NamingThem()
    {
        using var dir = Project();

        var (code, _, err) = Run("--root", dir.Path, "--templates", Templates);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("docker, kubernetes, toxiproxy", err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dir.Combine("chaos")));
    }

    [Fact]
    public void WithoutAnInstalledHarness_ItSaysSo_AndWritesNothing()
    {
        using var dir = new TempDir();

        var (code, _, err) = Scaffold(dir);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("setup", err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dir.Combine("chaos")));
    }

    [Theory]
    [InlineData("aws")]
    [InlineData("docker,docker")]
    [InlineData("Docker, docker")]
    [InlineData("")]
    [InlineData(",")]
    [InlineData("docker,,toxiproxy")]
    public void BadTargets_AreAUsageError_AndWriteNothing(string targets)
    {
        using var dir = Project();

        var (code, _, err) = Scaffold(dir, targets);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains("docker, kubernetes, toxiproxy", err, StringComparison.Ordinal);
        Assert.False(Directory.Exists(dir.Combine("chaos")));
    }

    [Theory]
    [InlineData("docker")]
    [InlineData("kubernetes")]
    [InlineData("toxiproxy")]
    public void OneTarget_WritesItsExperiments_AndNoOther(string target)
    {
        using var dir = Project();

        var (code, output, err) = Scaffold(dir, target);

        Assert.True(code == ExitCodes.Ok, err);
        Assert.All(Common.Concat(Experiments[target]), f =>
        {
            Assert.True(File.Exists(dir.Combine(f)), f);
            Assert.Contains(f, output, StringComparison.Ordinal);
        });
        Assert.All(AllExperiments.Except(Experiments[target]), f => Assert.False(File.Exists(dir.Combine(f)), f));
    }

    [Fact]
    public void Targets_AreTrimmedAndLowerCased()
    {
        using var dir = Project();

        var (code, _, err) = Scaffold(dir, " Toxiproxy , DOCKER ");

        Assert.True(code == ExitCodes.Ok, err);
        Assert.True(File.Exists(dir.Combine("chaos/experiments/docker-stop.yaml")));
        Assert.True(File.Exists(dir.Combine("chaos/experiments/toxiproxy-latency.yaml")));
    }

    [Theory]
    [InlineData("docker", "chaostoolkit-kubernetes", "chaostoolkit-toxiproxy")]
    [InlineData("kubernetes", "chaostoolkit-toxiproxy", null)]
    [InlineData("toxiproxy", "chaostoolkit-kubernetes", null)]
    public void Requirements_ArePinned_AndHoldOnlyTheChosenExtensions(string target, string absent, string? alsoAbsent)
    {
        using var dir = Project();
        Scaffold(dir, target);

        var requirements = Read(dir, "chaos/requirements.txt");

        Assert.Contains("chaostoolkit==1.21.4\n", requirements, StringComparison.Ordinal);
        Assert.Contains("chaostoolkit-addons==0.12.0\n", requirements, StringComparison.Ordinal);
        Assert.DoesNotContain(absent, requirements, StringComparison.Ordinal);
        if (alsoAbsent is not null)
        {
            Assert.DoesNotContain(alsoAbsent, requirements, StringComparison.Ordinal);
        }

        Assert.All(requirements.Split('\n').Where(l => l.StartsWith("chaostoolkit", StringComparison.Ordinal)),
            l => Assert.Matches(@"^[a-z-]+==\d+\.\d+\.\d+$", l));
    }

    [Fact]
    public void AllTargets_PinEveryExtension()
    {
        using var dir = Project();
        Scaffold(dir);

        var requirements = Read(dir, "chaos/requirements.txt");

        Assert.Contains("chaostoolkit-kubernetes==0.39.0\n", requirements, StringComparison.Ordinal);
        Assert.Contains("chaostoolkit-toxiproxy==0.3.1\n", requirements, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nunit", "\"--filter\", \"TestCategory=chaos\"")]
    [InlineData("mstest", "\"--filter\", \"TestCategory=chaos\"")]
    [InlineData("xunit", "\"--filter-trait\", \"Category=chaos\"")]
    public void EveryExperiment_RunsTheChaosCategory_OfTheTestProject(string framework, string filter)
    {
        using var dir = Project(framework);
        Scaffold(dir);

        Assert.All(AllExperiments, f =>
        {
            var text = Read(dir, f);
            Assert.Contains(filter, text, StringComparison.Ordinal);
            Assert.Contains("\"--project\", \"tests/Acme.Shop.Tests/Acme.Shop.Tests.csproj\"", text, StringComparison.Ordinal);
            Assert.Contains("\"--report-trx\", \"--results-directory\", \"TestResults/chaos\"", text, StringComparison.Ordinal);
            Assert.Contains("tolerance: 0\n", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EveryExperiment_HasADescription_ARollback_AndTheBaselineGate()
    {
        using var dir = Project();
        Scaffold(dir);

        Assert.All(AllExperiments, f =>
        {
            var text = Read(dir, f);
            Assert.Matches(@"(?m)^description: \S", text);
            Assert.Matches(@"(?m)^rollbacks:\n  - type: action\n", text);
            Assert.Contains("controls:\n  - name: baseline-gate\n    provider:\n      type: python\n      module: baseline_gate\n", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Experiments_TakeEnvironmentValuesFromTheEnvironment_AndKeepChaosPlaceholders()
    {
        using var dir = Project();
        Scaffold(dir);

        Assert.All(AllExperiments, f =>
        {
            var text = Read(dir, f);
            Assert.Contains("type: env\n", text, StringComparison.Ordinal);
            Assert.Matches(@"\$\{\w+\}", text);
            Assert.DoesNotMatch(@"\{\{", text);
            Assert.DoesNotContain("localhost", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void TheBaselineGate_FailsARunWhoseTestsFailedBeforeTheFault()
    {
        using var dir = Project();
        Scaffold(dir, "docker");

        var gate = Read(dir, "chaos/controls/baseline_gate.py");

        Assert.Contains("def after_experiment_control(", gate, StringComparison.Ordinal);
        Assert.Contains("steady_state_met", gate, StringComparison.Ordinal);
        Assert.Contains("state[\"status\"] = \"failed\"", gate, StringComparison.Ordinal);
    }

    // A docker-only install has no logzero (only the Toxiproxy extension brings it), and a gate that
    // cannot be imported stops every run. So it may import the standard library only.
    [Fact]
    public void TheBaselineGate_ImportsOnlyTheStandardLibrary()
    {
        using var dir = Project();
        Scaffold(dir, "docker");

        var imports = Read(dir, "chaos/controls/baseline_gate.py").Split('\n')
            .Where(l => l.StartsWith("import ", StringComparison.Ordinal) || l.StartsWith("from ", StringComparison.Ordinal));

        Assert.Equal(["import logging", "from typing import Any"], imports);
    }

    [Fact]
    public void TheGitignore_KeepsTheVenvAndLogsOut()
    {
        using var dir = Project();
        Scaffold(dir, "docker");

        var ignore = Read(dir, "chaos/.gitignore");

        Assert.Contains(".venv/\n", ignore, StringComparison.Ordinal);
        Assert.Contains("chaostoolkit.log\n", ignore, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWorkflow_RunsOnlyByHand_OnAChosenExperiment()
    {
        using var dir = Project();
        Scaffold(dir, "toxiproxy,docker");

        var workflow = Workflow(dir);

        Assert.Contains("on:\n  workflow_dispatch:\n", workflow, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?m)^\s+(pull_request|pull_request_target|push|schedule|workflow_run):", workflow);
        Assert.Contains("options: [toxiproxy-latency, toxiproxy-timeout, docker-stop]", workflow, StringComparison.Ordinal);
        Assert.Contains("cancel-in-progress: false", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWorkflow_ChecksTheGate_RunsWithRollbacks_ScansBeforeUploading_AndGivesTheVerdictLast()
    {
        using var dir = Project();
        Scaffold(dir, "docker");

        var workflow = Workflow(dir);
        int At(string text) => workflow.IndexOf(text, StringComparison.Ordinal);

        var gate = At("python -c \"import baseline_gate\"");
        var run = At("run --rollback-strategy always --journal-path TestResults/chaos/journal.json");
        var summary = At("ci-summary");
        var scan = At("secret-scan --path TestResults/chaos");
        var upload = At("actions/upload-artifact");
        var verdict = workflow.LastIndexOf("exit \"$CHAOS_EXIT\"", StringComparison.Ordinal);

        Assert.True(gate > 0 && gate < run && run < summary && summary < scan && scan < upload && upload < verdict, workflow);
        Assert.Contains("PYTHONUTF8: '1'", workflow, StringComparison.Ordinal);
        Assert.Contains("PYTHONPATH: chaos/controls", workflow, StringComparison.Ordinal);
        Assert.Contains("pip install -r chaos/requirements.txt", workflow, StringComparison.Ordinal);
        Assert.Contains("TRACE_DIR", workflow, StringComparison.Ordinal);
        Assert.Contains("uses: ./.github/actions/setup-harness", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWorkflow_HasLeastPrivilege_ATimeout_AndPinnedActions()
    {
        using var dir = Project();
        Scaffold(dir);

        var workflow = Workflow(dir);
        var uses = UsesLine().Matches(workflow).Select(m => m.Groups[1].Value).ToList();

        Assert.Contains("permissions:\n  contents: read\n", workflow, StringComparison.Ordinal);
        Assert.Contains("timeout-minutes:", workflow, StringComparison.Ordinal);
        Assert.Contains("actions/setup-python@v7", uses);
        Assert.All(uses, u => Assert.Matches(@"^(\./\.github/actions/[a-z-]+|actions/[a-z/-]+@v\d+)$", u));
    }

    [Fact]
    public void TheWorkflow_PassesInputsToShellsThroughTheEnvironment()
    {
        using var dir = Project();
        Scaffold(dir);

        var inRun = false;
        var indent = 0;
        foreach (var line in Workflow(dir).Split('\n'))
        {
            var trimmed = line.TrimStart();
            var current = line.Length - trimmed.Length;
            if (inRun && trimmed.Length > 0 && current <= indent)
            {
                inRun = false;
            }

            if (inRun || trimmed.StartsWith("run:", StringComparison.Ordinal) || trimmed.StartsWith("- run:", StringComparison.Ordinal))
            {
                Assert.False(line.Contains("${{", StringComparison.Ordinal), line);
            }

            if (trimmed.StartsWith("run: |", StringComparison.Ordinal))
            {
                inRun = true;
                indent = current;
            }
        }
    }

    [Fact]
    public void ExistingFiles_AreNeverOverwritten()
    {
        using var dir = Project();
        dir.Write("chaos/requirements.txt", "mine");

        var (code, _, err) = Scaffold(dir, "docker");

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("requirements.txt", err, StringComparison.Ordinal);
        Assert.Equal("mine", File.ReadAllText(dir.Combine("chaos/requirements.txt")));
        Assert.False(File.Exists(dir.Combine(".github/workflows/chaos.yml")));
    }

    [GeneratedRegex(@"(?m)^\s*(?:- )?uses:\s*(\S+)")]
    private static partial Regex UsesLine();
}
