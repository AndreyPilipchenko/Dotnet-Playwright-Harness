using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml;
using Harness.Tools.Reports;

namespace Harness.Tools.Atlassian;

/// <summary>
/// Imports a TRX run into Xray as a Test Execution: each test's <c>tc:</c> ids lead to the TC record and its
/// <c>jira:</c> key. Prints what it would send; posts only with <c>--apply</c> (Ask rule <c>atlassian-write</c>).
/// </summary>
internal static class XrayImportCommand
{
    public const string Usage = """
          xray-import          Import TRX results into Xray as a Test Execution, through each test's tc: category
                               and the TC record's jira: key. Prints the import; posts only with --apply.
                               Exit 1 when a secret is found or the import fails, 2 when nothing could be imported:
                                 --results <file-or-folder>        (required: a .trx file, or a folder of them)
                                 --root <dir>                      (default: current directory)
                                 --execution <KEY>                 (add to this Test Execution instead of a new one)
                                 --summary <text>                  (the new Test Execution's summary)
                                 --evidence <folder>               (attach failed tests' traces, after secret-scan)
                                 --apply                           (post the import)
        """;

    private const string ForbiddenEnv = "ATLASSIAN_API_TOKEN,XRAY_CLIENT_SECRET";

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env)
    {
        using var handler = new HttpClientHandler();
        return Run(args, stdout, stderr, env, handler);
    }

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, Func<string, string?> env, HttpMessageHandler handler)
    {
        if (!ReportOptions.TryParse(args, ["--results", "--root", "--execution", "--summary", "--evidence"], ["--apply"], out var options, out var error))
        {
            stderr.WriteLine(error);
            return ExitCodes.Usage;
        }

        if (options.Single("--results") is not { } results)
        {
            stderr.WriteLine("xray-import needs --results.");
            return ExitCodes.Usage;
        }

        var root = options.Single("--root") ?? Directory.GetCurrentDirectory();
        TrxRun run;
        AtlassianSettings settings;
        Dictionary<string, string?> keys;
        try
        {
            var files = TrxReader.Find(results);
            if (files.Length == 0)
            {
                stderr.WriteLine($"Not checked: no TRX at {results}.");
                return ExitCodes.NotChecked;
            }

            run = TrxReader.Read(files);
            settings = AtlassianSettings.Load(root);
            var folder = Path.Combine(root, "docs", "qa", "test-cases");
            keys = Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.md").Select(f => SyncRecord.Read("tc", f)).ToDictionary(r => r.Id, r => r.Field("jira"), StringComparer.Ordinal)
                : [];
        }
        catch (Exception ex) when (ex is AtlassianException or XmlException or InvalidDataException or IOException)
        {
            stderr.WriteLine("Not checked: " + ex.Message);
            return ExitCodes.NotChecked;
        }

        // A failed test also marks the run failed, so only a failure that no test shows is a run problem.
        if (run.RunProblem is not null && !run.With(TrxOutcome.Failed).Any())
        {
            stderr.WriteLine("Warning: the run itself reported a failure, so these results may be incomplete.");
        }

        var groups = GroupByTest(run, keys, stdout);
        if (groups.Count == 0)
        {
            stderr.WriteLine("Nothing to import: no test leads to a TC record with a jira: key.");
            return ExitCodes.NotChecked;
        }

        var forbidden = SecretScanCommand.ForbiddenValues(ForbiddenEnv, TextWriter.Null, env);
        var leaks = groups.SelectMany(g => ReportSecrets.Kinds(g.Comment, forbidden).Select(kind => $"{g.Key} ({g.Cases}): the comment holds {kind}")).ToList();
        foreach (var leak in leaks)
        {
            stderr.WriteLine(leak);
        }

        if (leaks.Count > 0)
        {
            stderr.WriteLine("Nothing was sent. Remove the secret from the test's failure message first.");
            return ExitCodes.Failed;
        }

        var evidence = options.Single("--evidence");
        if (evidence is not null)
        {
            // D3: traces are attached only after the whole folder scans clean.
            var scan = SecretScanCommand.Run(["--path", evidence, "--forbid-env", ForbiddenEnv], stdout, stderr, env);
            if (scan != ExitCodes.Ok)
            {
                stderr.WriteLine("Nothing was sent: the evidence folder did not scan clean.");
                return scan;
            }
        }

        var tests = new JsonArray();
        foreach (var group in groups)
        {
            stdout.WriteLine($"{group.Key}  {group.Status}  {group.Cases}: {string.Join(", ", group.Tests.Select(t => t.Name))}");
            var test = new JsonObject { ["testKey"] = group.Key, ["status"] = group.Status, ["comment"] = group.Comment };
            if (evidence is not null)
            {
                var attached = new JsonArray();
                foreach (var failed in group.Tests.Where(t => t.Outcome == TrxOutcome.Failed))
                {
                    var trace = Directory.GetFiles(evidence, $"*-{TraceFingerprint(failed.Name)}.zip").FirstOrDefault();
                    stdout.WriteLine(trace is null ? $"    no trace for {failed.Name}" : $"    evidence: {Path.GetFileName(trace)}");
                    if (trace is not null)
                    {
                        attached.Add(new JsonObject
                        {
                            ["data"] = Convert.ToBase64String(File.ReadAllBytes(trace)),
                            ["filename"] = Path.GetFileName(trace),
                            ["contentType"] = "application/zip",
                        });
                    }
                }

                if (attached.Count > 0)
                {
                    test["evidence"] = attached;
                }
            }

            tests.Add(test);
        }

        if (!options.ContainsKey("--apply"))
        {
            stdout.WriteLine($"Dry run: rerun with --apply to import {groups.Count} test(s).");
            return ExitCodes.Ok;
        }

        var execution = new JsonObject();
        if (options.Single("--execution") is { } key)
        {
            execution["testExecutionKey"] = key;
        }
        else
        {
            var info = new JsonObject
            {
                ["project"] = settings.JiraProject,
                ["summary"] = options.Single("--summary") ?? (run.Start is { } s ? "Automated run " + s.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "Automated run"),
            };
            if (run.Start is { } start)
            {
                info["startDate"] = Date(start);
                info["finishDate"] = Date(start + run.Duration);
            }

            execution["info"] = info;
        }

        execution["tests"] = tests;
        try
        {
            using var client = new AtlassianClient(AtlassianCredentials.From(env), handler);
            var reply = client.XrayImportAsync(execution).GetAwaiter().GetResult();
            stdout.WriteLine($"Imported: Test Execution {(string?)reply?["key"]}");
            return ExitCodes.Ok;
        }
        catch (AtlassianException ex)
        {
            stderr.WriteLine("Failed: " + ex.Message);
            return ex.Status is null ? ExitCodes.NotChecked : ExitCodes.Failed;
        }
    }

    /// <summary>
    /// The 8 hex digits that <c>TraceFiles.PathFor</c> puts in a trace's file name. Its input is the test's full name
    /// as <see cref="TrxReader"/> gives it (class, then the TRX test name), on all three frameworks.
    /// </summary>
    internal static string TraceFingerprint(string fullName) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullName)), 0, 4).ToLowerInvariant();

    private static List<Group> GroupByTest(TrxRun run, Dictionary<string, string?> keys, TextWriter stdout)
    {
        var groups = new List<Group>();
        foreach (var test in run.Tests)
        {
            if (test.Cases.Count == 0)
            {
                stdout.WriteLine($"Skipped  {test.Name}: no tc: category");
            }

            foreach (var id in test.Cases)
            {
                if (!keys.TryGetValue(id, out var key))
                {
                    stdout.WriteLine($"Skipped  {test.Name}: {id} has no record in docs/qa/test-cases");
                }
                else if (key is null)
                {
                    stdout.WriteLine($"Skipped  {test.Name}: {id} has no jira: key; run atlassian-sync --kind tc first");
                }
                else
                {
                    var group = groups.Find(g => g.Key == key) ?? Add(groups, new Group(key));
                    group.Add(id, test);
                }
            }
        }

        return groups;
    }

    private static Group Add(List<Group> groups, Group group)
    {
        groups.Add(group);
        return group;
    }

    private static string Date(DateTimeOffset time) => time.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);

    /// <summary>The tests that report on one Xray Test. The worst outcome wins.</summary>
    private sealed class Group(string key)
    {
        private readonly List<string> cases = [];

        public string Key { get; } = key;

        public List<TrxTest> Tests { get; } = [];

        public string Cases => string.Join(", ", cases);

        public string Status =>
            Tests.Any(t => t.Outcome == TrxOutcome.Failed) ? "FAILED"
            : Tests.Any(t => t.Outcome == TrxOutcome.Skipped) ? "TO DO"
            : "PASSED";

        public string Comment => string.Join('\n', Tests.Select(t => $"{t.Name}: {t.Outcome}" + (t.Message is null ? string.Empty : "\n" + t.Message)));

        public void Add(string id, TrxTest test)
        {
            if (!cases.Contains(id))
            {
                cases.Add(id);
            }

            if (!Tests.Contains(test))
            {
                Tests.Add(test);
            }
        }
    }
}
