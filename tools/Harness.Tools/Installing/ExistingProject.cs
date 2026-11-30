using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Harness.Tools.Installing;

/// <summary>
/// The Playwright test projects a project already has, read from its <c>.csproj</c> files and
/// <c>global.json</c>. A test project is one with a <c>Microsoft.Playwright*</c> package reference.
/// </summary>
/// <param name="Projects">Root-relative paths with <c>/</c>, sorted.</param>
/// <param name="Frameworks">nunit, xunit, mstest, or xunit-v2 (which the harness does not support); distinct, sorted.</param>
/// <param name="TargetFrameworks">Distinct, sorted.</param>
/// <param name="UnknownTargetFramework">A test project sets no target framework, or sets it from a property.</param>
/// <param name="Runner">mtp when the root global.json opts in to Microsoft.Testing.Platform, otherwise vstest.</param>
internal sealed record ExistingProject(
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> Frameworks,
    IReadOnlyList<string> TargetFrameworks,
    bool UnknownTargetFramework,
    string Runner)
{
    private static readonly HashSet<string> SkippedFolders = new(["bin", "obj", "node_modules"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The project's test projects, or null when it has none.</summary>
    public static ExistingProject? Find(string root)
    {
        try
        {
            return Scan(Path.GetFullPath(root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstallException($"Could not read the project's folders to find its test projects: {ex.Message}");
        }
    }

    private static ExistingProject? Scan(string root)
    {
        var projects = new List<string>();
        var frameworks = new SortedSet<string>(StringComparer.Ordinal);
        var tfms = new SortedSet<string>(StringComparer.Ordinal);
        var unknownTfm = false;

        foreach (var path in ProjectFiles(root))
        {
            XDocument document;
            try
            {
                document = XDocument.Load(path);
            }
            catch (System.Xml.XmlException ex)
            {
                throw new InstallException($"Could not read {Path.GetRelativePath(root, path)}: {ex.Message}");
            }

            var packages = document.Descendants().Where(e => e.Name.LocalName == "PackageReference")
                .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
                .ToList();
            if (!packages.Any(p => p.StartsWith("Microsoft.Playwright", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            projects.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
            foreach (var framework in packages.Select(FrameworkOf).OfType<string>())
            {
                frameworks.Add(framework);
            }

            var declared = document.Descendants()
                .Where(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks")
                .SelectMany(e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .ToList();
            if (declared.Count == 0 || declared.Any(t => t.Contains("$(", StringComparison.Ordinal)))
            {
                unknownTfm = true;
            }
            else
            {
                tfms.UnionWith(declared);
            }
        }

        if (projects.Count == 0)
        {
            return null;
        }

        projects.Sort(StringComparer.Ordinal);
        return new ExistingProject(projects, [.. frameworks], [.. tfms], unknownTfm, RunnerOf(root));
    }

    private static string? FrameworkOf(string package) => package.ToLowerInvariant() switch
    {
        "nunit" => "nunit",
        "xunit" => "xunit-v2",
        "mstest" or "mstest.testframework" => "mstest",
        var p when p == "xunit.v3" || p.StartsWith("xunit.v3.", StringComparison.Ordinal) => "xunit",
        _ => null,
    };

    private static string RunnerOf(string root)
    {
        var path = Path.Combine(root, "global.json");
        if (!File.Exists(path))
        {
            return "vstest";
        }

        JsonNode? runner;
        try
        {
            var document = JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            runner = ((document as JsonObject)?["test"] as JsonObject)?["runner"];
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new InstallException($"Could not read global.json: {ex.Message}");
        }

        return runner is JsonValue value && value.TryGetValue<string>(out var text) && text == "Microsoft.Testing.Platform" ? "mtp" : "vstest";
    }

    private static IEnumerable<string> ProjectFiles(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.csproj"))
        {
            yield return file;
        }

        // Links (junctions, symbolic links) are not followed: one pointing back up would loop forever.
        foreach (var sub in Directory.EnumerateDirectories(folder, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith('.') || SkippedFolders.Contains(name))
            {
                continue;
            }

            foreach (var file in ProjectFiles(sub))
            {
                yield return file;
            }
        }
    }
}
