using System.Text.Json.Nodes;
using Harness.Tools.Reports;

namespace Harness.Tools.Atlassian;

/// <summary>
/// Publishes a Markdown file as a Confluence page in the configured space. The page is found by its title (D2):
/// updated when it exists, created under the parent page when not. Writes only with <c>--apply</c>
/// (Ask rule <c>atlassian-write</c>).
/// </summary>
internal static class ConfluencePublishCommand
{
    public const string Usage = """
          confluence-publish   Publish a Markdown file as a Confluence page in atlassian.confluence.space: the page
                               with that title is updated, or created under the parent page. Writes only with
                               --apply. Exit 1 when a secret is found or the write fails, 2 when it could not look:
                                 --source <file.md>                (required; a front-matter block is left out)
                                 --title <text>                    (required)
                                 --root <dir>                      (default: current directory)
                                 --apply                           (write the page)
        """;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env)
    {
        using var handler = new HttpClientHandler();
        return Run(args, stdout, stderr, env, handler);
    }

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env, HttpMessageHandler handler)
    {
        if (!ReportOptions.TryParse(args, ["--source", "--title", "--root"], ["--apply"], out var options, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        if (options.Single("--source") is not { } source || options.Single("--title") is not { } title)
        {
            stderr.WriteLine("confluence-publish needs --source and --title.");
            return ExitCodes.Usage;
        }

        if (!File.Exists(source))
        {
            stderr.WriteLine($"Not checked: {source} does not exist.");
            return ExitCodes.NotChecked;
        }

        var markdown = WithoutFrontMatter(File.ReadAllText(source).ReplaceLineEndings("\n"));
        var forbidden = SecretScanCommand.ForbiddenValues("ATLASSIAN_API_TOKEN,XRAY_CLIENT_SECRET", TextWriter.Null, env);
        var leaks = ReportSecrets.Kinds(markdown, forbidden);
        if (leaks.Count > 0)
        {
            stderr.WriteLine($"{Path.GetFileName(source)}: {string.Join(", ", leaks.Order(StringComparer.Ordinal))}. Nothing was sent.");
            return ExitCodes.Failed;
        }

        var body = Storage.FromMarkdown(markdown);
        try
        {
            var settings = AtlassianSettings.Load(options.Single("--root") ?? Directory.GetCurrentDirectory());
            using var client = new AtlassianClient(AtlassianCredentials.From(env), handler);
            var (_, spaces) = client.SiteAsync(HttpMethod.Get, "/wiki/api/v2/spaces?keys=" + Uri.EscapeDataString(settings.ConfluenceSpace)).GetAwaiter().GetResult();
            var spaceId = (string?)(spaces?["results"] as JsonArray ?? []).FirstOrDefault()?["id"]
                ?? throw new AtlassianException($"No Confluence space has the key {settings.ConfluenceSpace} (atlassian.confluence.space).");
            var page = Find(client, spaceId, title);
            string? parentId = null;
            if (page is null)
            {
                parentId = (string?)Find(client, spaceId, settings.ConfluenceParentPage)?["id"]
                    ?? throw new AtlassianException($"Space {settings.ConfluenceSpace} has no page titled \"{settings.ConfluenceParentPage}\" (atlassian.confluence.parentPage).");
            }

            var version = (int?)page?["version"]?["number"] ?? 0;
            var apply = options.ContainsKey("--apply");
            stdout.WriteLine(page is null
                ? $"{(apply ? "Create" : "Would create")} \"{title}\" under \"{settings.ConfluenceParentPage}\" in space {settings.ConfluenceSpace} ({body.Length} characters)"
                : $"{(apply ? "Update" : "Would update")} \"{title}\" (page {(string?)page["id"]}, version {version} → {version + 1}, {body.Length} characters)");
            if (!apply)
            {
                stdout.WriteLine("Dry run: rerun with --apply to publish it.");
                return ExitCodes.Ok;
            }

            return Write(client, stdout, stderr, spaceId, parentId, page, title, body, version);
        }
        catch (AtlassianException ex)
        {
            stderr.WriteLine("Not checked: " + ex.Message);
            return ExitCodes.NotChecked;
        }
    }

    private static int Write(AtlassianClient client, TextWriter stdout, TextWriter stderr, string spaceId, string? parentId, JsonNode? page, string title, string body, int version)
    {
        var content = new JsonObject { ["representation"] = "storage", ["value"] = body };
        try
        {
            if (page is null)
            {
                var create = new JsonObject { ["spaceId"] = spaceId, ["status"] = "current", ["title"] = title, ["parentId"] = parentId, ["body"] = content };
                var (_, created) = client.SiteAsync(HttpMethod.Post, "/wiki/api/v2/pages", create).GetAwaiter().GetResult();
                stdout.WriteLine($"Created page {(string?)created?["id"]}");
            }
            else
            {
                var id = (string)page["id"]!;
                // A Confluence update needs exactly the next version number; anything else is a 409.
                var update = new JsonObject { ["id"] = id, ["status"] = "current", ["title"] = title, ["body"] = content, ["version"] = new JsonObject { ["number"] = version + 1 } };
                client.SiteAsync(HttpMethod.Put, "/wiki/api/v2/pages/" + Uri.EscapeDataString(id), update).GetAwaiter().GetResult();
                stdout.WriteLine($"Updated page {id} to version {version + 1}");
            }

            return ExitCodes.Ok;
        }
        catch (AtlassianException ex)
        {
            stderr.WriteLine("Failed: " + ex.Message);
            return ExitCodes.Failed;
        }
    }

    private static JsonNode? Find(AtlassianClient client, string spaceId, string title)
    {
        var (_, pages) = client.SiteAsync(HttpMethod.Get, $"/wiki/api/v2/pages?space-id={Uri.EscapeDataString(spaceId)}&title={Uri.EscapeDataString(title)}").GetAwaiter().GetResult();
        return (pages?["results"] as JsonArray ?? []).FirstOrDefault();
    }

    private static string WithoutFrontMatter(string text)
    {
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return text;
        }

        var end = text.IndexOf("\n---\n", 3, StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 5)..].TrimStart('\n');
    }
}
