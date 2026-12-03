using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Harness.Tools.Conventions;

/// <summary>
/// Runs the convention rules over a project. A run that cannot check what was asked (no files,
/// a file outside the layers, a broken baseline or project.json) throws <see cref="ConventionException"/>
/// instead of passing.
/// </summary>
internal static class ConventionChecker
{
    public const string BaselineRelativePath = ".harness/conventions-baseline.json";

    /// <summary>The backlog that <see cref="WriteBaseline"/> writes next to the baseline.</summary>
    public const string MigrationRelativePath = ".harness/migration.md";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <param name="root">The project root (where src/ and tests/ live).</param>
    /// <param name="files">Project-relative files to check; null for a full scan.</param>
    /// <param name="changedSince">Check only C# files changed since the merge base with this ref (plus untracked files).</param>
    public static ConventionReport Run(string root, IReadOnlyList<string>? files, string? changedSince = null)
    {
        root = Path.GetFullPath(root);
        var context = LoadContext(root);
        var fullScan = files is null && changedSince is null;

        var targets = files is not null ? Explicit(root, files, context.Layers)
            : changedSince is not null ? Changed(root, changedSince, context.Layers)
            : Everything(root, context.Layers);

        var findings = new List<Finding>();
        var applications = 0;
        foreach (var relative in targets)
        {
            var layer = context.Layers.Of(relative);
            var source = new SourceFile(relative, layer, File.ReadAllText(Path.Combine(root, relative)));
            foreach (var rule in ConventionRules.All.Where(r => r.AppliesTo(layer) && !context.Settings.IsOff(r.Id)))
            {
                applications++;
                foreach (var hit in rule.File!(source, context))
                {
                    if (rule.Exemptable && source.IsExempt(hit.Line))
                    {
                        continue;
                    }

                    findings.Add(new Finding(rule.Id, context.Settings.SeverityOf(rule, hit.Severity ?? rule.Severity), relative, hit.Line, rule.Why, hit.Excerpt ?? source.ExcerptAt(hit.Line)));
                }
            }
        }

        if (fullScan)
        {
            foreach (var rule in ConventionRules.All.Where(r => r.Repository is not null && !context.Settings.IsOff(r.Id)))
            {
                applications++;
                findings.AddRange(rule.Repository!(rule, context).Select(f => f with { Severity = context.Settings.SeverityOf(rule, f.Severity) }));
            }
        }

        var unique = findings
            .DistinctBy(f => (f.Rule, f.File, f.Line))
            .OrderBy(f => f.File, StringComparer.Ordinal)
            .ThenBy(f => f.Line)
            .ThenBy(f => f.Rule, StringComparer.Ordinal)
            .Select(f => f with { Fingerprint = Fingerprint(f) })
            .ToList();

        var (checkedFindings, unmatched) = ApplyBaseline(root, unique);
        return new ConventionReport(checkedFindings, targets.Count, applications, fullScan, fullScan ? unmatched : 0);
    }

    /// <summary>Records every current finding as legacy. Only a full scan can be a baseline, and secrets never are.</summary>
    public static string WriteBaseline(string root, ConventionReport report)
    {
        if (!report.FullScan)
        {
            throw new ConventionException("A baseline must come from a full scan, not from --files or --changed.");
        }

        var refused = report.Findings.Where(f => !ConventionRules.ById(f.Rule).Baselinable).ToList();
        if (refused.Count > 0)
        {
            var where = string.Join(", ", refused.Select(f => $"{f.File}:{f.Line} [{f.Rule}]"));
            throw new ConventionException($"These findings cannot be baselined and must be fixed first: {where}.");
        }

        var backlog = Backlog(report.Findings, LoadContext(root).Settings.Undecided, Later(root));
        var entries = new JsonArray();
        foreach (var f in report.Findings)
        {
            entries.Add(new JsonObject { ["rule"] = f.Rule, ["file"] = f.File, ["line"] = f.Line, ["fingerprint"] = f.Fingerprint });
        }

        var document = new JsonObject
        {
            ["note"] = "Known convention findings, reported as legacy. Fix them over time; never add new ones by hand.",
            ["entries"] = entries,
        };

        var path = Path.Combine(Path.GetFullPath(root), BaselineRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, document.ToJsonString(Indented) + Environment.NewLine);
        File.WriteAllText(Path.Combine(Path.GetFullPath(root), MigrationRelativePath), backlog);
        return path;
    }

    /// <summary>Titles of the profile's <c>later</c> entries; an invalid profile stops the baseline.</summary>
    private static List<string> Later(string root)
    {
        var path = Path.Combine(Path.GetFullPath(root), Installing.ProjectProfile.RelativePath);
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            return [.. Installing.ProjectProfile.Parse(File.ReadAllText(path)).Where(e => e.Decision == "later").Select(e => e.Title)];
        }
        catch (Installing.InstallException ex)
        {
            throw new ConventionException(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ConventionException($"{Installing.ProjectProfile.RelativePath} could not be read: {ex.Message}");
        }
    }

    /// <summary>The baselined findings by rule, most first, for people to work through; open decisions first.</summary>
    private static string Backlog(IReadOnlyList<Finding> findings, IReadOnlyList<string> undecided, List<string> later)
    {
        var text = new StringBuilder();
        text.AppendLine("# Convention backlog").AppendLine();
        text.AppendLine($"Findings recorded as legacy in `{BaselineRelativePath}`. They don't fail `check-conventions`, but new code must not");
        text.AppendLine("repeat them. Fix them over time (run-impl-loop), then run `check-conventions --write-baseline` again.");
        text.AppendLine("That command rewrites this file, so don't edit it by hand.").AppendLine();
        if (undecided.Count > 0 || later.Count > 0)
        {
            text.AppendLine("## Undecided").AppendLine();
            text.AppendLine("Left open at adoption: keep the project's way or adopt the harness's. Until decided, the harness's applies.").AppendLine();
            foreach (var id in undecided)
            {
                var count = findings.Count(f => f.Rule == id);
                text.AppendLine($"- `{id}`: {count} finding{(count == 1 ? string.Empty : "s")}");
            }

            foreach (var title in later)
            {
                text.AppendLine($"- Profile: {title}");
            }

            text.AppendLine();
        }

        if (findings.Count == 0)
        {
            return text.AppendLine("No legacy findings.").ToString();
        }

        var groups = findings.GroupBy(f => f.Rule)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
        text.AppendLine("| Rule | Severity | Findings | Files |").AppendLine("|---|---|---|---|");
        foreach (var g in groups)
        {
            var severity = g.Any(f => f.Severity == Severity.Fail) ? "FAIL" : "WARN";
            text.AppendLine($"| `{g.Key}` | {severity} | {g.Count()} | {g.Select(f => f.File).Distinct(StringComparer.Ordinal).Count()} |");
        }

        foreach (var g in groups)
        {
            text.AppendLine().AppendLine($"## {g.Key} ({g.Count()})").AppendLine();
            text.AppendLine(ConventionRules.ById(g.Key).Why).AppendLine();
            foreach (var f in g.OrderBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.Line))
            {
                text.AppendLine($"- `{f.File}:{f.Line}`");
            }
        }

        return text.ToString();
    }

    // ── scope ────────────────────────────────────────────────────────────

    private static List<string> Explicit(string root, IReadOnlyList<string> files, LayerMap layers)
    {
        if (files.Count == 0)
        {
            throw new ConventionException("No files were given to check.");
        }

        var result = new List<string>();
        foreach (var file in files)
        {
            var full = Path.GetFullPath(Path.Combine(root, file));
            var relative = Path.GetRelativePath(root, full).Replace('\\', '/');
            if (relative.StartsWith("../", StringComparison.Ordinal) || relative == ".." || Path.IsPathRooted(relative))
            {
                throw new ConventionException($"'{file}' is outside the project root {root}.");
            }

            if (layers.Of(relative) == Layer.None)
            {
                throw new ConventionException($"'{relative}' is not a checked C# file (only .cs files under {layers.Describe()}, outside bin/ and obj/).");
            }

            if (!File.Exists(full))
            {
                throw new ConventionException($"'{relative}' does not exist.");
            }

            result.Add(relative);
        }

        return [.. result.Distinct(StringComparer.Ordinal)];
    }

    private static List<string> Everything(string root, LayerMap layers)
    {
        var result = layers.Files(root, "*.cs").Where(f => layers.Of(f) != Layer.None).ToList();
        if (result.Count == 0)
        {
            throw new ConventionException($"Found no C# files under {layers.Describe()} in {root}. Nothing was checked; pass --root <project root>, or fix \"layout\" in .harness/project.json.");
        }

        // A typo in one entry would otherwise leave that folder unchecked while the rest passes.
        var unmatched = layers.Unmatched(root, result);
        if (unmatched.Count > 0)
        {
            throw new ConventionException($"\"layout\" in .harness/project.json names {string.Join(", ", unmatched)}, which holds no C# file (or, for testData, doesn't exist). Fix the entry or remove it; nothing was checked.");
        }

        return result;
    }

    private static List<string> Changed(string root, string baseRef, LayerMap layers)
    {
        var mergeBase = Git(root, "merge-base", baseRef, "HEAD").Trim();
        var changed = Git(root, "-c", "core.quotepath=off", "diff", "--name-only", "--relative", "--diff-filter=ACMR", mergeBase)
            + Git(root, "-c", "core.quotepath=off", "ls-files", "--others", "--exclude-standard");

        return [.. changed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Replace('\\', '/'))
            .Where(f => layers.Of(f) != Layer.None && File.Exists(Path.Combine(root, f)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    private static string Git(string root, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(start) ?? throw new ConventionException("Could not start git.");
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new ConventionException($"git {string.Join(' ', args)} failed: {error.Result.Trim()}");
            }

            return output;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new ConventionException("Could not run git: " + ex.Message);
        }
    }

    // ── project settings ─────────────────────────────────────────────────

    internal static RuleContext LoadContext(string root)
    {
        var path = Path.Combine(root, ".harness", "project.json");
        if (!File.Exists(path))
        {
            return new RuleContext(root, null, ConventionRules.DefaultCategories, LayerMap.Default, ConventionSettings.Default);
        }

        try
        {
            var json = JsonNode.Parse(File.ReadAllText(path));
            var framework = json?["framework"] switch
            {
                null => null,
                JsonValue value when value.TryGetValue<string>(out var name) => name,
                _ => throw new ConventionException($"{path}: \"framework\" must be a string such as \"nunit\"."),
            };
            var settings = ConventionSettings.Parse(json?["conventions"]);
            return new RuleContext(root, framework, settings.Categories ?? ConventionRules.DefaultCategories, LayerMap.Parse(json?["layout"]), settings);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException)
        {
            throw new ConventionException($"{path} is not valid: {ex.Message}");
        }
    }

    // ── baseline ─────────────────────────────────────────────────────────

    private static string Fingerprint(Finding f)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{f.Rule}|{f.File}|{f.Excerpt.Trim()}"));
        return Convert.ToHexStringLower(bytes)[..32];
    }

    /// <summary>
    /// Marks findings that match a baseline entry as legacy. Entries match by fingerprint (rule, file and
    /// line text), not by line number, so unrelated edits that move a line keep it legacy. A finding left
    /// over then takes an entry of the same rule and file that matched nothing, so editing a legacy line
    /// keeps it legacy while a file's count per rule never grows. Also returns how many entries matched nothing.
    /// </summary>
    private static (List<Finding> Findings, int Unmatched) ApplyBaseline(string root, List<Finding> findings)
    {
        var path = Path.Combine(root, BaselineRelativePath);
        if (!File.Exists(path))
        {
            return (findings, 0);
        }

        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        var places = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var entries = JsonNode.Parse(File.ReadAllText(path))?["entries"]?.AsArray()
                ?? throw new ConventionException($"{path} has no \"entries\" array.");
            foreach (var entry in entries)
            {
                var fingerprint = entry?["fingerprint"]?.GetValue<string>();
                if (entry?["rule"]?.GetValue<string>() is null || entry["file"]?.GetValue<string>() is null || string.IsNullOrEmpty(fingerprint))
                {
                    throw new ConventionException($"{path} has an entry without rule, file and fingerprint. Regenerate it with --write-baseline.");
                }

                known[fingerprint] = known.GetValueOrDefault(fingerprint) + 1;
                places[fingerprint] = Place(entry["rule"]!.GetValue<string>(), entry["file"]!.GetValue<string>());
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new ConventionException($"{path} is not valid: {ex.Message}");
        }

        var result = new List<Finding>(findings.Count);
        foreach (var finding in findings)
        {
            if (ConventionRules.ById(finding.Rule).Baselinable && known.GetValueOrDefault(finding.Fingerprint) > 0)
            {
                known[finding.Fingerprint]--;
                result.Add(finding with { Legacy = true });
            }
            else
            {
                result.Add(finding);
            }
        }

        // Second pass, after every exact match has taken its entry: an edited legacy line.
        var leftover = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (fingerprint, count) in known.Where(kv => kv.Value > 0))
        {
            leftover[places[fingerprint]] = leftover.GetValueOrDefault(places[fingerprint]) + count;
        }

        for (var i = 0; i < result.Count; i++)
        {
            var place = Place(result[i].Rule, result[i].File);
            if (!result[i].Legacy && ConventionRules.ById(result[i].Rule).Baselinable && leftover.GetValueOrDefault(place) > 0)
            {
                leftover[place]--;
                result[i] = result[i] with { Legacy = true };
            }
        }

        return (result, leftover.Values.Sum());
    }

    private static string Place(string rule, string file) => $"{rule}|{file}";
}
