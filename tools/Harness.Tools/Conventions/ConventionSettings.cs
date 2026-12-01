using System.Text.Json.Nodes;

namespace Harness.Tools.Conventions;

/// <summary>
/// A project's own conventions, from <c>conventions.rules</c> and <c>conventions.names</c> in
/// <c>.harness/project.json</c>. Read strictly: an unknown or invalid entry, or an override of a
/// <see cref="ConventionRule.Locked"/> rule, is a <see cref="ConventionException"/>.
/// </summary>
/// <param name="Rules">Rule id to its severity; null means off.</param>
/// <param name="TestMethodAsync">False: test methods may leave out the Async suffix.</param>
internal sealed record ConventionSettings(
    IReadOnlyDictionary<string, Severity?> Rules,
    bool TestMethodAsync,
    IReadOnlyList<string> LocatorSuffixes,
    string TestClassSuffix,
    string VerifyPrefix)
{
    private static readonly string[] Keys = ["categories", "rules", "names", "undecided"];
    private static readonly string[] NameKeys = ["testMethodAsync", "locatorSuffixes", "testClassSuffix", "verifyPrefix"];

    public static ConventionSettings Default { get; } =
        new(new Dictionary<string, Severity?>(), TestMethodAsync: true, ConventionRules.DefaultLocatorSuffixes, "Tests", "Verify");

    /// <summary>Rules whose keep-or-adopt question the user left open; they run as the harness defines them.</summary>
    public IReadOnlyList<string> Undecided { get; init; } = [];

    public bool IsOff(string id) => Rules.TryGetValue(id, out var severity) && severity is null;

    /// <summary>The configured severity of <paramref name="rule"/>, or <paramref name="hit"/> when none is set.</summary>
    public Severity SeverityOf(ConventionRule rule, Severity hit) =>
        Rules.TryGetValue(rule.Id, out var severity) && severity is { } set ? set : hit;

    /// <param name="conventions">The <c>conventions</c> object of project.json, or null.</param>
    public static ConventionSettings Parse(JsonNode? conventions)
    {
        if (conventions is null)
        {
            return Default;
        }

        if (conventions is not JsonObject root)
        {
            throw Invalid("\"conventions\" must be an object.");
        }

        if (root.Select(p => p.Key).FirstOrDefault(k => !Keys.Contains(k, StringComparer.Ordinal)) is { } unknownKey)
        {
            throw Invalid($"\"conventions\" has the unknown key \"{unknownKey}\". Use {string.Join(", ", Keys)}.");
        }

        var rules = ParseRules(root["rules"]);
        return new ConventionSettings(
            rules,
            Names(root, "testMethodAsync") is { } async ? Bool(async, "testMethodAsync") : Default.TestMethodAsync,
            Names(root, "locatorSuffixes") is { } suffixes ? Suffixes(suffixes) : Default.LocatorSuffixes,
            Names(root, "testClassSuffix") is { } suffix ? Text(suffix, "testClassSuffix") : Default.TestClassSuffix,
            Names(root, "verifyPrefix") is { } prefix ? Text(prefix, "verifyPrefix") : Default.VerifyPrefix)
        {
            Undecided = ParseUndecided(root["undecided"], rules),
            Categories = ParseCategories(root["categories"]),
        };
    }

    /// <summary>The project's category vocabulary, or null for the harness defaults.</summary>
    public IReadOnlyList<string>? Categories { get; init; }

    private static string[]? ParseCategories(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is not JsonArray items || !items.All(i => i is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0))
        {
            throw Invalid("\"conventions.categories\" must be an array of non-empty strings.");
        }

        return items.Count == 0 ? null : [.. items.Select(i => i!.GetValue<string>())];
    }

    private static List<string> ParseUndecided(JsonNode? node, Dictionary<string, Severity?> rules)
    {
        List<string> ids = [];
        if (node is null)
        {
            return ids;
        }

        if (node is not JsonArray items || !items.All(i => i is JsonValue v && v.TryGetValue<string>(out _)))
        {
            throw Invalid("\"conventions.undecided\" must be an array of rule ids.");
        }

        foreach (var id in items.Select(i => i!.GetValue<string>()))
        {
            var rule = ConventionRules.All.FirstOrDefault(r => r.Id == id)
                ?? throw Invalid($"\"conventions.undecided\" names \"{id}\", which is not a rule. See check-conventions --list-rules.");
            if (rule.Locked)
            {
                throw Invalid($"\"conventions.undecided\" names \"{id}\", a locked rule. There is nothing to decide about it.");
            }

            if (ids.Contains(id, StringComparer.Ordinal) || rules.ContainsKey(id))
            {
                throw Invalid($"\"conventions.undecided\" names \"{id}\" twice, or it is also set in \"conventions.rules\". A rule is either decided or not.");
            }

            ids.Add(id);
        }

        return ids;
    }

    private static Dictionary<string, Severity?> ParseRules(JsonNode? node)
    {
        var rules = new Dictionary<string, Severity?>(StringComparer.Ordinal);
        if (node is null)
        {
            return rules;
        }

        if (node is not JsonObject items)
        {
            throw Invalid("\"conventions.rules\" must be an object of rule id to \"off\", \"warn\" or \"fail\".");
        }

        foreach (var (id, value) in items)
        {
            var rule = ConventionRules.All.FirstOrDefault(r => r.Id == id)
                ?? throw Invalid($"\"conventions.rules\" names \"{id}\", which is not a rule. See check-conventions --list-rules.");
            if (rule.Locked)
            {
                throw Invalid($"\"conventions.rules\" sets \"{id}\", a locked rule. It can't be changed for the whole project; mark a deliberate exception with // conventions-ok: <reason>.");
            }

            rules[id] = (value as JsonValue)?.TryGetValue<string>(out var text) == true ? text switch
            {
                "off" => null,
                "warn" => Severity.Warn,
                "fail" => Severity.Fail,
                _ => throw BadSeverity(id),
            } : throw BadSeverity(id);
        }

        return rules;
    }

    private static JsonNode? Names(JsonObject root, string key)
    {
        if (root["names"] is not { } names)
        {
            return null;
        }

        if (names is not JsonObject items)
        {
            throw Invalid("\"conventions.names\" must be an object.");
        }

        if (items.Select(p => p.Key).FirstOrDefault(k => !NameKeys.Contains(k, StringComparer.Ordinal)) is { } unknown)
        {
            throw Invalid($"\"conventions.names\" has the unknown key \"{unknown}\". Use {string.Join(", ", NameKeys)}.");
        }

        return items[key];
    }

    private static bool Bool(JsonNode node, string key) =>
        node is JsonValue value && value.TryGetValue<bool>(out var b) ? b : throw Invalid($"\"conventions.names.{key}\" must be true or false.");

    private static string Text(JsonNode node, string key) =>
        node is JsonValue value && value.TryGetValue<string>(out var s) && s.Length > 0 ? s : throw Invalid($"\"conventions.names.{key}\" must be a non-empty string.");

    private static string[] Suffixes(JsonNode node) =>
        node is JsonArray items && items.All(i => i is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0)
            ? [.. items.Select(i => i!.GetValue<string>())]
            : throw Invalid("\"conventions.names.locatorSuffixes\" must be an array of non-empty strings.");

    private static ConventionException BadSeverity(string id) =>
        Invalid($"\"conventions.rules\" sets \"{id}\" to something other than \"off\", \"warn\" or \"fail\".");

    private static ConventionException Invalid(string message) => new($".harness/project.json: {message}");
}
