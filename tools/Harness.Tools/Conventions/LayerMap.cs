using System.Text.Json;
using System.Text.Json.Nodes;

namespace Harness.Tools.Conventions;

/// <summary>
/// Maps a project-relative path to its layer. <see cref="Default"/> is the generated layout:
/// <c>src/&lt;Name&gt;.Framework/{Pages,Apis,Dbs,Helpers,Utils,Config}/</c> and
/// <c>tests/&lt;Name&gt;.Tests/{Ui,Api,Setup}/</c>. A project with its own layout describes it in the
/// <c>layout</c> section of <c>.harness/project.json</c>: folder patterns for <c>framework</c> and
/// <c>tests</c>, where a <c>*</c> segment matches one folder name; folders or single files for <c>setup</c>
/// (base test classes, run-once hooks); and the <c>testData</c> folder. A file belongs to the longest
/// pattern that holds it; on a tie setup wins, then tests. Build output is never a layer.
/// </summary>
internal sealed class LayerMap
{
    private static readonly (string Folder, Layer Layer)[] FrameworkFolders =
    [
        ("Pages", Layer.Pages),
        ("Apis", Layer.Apis),
        ("Dbs", Layer.Dbs),
        ("Helpers", Layer.Helpers),
        ("Utils", Layer.Utils),
        ("Config", Layer.Config),
    ];

    private readonly string[][] framework;
    private readonly string[][] tests;
    private readonly string[][] setup;

    private LayerMap(string[] framework, string[] tests, string[] setup, string testData)
    {
        this.framework = [.. framework.Select(p => p.Split('/'))];
        this.tests = [.. tests.Select(p => p.Split('/'))];
        this.setup = [.. setup.Select(p => p.Split('/'))];
        TestDataFolder = testData;
        // A setup entry may name a file; enumerate its folder.
        SearchRoots = Heads([.. framework, .. tests, .. setup.Select(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(p)!.Replace('\\', '/') : p)]);
        Patterns = [.. framework, .. tests, .. setup];
    }

    public static LayerMap Default { get; } = new(["src/*"], ["tests/*"], [], "resources/testData");

    /// <summary>The folders to enumerate for a full scan: the literal start of every pattern, none inside another.</summary>
    public IReadOnlyList<string> SearchRoots { get; }

    /// <summary>The test data folder, project-relative with <c>/</c>.</summary>
    public string TestDataFolder { get; }

    private string[] Patterns { get; }

    /// <summary>The entries the project wrote itself (not defaults); each must match a file in a full scan.</summary>
    private string[] Written { get; init; } = [];

    private bool TestDataWritten { get; init; }

    /// <summary>The layout entries the project wrote that match none of <paramref name="files"/>, and a written test data folder that doesn't exist.</summary>
    public List<string> Unmatched(string root, IReadOnlyCollection<string> files)
    {
        var parts = files.Select(Split).ToList();
        var missing = Written.Where(entry =>
        {
            var pattern = entry.Split('/');
            return !parts.Any(p => Holds(pattern, p, wholePath: true));
        }).ToList();

        if (TestDataWritten && !Directory.Exists(Path.Combine(root, TestDataFolder)))
        {
            missing.Add(TestDataFolder);
        }

        return missing;
    }

    /// <summary>The <c>layout</c> section of project.json; null gives <see cref="Default"/>.</summary>
    public static LayerMap Parse(JsonNode? layout)
    {
        if (layout is null)
        {
            return Default;
        }

        if (layout is not JsonObject section)
        {
            throw new ConventionException("\"layout\" in .harness/project.json must be an object with framework, tests, setup and testData.");
        }

        foreach (var (key, _) in section)
        {
            if (key is not ("framework" or "tests" or "setup" or "testData"))
            {
                throw new ConventionException($"\"layout\" in .harness/project.json has an unknown key \"{key}\"; the keys are framework, tests, setup and testData.");
            }
        }

        var writtenFramework = PatternList(section, "framework");
        var writtenTests = PatternList(section, "tests");
        var setup = PatternList(section, "setup") ?? [];
        var framework = writtenFramework ?? ["src/*"];
        var tests = writtenTests ?? ["tests/*"];
        var testData = Default.TestDataFolder;
        if (section["testData"] is { } node)
        {
            testData = node is JsonValue value && value.TryGetValue<string>(out var text)
                ? Pattern("testData", text, allowStar: false)
                : throw new ConventionException("\"layout.testData\" in .harness/project.json must be a folder path.");
        }

        return new LayerMap(framework, tests, setup, testData)
        {
            Written = [.. writtenFramework ?? [], .. writtenTests ?? [], .. setup],
            TestDataWritten = section.ContainsKey("testData"),
        };
    }

    /// <summary>The layout recorded in <c>.harness/project.json</c>; <see cref="Default"/> when there is none.</summary>
    public static LayerMap Load(string root)
    {
        var path = Path.Combine(root, ".harness", "project.json");
        if (!File.Exists(path))
        {
            return Default;
        }

        try
        {
            return Parse(JsonNode.Parse(File.ReadAllText(path))?["layout"]);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ConventionException($"{path} is not valid: {ex.Message}");
        }
    }

    public Layer Of(string relativePath)
    {
        if (!relativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || IsBuildOutput(relativePath))
        {
            return Layer.None;
        }

        var parts = Split(relativePath);
        var (kind, length) = Match(parts);
        if (kind is Layer.None or Layer.Setup)
        {
            return kind;
        }

        var folders = parts[length..^1];
        if (kind == Layer.Tests)
        {
            return folders.Contains("Setup") ? Layer.Setup : Layer.Tests;
        }

        foreach (var folder in folders)
        {
            foreach (var (name, layer) in FrameworkFolders)
            {
                if (folder == name)
                {
                    return layer;
                }
            }
        }

        return Layer.Framework;
    }

    /// <summary>
    /// The folder right below the tests pattern a test sits in: <c>Ui</c>, <c>Api</c>, <c>Setup</c> or
    /// another name. Null for a path that is not in a folder under a tests pattern.
    /// </summary>
    public string? TestFolder(string relativePath)
    {
        var parts = Split(relativePath);
        var (kind, length) = Match(parts);
        return kind == Layer.Tests && parts.Length > length + 1 ? parts[length] : null;
    }

    /// <summary>True for any file (a <c>.csproj</c> too) whose folder belongs to a framework pattern and not to a longer tests or setup one.</summary>
    public bool IsUnderFramework(string relativePath) => Match(Split(relativePath)).Kind == Layer.Framework;

    /// <summary>
    /// True when a tests pattern starts at or below this folder, so a project file here compiles tests:
    /// <c>App</c> holds the tests of <c>App/Tests</c>.
    /// </summary>
    public bool HoldsTests(string relativeFolder)
    {
        var folder = relativeFolder.TrimEnd('/', '\\');
        if (folder.Length == 0)
        {
            return true;
        }

        var parts = Split(folder);
        return tests.Any(pattern => pattern.Length >= parts.Length
            && parts.Select((part, i) => SegmentMatches(pattern[i], part)).All(m => m));
    }

    /// <summary>
    /// Project-relative paths (with <c>/</c>, sorted) of the files matching <paramref name="searchPattern"/> under
    /// <see cref="SearchRoots"/>, spelled with the folders' real casing, as the hooks and git spell them.
    /// </summary>
    public List<string> Files(string root, string searchPattern)
    {
        var result = new List<string>();
        foreach (var head in SearchRoots)
        {
            var folder = RealFolder(root, head);
            if (folder is not null)
            {
                result.AddRange(Directory.EnumerateFiles(folder, searchPattern, SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')));
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    /// <summary>The patterns, for messages: <c>src/*, tests/*</c>.</summary>
    public string Describe() => string.Join(", ", Patterns);

    public static bool IsBuildOutput(string relativePath) =>
        Split(relativePath).Any(p => p is "bin" or "obj");

    public static bool IsFrameworkLayer(Layer layer) =>
        layer is Layer.Pages or Layer.Apis or Layer.Dbs or Layer.Helpers or Layer.Utils or Layer.Config or Layer.Framework;

    private static string[] Split(string relativePath) => relativePath.Replace('\\', '/').Split('/');

    /// <summary>
    /// The longest pattern that holds the file: <see cref="Layer.Setup"/>, <see cref="Layer.Tests"/> or
    /// <see cref="Layer.Framework"/>, in that order on a tie. A setup entry may also be the file itself.
    /// </summary>
    private (Layer Kind, int Length) Match(string[] parts)
    {
        var best = (Kind: Layer.None, Length: 0);
        foreach (var (patterns, kind) in new[] { (setup, Layer.Setup), (tests, Layer.Tests), (framework, Layer.Framework) })
        {
            foreach (var pattern in patterns)
            {
                if (pattern.Length > best.Length && Holds(pattern, parts, wholePath: kind == Layer.Setup))
                {
                    best = (kind, pattern.Length);
                }
            }
        }

        return best;
    }

    private static bool Holds(string[] pattern, string[] parts, bool wholePath = false)
    {
        if (pattern.Length > parts.Length || (pattern.Length == parts.Length && !wholePath))
        {
            return false;
        }

        for (var i = 0; i < pattern.Length; i++)
        {
            if (!SegmentMatches(pattern[i], parts[i]))
            {
                return false;
            }
        }

        return true;
    }

    // Without case, as Windows folders are. A '*' never matches a dot folder, so ".harness" (the harness's own tool source) and ".git" stay out.
    private static bool SegmentMatches(string pattern, string part) =>
        pattern == "*" ? !part.StartsWith('.') : string.Equals(pattern, part, StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder with its real casing on disk (an exact match first), or null when it doesn't exist.</summary>
    private static string? RealFolder(string root, string relative)
    {
        var current = root;
        foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Directory.Exists(current))
            {
                return null;
            }

            var names = Directory.EnumerateDirectories(current).Select(Path.GetFileName).ToList();
            var name = names.FirstOrDefault(n => n == segment) ?? names.FirstOrDefault(n => string.Equals(n, segment, StringComparison.OrdinalIgnoreCase));
            if (name is null)
            {
                return null;
            }

            current = Path.Combine(current, name);
        }

        return Directory.Exists(current) ? current : null;
    }

    private static string[] Heads(string[] patterns)
    {
        var heads = new List<string>();
        foreach (var pattern in patterns)
        {
            var head = string.Join('/', pattern.Split('/').TakeWhile(s => s != "*"));
            if (!heads.Contains(head))
            {
                heads.Add(head);
            }
        }

        return [.. heads.Where(h => !heads.Any(o => o != h && (o.Length == 0 || h.StartsWith(o + "/", StringComparison.Ordinal))))];
    }

    private static string[]? PatternList(JsonObject section, string key)
    {
        if (!section.ContainsKey(key))
        {
            return null;
        }

        var message = $"\"layout.{key}\" in .harness/project.json must be a non-empty array of folder patterns.";
        if (section[key] is not JsonArray { Count: > 0 } array)
        {
            throw new ConventionException(message);
        }

        return [.. array.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text)
            ? Pattern(key, text, allowStar: true)
            : throw new ConventionException(message))];
    }

    /// <summary>A project-relative folder with <c>/</c>, or an error naming the pattern.</summary>
    private static string Pattern(string key, string raw, bool allowStar)
    {
        var pattern = raw.Replace('\\', '/').TrimEnd('/');
        var problem =
            pattern.Length == 0 ? "it is empty"
            : pattern.StartsWith('/') || pattern.Contains(':', StringComparison.Ordinal) ? "it must be relative to the project root"
            : pattern.Split('/').Any(s => s is "" or "." or "..") ? "it has an empty, '.' or '..' folder"
            : pattern.Split('/').Any(s => s.Contains('*', StringComparison.Ordinal) && (s != "*" || !allowStar))
                ? allowStar ? "a '*' must be a whole folder name, and '**' is not supported" : "it can't hold '*'"
            : null;

        return problem is null
            ? pattern
            : throw new ConventionException(
                $"\"layout.{key}\" in .harness/project.json has the pattern \"{raw}\": {problem}. A pattern is a project-relative folder; a '*' segment matches one folder name.");
    }
}
