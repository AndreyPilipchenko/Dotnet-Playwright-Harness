using System.Security.Cryptography;
using System.Text;

namespace Harness.Tools.Atlassian;

/// <summary>One manual test step: the TC Steps table row, or an Xray step with empty data.</summary>
internal sealed record Step(string Action, string Result);

/// <summary>
/// The fields a sync compares, as either side gives them. <paramref name="Status"/> is the record's value (REQ, BUG; null
/// for TC), <paramref name="Priority"/> the TC priority or BUG severity (null for REQ), <paramref name="Links"/> the
/// sorted Jira keys of the requirements a TC covers.
/// </summary>
internal sealed record SyncFields(string Title, string? Status, string? Priority, string Body, IReadOnlyList<Step> Steps, IReadOnlyList<string> Links)
{
    /// <summary>16 hex characters of the SHA-256 of the canonical text.</summary>
    public string Hash()
    {
        var text = new StringBuilder()
            .Append("title=").Append(Title).Append('\n')
            .Append("status=").Append(Status).Append('\n')
            .Append("priority=").Append(Priority).Append('\n')
            .Append("links=").AppendJoin(',', Links).Append('\n');
        foreach (var step in Steps)
        {
            text.Append("step=").Append(step.Action).Append('\t').Append(step.Result).Append('\n');
        }

        text.Append("body=\n").Append(Normalize(Body));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>What differs from <paramref name="jira"/>, one line per field, for a conflict report.</summary>
    public List<string> Differences(SyncFields jira)
    {
        var differences = new List<string>();
        void Compare(string name, string? here, string? there)
        {
            if (here != there)
            {
                differences.Add($"{name}: \"{here}\" here, \"{there}\" in Jira");
            }
        }

        Compare("title", Title, jira.Title);
        Compare("status", Status, jira.Status);
        Compare("priority", Priority, jira.Priority);

        var mine = Normalize(Body).Split('\n');
        var theirs = Normalize(jira.Body).Split('\n');
        var line = Enumerable.Range(0, Math.Max(mine.Length, theirs.Length))
            .FirstOrDefault(i => i >= mine.Length || i >= theirs.Length || mine[i] != theirs[i], -1);
        if (line >= 0)
        {
            differences.Add($"body: line {line + 1} is \"{(line < mine.Length ? mine[line] : "")}\" here, \"{(line < theirs.Length ? theirs[line] : "")}\" in Jira");
        }

        if (Steps.Count != jira.Steps.Count)
        {
            differences.Add($"steps: {Steps.Count} here, {jira.Steps.Count} in Jira");
        }
        else if (Enumerable.Range(0, Steps.Count).FirstOrDefault(i => Steps[i] != jira.Steps[i], -1) is var step and >= 0)
        {
            differences.Add($"steps: step {step + 1} is \"{Steps[step].Action} → {Steps[step].Result}\" here, \"{jira.Steps[step].Action} → {jira.Steps[step].Result}\" in Jira");
        }

        if (!Links.SequenceEqual(jira.Links))
        {
            static string List(IReadOnlyList<string> keys) => keys.Count == 0 ? "(none)" : string.Join(", ", keys);
            differences.Add($"requirements: {List(Links)} here, {List(jira.Links)} in Jira");
        }

        return differences;
    }

    /// <summary><c>\n</c> line endings, no trailing whitespace on a line, no blank lines at either end.</summary>
    public static string Normalize(string body) =>
        string.Join('\n', body.ReplaceLineEndings("\n").Split('\n').Select(l => l.TrimEnd())).Trim('\n');
}
