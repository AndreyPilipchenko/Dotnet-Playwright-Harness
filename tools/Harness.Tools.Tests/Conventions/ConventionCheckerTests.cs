using System.Diagnostics;
using System.Text.Json.Nodes;
using Harness.Tools.Conventions;
using Harness.Tools.Scaffolding;
using Harness.Tools.Tests.Hooks;
using static Harness.Tools.Tests.Conventions.ConventionHost;

namespace Harness.Tools.Tests.Conventions;

public class ConventionCheckerTests
{
    private const string HardWait = "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(100);{0}\n    }\n}";

    private static string WithWait(string comment) => HardWait.Replace("{0}", comment, StringComparison.Ordinal);

    // ── exemptions ───────────────────────────────────────────────────────

    [Fact]
    public void Exemption_OnTheSameLine_WithAReason_Suppresses()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(" // conventions-ok: the widget animates for 100 ms"));

        Assert.DoesNotContain(host.FindingsFor(PagePath), f => f.Rule == "no-hard-wait");
    }

    [Fact]
    public void Exemption_OnTheLineAbove_Suppresses()
    {
        using var host = new ConventionHost().Write(PagePath,
            "class LoginPage\n{\n    async Task XAsync()\n    {\n        // conventions-ok: the widget animates for 100 ms\n        await Task.Delay(100);\n    }\n}");

        Assert.DoesNotContain(host.FindingsFor(PagePath), f => f.Rule == "no-hard-wait");
    }

    [Fact]
    public void Exemption_WithoutAReason_DoesNotSuppress()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(" // conventions-ok"));

        Assert.Contains(host.FindingsFor(PagePath), f => f.Rule == "no-hard-wait");
    }

    [Fact]
    public void Exemption_NeverSuppressesASecret()
    {
        var strong = "ABC123abc456" + "def789ghijklmnop=";
        using var host = new ConventionHost().Write(PagePath,
            "class LoginPage\n{\n    private const string Password = \"" + strong + "\"; // conventions-ok: test only\n}");

        Assert.Contains(host.FindingsFor(PagePath), f => f.Rule == "secret-literal");
    }

    // ── baseline ─────────────────────────────────────────────────────────

    [Fact]
    public void Baseline_TurnsKnownFindingsIntoLegacy_ButNotNewOnes()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));
        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());
        Assert.True(File.Exists(host.Root.Combine(".harness", "conventions-baseline.json")));

        var report = host.Check();
        Assert.All(report.Findings.Where(f => f.Rule == "no-hard-wait"), f => Assert.True(f.Legacy));

        host.Write(PagePath, "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(100);\n        await Task.Delay(200);\n    }\n}");
        Assert.Contains(host.Check().Findings, f => f.Rule == "no-hard-wait" && !f.Legacy && f.Line == 6);
    }

    [Fact]
    public void Baseline_AnEditedLegacyLine_StaysLegacy()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));
        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());

        host.Write(PagePath, "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(250);\n    }\n}");

        var report = host.Check();
        Assert.All(report.Findings.Where(f => f.Rule == "no-hard-wait"), f => Assert.True(f.Legacy));
        Assert.Equal(0, report.FixedCount);
    }

    [Fact]
    public void Baseline_AnEditedLineAndANewOne_OnlyTheExtraIsNew()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));
        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());

        host.Write(PagePath, "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(250);\n        await Task.Delay(300);\n    }\n}");

        var waits = host.Check().Findings.Where(f => f.Rule == "no-hard-wait").ToList();
        Assert.Equal(2, waits.Count);
        Assert.Single(waits, f => !f.Legacy);
    }

    [Fact]
    public void Baseline_AnotherFilesLeftoverEntry_DoesNotCoverANewFinding()
    {
        const string otherPage = "src/Acme.Framework/Pages/CartPage.cs";
        using var host = new ConventionHost().Write(otherPage, WithWait(string.Empty).Replace("LoginPage", "CartPage", StringComparison.Ordinal));
        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());

        host.Write(otherPage, "class CartPage\n{\n}");
        host.Write(PagePath, WithWait(string.Empty));

        Assert.Contains(host.Check().Findings, f => f.Rule == "no-hard-wait" && f.File == PagePath && !f.Legacy);
    }

    [Fact]
    public void Baseline_RefusesToRecordSecrets()
    {
        var strong = "ABC123abc456" + "def789ghijklmnop=";
        using var host = new ConventionHost().Write(PagePath, "class LoginPage\n{\n    private const string Password = \"" + strong + "\";\n}");

        Assert.Throws<ConventionException>(() => ConventionChecker.WriteBaseline(host.Root.Path, host.Check()));
    }

    // ── backlog (.harness/migration.md) ──────────────────────────────────

    private static string Backlog(ConventionHost host) => File.ReadAllText(host.Root.Combine(".harness", "migration.md"));

    [Fact]
    public void Baseline_WritesTheBacklog_ByRule_MostFindingsFirst()
    {
        using var host = new ConventionHost().Write(PagePath,
            "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(100);\n        await Task.Delay(200);\n    }\n\n    async Task Y()\n    {\n    }\n}");
        var report = host.Check();
        var byRule = report.Findings.GroupBy(f => f.Rule).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        Assert.True(byRule.Count >= 2, "the fixture should hit two rules");

        ConventionChecker.WriteBaseline(host.Root.Path, report);

        var text = Backlog(host);
        var rows = byRule.Select(g => text.IndexOf($"| `{g.Key}` |", StringComparison.Ordinal)).ToList();
        Assert.All(rows, i => Assert.True(i >= 0));
        Assert.Equal(rows.Order(), rows);
        Assert.Contains("| `no-hard-wait` | FAIL | 2 | 1 |", text, StringComparison.Ordinal);
        Assert.Contains("## no-hard-wait (2)", text, StringComparison.Ordinal);
        Assert.Contains(ConventionRules.ById("no-hard-wait").Why, text, StringComparison.Ordinal);
        Assert.Contains($"- `{PagePath}:5`", text, StringComparison.Ordinal);
        Assert.Contains($"- `{PagePath}:6`", text, StringComparison.Ordinal);
    }

    private const string HardWaitPage = "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(100);\n    }\n}";

    [Fact]
    public void Baseline_NothingUndecided_HasNoUndecidedSection()
    {
        using var host = new ConventionHost().Write(PagePath, HardWaitPage);

        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());

        Assert.DoesNotContain("Undecided", Backlog(host), StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_ListsUndecidedRulesAndProfileEntries_BeforeTheTable()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "conventions": { "undecided": ["async-naming", "no-locator-in-test"] } }""")
            .Write(".harness/project-profile.md", "### Helpers live in Tests\n- Section: 3\n- Decision: later\n- Example: `Waits`\n\n### Pages have no suffix\n- Section: 2\n- Decision: keep\n- Example: `Login`\n")
            .Write(PagePath, "class LoginPage\n{\n    async Task X()\n    {\n    }\n}");

        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());

        var text = Backlog(host);
        var undecided = text.IndexOf("## Undecided", StringComparison.Ordinal);
        Assert.True(undecided >= 0 && undecided < text.IndexOf("| Rule |", StringComparison.Ordinal));
        Assert.Contains("- `async-naming`: 1 finding", text, StringComparison.Ordinal);
        Assert.Contains("- `no-locator-in-test`: 0 findings", text, StringComparison.Ordinal);
        Assert.Contains("- Profile: Helpers live in Tests", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Pages have no suffix", text, StringComparison.Ordinal);
        Assert.Contains("| `async-naming` |", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_InvalidProfile_IsRefused_AndWritesNothing()
    {
        using var host = new ConventionHost()
            .Write(".harness/project-profile.md", "### X\n- Section: 4\n- Decision: keep\n- Example: y\n")
            .Write(PagePath, HardWaitPage);

        var ex = Assert.Throws<ConventionException>(() => ConventionChecker.WriteBaseline(host.Root.Path, host.Check()));

        Assert.Contains("project-profile.md line 2", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(host.Root.Combine(".harness", "migration.md")));
        Assert.False(File.Exists(host.Root.Combine(".harness", "conventions-baseline.json")));
    }

    [Fact]
    public void Baseline_UnreadableProfile_IsRefused_WithAMessage()
    {
        using var host = new ConventionHost()
            .Write(".harness/project-profile.md", "### X\n- Section: 2\n- Decision: keep\n- Example: y\n")
            .Write(PagePath, HardWaitPage);
        using var held = new FileStream(host.Root.Combine(".harness", "project-profile.md"), FileMode.Open, FileAccess.Read, FileShare.None);

        var ex = Assert.Throws<ConventionException>(() => ConventionChecker.WriteBaseline(host.Root.Path, host.Check()));

        Assert.Contains("project-profile.md", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(host.Root.Combine(".harness", "migration.md")));
    }

    [Fact]
    public void Baseline_WithNoFindings_WritesABacklogThatSaysSo()
    {
        using var host = new ConventionHost().Write(PagePath, "class LoginPage\n{\n}");
        var report = host.Check();
        Assert.Empty(report.Findings);

        ConventionChecker.WriteBaseline(host.Root.Path, report);

        Assert.Contains("No legacy findings.", Backlog(host), StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_Rerun_RewritesTheBacklog()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));
        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());
        host.Write(PagePath, "class LoginPage\n{\n}");

        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());

        Assert.DoesNotContain("no-hard-wait", Backlog(host), StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_Refused_WritesNoBacklog()
    {
        var strong = "ABC123abc456" + "def789ghijklmnop=";
        using var host = new ConventionHost().Write(PagePath, "class LoginPage\n{\n    private const string Password = \"" + strong + "\";\n}");

        Assert.Throws<ConventionException>(() => ConventionChecker.WriteBaseline(host.Root.Path, host.Check()));

        Assert.False(File.Exists(host.Root.Combine(".harness", "migration.md")));
        Assert.False(File.Exists(host.Root.Combine(".harness", "conventions-baseline.json")));
    }

    [Fact]
    public void Cli_WriteBaseline_NamesTheBacklog()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));

        var (code, output, _) = Cli("--root", host.Root.Path, "--write-baseline");

        Assert.Equal(0, code);
        Assert.Contains("migration.md", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Baseline_RefusesAPartialScan()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));

        Assert.Throws<ConventionException>(() => ConventionChecker.WriteBaseline(host.Root.Path, host.Check(PagePath)));
    }

    [Fact]
    public void Baseline_WithMalformedEntries_IsAnError()
    {
        using var host = new ConventionHost()
            .Write(PagePath, WithWait(string.Empty))
            .Write(".harness/conventions-baseline.json", "{ \"entries\": [ { \"rule\": \"x\" } ] }");

        Assert.Throws<ConventionException>(() => host.Check());
    }

    // ── scope ────────────────────────────────────────────────────────────

    [Fact]
    public void ZeroFiles_IsAnError_NotAPass()
    {
        using var host = new ConventionHost().Write("README.md", "x");

        Assert.Throws<ConventionException>(() => host.Check());
    }

    [Fact]
    public void Files_OutsideTheRoot_OrOutsideALayer_AreRejected()
    {
        using var host = new ConventionHost().Write(PagePath, "class LoginPage { }").Write("tools/x.cs", "class X { }");

        Assert.Throws<ConventionException>(() => host.Check("tools/x.cs"));
        Assert.Throws<ConventionException>(() => host.Check("../elsewhere/x.cs"));
    }

    [Fact]
    public void FullScan_SkipsBuildOutput()
    {
        using var host = new ConventionHost()
            .Write(PagePath, "class LoginPage { }")
            .Write("src/Acme.Framework/obj/Debug/Generated.cs", "class G { void X() { Thread.Sleep(1); } }");

        Assert.DoesNotContain(host.Check().Findings, f => f.File.Contains("/obj/", StringComparison.Ordinal));
    }

    [Fact]
    public void Changed_ChecksOnlyFilesChangedSinceTheBase()
    {
        using var host = new ConventionHost()
            .Write(PagePath, "class LoginPage { }")
            .Write(ApiPath, "class UsersApi { }");
        Git(host.Root.Path, "init", "-q");
        Git(host.Root.Path, "add", ".");
        Git(host.Root.Path, "-c", "user.email=t@example.com", "-c", "user.name=t", "commit", "-q", "-m", "base");
        host.Write(ApiPath, "class UsersApi\n{\n    void X() => Thread.Sleep(1);\n}");

        var report = ConventionChecker.Run(host.Root.Path, files: null, changedSince: "HEAD");

        Assert.Equal(1, report.FileCount);
        Assert.Contains(report.Findings, f => f.File == ApiPath && f.Rule == "no-hard-wait");
    }

    // ── command line ─────────────────────────────────────────────────────

    private static (int Code, string Out, string Err) Cli(params string[] args)
    {
        var io = new Console3();
        var code = Harness.Tools.Cli.Run(["check-conventions", .. args], io.In, io.Out, io.Err);
        return (code, io.Out.ToString(), io.Err.ToString());
    }

    [Fact]
    public void Cli_NewFailure_Exits1_AndPrintsIt()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));

        var (code, output, _) = Cli("--root", host.Root.Path);

        Assert.Equal(1, code);
        Assert.Contains("FAIL  " + PagePath + ":5  [no-hard-wait]", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_OnlyWarnings_Exits0_UnlessFailOnWarn()
    {
        using var host = new ConventionHost().Write(TestPath, "class LoginTests\n{\n    async Task XAsync() => await Page.GotoAsync(\"/\");\n}");

        Assert.Equal(0, Cli("--root", host.Root.Path, "--files", TestPath).Code);
        Assert.Equal(1, Cli("--root", host.Root.Path, "--files", TestPath, "--fail-on-warn").Code);
    }

    [Fact]
    public void Cli_Json_ListsFailuresAndWarnings()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));

        var (_, output, _) = Cli("--root", host.Root.Path, "--json");

        var json = JsonNode.Parse(output)!;
        Assert.Equal(1, json["files"]!.GetValue<int>());
        Assert.Equal("no-hard-wait", json["fail"]![0]!["rule"]!.GetValue<string>());
        Assert.NotNull(json["warn"]);
    }

    [Fact]
    public void Cli_ZeroFiles_Exits2()
    {
        using var host = new ConventionHost().Write("README.md", "x");

        var (code, _, err) = Cli("--root", host.Root.Path);

        Assert.Equal(2, code);
        Assert.Contains("no C# files", err, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--root")]
    [InlineData("--files", "a.cs", "--changed")]
    [InlineData("--base-ref", "main")]
    public void Cli_BadArguments_ExitUsage(params string[] args)
    {
        Assert.Equal(ExitCodes.Usage, Cli(args).Code);
    }

    [Fact]
    public void Cli_ListRules_PrintsEveryRule()
    {
        var (code, output, _) = Cli("--list-rules");

        Assert.Equal(0, code);
        Assert.All(ConventionRules.All, r => Assert.Contains(r.Id, output, StringComparison.Ordinal));
    }

    [Fact]
    public void Cli_ListRules_MarksLockedRules()
    {
        var lines = Cli("--list-rules").Out.Split('\n');

        Assert.Contains(lines, l => l.StartsWith("no-hard-wait ", StringComparison.Ordinal) && l.Contains("LOCKED", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("async-naming ", StringComparison.Ordinal) && !l.Contains("LOCKED", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("no-hard-wait", "hard")]
    [InlineData("async-naming", "style")]
    [InlineData("no-locator-in-test", "architecture")]
    [InlineData("test-logic", "anti-pattern")]
    public void Cli_ListRules_ShowsEachRulesGroup(string rule, string group)
    {
        var line = Cli("--list-rules").Out.Split('\n').Single(l => l.StartsWith(rule + " ", StringComparison.Ordinal));

        Assert.Contains($" {group} ", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_ListRules_ShowsThisProjectsSeverity()
    {
        using var dir = new TempDir();
        dir.Write(".harness/project.json", """{ "conventions": { "rules": { "timeout-literal": "off", "test-logic": "warn" } } }""");

        var lines = Cli("--list-rules", "--root", dir.Path).Out.Split('\n');

        Assert.Matches(@"^timeout-literal\s+OFF\s", lines.Single(l => l.StartsWith("timeout-literal ", StringComparison.Ordinal)));
        Assert.Matches(@"^test-logic\s+WARN\s", lines.Single(l => l.StartsWith("test-logic ", StringComparison.Ordinal)));
        Assert.Matches(@"^no-hard-wait\s+FAIL\s", lines.Single(l => l.StartsWith("no-hard-wait ", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("""{ "framework": 5 }""", "\"framework\"")]
    [InlineData("""{ "conventions": { "categories": "smoke" } }""", "\"conventions.categories\"")]
    public void Cli_MalformedProjectJson_Exits2_NamingTheEntry(string json, string named)
    {
        using var host = new ConventionHost().Write(PagePath, "class LoginPage { }");
        host.Write(".harness/project.json", json);

        var (code, _, err) = Cli("--root", host.Root.Path);

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains(named, err, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_ListRules_InvalidProjectJson_Exits2()
    {
        using var dir = new TempDir();
        dir.Write(".harness/project.json", """{ "conventions": { "rules": 5 } }""");

        var (code, _, err) = Cli("--list-rules", "--root", dir.Path);

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("conventions.rules", err, StringComparison.Ordinal);
    }

    // The settings errors say "See check-conventions --list-rules", so the list must still come out.
    [Fact]
    public void Cli_ListRules_UnknownRuleId_StillListsTheRules()
    {
        using var dir = new TempDir();
        dir.Write(".harness/project.json", """{ "conventions": { "rules": { "no-such-rule": "off" } } }""");

        var (code, output, err) = Cli("--list-rules", "--root", dir.Path);

        Assert.Equal(ExitCodes.NotChecked, code);
        Assert.Contains("no-such-rule", err, StringComparison.Ordinal);
        Assert.All(ConventionRules.All, r => Assert.Contains(r.Id, output, StringComparison.Ordinal));
    }

    // ── conventions.rules and conventions.names ──────────────────────────

    private const string UnsuffixedTest = "public class LoginTests\n{\n    [Test]\n    public async Task LogsIn()\n    {\n        await loginPage.VerifySignedInAsync();\n    }\n\n    private Task Helper() => Task.CompletedTask;\n}";

    private static ConventionHost WithConventions(string conventions) =>
        new ConventionHost().Write(".harness/project.json", $$"""{ "framework": "nunit", "conventions": {{conventions}} }""");

    [Fact]
    public void RuleOff_DropsAFileRule()
    {
        using var host = WithConventions("""{ "rules": { "async-naming": "off" } }""").Write(TestPath, UnsuffixedTest);

        Assert.DoesNotContain(host.FindingsFor(TestPath), f => f.Rule == "async-naming");
    }

    [Fact]
    public void RuleOff_DropsARepositoryRule()
    {
        using var host = new ConventionHost().Write(TestPath, UnsuffixedTest);
        Assert.Contains(host.Check().Findings, f => f.Rule == "test-data-pairing");

        host.Write(".harness/project.json", """{ "conventions": { "rules": { "test-data-pairing": "off" } } }""");

        Assert.DoesNotContain(host.Check().Findings, f => f.Rule == "test-data-pairing");
    }

    [Fact]
    public void RuleWarn_RegradesFailures_AndTheRunPasses()
    {
        using var host = WithConventions("""{ "rules": { "async-naming": "warn", "test-data-pairing": "off" } }""").Write(TestPath, UnsuffixedTest);

        var findings = host.Check().Findings.Where(f => f.Rule == "async-naming").ToList();

        Assert.NotEmpty(findings);
        Assert.All(findings, f => Assert.Equal(Severity.Warn, f.Severity));
        Assert.Equal(0, Cli("--root", host.Root.Path).Code);
        Assert.Equal(1, Cli("--root", host.Root.Path, "--fail-on-warn").Code);
    }

    [Fact]
    public void RuleOff_AfterABaseline_JustStopsReportingIt()
    {
        using var host = new ConventionHost().Write(TestPath, UnsuffixedTest);
        ConventionChecker.WriteBaseline(host.Root.Path, host.Check());
        host.Write(".harness/project.json", """{ "conventions": { "rules": { "async-naming": "off" } } }""");

        var report = host.Check();

        Assert.DoesNotContain(report.Findings, f => f.Rule == "async-naming");
        Assert.Empty(report.NewFailures);
    }

    [Fact]
    public void InvalidConventions_Exit2_NamingTheEntry()
    {
        using var host = WithConventions("""{ "rules": { "no-hard-wait": "off" } }""").Write(TestPath, UnsuffixedTest);

        var (code, _, err) = Cli("--root", host.Root.Path);

        Assert.Equal(2, code);
        Assert.Contains("no-hard-wait", err, StringComparison.Ordinal);
    }

    [Fact]
    public void TestMethodAsyncFalse_SparesTestMethods_ButNotOtherMethods()
    {
        using var host = WithConventions("""{ "names": { "testMethodAsync": false } }""").Write(TestPath, UnsuffixedTest);

        var lines = host.FindingsFor(TestPath).Where(f => f.Rule == "async-naming").Select(f => f.Line).ToList();

        Assert.Equal([9], lines);
    }

    [Fact]
    public void TestClassSuffix_IsTheProjects()
    {
        const string Spec = "tests/Acme.Tests/Ui/LoginSpec.cs";
        using var host = WithConventions("""{ "names": { "testClassSuffix": "Spec" } }""")
            .Write(Spec, "public class LoginSpec\n{\n    [Test]\n    public Task LogsInAsync() => loginPage.VerifySignedInAsync();\n}")
            .Write(TestPath, "public class LoginTests\n{\n    [Test]\n    public Task LogsInAsync() => loginPage.VerifySignedInAsync();\n}");

        Assert.DoesNotContain(host.FindingsFor(Spec), f => f.Rule == "test-class-naming");
        Assert.Contains(host.FindingsFor(TestPath), f => f.Rule == "test-class-naming");
    }

    [Fact]
    public void TestClassSuffix_AlsoNamesTheDataFile()
    {
        const string Spec = "tests/Acme.Tests/Ui/LoginSpec.cs";
        using var host = WithConventions("""{ "names": { "testClassSuffix": "Spec" } }""")
            .Write(Spec, "public class LoginSpec\n{\n    private readonly LoginData data = TestData.Load<LoginData>(\"Login\");\n\n    [Test]\n    public Task LogsInAsync() => loginPage.VerifySignedInAsync();\n}")
            .Write("resources/testData/LoginTestData.json", "{}");

        var findings = host.Check().Findings.Where(f => f.File == Spec).Select(f => f.Rule).ToList();

        Assert.DoesNotContain("test-data-pairing", findings);
        Assert.DoesNotContain("test-data-source", findings);
    }

    [Fact]
    public void VerifyPrefix_IsTheProjects()
    {
        using var host = WithConventions("""{ "names": { "verifyPrefix": "Assert" } }""")
            .Write(TestPath, "public class LoginTests\n{\n    [Test]\n    public Task LogsInAsync() => loginPage.AssertSignedInAsync();\n\n    [Test]\n    public Task ShowsErrorAsync() => loginPage.VerifyErrorAsync();\n}")
            .Write(PagePath, "class LoginPage\n{\n    public Task AssertSavedAsync() => Expect(SavedMessage).ToBeVisibleAsync();\n\n    public Task VerifySavedAsync() => Expect(SavedMessage).ToBeVisibleAsync();\n}");

        Assert.Equal([7], host.FindingsFor(TestPath).Where(f => f.Rule == "test-without-verify").Select(f => f.Line));
        Assert.Equal([5], host.FindingsFor(PagePath).Where(f => f.Rule == "action-verify-separation").Select(f => f.Line));
    }

    [Fact]
    public void InlineAssertions_CountAsAVerify_WhenTheProjectKeepsThem()
    {
        // The test on line 4 checks with Expect; the one on line 10 only acts.
        const string Test = "public class LoginTests\n{\n    [Test]\n    public async Task LogsIn()\n    {\n        await Expect(Page).ToHaveTitleAsync(\"Shop\");\n    }\n\n    [Test]\n    public Task Clicks() => Page.ClickAsync(\"#a\");\n}";
        using var kept = WithConventions("""{ "rules": { "no-assertion-in-test": "off" } }""").Write(TestPath, Test);
        using var harness = WithConventions("""{ "rules": {} }""").Write(TestPath, Test);

        Assert.Equal([10], kept.FindingsFor(TestPath).Where(f => f.Rule == "test-without-verify").Select(f => f.Line));
        Assert.Equal([4, 10], harness.FindingsFor(TestPath).Where(f => f.Rule == "test-without-verify").Select(f => f.Line));
    }

    [Theory]
    [InlineData("""["Btn"]""", "EmailBtn", true)]
    [InlineData("""["Btn"]""", "EmailInput", false)]
    [InlineData("""[]""", "Email", true)]
    [InlineData("""[]""", "email", false)]
    public void LocatorSuffixes_AreTheProjects(string suffixes, string name, bool allowed)
    {
        using var host = WithConventions($$"""{ "names": { "locatorSuffixes": {{suffixes}} } }""")
            .Write(PagePath, $"class LoginPage\n{{\n    private ILocator {name} => _page.GetByLabel(\"Email\");\n}}");

        Assert.Equal(!allowed, host.FindingsFor(PagePath).Any(f => f.Rule == "locator-naming"));
    }

    [Fact]
    public void PostEdit_InvalidConventions_AllowsSilently()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(".harness/project.json", """{ "conventions": { "rules": { "secret-literal": "off" } } }""");
        hooks.Root.Write(PagePath, WithWait(string.Empty));

        var r = hooks.AfterEdit(PagePath);

        Assert.Equal(0, r.Code);
        Assert.Equal(string.Empty, r.Out);
        Assert.Equal(string.Empty, r.Err);
    }

    [Fact]
    public void Cli_WriteBaseline_ThenRun_ReportsLegacyOnly()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));

        Assert.Equal(0, Cli("--root", host.Root.Path, "--write-baseline").Code);
        var (code, output, _) = Cli("--root", host.Root.Path);

        Assert.Equal(0, code);
        Assert.Contains("1 legacy", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_FullScan_CountsFixedBaselineEntries_AndSuggestsDroppingThem()
    {
        using var host = new ConventionHost().Write(PagePath, WithWait(string.Empty));
        Assert.Equal(0, Cli("--root", host.Root.Path, "--write-baseline").Code);
        host.Write(PagePath, "class LoginPage\n{\n}");

        var (code, output, _) = Cli("--root", host.Root.Path);
        var (_, partial, _) = Cli("--root", host.Root.Path, "--files", PagePath);
        var (_, json, _) = Cli("--root", host.Root.Path, "--json");

        Assert.Equal(0, code);
        Assert.Contains("0 legacy, 1 fixed (--write-baseline drops fixed entries)", output, StringComparison.Ordinal);
        Assert.DoesNotContain("fixed", partial, StringComparison.Ordinal);
        Assert.Equal(1, JsonNode.Parse(json)!["fixed"]!.GetValue<int>());

        // With a new finding, rewriting the baseline would hide it, so no suggestion.
        host.Write(TestPath, "public class LoginTests\n{\n    [Test]\n    public Task LogsInAsync() => Task.Delay(100);\n}");
        var (_, dirty, _) = Cli("--root", host.Root.Path);
        Assert.Contains("1 fixed.", dirty, StringComparison.Ordinal);
    }

    // ── the scaffolded skeleton is clean ─────────────────────────────────

    [Theory]
    [InlineData("nunit")]
    [InlineData("xunit")]
    [InlineData("mstest")]
    public void ScaffoldedSkeleton_HasNoFindings(string framework)
    {
        using var dir = new TempDir();
        Scaffolder.Run(new ScaffoldOptions(framework, "Acme.Shop", "net10.0", dir.Path, RepoPaths.Templates));
        dir.Write(".harness/project.json", $"{{ \"framework\": \"{framework}\" }}");

        var report = ConventionChecker.Run(dir.Path, files: null);

        Assert.Empty(report.Findings.Select(f => $"{f.File}:{f.Line} {f.Rule}"));
        Assert.True(report.FileCount >= 4);
    }

    // ── layout from project.json ─────────────────────────────────────────

    private const string PilotLayout =
        """{ "framework": "nunit", "layout": { "framework": ["App"], "tests": ["App/Tests"] } }""";

    [Fact]
    public void FullScan_WithLayout_ChecksFilesOutsideSrcAndTests()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", PilotLayout)
            .Write("App/TestBase.cs", "public abstract class TestBase\n{\n}")
            .Write("App/Tests/CartTests.cs", "public class CartTests : TestBase\n{\n    void X()\n    {\n        Thread.Sleep(100);\n    }\n}");

        var report = host.Check();

        Assert.Equal(2, report.FileCount);
        Assert.Contains(report.Findings, f => f.Rule == "no-hard-wait" && f.File == "App/Tests/CartTests.cs");
    }

    [Fact]
    public void FullScan_LayoutMatchingNothing_Throws()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "layout": { "framework": ["Ap"], "tests": ["Ap/Tests"] } }""")
            .Write("App/Tests/CartTests.cs", "public class CartTests\n{\n}");

        var ex = Assert.Throws<ConventionException>(() => host.Check());

        Assert.Contains("Ap, Ap/Tests", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FullScan_OneLayoutEntryMatchingNothing_ThrowsNamingIt()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "layout": { "framework": ["App", "Libb"], "tests": ["App/Tests"] } }""")
            .Write("App/Tests/CartTests.cs", "public class CartTests\n{\n}")
            .Write("Lib/Helper.cs", "class Helper { }");

        var ex = Assert.Throws<ConventionException>(() => host.Check());

        Assert.Contains("Libb", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("App/Tests", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FullScan_DefaultedKeysMayMatchNothing()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "layout": { "tests": ["App/Tests"] } }""")
            .Write("App/Tests/CartTests.cs", "public class CartTests\n{\n}");

        Assert.Equal(1, host.Check().FileCount);
    }

    [Fact]
    public void FullScan_ExplicitTestDataFolderMissing_Throws()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "layout": { "tests": ["App/Tests"], "testData": "App/dta" } }""")
            .Write("App/Tests/CartTests.cs", "public class CartTests\n{\n}");

        var ex = Assert.Throws<ConventionException>(() => host.Check());

        Assert.Contains("App/dta", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Layout_WithOtherCasing_ChecksTheFileTheHookAndFullScanAgreeOn()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "layout": { "tests": ["app/tests"] } }""")
            .Write("App/Tests/CartTests.cs", "public class CartTests\n{\n    void X()\n    {\n        Thread.Sleep(100);\n    }\n}");

        Assert.Contains(host.Check().Findings, f => f.Rule == "no-hard-wait" && f.File == "App/Tests/CartTests.cs");
        Assert.Contains(host.FindingsFor("App/Tests/CartTests.cs"), f => f.Rule == "no-hard-wait");
    }

    [Fact]
    public void Run_InvalidLayout_Throws()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", """{ "layout": { "tests": ["../x"] } }""")
            .Write(PagePath, "class LoginPage { }");

        var ex = Assert.Throws<ConventionException>(() => host.Check());

        Assert.Contains("../x", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitFile_OutsideLayout_ThrowsNamingLayout()
    {
        using var host = new ConventionHost()
            .Write(".harness/project.json", PilotLayout)
            .Write("Other/A.cs", "class A { }");

        var ex = Assert.Throws<ConventionException>(() => host.Check("Other/A.cs"));

        Assert.Contains("App, App/Tests", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PostEdit_FileInLayoutTests_GivesFeedback()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(".harness/project.json", PilotLayout);
        hooks.Root.Write("App/Tests/CartTests.cs", "public class CartTests\n{\n    void X()\n    {\n        Thread.Sleep(100);\n    }\n}");

        var r = hooks.AfterEdit("App/Tests/CartTests.cs");

        Assert.Equal(2, r.Code);
        Assert.Contains("no-hard-wait", r.Err, StringComparison.Ordinal);
    }

    [Fact]
    public void PostEdit_InvalidLayout_AllowsSilently()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(".harness/project.json", """{ "layout": { "tests": ["../x"] } }""");
        hooks.Root.Write(PagePath, WithWait(string.Empty));

        var r = hooks.AfterEdit(PagePath);

        Assert.Equal(0, r.Code);
        Assert.Equal(string.Empty, r.Out);
    }

    // ── post-edit hook ───────────────────────────────────────────────────

    [Fact]
    public void PostEdit_OnAViolatingFile_GivesFeedback_WithExit2()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(PagePath, WithWait(string.Empty));

        var r = hooks.AfterEdit(PagePath);

        Assert.Equal(2, r.Code);
        Assert.Contains("no-hard-wait", r.Err, StringComparison.Ordinal);
        Assert.Contains("warn-only", r.Err, StringComparison.Ordinal);
        var entry = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllLines(hooks.StateFile("hook-events.jsonl")).Single())!;
        Assert.Equal(PagePath, entry["trigger"]!.GetValue<string>());
    }

    [Fact]
    public void PostEdit_OnACleanFile_IsSilent()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(PagePath, "namespace Acme.Framework.Pages;\n\npublic sealed class LoginPage\n{\n}\n");

        var r = hooks.AfterEdit(PagePath);

        Assert.Equal(0, r.Code);
        Assert.Equal(string.Empty, r.Err);
    }

    [Theory]
    [InlineData("docs/x.cs")]
    [InlineData("src/Acme.Framework/Pages/LoginPage.json")]
    public void PostEdit_OutsideALayerOrNotCSharp_IsSilent(string path)
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(path, "class X { void Y() => Thread.Sleep(1); }");

        var r = hooks.AfterEdit(path);

        Assert.Equal(0, r.Code);
    }

    [Fact]
    public void PostEdit_SkipsBaselinedFindings()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(PagePath, WithWait(string.Empty));
        ConventionChecker.WriteBaseline(hooks.Root.Path, ConventionChecker.Run(hooks.Root.Path, files: null));

        Assert.Equal(0, hooks.AfterEdit(PagePath).Code);
    }

    [Fact]
    public void PostEdit_AnEditedBaselinedLine_IsNotBlocked()
    {
        using var hooks = new HookTestHost();
        hooks.Root.Write(PagePath, WithWait(string.Empty));
        ConventionChecker.WriteBaseline(hooks.Root.Path, ConventionChecker.Run(hooks.Root.Path, files: null));

        hooks.Root.Write(PagePath, "class LoginPage\n{\n    async Task XAsync()\n    {\n        await Task.Delay(250);\n    }\n}");

        Assert.Equal(0, hooks.AfterEdit(PagePath).Code);
    }

    private static void Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
