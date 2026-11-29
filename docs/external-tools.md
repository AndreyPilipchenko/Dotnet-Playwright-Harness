# External tools: vetting record

Every external skill, agent or MCP server goes through the vetting gate in this order:

1. Read it fully.
2. Check its provenance.
3. Test it in a scratch project.
4. Compare results with and without it.
5. Decide.

Items marked **pending** have not passed step 3 or 4 and are not used by the harness.

Checked on 2026-11-07 with Claude Code 2.1.319, .NET SDK 10.0.403 and 8.0.411, Node 24.13.1, Windows PowerShell 5.1 and pwsh 7.6.9.

## dotnet/skills (MIT, .NET team at Microsoft)

Distributed as a Claude Code plugin marketplace with `/plugin marketplace add dotnet/skills`.

### `dotnet-test` plugin 1.0.1

The plugin has 26 skills and 10 agents.

**Step 1, read:**
- No risky code was found.
- A pattern scan flagged only two `extensions/powershell.md` files, which are Pester guidance that names `Invoke-WebRequest` as something tests should avoid.
- The plugin includes PowerShell helpers and one Python script (`find_untested_sources.py`).
- Its agents are `.agent.md` files written for GitHub Copilot. Whether they load in Claude Code has not been checked.

**Most relevant skills:**
- **`run-tests`** maps each mode (classic, VSTest, VSTest-to-MTP bridge with `--`, native MTP with `--project`) to:
  - the command shape
  - the filter syntax for each framework (xUnit v3 on MTP uses `--filter-class` / `--filter-trait` / `--filter-query`)
  - the TRX and diagnostic flags
- **`platform-detection`** works out how MSBuild properties take precedence when choosing between VSTest and MTP.
- **`filter-syntax`**, **`assertion-quality`** and **`test-anti-patterns`** are possible inputs for `framework-review`.

**Conflict risk:**
- The `run-tests` description says "ALWAYS USE before running .NET tests", which competes with our `run-tests` skill and `suite-runner` agent.
- `run-tests` reads a repository overlay at `.agents/skill-overlays/dotnet-test/run-tests.md`. The overlay needs frontmatter with `core: dotnet-test/run-tests`, `binding-revision: "1"` and `mode: extend`.
- This gives a clean way to integrate if the plugin is installed: a harness-generated project could ship an overlay that contains its exact commands.

**Decision: take the idea only; the plugin is an optional install.**
- The Phase 1 spikes confirmed its MTP command and filter facts (see `framework-matrix.md`): `--project`, `--report-trx`, `--filter "TestCategory=x"` for NUnit and MSTest, `--filter-trait` for xUnit v3. These go into the `test-framework` and `run-tests` playbooks, written from our spike results.
- The plugin is not installed by `setup.ps1`. Its `run-tests` skill would compete with ours, and its agents are written for GitHub Copilot.
- If a user installs it anyway, `scaffold` writes `.agents/skill-overlays/dotnet-test/run-tests.md` with the project's exact commands, so both skills give the same commands.
- **Overlay checked live (Phase 7c pilot, 2026-11-20, Claude Code 2.1.329, plugin 1.0.1 at project scope):** with the plugin installed, both `run-tests` and `dotnet-test:run-tests` are listed. Asked "run the TC-006 test", the session chose the harness `run-tests`, so the overlay was not read. Asked to use `dotnet-test:run-tests`, the plugin skill read `.agents/skill-overlays/dotnet-test/run-tests.md` and ran the overlay's exact command (`--project`, `--report-trx`, `--filter-trait`) through `suite-runner`. Installing the plugin rewrote `.claude/settings.json` (keys reordered, `enabledPlugins` added) but kept every harness hook and deny rule.

### `eng/skill-validator`

- **`check`** does static analysis of skills, plugins and agents, with no LLM involved.
- **`evaluate`** runs an A/B comparison with an LLM judge, but needs a GitHub Copilot token through the Copilot SDK, so it doesn't fit a Claude-only setup.
- Binaries are published only as `skill-validator-nightly` builds, which are mutable and can't be pinned properly.
- The source repo pins an SDK 11 preview, but the validator itself targets `net10.0`. It **built cleanly with SDK 10.0.403** in a scratch copy.
- **Test run** with `check --skills` on the 24 pom-harness skills:
  - By default it flags every `../` link as an error. `--allow-repo-traversal` turns this off, and we need that because our skills deliberately link to each other.
  - It found one real error: an XML-like tag (`<repository>`) in a skill description, which Claude rejects.
  - It warned about missing code blocks or numbered steps (19 and 7 skills).
  - It warned that `test-case-design` is close to the size where gains drop off (3.7k tokens).

**Decision: adopt as an optional development check for this repo only.**
- Build it from source at a pinned dotnet/skills commit and run it with `check --allow-repo-traversal --skills .claude/skills`.
- Do not depend on the nightly binaries.
- `Harness.Tools validate-skills` is still required, because it covers the harness-specific checks: the routing table, leftover TypeScript or Azure DevOps terms, and links.
- Add the XML-tag rule and a token-size warning to `validate-skills`, so consumers get them without this tool.

## Live page observation: Playwright MCP vs playwright-cli

| | `@playwright/mcp` | `@playwright/cli` |
|---|---|---|
| Version (npm, 2026-11-07) | 0.0.84 (modified 2026-11-03) | 0.1.23 (modified 2026-10-31) |
| License | Apache-2.0 | Apache-2.0 |
| Owner | Microsoft (official) | Microsoft (official) |

**Flags confirmed in the MCP README:**
- `--allowed-origins` and `--blocked-origins`, both semicolon-separated. The blocklist is checked first. The README says this is **not a security boundary** and does not affect redirects.
- `--isolated`, which keeps the browser profile in memory only.
- `--output-dir`
- `--snapshot-mode full|none`
- `--secrets <dotenv file>`, which redacts matching text in tool responses. The README calls it "a convenience and not a security feature".
- `--redact-url-params`

**Effect on harness docs:**
- `docs/mcp.md` must not describe origin limits or secret redaction as protection.
- Throwaway test accounts remain the real safeguard.

The README says the CLI with skills uses fewer tokens than the MCP server, but it gives no numbers.

Both packages depend on `playwright` **1.65.0-alpha-2026-10-30**. Neither has install scripts, and they were installed with `--ignore-scripts`. Both ran against the installed Chrome (`--browser chrome`).

**Measured on 2026-11-07.**

- **Task:** on `https://demo.playwright.dev/todomvc/`, open the page, snapshot, add "buy milk", snapshot, complete it, snapshot, and check that "0 items left" appears.
- **MCP options:** `--headless --isolated --allowed-origins https://demo.playwright.dev`, driven over stdio JSON-RPC by a C# file-based app.
- **CLI:** driven from PowerShell.

| | Playwright MCP 0.0.84 | playwright-cli 0.1.23 |
|---|---|---|
| Task completed | yes | yes |
| Characters returned for the task | 5,151 | 5,615 |
| Fixed context cost | **25 tool schemas, 21,271 characters, loaded in every session** | Bundled `SKILL.md` of 15,702 characters, loaded only when the skill is used |
| Seen by our hooks | **No.** MCP calls bypass the `Bash` and `PowerShell` matchers | **Yes.** It runs through the shell, so `pre-shell` can guard it |
| Origin limits | `--allowed-origins` flag | Same `network.allowedOrigins` key in the config file (`--config`, or `.playwright/cli.config.json` by default). Tested live, see below |
| Code snippets in output | none | Each action prints the JavaScript it ran (`### Ran Playwright code`). Skills must ignore it and write C# instead |

**Decision: adopt `playwright-cli` 0.1.23, pinned, as the default page-observation tool.**
- Playwright MCP stays as a documented alternative that is off by default.
- Reasons for the CLI:
  - it has no fixed context cost
  - our hooks can see it
  - it completes the task as well as the MCP
- Our `automate-test` and `execute-test` playbooks will contain a short C#-oriented command guide instead of the bundled `SKILL.md`. That avoids loading 15.7 KB, and avoids the bundled skill's guidance on generating TypeScript tests.

**Origin limit, tested live on 2026-11-07.**
- Setup: `.playwright/cli.config.json` set to `{"network":{"allowedOrigins":["https://demo.playwright.dev"]}, "browser":{"isolated":true}}`. The CLI picked up the file without a `--config` flag.

| Action | Result |
|---|---|
| `open https://demo.playwright.dev/todomvc/` | Loaded |
| `goto https://example.com/` | `net::ERR_BLOCKED_BY_CLIENT` |
| `fetch('https://example.com/')` from the allowed page | `Failed to fetch` |
| `fetch` to the same origin from the allowed page | OK |

- The harness ships this file, with the test environment's origin, as the automate-test asset `.claude/skills/automate-test/assets/cli.config.json`, which the skill copies to `.playwright/cli.config.json` with the app's origin.
- As the MCP README says for the same feature, this is **not a security boundary**: redirects are not covered. Throwaway test accounts remain the real safeguard.
- The CLI writes snapshots and console logs to `.playwright-cli/` in the working directory. The consumer `.gitignore` must exclude that folder.

**Commands the skills use, verified on 2026-11-08** with 0.1.23 against `https://demo.playwright.dev/todomvc/`, with the origin-limit config above, on pwsh 7.6.9 and Windows PowerShell 5.1:

| Command | Result |
|---|---|
| `npx --yes @playwright/cli@0.1.23 --version` | `0.1.23`. This is also the availability check |
| `… open <url> --browser chrome` | Opened the installed Chrome. Prints the page URL, title, and a link to the snapshot file |
| `… snapshot` | An accessibility tree in YAML. Each element has its role, its accessible name and a ref such as `[ref=e8]` |
| `… fill e8 "buy milk"` | Filled the textbox. Printed the JavaScript it ran: `page.getByRole('textbox', { name: 'What needs to be done?' }).fill(…)` |
| `… press Enter` | Pressed the key and printed a new snapshot link |
| `… check e21`, `… click e30` | Checked the checkbox, followed the link. Each printed the `getByRole(…)` it used |
| `… generate-locator e8` | `getByRole('textbox', { name: 'What needs to be done?' })`. That is JavaScript syntax; in C# it becomes `GetByRole(AriaRole.Textbox, new() { Name = "What needs to be done?" })` |
| `… find "items left"` | The matching snapshot nodes with their context, or `No matches found` |
| `… requests` | The network requests since the page loaded (static files hidden unless `--static`) |
| `… console` | The console messages with counts of errors and warnings |
| `… goto https://example.com/` | `net::ERR_BLOCKED_BY_CLIENT` (the origin limit) |
| `… close` | `Browser 'default' closed` |

- Refs of elements still on the page were unchanged after an in-page update (`e8` stayed `e8`), and new elements got new refs. Skills still take each ref from the latest snapshot.
- Outputs are short: 50 to 1,700 characters per command on this page. A snapshot of a large page is longer. `find` returns only the matching part.
- **PowerShell detail:** calling `npx` through a PowerShell function that forwards `$args` lost the arguments (the CLI printed its help). Calling `npx --yes @playwright/cli@0.1.23 <command>` directly works on both editions.
- **Not verified:** `select`, `upload`, `dialog-accept`, the `request <n>` detail commands, and pages that make API calls. The demo page has none.

## Documentation servers

**Tested on 2026-11-07** with three questions whose answers the Phase 1 spikes verified:

1. How to override `ContextOptions()` in a Playwright .NET `PageTest`.
2. How to filter MSTest by `TestCategory` under MTP.
3. How to filter xUnit v3 by trait under MTP.

Both servers were driven over streamable HTTP by a small PowerShell client, without an API key.

| | Microsoft Learn MCP (`https://learn.microsoft.com/api/mcp`) | Context7 (`https://mcp.context7.com/mcp`) |
|---|---|---|
| Tools, schema size | 3 tools, 4,928 characters | 2 tools, 5,262 characters |
| 1. Playwright `ContextOptions` | **Wrong.** Only Azure Playwright JavaScript pages | **Right.** `public override BrowserNewContextOptions ContextOptions()` from `/websites/playwright_dev_dotnet` |
| 2. MSTest filter | **Right.** `--filter "…TestCategory=CategoryA"` | **Right.** `dotnet test --project … --filter "TestCategory=…" --report-trx` from `/microsoft/testfx` |
| 3. xUnit v3 trait filter | **Right.** Lists `--filter-trait` and the other xUnit options | **Wrong** on both `/xunit/xunit` and `/websites/xunit_net`. It returned the in-process `XunitFilters` API instead |
| Characters per answer | about 21,000 to 23,000 | about 4,300 to 5,500 |

| Candidate | Decision |
|---|---|
| Microsoft Learn MCP | **Adopt as optional, off by default.** Best for the .NET test platform and SDK. Its answers are large, so the skill tells the agent to set a token budget where the client supports one. Queries go to a Microsoft-hosted service |
| Context7 | **Adopt as optional, off by default.** Best for the Playwright .NET API. Sends queries to a third-party hosted service, and works without a key at a lower rate limit. The Claude plugin in this environment asked for authentication, so the documented setup is the plain HTTP server entry |
| NuGet MCP (`NuGet.Mcp.Server` 1.4.23, Microsoft, verified owner) | **Reject.** It starts through `dotnet dnx NuGet.Mcp.Server@1.4.23 --yes` and offers 6 tools, but their schemas are **35,406 characters**, loaded in every session. On a spike project, `upgrade_packages_to_latest` returned `"NuGetSolver could not find a compatible set of package versions … for an unknown reason"` |

Neither documentation server is required, and every skill works without them. No skill names them. `docs/mcp.md` says when each is useful, and that their answers are checked against `framework-matrix.md` before use.

**Open item for `csharp-standards` (Phase 3):** on the same spike project, `dotnet list package --outdated` and `dotnet package list --outdated --format json` also failed. Every package was reported as "Not found at the sources", although all are current on nuget.org and no `nuget.config` was involved. `--vulnerable` worked. The cause must be found before a skill relies on the outdated check.

## GitHub CLI (`gh`) for CI tasks

- Official GitHub tool, MIT license. Version 2.103.3 (2026-10-26) is installed.
- Logged in through the keyring with scopes `repo`, `workflow`, `read:org` and `gist`.
- Replaces the GitHub MCP server, which is rejected: it adds context cost, our hooks can't see it, and it failed to connect in this environment.

**Tested read-only** against the sample project's failed nightly run:

| Command | Result |
|---|---|
| `gh run list --json databaseId,workflowName,conclusion,headBranch` | OK |
| `gh run view <id> --json jobs`, then `ConvertFrom-Json` | OK. Jobs with their conclusions |
| `gh api repos/<owner>/<repo>/actions/runs/<id>/artifacts`, then `ConvertFrom-Json` | OK. 15 artifacts |
| `gh run download <id> -n results-local-api -D <scratch>` | OK. `results-slim.json` with per-test status, 7.8 KB |
| `gh run view <id> --log-failed` | Works, but returned **1.5 MB**. It must never go straight into the conversation |
| `--jq '<filter with "…">'` on Windows PowerShell 5.1 | **Breaks.** 5.1 splits the argument and gh fails with "accepts at most 1 arg(s), received 2" |

**Decision: adopt as the required tool for CI and pull-request skills.** It is optional elsewhere: the core harness works without it.

Used by these skills and agents:
- `ci-pipeline`: `gh workflow run` and `gh run watch`, but only when the user asks.
- `maintain-test`: `gh run list --json …`, `gh run view <id> --json jobs` and `gh run download <id> -n <artifact> -D TestResults/ci/<id>`, to read the TRX from CI. Never `--log-failed` into the conversation. When a log is really needed, `suite-runner` extracts only the failing step.
- `pr-review-loop`, tested read-only on 2026-11-08 (gh 2.103.3):
  - `gh pr view <n> --json number,title,state,reviewDecision,headRefName` works.
  - `gh pr checks <n>` exits 1 and prints "no checks reported" when a PR has none. That isn't a failed check.
  - `gh api graphql -F owner=… -F name=… -F number=… -F query=@<file>` lists `reviewThreads` with `id`, `isResolved`, `isOutdated`, `path`, `line` and the comments. Tried on a public PR, on Windows PowerShell with a query file, which avoids the quoting problem above. The REST list of review comments has no resolved state, so the skill uses this.
  - Replies go through `gh pr comment <n> --body-file <file>` (flag checked in `--help`; not run, because it posts to a live PR). Threaded replies and resolving a thread are writes that weren't tested, so the skill leaves resolving to the user.
- `ci-summary`: reads the downloaded results artifacts.
- `bug-report`: `gh issue create --title <t> --body-file <file>` (flags checked in `gh issue create --help`, 2.103.3), only when the user asks.
- `requirements-analysis`: `gh issue view <n>` to read a story, and `gh issue comment` only when the user asks.

**Rules carried into the skills:**
1. **Read results artifacts, not logs.** CI templates publish a small results artifact (TRX plus a summary JSON) on every run. Skills download it to a gitignored folder and run `Harness.Tools ci-summary` on it. Raw logs are a last resort: run them through the `suite-runner` agent, and only extract the failing step.
2. **Use `--json` with `ConvertFrom-Json`, never `--jq` or `--template` with embedded quotes.** This works on both 5.1 and pwsh 7.
3. **Read-only by default.** These actions need the user's explicit request, and `hook pre-shell` asks before running them:
   - `gh workflow run`
   - `gh run rerun` and `gh run cancel`
   - `gh pr create`, `gh pr merge` and `gh pr comment`
   - `gh issue create`, `gh issue comment`, `gh issue edit` and `gh issue close`
   - `gh release`
   - `gh api` with `-X POST`, `PUT`, `PATCH` or `DELETE`
   - `gh secret` and `gh variable`
4. **Missing or logged out:** the skill says so and stops. `harness-setup` checks `gh auth status` and reports the result without failing.

## actionlint, for the rendered workflows (checked 2026-11-29)

1. **Read:** a static checker for GitHub Actions workflows. It reads `.github/workflows/*.yml` and the `action.yml` of local actions, and checks expressions, contexts, inputs and runner labels. It runs shellcheck on bash `run:` scripts and pyflakes on Python ones. It writes nothing and needs no network.
2. **Provenance:** `rhysd/actionlint`, MIT license, about 4.4k stars, active (last push 2026-07-16). Release v1.7.12 (2026-03-30). It is used through the maintainer's Docker image, pinned by digest: `rhysd/actionlint:1.7.12` = `rhysd/actionlint@sha256:b1934ee5f1c509618f2508e6eb47ee0d3520686341fec936f3b79331f9315667` (Go 1.26.1, ShellCheck 0.11.0). Nothing is installed on the host.
3. **Tested** in a scratch project made with `setup.ps1`, where `scaffold-ci --browsers chromium,firefox,webkit` and `scaffold-chaos --targets docker,kubernetes,toxiproxy` were rendered, and on this repository:
   ```powershell
   docker run --rm --network none -v "${PWD}:/repo:ro" -w /repo rhysd/actionlint@sha256:b1934ee5f1c509618f2508e6eb47ee0d3520686341fec936f3b79331f9315667 -no-color
   ```
   - The folder must be a git repository; otherwise it exits 3 with "No project was found".
   - Rendered `static-checks.yml`, `smoke.yml`, `nightly.yml` (three browsers) and `chaos.yml`: 0 errors, exit 0. The default `scaffold-ci` (no `--browsers`): 0 errors in 3 files. This repository's `ci.yml`: 0 errors.
4. **With and without:** the YAML-parse tests can't see these faults, and actionlint found each one planted in a copy of `smoke.yml`, exit 1:
   - `${{ github.evnt.name }}`: property "evnt" is not defined (`[expression]`);
   - an unquoted `$HOME/x`: shellcheck SC2086 (`[shellcheck]`);
   - `bogus-input` on `./.github/actions/run-tests`: input is not defined, with the action's real inputs listed (`[action]`).
5. **Decision: adopt as a by-hand check for harness maintainers** after a change to `templates/ci/` or `templates/chaos/`. It is not part of the payload, no skill or hook calls it, and consumer projects don't need it.

## Claude Code workflows

Documented at code.claude.com/docs/en/workflows.

- Saved workflows live in `.claude/workflows/*.js` as plain JavaScript.
- They use `agent()`, `pipeline()`, `parallel()` and `phase()`.
- They cannot import modules or access files directly.
- `Date.now()` and `Math.random()` throw inside a workflow.
- They are available on paid plans and can be turned off with `disableWorkflows`.
- In auto mode, prompts that a script passes to `agent()` don't count as user requests.

**Decision:**
- Workflows are allowed, but **optional**.
- Every workflow-driven loop must also work with workflows disabled, by having the main agent drive the subagents.
- The `Workflow` tool was not available in the vetting session, and it was still not available on the second check on 2026-11-07. **The live run is deferred** to the first session where the tool exists. Until then no workflow file is written, and the loops are driven by the main agent.
- Checked a third time on 2026-11-22: still no `Workflow` tool. Even when it arrives, a workflow could only duplicate loops that must already work without it, and it would add `.js`. So build one only if that live run shows a gain the main agent can't get, such as cost or parallel work.

## Chaos testing: Chaos Toolkit vs Thales Chaos Engine (checked 2026-11-22, spiked 2026-11-29)

**Thales Chaos Engine: rejected.** The repository is archived, it has no license, and it works on infrastructure, not on a test suite.

**Chaos Toolkit: accepted, as an optional layer.**
- **Provenance:** chaostoolkit.org, Apache-2.0. Versions are `chaostoolkit` 1.21.4 (2026-10-05) and `chaostoolkit-lib` 1.45.1. The extensions are `chaostoolkit-addons` 0.12.0, `chaostoolkit-toxiproxy` 0.3.1 and `chaostoolkit-kubernetes` 0.39.0.
- **How it fits:** a `process` probe runs `dotnet test` on the `chaos` category as the steady state, so the harness adds experiments, not a new test runner. It needs Python 3.12 or later, as an external tool (like Node for playwright-cli). It is installed only when the user chooses the layer (chaos-testing, `scaffold-chaos`).
- **Tested:** Docker, Toxiproxy and Kubernetes (kind) against Toolshop and a local cluster. The results are in `framework-matrix.md` "Chaos Toolkit".
- **What the harness adds, and why:**
  - `chaos run` exits 0 when the tests fail before the fault, so every experiment declares the `baseline_gate` control. That is the harness's only Python file, because Chaos Toolkit controls must be Python.
  - A missing control is only a warning, so the gate's import is checked before each run.
  - `hook pre-shell` asks before `chaos run`, unless `--dry=actions` or `--dry=activities` is given.
- **Not used:** Chaos Toolkit's own agent skill (`chaos skills install`). The harness doesn't copy it. The user may install it through their tool.
- **Not verified:** the cloud extensions (`chaostoolkit-aws` 0.35.1, `chaostoolkit-azure` 0.17.0, `chaostoolkit-google-cloud-platform` 0.37.0). They are listed in chaos-testing only as unverified recipes.

## Atlassian client libraries: AdfDotNet, Atlassian.SDK (checked 2026-11-29)

**AdfDotNet 1.0.0 (Markdown ↔ ADF): rejected.**

1. **Read:** a typed ADF model with Markdown (on Markdig), HTML and JSON (on Newtonsoft.Json) converters. Its README says that unknown Markdown and HTML are dropped, ADF types it doesn't model are "silently dropped (a node together with its content)", and media is dropped.
2. **Provenance:** `decimvs/AdfDotNet`, MIT license, one author, one release (`AdfDotNet.Converters.Markdown` 1.0.0, 2026-09-30, netstandard2.0). `AdfDotNet.Converters.Markdown` depends on `AdfDotNet.Core`, `AdfDotNet.Json.Newtonsoft`, `Markdig` and `Microsoft.Extensions.DependencyInjection.Abstractions`.
3. **Tested** in a scratch console app with the cases of `Harness.Tools.Tests/Atlassian/ConverterTests.cs` and the Phase 3 spike's ADF payloads (`MarkdownToAdfConverter.Convert`, `AdfToMarkdownConverter.Convert`):
   - The spike's story Markdown → ADF differed from what the spike sent only by the missing `orderedList` `attrs.order`. ADF → Markdown wrote the link as `[a link](<https://example.com/a>)`, so the Markdown round trip was not unchanged.
   - **Text was lost or changed:** a soft line break joined the words (`one\ntwo` → `onetwo`, also in a quote: `a quotemore`). `![logo](logo.png)`, `<div>html</div>` and a pipe table with no delimiter row became an empty paragraph. `a <b> & "c"` lost `<b>`. ADF → Markdown dropped a `layoutSection` with its text, a `mediaSingle`, and the `underline` mark, with no error.
   - There is no storage-format output. Its HTML has `<li><p>…</p></li>`, no `<tbody>`, and `<pre><code>` instead of the `code` macro.
4. **With and without:** the harness rule is that nothing in a record is dropped. Content outside the subset is kept as a code block. AdfDotNet breaks this rule in both directions, and it adds four packages to every consumer project.
5. **Decision: rejected.** `Harness.Tools/Atlassian/Adf.cs` and `Storage.cs` are written by hand for the spiked subset.

**Atlassian.SDK (Jira): rejected without a spike.** On NuGet, its newest release (13.0.0) is from 2022-03-13. It depends on RestSharp and Newtonsoft.Json. Nothing found says it supports Jira REST v3 (ADF descriptions) or `POST /rest/api/3/search/jql`, which the Phase 3 spike verified; the old search API returns 410. There is also no .NET client for Xray Cloud's GraphQL and import API, or for Confluence v2. The harness's `AtlassianClient` is a thin `HttpClient` wrapper over the spiked calls.

## Atlassian Cloud REST APIs: Jira v3, Xray Cloud v2, Confluence v2 (checked 2026-11-29)

1. **Read:** the Jira Cloud platform REST API v3, Xray Cloud's REST v2 and GraphQL API, and the Confluence Cloud REST API v2. These are the vendors' own public APIs. No package is added; `Harness.Tools/Atlassian/AtlassianClient.cs` calls them over `HttpClient`.
2. **Provenance:** first-party (Atlassian, and Xblend for Xray). Auth: Basic with an Atlassian API token for Jira and Confluence, and an Xray API key exchanged at `POST /api/v2/authenticate` for a token.
3. **Tested:** every call the harness makes was spiked against a sandbox site (`framework-matrix.md`, "Atlassian Cloud", "Phase 4b spike" and "Phase 4c spike"), and the suite uses the recorded payloads with no live calls.
4. **With and without:** without them, records and Jira would be kept in step by hand. With them, writes go through commands that print the plan first, and `hook pre-shell` asks before each `--apply` (rule `atlassian-write`).
5. **Decision: adopted** for `atlassian check`, `atlassian-sync`, `xray-import`, `confluence-publish` and `scaffold-ci --xray`.

**Atlassian MCP server: rejected, not spiked.** Its writes would go around the dry run and the `atlassian-write` Ask rule, because hooks can't see MCP calls. It would also cost tool-schema context in every session. The commands above do the same jobs (see `mcp.md`).
