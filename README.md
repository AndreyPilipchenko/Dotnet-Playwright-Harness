# Dotnet Playwright Harness

A [Claude Code](https://claude.com/claude-code) harness for building Playwright + C#/.NET test frameworks. It supports NUnit, xUnit v3 and MSTest v4.

> **Work in progress.** The skills, agents, hooks and templates are still changing. Commands, package versions and file layouts may change without notice, and there is no stable release yet.

## What it contains

- **Skills and agents** (`.claude/`): 34 skills and 9 agents. They cover conventions for page, Api and test classes, locators, test data and assertions, a QA lifecycle (requirements, test cases, test plans, bug reports, traceability), automating and maintaining tests, reviews, reporting, CI, chaos testing, and Jira, Xray and Confluence.
- **`Harness.Tools`** (`tools/Harness.Tools/`): a C# console app with the Claude Code hooks and the commands below.
- **Templates** (`templates/`): rendered into a walking skeleton for the chosen test framework, and optionally into GitHub Actions workflows and a chaos layer.
- **Docs** (`docs/`): see [Documentation](#documentation).

| Command | Does |
|---|---|
| `scaffold`, `scaffold-ci`, `scaffold-chaos` | Render the walking skeleton, the GitHub Actions workflows (`--xray` adds the Xray import), and the optional chaos layer (Chaos Toolkit) |
| `check-conventions`, `validate-skills` | Check the C# code, and the skills and agents |
| `traceability`, `tracker` | Check the links from requirement to test to bug, and report them as a page |
| `ci-summary`, `dashboard` | Turn TRX results into a Markdown summary and an HTML page |
| `secret-scan`, `package-report` | Fail on secrets in reports, and on vulnerable or outdated packages |
| `scratch-copy` | Copy a project to a throwaway folder, for example to break a test once |
| `atlassian check`, `atlassian-sync`, `xray-import`, `confluence-publish` | Check the Atlassian setup, sync the QA records with Jira and Xray, import results into Xray, publish Markdown to Confluence. Each prints its plan and writes only with `--apply` |

This repository is not a test project. `setup.ps1` copies the harness into your project.

## Quick start

You need the .NET SDK 10 and PowerShell (Windows PowerShell 5.1 or PowerShell 7).

```powershell
scripts/setup.ps1 -Target C:\src\shop-tests -Framework nunit -Name Acme.Shop
```

Then start Claude Code in that project and ask for what you want, for example "create the framework for https://your-app.example". The [walkthrough](#walkthrough) goes through every stage.

## Walkthrough

Each step gives what to type or ask, and what you should see. You don't need to name a skill: the [routing guide](docs/routing-guide.md) lists the requests each one answers. `<Name>` is the name given to setup, and `Harness.Tools.dll` is short for `dotnet .harness/tools/bin/Harness.Tools.dll`.

1. **Prerequisites.**
   - Required: the .NET SDK 10 (projects can also target net8.0 or net9.0), and Windows PowerShell 5.1 or PowerShell 7.
   - Optional: the GitHub CLI `gh` (CI and pull requests), Node with `npx` (`playwright-cli`, to observe pages and run cases by hand), Python 3.12 or later and Docker (the chaos layer), and an Atlassian Cloud site (Jira, Xray, Confluence).
2. **Install.** Run `scripts/setup.ps1 -Target <project> -Framework nunit|xunit|mstest -Name <Name>` from a clone of this repository. It copies the harness under `.harness/` and `.claude/`, builds the tool, and merges the hooks into `.claude/settings.json`. It also adds the line `@.harness/templates/CLAUDE.harness.md` to the project's `CLAUDE.md`, so Claude Code reads the harness's standing instructions. **Restart Claude Code in the project**, then ask "is this machine ready?". You get a table of ready, missing and not-configured items. After cloning a project that already has the harness, run `.harness/setup.ps1`: until then Claude Code still reads the instructions, but the hooks guard nothing.
3. **Scaffold.** Ask "create the framework for https://your-app.example". You get `src/<Name>.Framework` and `tests/<Name>.Tests`, with a first page class and a first test. Set `BASE_URL` to the test environment, never production. Install a browser once after a build with `tests/<Name>.Tests/bin/Debug/net10.0/playwright.ps1 install chromium`. The first run is `dotnet test --project tests/<Name>.Tests/<Name>.Tests.csproj --report-trx`, and it should be green.
4. **Requirements.** Give Claude a story, a specification or acceptance criteria, and ask to analyze it. You get REQ records under `docs/qa/requirements/`, and the gaps and contradictions written up as questions for the business. A Jira story can be the source too: `Harness.Tools.dll atlassian-sync --kind req --import <KEY>` (step 10).
5. **Test cases.** Ask "design test cases for REQ-001". You get TC records under `docs/qa/test-cases/` with steps, expected results and priorities. To keep them as Xray Tests, run `Harness.Tools.dll atlassian-sync --kind tc` after `--kind req`. The dry run prints the plan, and `--apply` writes it.
6. **Automate a case.** Ask "automate TC-001". Claude observes the page, writes the page members and the test, and has the change reviewed by an agent that didn't write it. It breaks the new test once to prove it can fail, then runs it green twice. The test carries a `tc:TC-001` category, and `Harness.Tools.dll traceability` checks the chain from requirement to test.
7. **Run and read results.** Ask "run the smoke tests" or "is this run green". A runner agent reports the counts and each failure's first line, not the whole log. With `TRACE_DIR` set, every failed test leaves a masked Playwright trace. `Harness.Tools.dll ci-summary --results TestResults/<label>` gives a Markdown summary, and `Harness.Tools.dll dashboard --run <label>=TestResults/<label>` an HTML page. Run `Harness.Tools.dll secret-scan --path TestResults/<label>` before sharing anything.
8. **CI.** Ask "add CI". Claude asks which browsers the nightly run covers, then runs `Harness.Tools.dll scaffold-ci --browsers chromium,firefox`. You get static checks on pull requests, smoke on pushes to `main`, and a nightly run with an HTML report. Set the repository variable `BASE_URL`, and map secrets onto the test step as `ci-pipeline` describes. Ask "what did last night's CI run do" to read a run.
9. **Bugs.** When a test fails because the product is wrong, ask to file a bug. You get a BUG record under `docs/qa/bug-reports/`, and the test keeps asserting the documented behaviour, with a `bug:BUG-001` category. When asked, the issue goes to the tracker named by `bugTracker` in `.harness/project.json`: a GitHub issue through `gh` (the default), or a Jira Bug through `Harness.Tools.dll atlassian-sync --kind bug`.
10. **Status and publishing.** Ask "what's our coverage" or "QA status for the release". You get counts, gaps and open bugs, and `Harness.Tools.dll tracker --results TestResults/<label>` writes them as a page. With the Atlassian variables set and an `atlassian` section in `.harness/project.json`:
    - `Harness.Tools.dll atlassian check` says what is ready;
    - `Harness.Tools.dll xray-import --results TestResults/<label>` imports a run as a Test Execution;
    - `Harness.Tools.dll confluence-publish --source docs/qa/test-plans/<plan>.md --title <title>` publishes a page;
    - `Harness.Tools.dll scaffold-ci --xray` imports every nightly run.

    `hook pre-shell` asks before each `--apply`.
11. **Maintain.** Ask "this test fails", "it's flaky" or "it only fails in CI". You get a classification (product, test or framework, intermittent, environment, requirement change) with ranked hypotheses, and a fix only when you ask for one. Ask "what does this change affect" for the tests to rerun, and "is this spec fully covered" for a line-by-line audit by an agent that didn't write the tests.
12. **Chaos (optional).** Ask "add chaos tests". Claude asks which targets the environment has, then runs `Harness.Tools.dll scaffold-chaos --targets docker`. Chaos Toolkit stops a container, kills a pod or slows a dependency while the `chaos` tests run, then always rolls the fault back. Never point it at production.
13. **Update and roll back.** `.harness/update.ps1 -Source <this repository>` brings in a newer harness. A file you changed is never overwritten: the new version is written next to it as `.harness-new`. To roll back, revert the install commit. If it was never committed, restore the files and remove the `@.harness/templates/CLAUDE.harness.md` line from `CLAUDE.md`. Restart Claude Code after either.

## What has been verified

The repository's CI builds the tool and runs its tests on Ubuntu and Windows, checks the setup scripts on both PowerShell editions, and generates and runs a skeleton for each framework on Ubuntu, on Chromium, Firefox and WebKit. All three browsers are verified with real navigation against a sample shop application, on Windows and in a Linux container. Allure on xUnit and MSTest uses preview packages.

The generated workflows were checked with actionlint. `chaos.yml`, and `nightly.yml` with the Xray import, ran on GitHub Actions in a throwaway repository. The commands that `smoke.yml` and `static-checks.yml` run were run one by one on Windows. The Atlassian commands ran against a sandbox Jira, Xray and Confluence site; `confluence-publish --apply` has run only through its tests so far. An acceptance pilot ran every lifecycle stage against a local sample shop application, on all three frameworks, in fresh Claude Code sessions. The details are in the [framework matrix](docs/framework-matrix.md).

## Documentation

- [Routing guide](docs/routing-guide.md): what to ask for, and which skill and agents handle it.
- [Framework matrix](docs/framework-matrix.md): the versions, commands and behaviour verified by spikes.
- [External tools](docs/external-tools.md) and [MCP servers](docs/mcp.md): what was vetted, what was adopted, and the safety rules.
- [Porting notes](docs/porting-notes.md): what was left out of the source harnesses, and why.

## Contributing

Read [CLAUDE.md](CLAUDE.md) for the layout, commands and rules.

## License

[MIT](LICENSE). Parts are adapted from other MIT projects; see [NOTICE.md](NOTICE.md).
