using System.Text.Json.Nodes;
using Harness.Tools.Conventions;

namespace Harness.Tools.Tests.Conventions;

public class LayerMapTests
{
    private static LayerMap Pilot() => LayerMap.Parse(JsonNode.Parse(
        """{ "framework": ["PlaywrightExamples"], "tests": ["PlaywrightExamples/Tests"] }"""));

    [Theory]
    [InlineData("src/S.Framework/Pages/A.cs", "Pages")]
    [InlineData("src/S.Framework/Apis/A.cs", "Apis")]
    [InlineData("src/S.Framework/Utils/Extensions/A.cs", "Utils")]
    [InlineData("src/S.Framework/X.cs", "Framework")]
    [InlineData("tests/S.Tests/Ui/A.cs", "Tests")]
    [InlineData("tests/S.Tests/Setup/A.cs", "Setup")]
    [InlineData("other/A.cs", "None")]
    [InlineData("src/S.Framework/bin/A.cs", "None")]
    [InlineData("src/S.Framework/A.txt", "None")]
    public void Default_MatchesTodaysLayout(string path, string expected) =>
        Assert.Equal(expected, LayerMap.Default.Of(path).ToString());

    [Theory]
    [InlineData("tests/S.Tests/Ui/A.cs", "Ui")]
    [InlineData("tests/S.Tests/Api/Deep/A.cs", "Api")]
    [InlineData("tests/S.Tests/A.cs", null)]
    [InlineData("src/S/Ui/A.cs", null)]
    public void Default_TestFolder(string path, string? expected) =>
        Assert.Equal(expected, LayerMap.Default.TestFolder(path));

    [Fact]
    public void Default_TestDataFolder_IsTodays() =>
        Assert.Equal("resources/testData", LayerMap.Default.TestDataFolder);

    [Theory]
    [InlineData("PlaywrightExamples/TestBase.cs", "Framework")]
    [InlineData("PlaywrightExamples/Pages/LoginPage.cs", "Pages")]
    [InlineData("PlaywrightExamples/Tests/CartTests.cs", "Tests")]
    [InlineData("PlaywrightExamples/Tests/Setup/A.cs", "Setup")]
    [InlineData("src/S.Framework/Pages/A.cs", "None")]
    public void Layout_PilotShape(string path, string expected) =>
        Assert.Equal(expected, Pilot().Of(path).ToString());

    [Fact]
    public void Layout_PilotShape_CsprojIsFrameworkNotTests()
    {
        var map = Pilot();

        Assert.True(map.IsUnderFramework("PlaywrightExamples/PlaywrightExamples.csproj"));
        Assert.False(map.IsUnderFramework("PlaywrightExamples/Tests/X.csproj"));
    }

    [Theory]
    [InlineData("PlaywrightExamples", true)]
    [InlineData("PlaywrightExamples/Tests", true)]
    [InlineData("PlaywrightExamples/Pages", false)]
    [InlineData("Other", false)]
    public void Layout_PilotShape_HoldsTests(string folder, bool expected) =>
        Assert.Equal(expected, Pilot().HoldsTests(folder));

    [Theory]
    [InlineData("tests", true)]
    [InlineData("tests/S.Tests", true)]
    [InlineData("src/S.Framework", false)]
    [InlineData("", true)]
    public void Default_HoldsTests(string folder, bool expected) =>
        Assert.Equal(expected, LayerMap.Default.HoldsTests(folder));

    [Fact]
    public void Layout_TestFolder_IsTheSegmentAfterTheTestsPattern() =>
        Assert.Equal("Api", LayerMap.Parse(JsonNode.Parse("""{ "tests": ["e2e"] }""")).TestFolder("e2e/Api/A.cs"));

    [Theory]
    [InlineData("App/TestBase.cs", "Setup")]
    [InlineData("App/Hooks/Global.cs", "Setup")]
    [InlineData("App/CartTests.cs", "Tests")]
    [InlineData("App/TestBase2.cs", "Tests")]
    public void Layout_Setup_TakesFilesAndFolders(string path, string expected) =>
        Assert.Equal(expected, LayerMap.Parse(JsonNode.Parse("""{ "tests": ["App"], "setup": ["App/TestBase.cs", "App/Hooks"] }""")).Of(path).ToString());

    [Fact]
    public void Layout_Setup_HasNoTestFolder() =>
        Assert.Null(LayerMap.Parse(JsonNode.Parse("""{ "tests": ["App"], "setup": ["App/Hooks"] }""")).TestFolder("App/Hooks/Api/A.cs"));

    [Fact]
    public void Layout_Setup_InsideAFrameworkFolder_IsSetup() =>
        Assert.Equal(Layer.Setup, LayerMap.Parse(JsonNode.Parse("""{ "framework": ["App"], "tests": ["App/Tests"], "setup": ["App/TestBase.cs"] }""")).Of("App/TestBase.cs"));

    [Fact]
    public void Layout_MatchesFoldersWithoutCase() =>
        Assert.Equal(Layer.Tests, LayerMap.Parse(JsonNode.Parse("""{ "tests": ["app/tests"] }""")).Of("App/Tests/CartTests.cs"));

    [Theory]
    [InlineData("src/A.cs", "None")]
    [InlineData("tests/A.cs", "None")]
    public void Default_AFileDirectlyInSrcOrTests_IsNotALayer(string path, string expected) =>
        Assert.Equal(expected, LayerMap.Default.Of(path).ToString());

    [Fact]
    public void Layout_StarNeverMatchesADotFolder()
    {
        var map = LayerMap.Parse(JsonNode.Parse("""{ "framework": ["*"], "tests": ["*/Tests"] }"""));

        Assert.Equal(Layer.None, map.Of(".harness/tools/Harness.Tools/Cli.cs"));
        Assert.Equal(Layer.Framework, map.Of("App/TestBase.cs"));
    }

    [Fact]
    public void Layout_SameFolderInBoth_TestsWins() =>
        Assert.Equal(Layer.Tests, LayerMap.Parse(JsonNode.Parse("""{ "framework": ["App"], "tests": ["App"] }""")).Of("App/A.cs"));

    [Fact]
    public void Layout_BackslashesEqualSlashes()
    {
        var map = LayerMap.Parse(JsonNode.Parse("""{ "tests": ["PlaywrightExamples\\Tests"] }"""));

        Assert.Equal(Layer.Tests, map.Of("PlaywrightExamples/Tests/A.cs"));
        Assert.Equal(Layer.Tests, map.Of("PlaywrightExamples\\Tests\\A.cs"));
    }

    [Fact]
    public void Layout_MissingKeysTakeDefaults()
    {
        var map = LayerMap.Parse(JsonNode.Parse("""{ "tests": ["T"] }"""));

        Assert.Equal(Layer.Pages, map.Of("src/S.Framework/Pages/A.cs"));
        Assert.Equal(Layer.Tests, map.Of("T/A.cs"));
        Assert.Equal(Layer.None, map.Of("tests/S.Tests/Ui/A.cs"));
        Assert.Equal("resources/testData", map.TestDataFolder);
    }

    [Fact]
    public void Layout_TestData_IsKeptWithSlashes() =>
        Assert.Equal("App/resources/testData", LayerMap.Parse(JsonNode.Parse("""{ "testData": "App\\resources\\testData" }""")).TestDataFolder);

    [Fact]
    public void Parse_Null_IsDefault() =>
        Assert.Same(LayerMap.Default, LayerMap.Parse(null));

    [Theory]
    [InlineData("""{ "tests": [""] }""", "\"\"")]
    [InlineData("""{ "tests": ["../x"] }""", "../x")]
    [InlineData("""{ "tests": ["C:/x"] }""", "C:/x")]
    [InlineData("""{ "tests": ["/x"] }""", "/x")]
    [InlineData("""{ "tests": ["a/**"] }""", "a/**")]
    [InlineData("""{ "tests": ["a/b*"] }""", "a/b*")]
    [InlineData("""{ "framework": ["a//b"] }""", "a//b")]
    [InlineData("""{ "tests": [1] }""", "tests")]
    [InlineData("""{ "tests": "T" }""", "tests")]
    [InlineData("""{ "tests": [] }""", "tests")]
    [InlineData("""{ "testData": "../x" }""", "../x")]
    [InlineData("""{ "testData": "a/*" }""", "a/*")]
    [InlineData("""{ "tset": ["T"] }""", "tset")]
    [InlineData("""{ "setup": ["../TestBase.cs"] }""", "../TestBase.cs")]
    [InlineData("""{ "setup": [] }""", "setup")]
    [InlineData("""["T"]""", "layout")]
    public void Parse_RejectsBadInput(string json, string named)
    {
        var ex = Assert.Throws<ConventionException>(() => LayerMap.Parse(JsonNode.Parse(json)));

        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchRoots_AreLiteralHeads()
    {
        Assert.Equal(["src", "tests"], LayerMap.Default.SearchRoots);
        Assert.Equal(["src", "A/B"], LayerMap.Parse(JsonNode.Parse("""{ "tests": ["A/B/*/C"] }""")).SearchRoots);
        Assert.Equal(["PlaywrightExamples"], Pilot().SearchRoots);
    }

    [Fact]
    public void Describe_NamesThePatterns() =>
        Assert.Equal("src/*, tests/*", LayerMap.Default.Describe());

    [Fact]
    public void Load_NoProjectJson_IsDefault()
    {
        using var root = new TempDir();

        Assert.Same(LayerMap.Default, LayerMap.Load(root.Path));
    }

    [Fact]
    public void Load_ReadsLayout()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", """{ "framework": "nunit", "layout": { "tests": ["e2e"] } }""");

        Assert.Equal(Layer.Tests, LayerMap.Load(root.Path).Of("e2e/A.cs"));
    }

    [Fact]
    public void Load_InvalidJson_Throws()
    {
        using var root = new TempDir();
        root.Write(".harness/project.json", "{ not json");

        Assert.Throws<ConventionException>(() => LayerMap.Load(root.Path));
    }
}
