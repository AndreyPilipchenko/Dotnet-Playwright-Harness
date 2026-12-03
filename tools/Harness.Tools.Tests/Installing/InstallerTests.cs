using System.Text.Json.Nodes;
using Harness.Tools.Hooks;
using Harness.Tools.Installing;

namespace Harness.Tools.Tests.Installing;

public class InstallerTests
{
    private static string Template => Path.Combine(RepoPaths.Templates, "settings.harness.json");

    private static InstallResult Install(TempDir root, string? framework = "nunit", string? name = "Acme.Shop", string? tfm = null) =>
        Installer.Run(new InstallOptions(root.Path, framework, name, tfm, Template));

    private static JsonNode Settings(TempDir root) => JsonNode.Parse(File.ReadAllText(root.Combine(".claude", "settings.json")))!;

    private static JsonNode Project(TempDir root) => JsonNode.Parse(File.ReadAllText(root.Combine(".harness", "project.json")))!;

    /// <summary>Every command handler in a settings document, with its event and matcher.</summary>
    private static List<(string Event, string? Matcher, JsonObject Handler)> Handlers(JsonNode settings) =>
        [.. (settings["hooks"]?.AsObject() ?? [])
            .SelectMany(e => e.Value!.AsArray().SelectMany(g => g!["hooks"]!.AsArray()
                .Select(h => (e.Key, g["matcher"]?.GetValue<string>(), h!.AsObject()))))];

    private static bool IsHarness(JsonObject handler) => handler.ToJsonString().Contains("Harness.Tools.dll", StringComparison.Ordinal);

    // ── the template matches the tool ────────────────────────────────────

    [Fact]
    public void Template_SendsFailedShellCommands_ToPostShell()
    {
        // Claude Code fires PostToolUseFailure, not PostToolUse, for a command that exits non-zero.
        var groups = JsonNode.Parse(File.ReadAllText(Template))!["hooks"]!["PostToolUseFailure"]!.AsArray();

        var group = Assert.Single(groups);
        Assert.Equal("Bash|PowerShell", group!["matcher"]!.GetValue<string>());
        var handler = Assert.Single(group["hooks"]!.AsArray());
        Assert.Equal("post-shell", handler!["args"]![2]!.GetValue<string>());
    }

    [Fact]
    public void Template_HasAnExecFormHandler_ForEveryHookMode()
    {
        var handlers = Handlers(JsonNode.Parse(File.ReadAllText(Template))!);

        var modes = handlers.Select(h => h.Handler["args"]!.AsArray().Select(a => a!.GetValue<string>()).ToArray()).ToList();
        Assert.All(handlers, h => Assert.Equal("dotnet", h.Handler["command"]!.GetValue<string>()));
        Assert.All(modes, args =>
        {
            Assert.Equal("${CLAUDE_PROJECT_DIR}/.harness/tools/bin/Harness.Tools.dll", args[0]);
            Assert.Equal("hook", args[1]);
        });
        Assert.Equal(HookRunner.Modes.Order(StringComparer.Ordinal), modes.Select(a => a[2]).Distinct().Order(StringComparer.Ordinal));
    }

    // ── project.json ─────────────────────────────────────────────────────

    [Fact]
    public void FreshProject_GetsProjectJson()
    {
        using var root = new TempDir();

        Install(root, "XUnit", "Acme.Shop", "net9.0");

        var project = Project(root);
        Assert.Equal("xunit", project["framework"]!.GetValue<string>());
        Assert.Equal("Acme.Shop", project["name"]!.GetValue<string>());
        Assert.Equal("net9.0", project["targetFramework"]!.GetValue<string>());
    }

    [Fact]
    public void Rerun_WithoutOptions_UsesProjectJson_AndKeepsOtherKeys()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "mstest", "name": "Acme.Shop", "targetFramework": "net10.0", "conventions": { "categories": ["smoke"] } }""");

        Install(root, framework: null, name: null);

        var project = Project(root);
        Assert.Equal("mstest", project["framework"]!.GetValue<string>());
        Assert.Equal("smoke", project["conventions"]!["categories"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Rerun_KeepsLayoutAndRunner()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "nunit", "name": "Acme.Shop", "layout": { "framework": ["App"], "tests": ["App/Tests"], "testData": "App/data" }, "runner": "vstest" }""");

        Install(root, framework: null, name: null);

        var project = Project(root);
        Assert.Equal("""{"framework":["App"],"tests":["App/Tests"],"testData":"App/data"}""", project["layout"]!.ToJsonString());
        Assert.Equal("vstest", project["runner"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{ "framework": "nunit", "layout": { "tests": ["../x"] } }""", "../x")]
    [InlineData("""{ "framework": "nunit", "runner": "nunit-console" }""", "vstest")]
    [InlineData("""{ "framework": "nunit", "runner": 1 }""", "mtp")]
    public void InvalidLayoutOrRunner_IsRefused_AndNothingIsWritten(string projectJson, string named)
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", projectJson);

        var ex = Assert.Throws<InstallException>(() => Install(root, framework: null));

        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.Equal(projectJson, File.ReadAllText(root.Combine(".harness", "project.json")));
        Assert.False(File.Exists(root.Combine(".claude", "settings.json")));
    }

    [Fact]
    public void Rerun_KeepsConventionSettings()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "nunit", "conventions": { "rules": { "no-locator-in-test": "off" }, "names": { "testMethodAsync": false } } }""");

        Install(root, framework: null);

        Assert.Equal("off", Project(root)["conventions"]!["rules"]!["no-locator-in-test"]!.GetValue<string>());
        Assert.False(Project(root)["conventions"]!["names"]!["testMethodAsync"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("""{ "rules": { "no-hard-wait": "off" } }""", "no-hard-wait")]
    [InlineData("""{ "names": { "verifyPrefix": "" } }""", "verifyPrefix")]
    [InlineData("""{ "undecided": ["secret-literal"] }""", "secret-literal")]
    public void InvalidConventionSettings_AreRefused_AndNothingIsWritten(string conventions, string named)
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", $$"""{ "framework": "nunit", "conventions": {{conventions}} }""");

        var ex = Assert.Throws<InstallException>(() => Install(root, framework: null));

        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(root.Combine(".claude", "settings.json")));
    }

    [Fact]
    public void ChangingTheFramework_OfAnInstalledProject_IsRefused()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "mstest", "name": "Acme.Shop" }""");

        var ex = Assert.Throws<InstallException>(() => Install(root, "nunit"));
        Assert.Contains("mstest", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FreshProject_WithoutAFramework_IsRefused()
    {
        using var root = new TempDir();

        Assert.Throws<InstallException>(() => Install(root, framework: null));
    }

    [Fact]
    public void InvalidName_IsRefused()
    {
        using var root = new TempDir();

        Assert.Throws<InstallException>(() => Install(root, name: "1-bad name"));
    }

    [Theory]
    [InlineData("acme-shop", "AcmeShop")]
    [InlineData("my shop.e2e tests", "MyShop.E2eTests")]
    [InlineData("2024-app", "_2024App")]
    [InlineData("---", "Tests")]
    public void DefaultName_ComesFromTheFolderName(string folder, string expected)
    {
        Assert.Equal(expected, Installer.DefaultName(folder));
    }

    // ── a project that already has Playwright tests ──────────────────────

    private static void TestProject(TempDir root, string path, string framework = "NUnit", string tfm = "<TargetFramework>net8.0</TargetFramework>") =>
        root.Write(path, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>{tfm}</PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.Playwright" Version="1.0.0" />
                <PackageReference Include="{framework}" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """);

    private static bool ProjectJsonExists(TempDir root) => File.Exists(root.Combine(".harness", "project.json"));

    [Fact]
    public void ExistingProject_FirstInstall_RecordsItsFrameworkTfmAndRunner()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");

        var result = Install(root, framework: null);

        var project = Project(root);
        Assert.Equal("nunit", project["framework"]!.GetValue<string>());
        Assert.Equal("net8.0", project["targetFramework"]!.GetValue<string>());
        Assert.Equal("vstest", project["runner"]!.GetValue<string>());
        Assert.Equal(["Shop.Tests/Shop.Tests.csproj"], result.Adopted!.Projects);
    }

    [Theory]
    [InlineData("Shop.Tests/Shop.Tests.csproj", "Shop")]
    [InlineData("PlaywrightExamples/PlaywrightExamples.csproj", "PlaywrightExamples")]
    [InlineData("e2e/acme-shop.test.csproj", "AcmeShop")]
    public void ExistingProject_FirstInstall_NamesItAfterItsTestProject(string csproj, string expected)
    {
        using var root = new TempDir();
        TestProject(root, csproj);

        Install(root, framework: null, name: null);

        Assert.Equal(expected, Project(root)["name"]!.GetValue<string>());
    }

    [Fact]
    public void ExistingProject_OnMtp_RecordsMtp()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");
        root.Write("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

        Install(root, framework: null);

        Assert.Equal("mtp", Project(root)["runner"]!.GetValue<string>());
    }

    [Fact]
    public void ExistingProject_GivenTheSameFrameworkAndTfm_IsAccepted()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");

        Install(root, framework: "NUnit", tfm: "net8.0");

        Assert.Equal("nunit", Project(root)["framework"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("mstest", null, "nunit")]
    [InlineData(null, "net10.0", "net8.0")]
    public void ExistingProject_OptionThatContradictsIt_IsRefused_AndNothingIsWritten(string? framework, string? tfm, string named)
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");

        var ex = Assert.Throws<InstallException>(() => Install(root, framework, tfm: tfm));

        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.False(ProjectJsonExists(root));
    }

    [Fact]
    public void ExistingProjects_OnTwoFrameworks_AreRefused_NamingEach()
    {
        using var root = new TempDir();
        TestProject(root, "A/A.csproj");
        TestProject(root, "B/B.csproj", "MSTest");

        var ex = Assert.Throws<InstallException>(() => Install(root, framework: null));

        Assert.Contains("A/A.csproj", ex.Message, StringComparison.Ordinal);
        Assert.Contains("mstest", ex.Message, StringComparison.Ordinal);
        Assert.Contains("--framework", ex.Message, StringComparison.Ordinal);
        Assert.False(ProjectJsonExists(root));
    }

    [Fact]
    public void ExistingProjects_OnTwoFrameworks_TakeAGivenOneOfThem()
    {
        using var root = new TempDir();
        TestProject(root, "A/A.csproj");
        TestProject(root, "B/B.csproj", "MSTest");

        Install(root, framework: "mstest");

        Assert.Equal("mstest", Project(root)["framework"]!.GetValue<string>());
    }

    [Fact]
    public void ExistingProject_WithoutAFrameworkPackage_IsRefused_NamingTheOption()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj", "FluentAssertions");

        var ex = Assert.Throws<InstallException>(() => Install(root, framework: null));

        Assert.Contains("--framework", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingProject_WithAnUnknownTfm_IsRefused_UnlessGiven()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj", tfm: "<TargetFramework>$(Tfm)</TargetFramework>");

        var ex = Assert.Throws<InstallException>(() => Install(root, framework: null));
        Assert.Contains("--target-framework", ex.Message, StringComparison.Ordinal);
        Assert.False(ProjectJsonExists(root));

        Install(root, framework: null, tfm: "net9.0");
        Assert.Equal("net9.0", Project(root)["targetFramework"]!.GetValue<string>());
    }

    [Fact]
    public void ExistingProject_OnXunitV2_IsRefused()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj", "xunit");

        var ex = Assert.Throws<InstallException>(() => Install(root, framework: null));

        Assert.Contains("xunit.v3", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingProject_Reinstall_KeepsTheRecordedValues()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");
        root.Write(".harness/project.json", """{ "framework": "nunit", "name": "Acme.Shop", "targetFramework": "net10.0" }""");

        var result = Install(root, framework: null, name: null);

        Assert.Null(result.Adopted);
        Assert.Equal("net10.0", Project(root)["targetFramework"]!.GetValue<string>());
        Assert.Null(Project(root)["runner"]);
    }

    [Fact]
    public void Cli_Install_ExistingProject_SaysWhatItFound()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");
        var io = new Console3();

        var code = Cli.Run(["install", "--root", root.Path, "--settings-template", Template], io.In, io.Out, io.Err);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Found 1 test project: Shop.Tests/Shop.Tests.csproj (nunit, net8.0, vstest).", io.Out.ToString(), StringComparison.Ordinal);
    }

    // ── settings.json ────────────────────────────────────────────────────

    [Fact]
    public void FreshProject_GetsTheHarnessHooks_AndDenyList()
    {
        using var root = new TempDir();

        Install(root);

        var settings = Settings(root);
        Assert.Equal(8, Handlers(settings).Count(h => IsHarness(h.Handler)));
        Assert.Contains("Read(./.env)", settings["permissions"]!["deny"]!.AsArray().Select(d => d!.GetValue<string>()));
    }

    [Fact]
    public void UserEntries_ArePreserved()
    {
        using var root = new TempDir();
        root.Write(".claude/settings.json", """
            {
              "model": "opus",
              "permissions": { "allow": ["Bash(git status)"], "deny": ["Read(./secret.txt)", "Read(./.env)"] },
              "hooks": {
                "PreToolUse": [
                  { "matcher": "Bash", "hooks": [ { "type": "command", "command": "my-guard.exe" } ] }
                ],
                "Stop": [ { "hooks": [ { "type": "command", "command": "notify.exe" } ] } ]
              }
            }
            """);

        Install(root);

        var settings = Settings(root);
        Assert.Equal("opus", settings["model"]!.GetValue<string>());
        Assert.Equal("Bash(git status)", settings["permissions"]!["allow"]![0]!.GetValue<string>());
        var deny = settings["permissions"]!["deny"]!.AsArray().Select(d => d!.GetValue<string>()).ToList();
        Assert.Equal("Read(./secret.txt)", deny[0]);
        Assert.Single(deny, d => d == "Read(./.env)");
        var handlers = Handlers(settings);
        Assert.Contains(handlers, h => h.Event == "PreToolUse" && h.Handler["command"]!.GetValue<string>() == "my-guard.exe");
        Assert.Contains(handlers, h => h.Event == "Stop");
        Assert.Equal(8, handlers.Count(h => IsHarness(h.Handler)));
    }

    [Fact]
    public void Rerun_IsByteIdentical()
    {
        using var root = new TempDir();
        Install(root);
        var first = File.ReadAllText(root.Combine(".claude", "settings.json"));

        Install(root);

        Assert.Equal(first, File.ReadAllText(root.Combine(".claude", "settings.json")));
    }

    [Fact]
    public void UserHandlers_ThatRunOtherHarnessCommands_Stay()
    {
        using var root = new TempDir();
        root.Write(".claude/settings.json", """
            {
              "hooks": {
                "Stop": [ { "hooks": [
                  { "type": "command", "command": "dotnet .harness/tools/bin/Harness.Tools.dll check-conventions" },
                  { "type": "command", "command": "dotnet", "args": ["${CLAUDE_PROJECT_DIR}/.harness/tools/bin/Harness.Tools.dll", "traceability"] }
                ] } ]
              }
            }
            """);

        Install(root);

        var stop = Handlers(Settings(root)).Where(h => h.Event == "Stop").Select(h => h.Handler.ToJsonString()).ToList();
        Assert.Equal(2, stop.Count);
        Assert.Contains(stop, h => h.Contains("check-conventions", StringComparison.Ordinal));
        Assert.Contains(stop, h => h.Contains("traceability", StringComparison.Ordinal));
    }

    [Fact]
    public void StaleHarnessHandlers_AreReplaced_ButUserHandlersInTheSameGroupStay()
    {
        using var root = new TempDir();
        root.Write(".claude/settings.json", """
            {
              "hooks": {
                "PreToolUse": [
                  { "matcher": "Bash", "hooks": [
                    { "type": "command", "command": "dotnet .harness/tools/bin/Harness.Tools.dll hook old-mode" },
                    { "type": "command", "command": "my-guard.exe" }
                  ] }
                ],
                "Notification": [ { "hooks": [ { "type": "command", "command": "dotnet", "args": ["x/Harness.Tools.dll", "hook", "gone"] } ] } ]
              }
            }
            """);

        Install(root);

        var settings = Settings(root);
        var handlers = Handlers(settings);
        Assert.DoesNotContain(handlers, h => h.Handler.ToJsonString().Contains("old-mode", StringComparison.Ordinal));
        Assert.Null(settings["hooks"]!["Notification"]);
        Assert.Contains(handlers, h => h.Matcher == "Bash" && h.Handler["command"]!.GetValue<string>() == "my-guard.exe");
        Assert.Equal(8, handlers.Count(h => IsHarness(h.Handler)));
    }

    [Fact]
    public void MalformedSettings_AreAnError_AndLeftUntouched()
    {
        using var root = new TempDir();
        root.Write(".claude/settings.json", "{ not json");

        Assert.Throws<InstallException>(() => Install(root));
        Assert.Equal("{ not json", File.ReadAllText(root.Combine(".claude", "settings.json")));
        Assert.False(File.Exists(root.Combine(".harness", "project.json")));
    }

    // ── .harness/.gitignore ──────────────────────────────────────────────

    [Fact]
    public void HarnessGitignore_KeepsBuildOutputAndStateOut_WithoutDuplicates()
    {
        using var root = new TempDir();
        root.Write(".harness/.gitignore", "notes-local.md\nstate/\n");

        Install(root);
        Install(root);

        var lines = File.ReadAllLines(root.Combine(".harness", ".gitignore"));
        Assert.Equal("notes-local.md", lines[0]);
        Assert.Single(lines, l => l == "state/");
        Assert.Contains("tools/bin/", lines);
        Assert.Contains("tools/**/obj/", lines);
    }

    // ── root .gitignore of an adopted project ────────────────────────────

    [Fact]
    public void ExistingProject_FirstInstall_IgnoresPlaywrightCliSnapshots_KeepingTheRest()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");
        root.Write(".gitignore", "bin/\nobj/\n");

        Install(root, framework: null);

        Assert.Equal(["bin/", "obj/", ".playwright-cli/"], File.ReadAllLines(root.Combine(".gitignore")));
    }

    [Theory]
    [InlineData(".playwright-cli/")]
    [InlineData("/.playwright-cli")]
    public void ExistingProject_FirstInstall_DoesNotRepeatAnIgnoreLineItHas(string existing)
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");
        root.Write(".gitignore", existing + "\n");

        Install(root, framework: null);

        Assert.Equal([existing], File.ReadAllLines(root.Combine(".gitignore")));
    }

    [Fact]
    public void ExistingProject_WithoutAGitignore_GetsOne()
    {
        using var root = new TempDir();
        TestProject(root, "Shop.Tests/Shop.Tests.csproj");

        Install(root, framework: null);

        Assert.Contains(".playwright-cli/", File.ReadAllLines(root.Combine(".gitignore")));
    }

    [Fact]
    public void NewProject_Install_LeavesTheRootGitignoreToTheScaffold()
    {
        using var root = new TempDir();

        Install(root);

        Assert.False(File.Exists(root.Combine(".gitignore")));
    }

    // ── command line ─────────────────────────────────────────────────────

    [Fact]
    public void Cli_Install_Exits0_AndReports()
    {
        using var root = new TempDir();
        var io = new Console3();

        var code = Cli.Run(["install", "--root", root.Path, "--framework", "nunit", "--name", "Acme.Shop", "--settings-template", Template], io.In, io.Out, io.Err);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("settings.json", io.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("CLAUDE.md: created", io.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Install_BadFramework_Exits1()
    {
        using var root = new TempDir();
        var io = new Console3();

        var code = Cli.Run(["install", "--root", root.Path, "--framework", "jest", "--settings-template", Template], io.In, io.Out, io.Err);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("jest", io.Err.ToString(), StringComparison.Ordinal);
    }

    // ── project profile ──────────────────────────────────────────────────

    private const string Profile = "### Pages have no suffix\n- Section: 2\n- Decision: keep\n- Example: `Login`\n";

    [Fact]
    public void Profile_IsImported_NextToTheHarness()
    {
        using var root = new TempDir();
        root.Write(".harness/project-profile.md", Profile);

        Install(root);

        var lines = File.ReadAllLines(root.Combine("CLAUDE.md"));
        Assert.Contains("@.harness/templates/CLAUDE.harness.md", lines);
        Assert.Contains("@.harness/project-profile.md", lines);
    }

    [Fact]
    public void NoProfile_ImportsOnlyTheHarness()
    {
        using var root = new TempDir();

        Install(root);

        Assert.DoesNotContain("project-profile", File.ReadAllText(root.Combine("CLAUDE.md")), StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidProfile_IsRefused_AndNothingIsWritten()
    {
        using var root = new TempDir();
        root.Write(".harness/project-profile.md", Profile.Replace("Section: 2", "Section: 4", StringComparison.Ordinal));

        var ex = Assert.Throws<InstallException>(() => Install(root));

        Assert.Contains(".harness/project-profile.md line 2", ex.Message, StringComparison.Ordinal);
        Assert.False(ProjectJsonExists(root));
        Assert.False(File.Exists(root.Combine(".claude", "settings.json")));
        Assert.False(File.Exists(root.Combine("CLAUDE.md")));
    }

    [Fact]
    public void UnreadableProfile_IsRefused_WithAMessage()
    {
        using var root = new TempDir();
        root.Write(".harness/project-profile.md", Profile);
        using var held = new FileStream(root.Combine(".harness", "project-profile.md"), FileMode.Open, FileAccess.Read, FileShare.None);

        var ex = Assert.Throws<InstallException>(() => Install(root));

        Assert.Contains(".harness/project-profile.md", ex.Message, StringComparison.Ordinal);
        Assert.False(ProjectJsonExists(root));
    }

    [Fact]
    public void Cli_Install_WithProfile_ReportsTheImportLines()
    {
        using var root = new TempDir();
        root.Write("CLAUDE.md", "# Team\n");
        root.Write(".harness/project-profile.md", Profile);
        var io = new Console3();

        Cli.Run(["install", "--root", root.Path, "--framework", "nunit", "--name", "Acme.Shop", "--settings-template", Template], io.In, io.Out, io.Err);

        Assert.Contains("CLAUDE.md: import lines added", io.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Install_WithProfile_HarnessLinePresent_ReportsOneLine()
    {
        using var root = new TempDir();
        root.Write("CLAUDE.md", $"# Team\n\n{ClaudeMd.ImportLine}\n");
        root.Write(".harness/project-profile.md", Profile);
        var io = new Console3();

        Cli.Run(["install", "--root", root.Path, "--framework", "nunit", "--name", "Acme.Shop", "--settings-template", Template], io.In, io.Out, io.Err);

        Assert.Contains("CLAUDE.md: project profile import line added", io.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Install_WithProfile_UnwritableClaudeMd_NamesBothLines()
    {
        using var root = new TempDir();
        root.Write("CLAUDE.md", "# Team\n");
        root.Write(".harness/project-profile.md", Profile);
        File.SetAttributes(root.Combine("CLAUDE.md"), FileAttributes.ReadOnly);
        var io = new Console3();
        try
        {
            Cli.Run(["install", "--root", root.Path, "--framework", "nunit", "--name", "Acme.Shop", "--settings-template", Template], io.In, io.Out, io.Err);
        }
        finally
        {
            File.SetAttributes(root.Combine("CLAUDE.md"), FileAttributes.Normal);
        }

        Assert.Contains("@.harness/templates/CLAUDE.harness.md", io.Out.ToString(), StringComparison.Ordinal);
        Assert.Contains("@.harness/project-profile.md", io.Out.ToString(), StringComparison.Ordinal);
    }
}
