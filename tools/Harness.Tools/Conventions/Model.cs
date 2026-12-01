namespace Harness.Tools.Conventions;

internal enum Severity
{
    Fail,
    Warn,
}

/// <summary>What kind of convention a rule guards; it decides how adoption asks about the rule's findings.</summary>
internal enum ConventionGroup
{
    /// <summary>Locked: no project setting can change it.</summary>
    Hard,

    /// <summary>Code that works but misleads or breaks under load; recorded as a problem to fix, not a choice.</summary>
    AntiPattern,

    /// <summary>Where code lives and what each layer may do; a project may keep its own.</summary>
    Architecture,

    /// <summary>Names and layout of code; a project may keep its own.</summary>
    Style,
}

internal enum RuleKind
{
    /// <summary>Checks one C# file at a time.</summary>
    File,

    /// <summary>Checks the project as a whole (folders, project files).</summary>
    Repository,
}

/// <summary>Where a file sits in the generated project layout.</summary>
internal enum Layer
{
    None,
    Tests,
    Setup,
    Pages,
    Apis,
    Dbs,
    Helpers,
    Utils,
    Config,

    /// <summary>Any other file under <c>src/</c>.</summary>
    Framework,
}

internal sealed record Finding(string Rule, Severity Severity, string File, int Line, string Why, string Excerpt)
{
    public string Fingerprint { get; init; } = string.Empty;

    /// <summary>Recorded in the baseline: reported, but does not fail the run.</summary>
    public bool Legacy { get; init; }
}

/// <param name="FixedCount">Baseline entries a full scan no longer finds; 0 for a partial scan, which can't tell.</param>
internal sealed record ConventionReport(IReadOnlyList<Finding> Findings, int FileCount, int RuleApplications, bool FullScan, int FixedCount = 0)
{
    public IEnumerable<Finding> NewFailures => Findings.Where(f => !f.Legacy && f.Severity == Severity.Fail);

    public IEnumerable<Finding> NewWarnings => Findings.Where(f => !f.Legacy && f.Severity == Severity.Warn);

    public int LegacyCount => Findings.Count(f => f.Legacy);
}

/// <summary>The check could not run as asked. This is never a pass.</summary>
internal sealed class ConventionException(string message) : Exception(message);
