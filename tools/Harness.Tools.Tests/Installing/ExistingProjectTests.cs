using Harness.Tools.Installing;

namespace Harness.Tools.Tests.Installing;

public class ExistingProjectTests
{
    private static string Csproj(string tfmElement, params string[] packages) => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>{tfmElement}</PropertyGroup>
          <ItemGroup>
        {string.Concat(packages.Select(p => $"    <PackageReference Include=\"{p}\" Version=\"1.0.0\" />\n"))}  </ItemGroup>
        </Project>
        """;

    private static string NUnitNet8 => Csproj("<TargetFramework>net8.0</TargetFramework>", "Microsoft.Playwright.NUnit", "NUnit", "Microsoft.NET.Test.Sdk");

    [Fact]
    public void NoTestProject_IsNull()
    {
        using var root = new TempDir();
        root.Write("Lib/Lib.csproj", Csproj("<TargetFramework>net8.0</TargetFramework>", "NUnit"));

        Assert.Null(ExistingProject.Find(root.Path));
    }

    [Fact]
    public void NUnitProject_WithoutGlobalJson_IsVsTest()
    {
        using var root = new TempDir();
        root.Write("Shop.Tests/Shop.Tests.csproj", NUnitNet8);

        var found = ExistingProject.Find(root.Path)!;

        Assert.Equal(["Shop.Tests/Shop.Tests.csproj"], found.Projects);
        Assert.Equal(["nunit"], found.Frameworks);
        Assert.Equal(["net8.0"], found.TargetFrameworks);
        Assert.False(found.UnknownTargetFramework);
        Assert.Equal("vstest", found.Runner);
    }

    [Fact]
    public void GlobalJsonSelectingMtp_IsMtp()
    {
        using var root = new TempDir();
        root.Write("Shop.Tests/Shop.Tests.csproj", NUnitNet8);
        root.Write("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

        Assert.Equal("mtp", ExistingProject.Find(root.Path)!.Runner);
    }

    [Fact]
    public void GlobalJsonWithoutTestRunner_IsVsTest()
    {
        using var root = new TempDir();
        root.Write("Shop.Tests/Shop.Tests.csproj", NUnitNet8);
        root.Write("global.json", """{ "sdk": { "version": "10.0.100" } }""");

        Assert.Equal("vstest", ExistingProject.Find(root.Path)!.Runner);
    }

    [Theory]
    [InlineData("xunit.v3", "xunit")]
    [InlineData("xunit.v3.mtp-v2", "xunit")]
    [InlineData("xunit", "xunit-v2")]
    [InlineData("MSTest", "mstest")]
    [InlineData("MSTest.TestFramework", "mstest")]
    [InlineData("nunit", "nunit")]
    public void FrameworkPackage_GivesTheFramework(string package, string framework)
    {
        using var root = new TempDir();
        root.Write("T/T.csproj", Csproj("<TargetFramework>net8.0</TargetFramework>", "Microsoft.Playwright", package));

        Assert.Equal([framework], ExistingProject.Find(root.Path)!.Frameworks);
    }

    [Fact]
    public void TargetFrameworks_GivesEach()
    {
        using var root = new TempDir();
        root.Write("T/T.csproj", Csproj("<TargetFrameworks>net8.0;net9.0</TargetFrameworks>", "Microsoft.Playwright.NUnit", "NUnit"));

        Assert.Equal(["net8.0", "net9.0"], ExistingProject.Find(root.Path)!.TargetFrameworks);
    }

    [Theory]
    [InlineData("<TargetFramework>$(Tfm)</TargetFramework>")]
    [InlineData("")]
    public void TargetFrameworkFromAPropertyOrMissing_IsUnknown(string tfmElement)
    {
        using var root = new TempDir();
        root.Write("T/T.csproj", Csproj(tfmElement, "Microsoft.Playwright.NUnit", "NUnit"));

        var found = ExistingProject.Find(root.Path)!;

        Assert.True(found.UnknownTargetFramework);
        Assert.Empty(found.TargetFrameworks);
    }

    [Theory]
    [InlineData(".harness/tools/T.csproj")]
    [InlineData("T/bin/Debug/T.csproj")]
    [InlineData("T/obj/T.csproj")]
    [InlineData("node_modules/x/T.csproj")]
    public void ProjectsInSkippedFolders_AreIgnored(string path)
    {
        using var root = new TempDir();
        root.Write(path, NUnitNet8);

        Assert.Null(ExistingProject.Find(root.Path));
    }

    [Fact]
    public void AFolderLinkBackToTheRoot_IsNotFollowed()
    {
        using var root = new TempDir();
        root.Write("Shop.Tests/Shop.Tests.csproj", NUnitNet8);
        var link = root.Combine("Shop.Tests", "loop");
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no privilege, unlike a symbolic link.
            using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{root.Path}\"") { RedirectStandardOutput = true, UseShellExecute = false })!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, root.Path);
        }

        try
        {
            Assert.Equal(["Shop.Tests/Shop.Tests.csproj"], ExistingProject.Find(root.Path)!.Projects);
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void MalformedCsproj_ThrowsNamingIt()
    {
        using var root = new TempDir();
        root.Write("T/T.csproj", "<Project>");

        var ex = Assert.Throws<InstallException>(() => ExistingProject.Find(root.Path));
        Assert.Contains("T.csproj", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MalformedGlobalJson_Throws()
    {
        using var root = new TempDir();
        root.Write("Shop.Tests/Shop.Tests.csproj", NUnitNet8);
        root.Write("global.json", "{");

        Assert.Throws<InstallException>(() => ExistingProject.Find(root.Path));
    }

    [Fact]
    public void GlobalJsonWithAStringTest_IsVsTest()
    {
        using var root = new TempDir();
        root.Write("Shop.Tests/Shop.Tests.csproj", NUnitNet8);
        root.Write("global.json", """{ "test": "x" }""");

        Assert.Equal("vstest", ExistingProject.Find(root.Path)!.Runner);
    }

    [Fact]
    public void TwoProjects_GiveDistinctSortedValues()
    {
        using var root = new TempDir();
        root.Write("B/B.csproj", Csproj("<TargetFramework>net9.0</TargetFramework>", "Microsoft.Playwright.MSTest", "MSTest"));
        root.Write("A/A.csproj", NUnitNet8);
        root.Write("C/C.csproj", NUnitNet8);

        var found = ExistingProject.Find(root.Path)!;

        Assert.Equal(["A/A.csproj", "B/B.csproj", "C/C.csproj"], found.Projects);
        Assert.Equal(["mstest", "nunit"], found.Frameworks);
        Assert.Equal(["net8.0", "net9.0"], found.TargetFrameworks);
    }
}
