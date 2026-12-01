using System.Text.Json;
using System.Text.Json.Nodes;
using Harness.Tools.Atlassian;
using Harness.Tools.Conventions;
using Harness.Tools.Hooks;
using Harness.Tools.Installing;
using Harness.Tools.Reports;
using Harness.Tools.Scaffolding;
using Harness.Tools.Scratch;
using Harness.Tools.Skills;
using Harness.Tools.Traceability;

namespace Harness.Tools;

/// <summary>Routes the first argument to a command.</summary>
internal static class Cli
{
    private static readonly string UsageText = $$"""
        Usage: Harness.Tools <command> [options]

        Commands:
          hook <mode>          Claude Code hook. Modes: session-start, pre-shell, post-shell,
                               post-edit, pre-write, pre-compact, session-end. Always fails open.
          scaffold             Render the walking skeleton:
                                 --framework <nunit|xunit|mstest>  (required)
                                 --name <Name>                     (required, e.g. Acme.Shop)
                                 --target-framework <tfm>          (default net10.0)
                                 --output <dir>                    (default: current directory)
                                 --templates <dir>                 (default: found above the tool)
                                 --only <path>                     render one file into an existing project,
                                                                   e.g. Setup/ApiTest.cs after an update
          scaffold-ci         Render the GitHub Actions workflows into a project where the harness is installed.
                               Existing files are never overwritten:
                                 --root <dir>                      (default: current directory)
                                 --templates <dir>                 (default: found above the tool)
                                 --browsers <list>                 nightly browsers, e.g. chromium,firefox,webkit;
                                                                   smoke runs on the first (default chromium)
                                 --xray                            add only xray.yml, which imports each nightly
                                                                   run into Xray; needs nightly.yml already
          scaffold-chaos      Render the optional chaos layer (Chaos Toolkit experiments, the baseline gate and a
                               workflow that runs only by hand). Existing files are never overwritten:
                                 --targets <list>                  (required) docker, kubernetes, toxiproxy
                                 --root <dir>                      (default: current directory)
                                 --templates <dir>                 (default: found above the tool)
          install           Record .harness/project.json and merge the harness hooks into
                               .claude/settings.json (user entries are kept), and add the
                               harness import line to CLAUDE.md. Safe to re-run:
                                 --root <dir>                      (default: current directory)
                                 --framework <nunit|xunit|mstest>  (default: from project.json)
                                 --name <Name>                     (default: project.json, test project, folder)
                                 --target-framework <tfm>          (default: from project.json or net10.0)
                                 --settings-template <file>        (default: templates/settings.harness.json)
        {{ConventionCommand.Usage.TrimEnd()}}
        {{TraceabilityCommand.Usage.TrimEnd()}}
        {{ScratchCopyCommand.Usage.TrimEnd()}}
        {{CiSummaryCommand.Usage.TrimEnd()}}
        {{SecretScanCommand.Usage.TrimEnd()}}
        {{PackageReportCommand.Usage.TrimEnd()}}
        {{DashboardCommand.Usage.TrimEnd()}}
        {{TrackerCommand.Usage.TrimEnd()}}
        {{ValidateSkillsCommand.Usage.TrimEnd()}}
        {{AtlassianCheckCommand.Usage.TrimEnd()}}
        {{AtlassianSyncCommand.Usage.TrimEnd()}}
        {{XrayImportCommand.Usage.TrimEnd()}}
        {{ConfluencePublishCommand.Usage.TrimEnd()}}
        """;

    public static int Run(IReadOnlyList<string> args, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        if (args.Count == 0)
        {
            stderr.WriteLine(UsageText);
            return ExitCodes.Usage;
        }

        var command = args[0];
        var rest = args.Skip(1).ToArray();

        switch (command)
        {
            case "--help" or "-h" or "help":
                stdout.WriteLine(UsageText);
                return ExitCodes.Ok;
            case "hook":
                return HookRunner.Run(rest.FirstOrDefault(), stdin, stdout, stderr);
            case "check-conventions":
                return ConventionCommand.Run(rest, stdout, stderr);
            case "traceability":
                return TraceabilityCommand.Run(rest, stdout, stderr);
            case "scratch-copy":
                return ScratchCopyCommand.Run(rest, stdout, stderr);
            case "ci-summary":
                return CiSummaryCommand.Run(rest, stdout, stderr, Environment.GetEnvironmentVariable);
            case "secret-scan":
                return SecretScanCommand.Run(rest, stdout, stderr, Environment.GetEnvironmentVariable);
            case "package-report":
                return PackageReportCommand.Run(rest, stdout, stderr);
            case "dashboard":
                return DashboardCommand.Run(rest, stdout, stderr, Environment.GetEnvironmentVariable);
            case "tracker":
                return TrackerCommand.Run(rest, stdout, stderr);
            case "scaffold":
                return RunScaffold(rest, stdout, stderr);
            case "scaffold-ci":
                return RunScaffoldCi(rest, stdout, stderr);
            case "scaffold-chaos":
                return RunScaffoldChaos(rest, stdout, stderr);
            case "install":
                return RunInstall(rest, stdout, stderr);
            case "validate-skills":
                return ValidateSkillsCommand.Run(rest, stdout, stderr);
            case "atlassian" when rest.FirstOrDefault() == "check":
                return AtlassianCheckCommand.Run(rest[1..], stdout, stderr, Environment.GetEnvironmentVariable);
            case "atlassian-sync":
                return AtlassianSyncCommand.Run(rest, stdout, stderr, Environment.GetEnvironmentVariable);
            case "xray-import":
                return XrayImportCommand.Run(rest, stdout, stderr, Environment.GetEnvironmentVariable);
            case "confluence-publish":
                return ConfluencePublishCommand.Run(rest, stdout, stderr, Environment.GetEnvironmentVariable);
            default:
                stderr.WriteLine($"Unknown command '{command}'.");
                stderr.WriteLine(UsageText);
                return ExitCodes.Usage;
        }
    }

    private static int RunInstall(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseOptions(args, ["--root", "--framework", "--name", "--target-framework", "--settings-template"], out var values, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        var template = values.GetValueOrDefault("--settings-template")
            ?? (TemplateLocator.Find(AppContext.BaseDirectory) is { } templates ? Path.Combine(templates, "settings.harness.json") : null);
        if (template is null)
        {
            stderr.WriteLine("No templates/ folder found above the tool. Pass --settings-template <file>.");
            return ExitCodes.Failed;
        }

        try
        {
            var result = Installer.Run(new InstallOptions(
                values.GetValueOrDefault("--root") ?? Directory.GetCurrentDirectory(),
                values.GetValueOrDefault("--framework"),
                values.GetValueOrDefault("--name"),
                values.GetValueOrDefault("--target-framework"),
                template));
            if (result.Adopted is { } found)
            {
                var project = JsonNode.Parse(File.ReadAllText(result.ProjectJson))!;
                stdout.WriteLine(
                    $"Found {found.Projects.Count} test project{(found.Projects.Count == 1 ? string.Empty : "s")}: {string.Join(", ", found.Projects)} " +
                    $"({project["framework"]}, {project["targetFramework"]}, {project["runner"]}).");
            }

            stdout.WriteLine($"Project settings: {result.ProjectJson}");
            stdout.WriteLine($"Hooks: {result.HarnessHandlers} harness hooks merged into {result.Settings} ({result.UserHandlers} of your own kept).");
            var lines = result.Profile ? $"the lines {ClaudeMd.ImportLine} and {ClaudeMd.ProfileImportLine}" : $"the line {ClaudeMd.ImportLine}";
            stdout.WriteLine(result.ClaudeMd switch
            {
                ClaudeMdChange.Created => "CLAUDE.md: created",
                ClaudeMdChange.Appended => "CLAUDE.md: harness import line added",
                ClaudeMdChange.ProfileAppended => "CLAUDE.md: project profile import line added",
                ClaudeMdChange.BothAppended => "CLAUDE.md: import lines added",
                ClaudeMdChange.Unchanged => result.Profile ? "CLAUDE.md: already imports the harness and the project profile" : "CLAUDE.md: already imports the harness",
                ClaudeMdChange.NotUtf8 => $"CLAUDE.md: not UTF-8, left unchanged. Save it as UTF-8 and re-run setup, or add {lines} by hand.",
                _ => $"CLAUDE.md: could not be written, left unchanged. Add {lines} by hand.",
            });
            return ExitCodes.Ok;
        }
        catch (InstallException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.Failed;
        }
    }

    private static int RunScaffold(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseOptions(args, ["--framework", "--name", "--target-framework", "--output", "--templates", "--only"], out var values, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        if (!values.TryGetValue("--framework", out var framework) || !values.TryGetValue("--name", out var name))
        {
            stderr.WriteLine("scaffold needs --framework and --name.");
            return ExitCodes.Usage;
        }

        var templates = values.GetValueOrDefault("--templates") ?? TemplateLocator.Find(AppContext.BaseDirectory);
        if (templates is null)
        {
            stderr.WriteLine("No templates/ folder found above the tool. Pass --templates <dir>.");
            return ExitCodes.Failed;
        }

        var options = new ScaffoldOptions(
            framework,
            name,
            values.GetValueOrDefault("--target-framework") ?? "net10.0",
            Path.GetFullPath(values.GetValueOrDefault("--output") ?? Directory.GetCurrentDirectory()),
            templates)
        {
            Only = values.GetValueOrDefault("--only"),
        };

        try
        {
            var written = Scaffolder.Run(options);
            stdout.WriteLine($"Scaffolded {written.Count} files into {options.OutputDirectory}:");
            foreach (var file in written)
            {
                stdout.WriteLine("  " + file);
            }

            return ExitCodes.Ok;
        }
        catch (ScaffoldException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.Failed;
        }
    }

    private static int RunScaffoldCi(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var xray = args.Contains("--xray", StringComparer.Ordinal);
        if (!TryParseOptions([.. args.Where(a => a != "--xray")], ["--root", "--templates", "--browsers"], out var values, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        if (xray)
        {
            if (values.ContainsKey("--browsers"))
            {
                stderr.WriteLine("--xray adds only xray.yml, so it takes no --browsers.");
                return ExitCodes.Usage;
            }

            return RunIntoProject(values, stdout, stderr, Scaffolder.RunCiXray);
        }

        IReadOnlyList<string>? browsers = null;
        if (values.TryGetValue("--browsers", out var browserList))
        {
            try
            {
                browsers = Scaffolder.ParseBrowsers(browserList);
            }
            catch (ScaffoldException ex)
            {
                stderr.WriteLine(ex.Message);
                return ExitCodes.Usage;
            }
        }

        return RunIntoProject(values, stdout, stderr, options => Scaffolder.RunCi(options with { Browsers = browsers }));
    }

    private static int RunScaffoldChaos(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (!TryParseOptions(args, ["--root", "--templates", "--targets"], out var values, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        IReadOnlyList<string> targets;
        try
        {
            targets = values.TryGetValue("--targets", out var list)
                ? Scaffolder.ParseChaosTargets(list)
                : throw new ScaffoldException($"scaffold-chaos needs --targets, one or more of: {string.Join(", ", Scaffolder.ChaosTargets.Keys)}.");
        }
        catch (ScaffoldException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.Usage;
        }

        return RunIntoProject(values, stdout, stderr, options => Scaffolder.RunChaos(options, targets));
    }

    /// <summary>Renders into a project where the harness is installed, with the settings recorded in .harness/project.json.</summary>
    private static int RunIntoProject(
        Dictionary<string, string> values,
        TextWriter stdout,
        TextWriter stderr,
        Func<ScaffoldOptions, IReadOnlyList<string>> render)
    {
        var root = Path.GetFullPath(values.GetValueOrDefault("--root") ?? Directory.GetCurrentDirectory());
        var projectFile = Path.Combine(root, ".harness", "project.json");
        JsonNode? project = null;
        try
        {
            project = File.Exists(projectFile) ? JsonNode.Parse(File.ReadAllText(projectFile)) : null;
        }
        catch (JsonException)
        {
            // Reported below, as a project file that says nothing.
        }

        if (project?["framework"]?.GetValue<string>() is not { } framework
            || project["name"]?.GetValue<string>() is not { } name
            || project["targetFramework"]?.GetValue<string>() is not { } targetFramework)
        {
            stderr.WriteLine($"{projectFile} is missing or incomplete. Install the harness first with setup.ps1.");
            return ExitCodes.Failed;
        }

        var templates = values.GetValueOrDefault("--templates") ?? TemplateLocator.Find(AppContext.BaseDirectory);
        if (templates is null)
        {
            stderr.WriteLine("No templates/ folder found above the tool. Pass --templates <dir>.");
            return ExitCodes.Failed;
        }

        try
        {
            var written = render(new ScaffoldOptions(framework, name, targetFramework, root, templates));
            stdout.WriteLine($"Wrote {written.Count} files into {root}:");
            foreach (var file in written)
            {
                stdout.WriteLine("  " + file);
            }

            return ExitCodes.Ok;
        }
        catch (ScaffoldException ex)
        {
            stderr.WriteLine(ex.Message);
            return ExitCodes.Failed;
        }
    }

    /// <summary>Parses <c>--key value</c> pairs. Every key must be known and have a value.</summary>
    private static bool TryParseOptions(
        string[] args,
        string[] known,
        out Dictionary<string, string> values,
        out string error)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        error = string.Empty;
        for (var i = 0; i < args.Length; i += 2)
        {
            var key = args[i];
            if (!known.Contains(key, StringComparer.Ordinal))
            {
                error = $"Unknown option '{key}'.";
                return false;
            }

            if (i + 1 >= args.Length)
            {
                error = $"Option '{key}' needs a value.";
                return false;
            }

            values[key] = args[i + 1];
        }

        return true;
    }
}
