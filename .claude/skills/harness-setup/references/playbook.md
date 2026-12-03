# Harness setup: playbook

The harness is copied into a project and committed there: tools under `.harness/tools/`, templates,
and the Claude Code payload under `.claude/`. The tool's build output and `.harness/state/` are
gitignored. Both scripts work on Windows PowerShell 5.1 and PowerShell 7, and need the .NET 10 SDK.

## 1. Install

From a clone of the harness repository:

```powershell
scripts/setup.ps1 -Target C:\src\shop-tests -Framework nunit -Name Acme.Shop
```

| Parameter | Meaning |
|---|---|
| `-Target` | The project root. Default: the current directory |
| `-Framework` | `nunit`, `xunit` or `mstest`. Needed on the first install, unless the project already has Playwright tests (see Adopt an existing project); later runs use `.harness/project.json` |
| `-Name` | The project name used by scaffold. Default: from `project.json`; on adopting, the test project's name without `.Tests`; otherwise the folder name |
| `-TargetFramework` | Default: from `project.json`, or `net10.0` |

Confirm the framework and the name with the user first: changing the framework later means porting
every test.

The script copies the payload, builds the tool, writes `.harness/project.json` and merges the harness
hooks into `.claude/settings.json`. Your own settings entries are kept. When it adopts an existing
project, it also adds `.playwright-cli/` to the root `.gitignore`, so playwright-cli's snapshots aren't committed.

It also makes the project's root `CLAUDE.md` import the harness instructions with one line,
`@.harness/templates/CLAUDE.harness.md`. If there is no `CLAUDE.md`, it creates one. If there is one,
it appends the line and leaves the rest of the text alone. The output says which happened. A
`CLAUDE.md` that is not UTF-8, for example UTF-16 written by `>` in Windows PowerShell 5.1, or one that
can't be written, is left unchanged and reported. Ask the user to save it as UTF-8 or add the line by
hand. Put the
team's own rules in `CLAUDE.md`, never in the imported file, because updates replace that file.
When `.harness/project-profile.md` exists (section 3, "Project profile"), install checks it first and
adds a second line, `@.harness/project-profile.md`.

**After cloning a project** where the harness is already committed, run `.harness/setup.ps1`. It only
builds the tool and re-merges the hooks. Until it runs, the hooks fail open and guard nothing.

Then restart Claude Code, and go to scaffold-framework if there is no framework yet.

### Adopt an existing project

When the project already has Playwright tests, don't scaffold. Adopt it:

1. Run `scripts/setup.ps1 -Target <project>` without `-Framework`. Install reads the test projects (a `.csproj` with a `Microsoft.Playwright` package) and records their framework, target framework and `runner`: `mtp` when `global.json` selects `Microsoft.Testing.Platform`, otherwise `vstest`. It prints what it found. When it can't decide (two frameworks, a target framework set in `Directory.Build.props`) it stops and names the option to pass. xunit v2 is refused; the harness is for xunit.v3.
2. Note the printed values (framework, target framework, runner, and the name, taken from the test project). They are confirmed with the user in step 6, with the rest.
3. Read the project's folders and propose a `layout` (section 3, "A project with its own layout"): where the framework code, the tests, the base test class and the test data are. Write the proposal into `.harness/project.json` and re-run `.harness/setup.ps1`; the user confirms it in step 6, so the survey can run first and every question comes in one round.
4. **Survey.** Dispatch the `convention-surveyor` agent (Agent tool, `subagent_type: convention-surveyor`) with the project root as the work folder. It edits nothing and returns the findings by rule and group, with a proposal for each difference. If it lists layout gaps, fix the `layout` with the user and survey again. If the agent isn't available (Claude Code not restarted since setup), follow `.claude/agents/convention-surveyor.md` yourself.
5. **Hard findings: report, don't ask.** Fix every `secret-literal`, `secret-in-test-data` and `playwright-internal-api` finding before the baseline: they can't be recorded as legacy. Move the values to `Secrets.Get` or use the public API. The other hard findings become legacy like the rest.
6. **Detected values and layout, then anti-patterns.** In the first AskUserQuestion call, ask whether the values from step 2 and the layout from step 3 are right. If the user changes the layout, write it, re-run setup and survey again before going on. Then show the anti-pattern table and ask once: "these are recorded as legacy to fix; new code must not repeat them". If the user objects to a rule, ask about it as a conflict in step 7.
7. **Conflicts: one question each.** With AskUserQuestion, first offer "accept all proposals". Otherwise ask one question per conflict and per written-only convention, at most four per call, with these options and the surveyor's proposal first, marked (Recommended). Rules the surveyor marks as one decision get one question:
   - **Keep the project's way:** a rule conflict gets the surveyor's setting under `conventions` (`names` or `rules`); a written-only one gets a `keep` profile entry.
   - **Adopt the harness's:** a rule conflict gets nothing (its findings go to the backlog); a written-only one gets a `fix` entry.
   - **Decide later:** a rule conflict goes in `conventions.undecided`; a written-only one gets a `later` entry. The harness's way applies meanwhile, and the backlog lists them under "Undecided".
8. **Write the answers** to `.harness/project.json` and `.harness/project-profile.md` (section 3), then re-run `.harness/setup.ps1`. Its install step checks both and adds the profile import to `CLAUDE.md`.
9. **Baseline.** Run `dotnet .harness/tools/bin/Harness.Tools.dll check-conventions`, then `check-conventions --write-baseline`. It records the remaining findings as legacy in `.harness/conventions-baseline.json`, so only new code is held to the conventions, and writes `.harness/migration.md`: the open decisions under "Undecided", then the findings by rule, most first, as a backlog for run-impl-loop. Show the user both.
10. Commit nothing. Show `git status --short` and suggest a commit message.

## 2. Update

```powershell
.harness/update.ps1 -Source C:\src\dotnet-playwright-harness
```

Or `scripts/update.ps1 -Target <project>` from the harness repository.

| A payload file is | What the script does |
|---|---|
| Unchanged since the last install | Replaces it with the new version |
| Changed locally, and the harness changed it too | Keeps yours, writes the new one next to it as `<file>.harness-new`, and lists a conflict |
| No longer shipped, unchanged | Removes it |
| No longer shipped, changed locally | Keeps it, with a warning |

**Conflicts.** For each `.harness-new` file, compare it with your file and show the user the
differences. Keep what they decide, then delete the `.harness-new` file. Your merged file still counts
as changed locally, so a later update that touches it reports a conflict again.

The harness instructions in `.harness/templates/CLAUDE.harness.md` are refreshed like any other payload
file. The import line in `CLAUDE.md` is already there, so the update leaves `CLAUDE.md` unchanged.

**New or wider convention rules.** A newer harness can add a rule or let one check more code, so
a project that was clean, or fully baselined, can get new findings. After an update, run
`check-conventions` and show the user the new findings, grouped by rule. Fix them, or, with the user's
word, record them as legacy again with `--write-baseline`, which also rewrites `.harness/migration.md`.
A change to the baseline relaxes checks, so it goes through review like any other.

**Files a newer harness adds to the skeleton.** An update refreshes the payload, never your project's
code. When a skill or `check-conventions` names a skeleton file the project lacks (such as
`Setup/ApiTest.cs`, the browserless base for tests in `Api/`), render just that file with the values
from `.harness/project.json`:

```powershell
dotnet .harness/tools/bin/Harness.Tools.dll scaffold --framework <framework> --name <name> --only Setup/ApiTest.cs
```

It writes one file and never overwrites; build afterwards.

**Signing in once per role** came later than some projects. To add it:
- Render `Setup/Roles.cs`, `Setup/SignInOnce.cs` and `Utils/SignedInSessions.cs` with `--only`, one at a
  time.
- Edit the project's own `Setup/UiTest.cs` to match the template: `BaseContextOptions()`, `Role`, and
  `StorageStatePath` unless the test has `[SignedOut]`.
- Look for an existing run-once hook first. MSTest allows only one `[AssemblyInitialize]`, so the
  sign-in goes into the existing one.

The steps are in [signed-in sessions](../../utility-classes/references/signed-in-sessions.md#projects-scaffolded-before-this).

**Browser diagnostics and masked traces** came later still. To add them:
- Render `Utils/Redaction.cs` and `Utils/BrowserDiagnostics.cs` with `--only`, one at a time.
- `Utils/Secrets.cs`:
  - If the project has none, render it with `--only`.
  - If it has its own, add `Redaction.Remember(value);` before it returns the value. check-conventions
    flags it until then. `[secrets-remembered]`
- `Utils/TraceFiles.cs` and `Setup/UiTest.cs` already exist, so `--only` won't overwrite them:
  1. Scaffold the same framework into a scratch folder.
  2. Copy `MaskOrRemove` into `TraceFiles`.
  3. Bring `UiTest`'s setup and teardown in line: `BrowserDiagnostics.Attach(Context)`; then, on
     failure, `TraceFiles.MaskOrRemove` on the saved trace, followed by the `Report()` lines on the
     framework's test output.
- Run check-conventions. Rename secret-named test data fields that hold made-up values, such as
  `wrongPassword`, `candidatePassword` or `tooShortPassword`, and move real credentials to
  `Secrets.Get`. `[secret-in-test-data]`
  - This rule and `[secret-literal]` can't be exempted or recorded in a baseline.
  - `--write-baseline` refuses while a finding from either is open, so fix those first.

## 3. Configure

- **Application URL:** tests read the `BASE_URL` environment variable (`Setup/UiTest.cs`). Ask for the test environment's URL. Never assume that production is acceptable.
- **API URL:** when the API has its own origin, Api classes read `API_URL` (`Utils/ApiContext`); unset or empty, they use `BASE_URL`. Ask whether the API shares the app's origin.
- **Secrets:** the framework reads them with `Secrets.Get("<NAME>")`, from the environment, and fails loudly when one is missing. Give the user the names to set. The harness denies reading `.env` files. A signed-in role needs `<ROLE>_EMAIL` and `<ROLE>_PASSWORD`, for example `CUSTOMER_EMAIL`.
- **Browser:** `BROWSER` (`chromium`, `firefox` or `webkit`) and `HEADED=1`. Install it once after a build: `tests/<Name>.Tests/bin/Debug/<tfm>/playwright.ps1 install chromium` (or `firefox`, `webkit`; add `--with-deps` on Linux). Which browsers CI runs nightly is asked when the workflows are generated (ci-pipeline).
- **Page observation:** automate-test and execute-test copy `cli.config.json` with the app's origin when they need it. Nothing to do here.
- **Jira, Xray and Confluence (optional):** the variables `ATLASSIAN_SITE`, `ATLASSIAN_EMAIL` and `ATLASSIAN_API_TOKEN`, plus `XRAY_CLIENT_ID` and `XRAY_CLIENT_SECRET` for Xray, and an `atlassian` section in `.harness/project.json` (atlassian).
- **A project with its own layout:** when the tests don't sit in `src/<Name>.Framework` and `tests/<Name>.Tests`, describe where they are in `.harness/project.json`, then re-run `.harness/setup.ps1`, whose install step checks the section:
  ```json
  "layout": {
    "framework": ["PlaywrightExamples"],
    "tests": ["PlaywrightExamples/Tests"],
    "setup": ["PlaywrightExamples/TestBase.cs"],
    "testData": "PlaywrightExamples/TestData"
  },
  "runner": "vstest"
  ```
  Each entry is a project-relative folder, and a `*` segment matches one folder name. `setup` also takes single files: the base test class and run-once hooks, which the scaffolded layout keeps in `Setup/`. A file belongs to the longest entry that holds it. Missing keys keep the defaults (`src/*`, `tests/*`, no `setup`, `resources/testData`). `runner` is `mtp` (the default) or `vstest`, for a project that uses `Microsoft.NET.Test.Sdk` with a test adapter. Then run `Harness.Tools.dll check-conventions` once. It fails when an entry you wrote holds no C# file, or when the `testData` you wrote doesn't exist, so a typo can't leave a folder unchecked. Folder names match without case.
- **Project conventions:** a project that keeps some of its own conventions records them in `.harness/project.json`:
  ```json
  "conventions": {
    "names": { "testMethodAsync": false, "locatorSuffixes": ["Btn", "Field"], "testClassSuffix": "Tests", "verifyPrefix": "Verify" },
    "rules": { "no-locator-in-test": "off", "test-without-verify": "warn" },
    "undecided": ["no-assertion-in-test"]
  }
  ```
  - `testMethodAsync: false` lets test methods leave out `Async`; other methods still need it.
  - An empty `locatorSuffixes` means locators need no suffix.
  - `rules` sets a rule to `"off"`, `"warn"` or `"fail"` for the whole project. With `no-assertion-in-test` off, `test-without-verify` counts the test's own assertions (`Expect`, `Assert`, `Should`) as checks too, so a project that keeps inline assertions leaves it on. Locked rules can't be set (`check-conventions --list-rules` marks them `LOCKED`); a deliberate exception on one line still takes `// conventions-ok: <reason>`.
  - `undecided` lists rules whose keep-or-adopt question was left open. They run as the harness defines them, and `--write-baseline` lists them under "Undecided" in `.harness/migration.md`. A rule can't be both in `rules` and in `undecided`.
  - An unknown key, a locked rule or a wrong value fails `check-conventions` (exit 2) and the install step of `.harness/setup.ps1`.
- **Project profile:** conventions the project keeps that no rule checks go in `.harness/project-profile.md`. The project owns it; setup and update never touch it. Only create it when there is an entry to write:
  ```markdown
  # Project profile

  ### Page classes have no Page suffix
  - Section: 2
  - Decision: keep
  - Example: `Login` in `PlaywrightExamples/Pages/Login.cs`

  One or two sentences on the convention.
  ```
  - `Section` is `2` (Naming) or `3` (Class anatomy) of design-conventions; nothing else can be overridden.
  - `Decision` is `keep` (follow the project's way), `fix` (follow the harness; the old code that differs is legacy, so new code doesn't copy it) or `later` (not decided yet; follow the harness meanwhile; listed under "Undecided" in `.harness/migration.md`).
  - `Example` is one real instance from the project.
  - Re-run `.harness/setup.ps1`. Its install step refuses a missing line, another section or decision, a file with no entries, or any mention of a locked rule id, and writes nothing; otherwise it adds `@.harness/project-profile.md` to `CLAUDE.md`.
- **Chaos tests (optional):** never installed by setup. chaos-testing offers the layer when the user asks for chaos or resilience testing, and installs nothing without a yes.

## 4. Check readiness

Report each item as ready, missing (with what to do), or not configured. A missing optional tool is
not a failure.

| Item | Check | Needed for |
|---|---|---|
| .NET SDK 10 or later | `dotnet --version` | everything |
| The tool is built | `.harness/tools/bin/Harness.Tools.dll` exists | hooks, checks. If not: `.harness/setup.ps1` |
| Project settings | `.harness/project.json` exists | scaffold, skills |
| Hooks are merged | `.claude/settings.json` mentions `Harness.Tools.dll` | safety rules |
| Framework exists | `src/` and `tests/` exist, or the folders in `layout` | everything after scaffold |
| `BASE_URL` | `$env:BASE_URL` is set | tests against an application |
| `API_URL` (optional) | `$env:API_URL` is set | API tests when the API has its own origin |
| GitHub CLI (optional) | `gh auth status` | CI and pull-request skills |
| Node and npx (optional) | `npx --yes @playwright/cli@0.1.23 --version` | execute-test, page observation |
| Atlassian (optional) | the five variables are set, and `Harness.Tools.dll atlassian check` exits 0 | atlassian, only when project.json has an `atlassian` section |
| Python 3.12+ and Chaos Toolkit (optional) | `chaos/.venv` exists and its `chaos --version` works | chaos-testing, only when the chaos layer was added |

Check whether a secret is set without printing it: `[string]::IsNullOrEmpty($env:NAME)`.

## 5. Roll back

There is no uninstall command, because the install is ordinary files in git.

1. If the install or update is committed: `git revert <that commit>`. The user decides and runs it.
2. If it isn't committed: show `git status --short`. Undoing it discards work, so confirm with the user which files to restore.
3. If `CLAUDE.md` still has the line `@.harness/templates/CLAUDE.harness.md` or `@.harness/project-profile.md`, delete those lines. If the file is then empty, delete the file.
4. Restart Claude Code.
