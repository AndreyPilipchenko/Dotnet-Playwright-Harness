using System.Text.RegularExpressions;

namespace Harness.Tools.Tests;

/// <summary>
/// The routing guide is the first thing a person reads, so it has to name everything the payload
/// ships, and the links in the top-level documents have to lead somewhere.
/// </summary>
public partial class DocsTests
{
    private static string ClaudeRoot => Path.Combine(RepoPaths.Root, ".claude");

    private static string Guide => File.ReadAllText(Path.Combine(RepoPaths.Root, "docs", "routing-guide.md"));

    public static TheoryData<string> Skills() =>
        [.. Directory.GetDirectories(Path.Combine(ClaudeRoot, "skills")).Select(d => Path.GetFileName(d)!)];

    public static TheoryData<string> Agents() =>
        [.. Directory.GetFiles(Path.Combine(ClaudeRoot, "agents"), "*.md").Select(f => Path.GetFileNameWithoutExtension(f)!)];

    public static TheoryData<string> Documents() =>
        ["README.md", "docs/routing-guide.md", "docs/porting-notes.md", "docs/mcp.md"];

    [Theory]
    [MemberData(nameof(Skills))]
    public void RoutingGuide_NamesEverySkill(string skill) =>
        Assert.Contains($"`{skill}`", Guide, StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Agents))]
    public void RoutingGuide_NamesEveryAgent(string agent) =>
        Assert.Contains($"`{agent}`", Guide, StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Documents))]
    public void Document_RelativeLinks_Resolve(string document)
    {
        var path = Path.Combine(RepoPaths.Root, document);
        var folder = Path.GetDirectoryName(path)!;

        var broken = RelativeLink().Matches(File.ReadAllText(path))
            .Select(m => m.Groups[1].Value)
            .Where(target => !File.Exists(Path.Combine(folder, target)) && !Directory.Exists(Path.Combine(folder, target)))
            .ToList();

        Assert.True(broken.Count == 0, $"{document} links to missing files: {string.Join(", ", broken)}");
    }

    [Fact]
    public void Readme_CountsEverySkillAndAgent()
    {
        var readme = File.ReadAllText(Path.Combine(RepoPaths.Root, "README.md"));

        Assert.Contains($"{Skills().Count} skills and {Agents().Count} agents", readme, StringComparison.Ordinal);
    }

    /// <summary>Every <c>Harness.Tools.dll</c> command in the README exists, with each option it is shown with.</summary>
    [Fact]
    public void Readme_Commands_MatchTheUsageText()
    {
        var io = new Console3();
        Cli.Run(["--help"], io.In, io.Out, io.Err);
        var usage = Usage(io.Out.ToString());
        var readme = File.ReadAllText(Path.Combine(RepoPaths.Root, "README.md"));

        var uses = ReadmeCommand().Matches(readme).ToList();
        var problems = new List<string>();
        foreach (Match use in uses)
        {
            var command = use.Groups[1].Value;
            if (!usage.TryGetValue(command, out var block))
            {
                problems.Add($"unknown command '{command}'");
                continue;
            }

            problems.AddRange(OptionName().Matches(use.Groups[2].Value)
                .Select(o => o.Value)
                .Where(o => !Regex.IsMatch(block, $@"(?<![\w-]){Regex.Escape(o)}(?![\w-])"))
                .Select(o => $"'{command}' has no option {o}"));
        }

        Assert.NotEmpty(uses);
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    /// <summary>The usage text split into one block per command, keyed by its name.</summary>
    private static Dictionary<string, string> Usage(string text)
    {
        var blocks = new Dictionary<string, string>(StringComparer.Ordinal);
        string? current = null;
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var start = UsageCommand().Match(line);
            if (start.Success)
            {
                current = start.Groups[1].Value;
                blocks[current] = string.Empty;
            }

            if (current is not null)
            {
                blocks[current] += line + "\n";
            }
        }

        return blocks;
    }

    [GeneratedRegex(@"\]\((?!https?:|#)([^)#\s]+)")]
    private static partial Regex RelativeLink();

    [GeneratedRegex(@"Harness\.Tools\.dll ((?:atlassian check)|[a-z][a-z-]*)([^\n`]*)")]
    private static partial Regex ReadmeCommand();

    [GeneratedRegex(@"^  ((?:atlassian check)|[a-z][a-z-]*)(?:\s|$)")]
    private static partial Regex UsageCommand();

    [GeneratedRegex(@"(?<![\w-])--[a-z][a-z-]*")]
    private static partial Regex OptionName();
}
