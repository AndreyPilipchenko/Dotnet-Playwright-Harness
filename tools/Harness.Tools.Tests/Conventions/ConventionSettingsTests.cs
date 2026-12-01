using System.Text.Json.Nodes;
using Harness.Tools.Conventions;

namespace Harness.Tools.Tests.Conventions;

public class ConventionSettingsTests
{
    private static ConventionSettings Parse(string json) => ConventionSettings.Parse(JsonNode.Parse(json));

    [Fact]
    public void LockedRules_AreTheHardRules()
    {
        string[] expected =
        [
            "async-discipline", "mixed-test-frameworks", "no-hard-wait", "no-persistent-dialog-handler", "no-skipped-test",
            "playwright-internal-api", "secret-in-test-data", "secret-literal",
        ];

        Assert.Equal(expected, ConventionRules.All.Where(r => r.Locked).Select(r => r.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EachRule_HasItsGroup_AndLockedIsHard()
    {
        Dictionary<ConventionGroup, string[]> expected = new()
        {
            [ConventionGroup.Hard] =
            [
                "async-discipline", "mixed-test-frameworks", "no-hard-wait", "no-persistent-dialog-handler", "no-skipped-test",
                "playwright-internal-api", "secret-in-test-data", "secret-literal",
            ],
            [ConventionGroup.AntiPattern] =
            [
                "brittle-selector", "credential-literal", "hard-coded-app-url", "no-assertion-in-extension", "no-console-output", "no-id-engine-prefix", "no-try-outside-utils", "secrets-remembered",
                "test-logic", "test-without-verify", "timeout-literal",
            ],
            [ConventionGroup.Architecture] =
            [
                "action-verify-separation", "extension-placement", "layer-boundary", "no-assertion-in-test", "no-base-page",
                "no-element-locator-extension", "no-http-in-test", "no-locator-in-test", "no-navigation-in-test",
                "no-test-data-in-business-layer", "locator-visibility", "page-goto-owner", "test-base-class", "test-data-folder",
                "test-data-pairing", "test-data-source",
            ],
            [ConventionGroup.Style] =
            [
                "anatomy-spacing", "async-naming", "category-vocabulary", "extension-naming", "locator-in-method-body",
                "locator-naming", "test-class-naming",
            ],
        };

        foreach (var (group, ids) in expected)
        {
            Assert.Equal(ids.Order(StringComparer.Ordinal), ConventionRules.All.Where(r => r.Group == group).Select(r => r.Id).Order(StringComparer.Ordinal));
        }

        Assert.All(ConventionRules.All, r => Assert.Equal(r.Group == ConventionGroup.Hard, r.Locked));
    }

    [Fact]
    public void Nothing_GivesTheDefaults()
    {
        var settings = ConventionSettings.Parse(null);

        Assert.Same(ConventionSettings.Default, settings);
        Assert.True(settings.TestMethodAsync);
        Assert.Equal("Tests", settings.TestClassSuffix);
        Assert.Equal("Verify", settings.VerifyPrefix);
        Assert.Contains("Button", settings.LocatorSuffixes);
        Assert.Empty(settings.Rules);
    }

    [Fact]
    public void Categories_Alone_GiveTheDefaults()
    {
        var settings = Parse("""{ "categories": ["smoke"] }""");

        Assert.True(settings.TestMethodAsync);
        Assert.Empty(settings.Rules);
    }

    [Fact]
    public void Rules_TakeOffWarnAndFail()
    {
        var settings = Parse("""{ "rules": { "no-locator-in-test": "off", "async-naming": "warn", "page-goto-owner": "fail" } }""");

        Assert.True(settings.IsOff("no-locator-in-test"));
        Assert.False(settings.IsOff("async-naming"));
        Assert.Equal(Severity.Warn, settings.SeverityOf(ConventionRules.ById("async-naming"), Severity.Fail));
        Assert.Equal(Severity.Fail, settings.SeverityOf(ConventionRules.ById("page-goto-owner"), Severity.Warn));
        Assert.Equal(Severity.Warn, settings.SeverityOf(ConventionRules.ById("no-navigation-in-test"), Severity.Warn));
    }

    [Fact]
    public void Names_AreRead()
    {
        var settings = Parse("""
            { "names": { "testMethodAsync": false, "locatorSuffixes": ["Btn", "Field"], "testClassSuffix": "Spec", "verifyPrefix": "Assert" } }
            """);

        Assert.False(settings.TestMethodAsync);
        Assert.Equal(["Btn", "Field"], settings.LocatorSuffixes);
        Assert.Equal("Spec", settings.TestClassSuffix);
        Assert.Equal("Assert", settings.VerifyPrefix);
    }

    [Fact]
    public void Undecided_IsRead_AndChangesNoSeverity()
    {
        var settings = Parse("""{ "undecided": ["no-locator-in-test", "async-naming"] }""");

        Assert.Equal(["no-locator-in-test", "async-naming"], settings.Undecided);
        Assert.False(settings.IsOff("no-locator-in-test"));
        Assert.Empty(ConventionSettings.Default.Undecided);
    }

    [Fact]
    public void EmptyLocatorSuffixes_AreAllowed()
    {
        Assert.Empty(Parse("""{ "names": { "locatorSuffixes": [] } }""").LocatorSuffixes);
    }

    [Theory]
    [InlineData("""[]""", "conventions")]
    [InlineData("""{ "rules": [] }""", "rules")]
    [InlineData("""{ "rules": { "no-such-rule": "off" } }""", "no-such-rule")]
    [InlineData("""{ "rules": { "no-hard-wait": "off" } }""", "no-hard-wait")]
    [InlineData("""{ "rules": { "secret-literal": "warn" } }""", "secret-literal")]
    [InlineData("""{ "rules": { "async-naming": "error" } }""", "async-naming")]
    [InlineData("""{ "rules": { "async-naming": false } }""", "async-naming")]
    [InlineData("""{ "names": [] }""", "names")]
    [InlineData("""{ "names": { "asyncSuffix": false } }""", "asyncSuffix")]
    [InlineData("""{ "names": { "testMethodAsync": "no" } }""", "testMethodAsync")]
    [InlineData("""{ "names": { "locatorSuffixes": "Button" } }""", "locatorSuffixes")]
    [InlineData("""{ "names": { "locatorSuffixes": ["Button", ""] } }""", "locatorSuffixes")]
    [InlineData("""{ "names": { "locatorSuffixes": [1] } }""", "locatorSuffixes")]
    [InlineData("""{ "names": { "testClassSuffix": "" } }""", "testClassSuffix")]
    [InlineData("""{ "names": { "verifyPrefix": 3 } }""", "verifyPrefix")]
    [InlineData("""{ "categories": ["smoke"], "other": 1 }""", "other")]
    [InlineData("""{ "undecided": "async-naming" }""", "undecided")]
    [InlineData("""{ "undecided": ["no-such-rule"] }""", "no-such-rule")]
    [InlineData("""{ "undecided": ["no-hard-wait"] }""", "no-hard-wait")]
    [InlineData("""{ "undecided": ["async-naming", "async-naming"] }""", "async-naming")]
    [InlineData("""{ "undecided": ["async-naming"], "rules": { "async-naming": "off" } }""", "async-naming")]
    [InlineData("""{ "undecided": [1] }""", "undecided")]
    [InlineData("""{ "categories": "smoke" }""", "conventions.categories")]
    [InlineData("""{ "categories": [1] }""", "conventions.categories")]
    [InlineData("""{ "categories": [""] }""", "conventions.categories")]
    public void InvalidSettings_ThrowNamingTheEntry(string json, string named)
    {
        var ex = Assert.Throws<ConventionException>(() => Parse(json));

        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
    }
}
