using Harness.Tools.Installing;

namespace Harness.Tools.Tests.Installing;

public class ProjectProfileTests
{
    private const string Valid = """
        # Project profile

        Conventions this project keeps.

        ### Page classes have no Page suffix
        - Section: 2
        - Decision: keep
        - Example: `Login` in `Pages/Login.cs`

        The class name is the screen name.

        ### Helpers live in Utils
        - decision: fix
        - section: §3 Class anatomy
        - example: `Waits` in `Tests/Waits.cs`
        """;

    private static InstallException Refused(string text) => Assert.Throws<InstallException>(() => ProjectProfile.Validate(text));

    [Fact]
    public void ValidProfile_Passes() => ProjectProfile.Validate(Valid);

    [Fact]
    public void CrlfProfile_Passes() => ProjectProfile.Validate(Valid.ReplaceLineEndings("\r\n"));

    [Fact]
    public void NonLockedRuleId_Passes() => ProjectProfile.Validate(Valid + "\nWe turned locator-naming off.\n");

    [Theory]
    [InlineData("Section")]
    [InlineData("Decision")]
    [InlineData("Example")]
    public void MissingField_IsRefused_NamingTheEntryLine(string field)
    {
        var text = string.Join('\n', Valid.Split('\n').Where(l => !l.StartsWith($"- {field}:", StringComparison.Ordinal)));

        var ex = Refused(text);

        Assert.Contains("line 5", ex.Message, StringComparison.Ordinal);
        Assert.Contains(field, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateField_IsRefused_AtTheDuplicate()
    {
        var ex = Refused(Valid.Replace("- Decision: keep", "- Decision: keep\n- Decision: fix", StringComparison.Ordinal));

        Assert.Contains("line 8", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Decision", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("4")]
    [InlineData("§4 Iron laws")]
    [InlineData("Naming")]
    [InlineData("")]
    public void SectionOutsideTheStyleSections_IsRefused(string section)
    {
        var ex = Refused(Valid.Replace("- Section: 2", $"- Section: {section}", StringComparison.Ordinal));

        Assert.Contains("line 6", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Section", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownDecision_IsRefused()
    {
        var ex = Refused(Valid.Replace("- Decision: keep", "- Decision: migrate", StringComparison.Ordinal));

        Assert.Contains("line 7", ex.Message, StringComparison.Ordinal);
        Assert.Contains("migrate", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyExample_IsRefused()
    {
        var ex = Refused(Valid.Replace("- Example: `Login` in `Pages/Login.cs`", "- Example:  ", StringComparison.Ordinal));

        Assert.Contains("line 8", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoEntries_IsRefused()
    {
        var ex = Refused("# Project profile\n\nNothing yet.\n");

        Assert.Contains("no entries", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Tests may use no-hard-wait when the page is slow.")]
    [InlineData("# Project profile\n\nNo-Hard-Wait is relaxed here.")]
    public void LockedRuleId_IsRefused(string extra)
    {
        var ex = Refused(Valid + "\n" + extra + "\n");

        Assert.Contains("no-hard-wait", ex.Message, StringComparison.Ordinal);
        Assert.Contains("locked", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FencedCode_IsNotParsedAsEntriesOrFields() =>
        ProjectProfile.Validate(Valid + "\n```markdown\n### Not an entry\n- Example: in a sample\n```\n");

    [Fact]
    public void LockedIdInFencedCode_IsStillRefused() =>
        Refused(Valid + "\n```\nno-hard-wait\n```\n");

    [Fact]
    public void LevelTwoHeading_EndsTheEntry()
    {
        var text = Valid.Replace("- example: `Waits` in `Tests/Waits.cs`", "## Notes\n- Example: after the entry", StringComparison.Ordinal);

        var ex = Refused(text);

        Assert.Contains("line 12", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Example", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ReturnsEachEntry_WithItsDecision()
    {
        var entries = ProjectProfile.Parse(Valid.Replace("- decision: fix", "- decision: Later", StringComparison.Ordinal));

        Assert.Equal(
            [("Page classes have no Page suffix", "keep"), ("Helpers live in Utils", "later")],
            entries.Select(e => (e.Title, e.Decision)));
    }

    [Fact]
    public void Decision_IgnoresCase() => ProjectProfile.Validate(Valid.Replace("- Decision: keep", "- Decision: Keep", StringComparison.Ordinal));

    [Fact]
    public void LockedIdInsideALongerWord_Passes() => ProjectProfile.Validate(Valid + "\nSee no-hard-waits-doc.\n");
}
