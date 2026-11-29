using Harness.Tools.Hooks;

namespace Harness.Tools.Tests.Hooks;

/// <summary>
/// <c>ShellText.Shape</c> is what hook-events.jsonl records as a shell rule's trigger: command
/// names and flag names only, never a value.
/// </summary>
public class ShellShapeTests
{
    [Theory]
    [InlineData("gci env:", "gci env:")]
    [InlineData("Get-ChildItem Env: | Sort-Object Name", "Get-ChildItem Env: | Sort-Object")]
    [InlineData("dotnet user-secrets list --project src/App", "dotnet user-secrets list --project")]
    [InlineData("dotnet user-secrets set Password hunter", "dotnet user-secrets set")]
    [InlineData("git reset --hard HEAD~1", "git reset --hard")]
    [InlineData("git commit -m \"fix the login\"", "git commit -m")]
    [InlineData("git commit \"letmein\"", "git commit")]
    [InlineData("cd C:\\x && dotnet test --filter \"Category=tc:TC-001\"", "cd && dotnet test --filter")]
    [InlineData("Remove-Item -Recurse -Force .\\bin", "Remove-Item -Recurse -Force")]
    [InlineData("taskkill /F /IM chrome.exe", "taskkill /F /IM")]
    [InlineData("/usr/bin/printenv", "printenv")]
    [InlineData("dotnet .harness/tools/Harness.Tools.dll atlassian-sync --apply", "dotnet Harness.Tools.dll atlassian-sync --apply")]
    public void KeepsCommandAndFlagNames(string command, string shape)
    {
        Assert.Equal(shape, ShellText.Shape(command));
    }

    [Theory]
    [InlineData("curl -H \"Authorization: Bearer abc123\" https://x/api?token=s3cret", "abc123", "s3cret")]
    [InlineData("echo letmein password", "letmein", "password")]
    [InlineData("mysql -psupersecret -e \"DELETE FROM users\"", "supersecret", "users")]
    [InlineData("curl --user=admin:hunter2 https://x", "hunter2", "admin")]
    [InlineData("$env:API_TOKEN = 'tok'; echo $env:API_TOKEN", "API_TOKEN", "tok")]
    public void DropsValues(string command, string value1, string value2)
    {
        var shape = ShellText.Shape(command);

        Assert.DoesNotContain(value1, shape, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(value2, shape, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IsCappedInLength()
    {
        Assert.True(ShellText.Shape(string.Join(" && ", Enumerable.Repeat("git status --short", 50))).Length <= 200);
    }
}
