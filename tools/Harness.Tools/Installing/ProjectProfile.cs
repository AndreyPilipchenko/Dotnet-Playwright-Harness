using System.Text.RegularExpressions;
using Harness.Tools.Conventions;

namespace Harness.Tools.Installing;

/// <summary>
/// Checks <c>.harness/project-profile.md</c>, the written-only conventions a project keeps. Each <c>### </c>
/// entry names a style section it overrides (2 Naming or 3 Class anatomy), a decision (keep or fix) and an
/// example. The file may not name a locked rule, so it can't talk its way around one.
/// </summary>
internal static partial class ProjectProfile
{
    public const string RelativePath = ".harness/project-profile.md";

    private static readonly string[] Fields = ["Section", "Decision", "Example"];

    public static void Validate(string text) => Parse(text);

    /// <summary>The entries of a valid profile; throws <see cref="InstallException"/> naming the line otherwise.</summary>
    public static IReadOnlyList<ProfileEntry> Parse(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var locked = ConventionRules.All.Where(r => r.Locked).Select(r => r.Id).ToList();
        List<ProfileEntry> entries = [];
        var heading = 0;
        var title = string.Empty;
        var decision = string.Empty;
        Dictionary<string, int> seen = [];
        var fenced = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var number = i + 1;
            var line = lines[i];
            foreach (var id in locked)
            {
                if (Regex.IsMatch(line, $@"(?<![\w-]){Regex.Escape(id)}(?![\w-])", RegexOptions.IgnoreCase))
                {
                    throw Error(number, $"names the locked rule {id}. A profile can't change a locked rule; remove it.");
                }
            }

            // Locked ids are refused anywhere, fenced samples included; entries and fields only outside fences.
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (fenced)
            {
                continue;
            }

            if (line.StartsWith('#'))
            {
                Complete(heading, title, decision, seen, entries);
                var entry = line.StartsWith("### ", StringComparison.Ordinal);
                heading = entry ? number : 0;
                title = entry ? line[4..].Trim() : string.Empty;
                seen = [];
                continue;
            }

            var field = FieldLine().Match(line);
            if (heading == 0 || !field.Success)
            {
                continue;
            }

            var key = Fields.FirstOrDefault(f => f.Equals(field.Groups["key"].Value, StringComparison.OrdinalIgnoreCase));
            if (key is null)
            {
                continue;
            }

            if (!seen.TryAdd(key, number))
            {
                throw Error(number, $"a second {key} line in the entry; each entry has one.");
            }

            var value = field.Groups["value"].Value.Trim();
            switch (key)
            {
                case "Section" when !StyleSection().IsMatch(value):
                    throw Error(number, $"Section '{value}' is not 2 (Naming) or 3 (Class anatomy). A profile overrides only those style sections.");
                case "Decision" when value.ToLowerInvariant() is not ("keep" or "fix" or "later"):
                    throw Error(number, $"Decision '{value}' is not keep, fix or later.");
                case "Decision":
                    decision = value.ToLowerInvariant();
                    break;
                case "Example" when value.Length == 0:
                    throw Error(number, "Example is empty; give one real instance from the project.");
            }
        }

        Complete(heading, title, decision, seen, entries);
        if (entries.Count == 0)
        {
            throw new InstallException($"{RelativePath} has no entries (### headings). Delete it, or add an entry.");
        }

        return entries;
    }

    private static void Complete(int heading, string title, string decision, Dictionary<string, int> seen, List<ProfileEntry> entries)
    {
        if (heading == 0)
        {
            return;
        }

        var missing = Fields.Where(f => !seen.ContainsKey(f)).ToList();
        if (missing.Count > 0)
        {
            throw Error(heading, $"the entry has no {string.Join(", ", missing)} line. Each entry needs - Section:, - Decision: and - Example:.");
        }

        entries.Add(new ProfileEntry(title, decision));
    }

    private static InstallException Error(int line, string problem) => new($"{RelativePath} line {line}: {problem}");

    [GeneratedRegex(@"^\s*-\s*(?<key>\w+)\s*:(?<value>.*)$")]
    private static partial Regex FieldLine();

    [GeneratedRegex(@"^§?\s*[23](\s+\S.*)?$")]
    private static partial Regex StyleSection();
}

/// <summary>One profile entry.</summary>
/// <param name="Title">The text of its <c>### </c> heading.</param>
/// <param name="Decision">keep, fix or later, lower case.</param>
internal sealed record ProfileEntry(string Title, string Decision);
