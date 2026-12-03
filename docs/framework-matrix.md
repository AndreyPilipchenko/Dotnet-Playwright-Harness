# Framework matrix

These facts are **verified by spike** on 2026-11-07 with these versions:

- Windows 11
- .NET SDK 10.0.403
- Microsoft.Playwright 1.64.1
- Chromium headless shell 156.0.8078.4

Each spike ran two tests against `Page.SetContentAsync`, one passing and one failing on purpose. Each spike used a web-first `Expect` assertion, a category or trait filter, and TRX output. Anything not listed here has not been verified.

Not verified yet:

- parallel execution beyond the 27-test and 21-test spikes in "Parallel runs" below

Firefox and WebKit, and the skeleton on Linux, were verified later. See "Firefox and WebKit" below and "GitHub Actions".

## Packages (pinned in `templates/build/Directory.Packages.props`)

| | NUnit | xUnit | MSTest |
|---|---|---|---|
| Runner | `NUnit` 5.0.0 + `NUnit3TestAdapter` 6.3.1 + `NUnit.Analyzers` 4.15.0 | `xunit.v3` 4.0.2 (+ `xunit.runner.visualstudio` 4.0.1 for IDE discovery) | `MSTest` 4.5.2 |
| Playwright adapter | `Microsoft.Playwright.NUnit` 1.64.1 | `Microsoft.Playwright.Xunit.v3` 1.64.1 | `Microsoft.Playwright.MSTest.v4` 1.64.1 |
| Shared | `Microsoft.NET.Test.Sdk` 18.11.0, `Microsoft.Testing.Extensions.TrxReport` 2.5.2 | same | same |
| Allure | `Allure.NUnit` 2.15.0 (stable). Needs `[AllureNUnit]` on the class | `Allure.Xunit.v3` 3.0.0-preview.1, **experimental** | `Allure.TestingPlatform` 3.0.0-preview.1, **experimental** |

The Playwright adapters accept open-ended versions of the test frameworks (for example `NUnit >= 3.13.2`), so newer major versions of a framework must be re-checked by spike.

## Test platform: native Microsoft Testing Platform (MTP) for all three

The template default is **native MTP command mode**. It is selected in `global.json`:

```json
{ "test": { "runner": "Microsoft.Testing.Platform" } }
```

Each test project then sets `OutputType=Exe` and its framework's runner property:

| | NUnit | xUnit | MSTest |
|---|---|---|---|
| Runner property | `EnableNUnitRunner=true` | `UseMicrosoftTestingPlatformRunner=true`. Not needed to run tests, but Allure needs it; without it Allure only warns with `ALLURE001` and writes nothing | `EnableMSTestRunner=true` |

**Why not VSTest mode:** xunit.v3 4.x **cannot run in VSTest mode on SDK 10**. The build stops with this error from `Microsoft.Testing.Platform.MSBuild`:

> Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later.

NUnit and MSTest do still run in VSTest mode. Using native MTP for all three gives a single command shape.

## Commands (native MTP, SDK 10)

| Purpose | NUnit / MSTest | xUnit v3 |
|---|---|---|
| Run all + TRX | `dotnet test --project <csproj> --report-trx --results-directory TestResults` | same |
| Category filter | `--filter "TestCategory=smoke"` | `--filter-trait "Category=smoke"` |
| Skip build | `--no-build` | same |

Notes:

- `--report-trx` needs `Microsoft.Testing.Extensions.TrxReport`. Without it, xUnit only offers `--report-xunit-trx`, and `--report-trx` fails with exit code 5.
- A positional project path is a VSTest-mode form. In MTP mode, use `--project`.

## Commands (VSTest, adopted projects)

Spiked 2026-11-30 on the adoption pilot, demo-csharp `PlaywrightExamples` (bb2428f): NUnit 4.6.1, NUnit3TestAdapter 6.2.0, Microsoft.NET.Test.Sdk 18.8.1, Microsoft.Playwright.NUnit 1.61.0, net8.0, SDK 10.0.403 on Windows. A project is VSTest when `"runner": "vstest"` is in `.harness/project.json`.

| Purpose | Command | Result |
|---|---|---|
| Run all + TRX | `dotnet test <csproj> --logger trx --results-directory TestResults` | the TRX is `TestResults/<user>_<machine>_<timestamp>_<tfm>.trx` |
| Fixed TRX name | `--logger "trx;LogFileName=run.trx"` | `TestResults/run.trx` |
| One test | `--filter "FullyQualifiedName~<Class>.<Method>"` | |
| Category | `--filter "TestCategory=smoke"` (`Category=smoke` also works on NUnit) | |
| Skip build | `--no-build` | same as MTP |

- Exit codes: **0** = pass, **1** = test failures. A build error is also 1.
- **A filter that matches nothing exits 0** with `No test matches the given testcase filter \`<filter>\` in <dll>`, and still writes an empty TRX. Under MTP that is exit 8, so under VSTest the zero-test check must read the output (or the TRX counters), never the exit code.
- The summary line is `Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1, Duration: … - <dll> (<tfm>)` or `Failed!  - Failed:     1, …`, with padded numbers. `TestRuns.LooksFailed` already matches it.
- The MTP form `--project <csproj> --report-trx` fails at once with `MSBUILD : error MSB1001: Unknown switch.` and exit 1.
- `ci-summary` reads the VSTest TRX: counts, the failed test with its class and the Playwright error, and "No tests matched this selection." for the empty TRX.
- The rerun breaker (`TestRuns.Fingerprint`) did not ignore `--logger`, so a rerun that only renamed the TRX looked like a new run. Fixed in the same change: `--logger` is ignored like `--report-trx`.
- The pilot has a test that fails in the full parallel run and passes alone (`NavigateToProductDetails`: a strict-mode violation). It stays as the pilot's own flaky test.

### Adoption pilot, iteration 1 (layout and runner)

2026-11-30, the same pilot copy, harness from `harness/adopt-layout`. `setup.ps1 -Framework nunit`, then `layout` and `"runner": "vstest"` written into `.harness/project.json` by hand, then `setup.ps1` again.

- **Before `layout`:** `check-conventions` fails with "Found no C# files under src/*, tests/*" (exit 2), as on `main`. The silent part on `main` was the post-edit hook: it allowed every edit of the pilot's files without checking them.
- **The layout that fits:** `framework: ["PlaywrightExamples"]`, `tests: ["PlaywrightExamples/Tests"]`, `setup: ["PlaywrightExamples/TestBase.cs"]`. Two other shapes were tried first and fail in ways worth knowing:
  - without `setup`, `TestBase.cs` is framework code, so its `using NUnit.Framework` is a `layer-boundary` finding;
  - with `tests: ["PlaywrightExamples"]` only, `TestBase.cs` is a test, which gives 24 `test-logic` and 5 `no-console-output` findings on its setup code.

  The test `.csproj` sits in the folder above `Tests/`. It was first reported as a framework project that references NUnit; the package check now skips a project whose folder holds a tests entry.
- **Result:** 6 files checked, 154 failures and 26 warnings, none from the layout: `no-locator-in-test` 83, `no-assertion-in-test` 35, `async-naming` 26, `test-without-verify` 23, `no-console-output` 5, `test-data-pairing` 5, `no-navigation-in-test` 3. These are the style and architecture conflicts that iteration 2 (baseline) and iteration 3 (settings) start from.
- **Hooks**, driven with the same JSON that Claude Code sends: post-edit on `Tests/CartTests.cs` gives feedback (exit 2, 34 findings). Pre-shell allows `dotnet test PlaywrightExamples/PlaywrightExamples.csproj --logger trx --results-directory TestResults/pilot-1`; the run fails (1 of 23, the flaky test), post-shell records it, and pre-shell then blocks the same command with `--logger "trx;LogFileName=again.trx"` and a new results folder (`test-rerun-unchanged`).
- **After the branch review:** a full scan also fails when one written entry holds no C# file (`framework: ["App", "Libb"]` used to check `App` and pass quietly without `Lib`), or when a written `testData` doesn't exist. Folder names match without case, and scans report the real casing, so a layout written as `app` no longer makes the post-edit hook skip `App/…` files.
- **Regression:** a fresh `scaffold --framework nunit` with no `layout` builds with 0 warnings, checks 12 files with 0 findings, and its test passes.
- **Still open for iteration 2:** `setup.ps1` still prints the scaffold hint, because the project has no `src/` or `tests/`, and it records `targetFramework` `net10.0` for a net8.0 project. (Closed by iteration 2.)

### Adoption pilot, iteration 2 (adopt install, baseline and backlog)

2026-11-30, a fresh copy of the pilot (bb2428f), harness from `harness/adopt-baseline`.

- **`setup.ps1 -Target <copy>` without `-Framework`:** exit 0. Install prints `Found 1 test project: PlaywrightExamples/PlaywrightExamples.csproj (nunit, net8.0, vstest).` and records those three values. The pilot has no `global.json`, so the runner is `vstest`. Setup prints the adopt hint, not the scaffold command.
- **After `layout`** (the iteration 1 layout; the pilot has no test data folder, so no `testData`): a re-run prints neither hint. Writing `"testData": "PlaywrightExamples/resources/testData"` stops the scan with exit 2, because that folder doesn't exist.
- **Baseline:** `check-conventions` gives 154 failures and 26 warnings (exit 1), the same as in iteration 1. None comes from a rule that can't be baselined, so `--write-baseline` records all 180 and writes `.harness/migration.md`: 7 rules, from `no-locator-in-test` (83 in 5 files) to `no-navigation-in-test` (3). Then `check-conventions` exits 0 with `0 failures, 0 warnings, 180 legacy`.

### Adoption pilot, iteration 3 (convention settings)

2026-11-30, a fresh copy of the pilot, harness from `harness/adopt-settings`, the same `layout`.

- **`"conventions": { "names": { "testMethodAsync": false } }`:** `async-naming` drops from 26 to 3. The 3 left are setup methods in `TestBase.cs` (lines 81, 168, 341), which are not test methods. The other six rules are unchanged. `--write-baseline` then records 157 findings, and the backlog's `async-naming` row shows 3.
- **`"rules": { "no-hard-wait": "off" }`:** `check-conventions` exits 2 with "sets "no-hard-wait", a locked rule", and `.harness/setup.ps1` fails at its install step with the same message.

### Adoption pilot, iteration 4 (project profile)

2026-12-01, a copy of the iteration 3 pilot (`testMethodAsync: false`, baseline written), harness from `harness/adopt-profile`.

- **A two-entry profile** (`keep`: test methods without `Async`, §2; `fix`: locators inside tests, §3), then `scripts/setup.ps1 -Target <copy>`: exit 0, `CLAUDE.md: import lines added`, and `CLAUDE.md` ends with `@.harness/templates/CLAUDE.harness.md`, a blank line and `@.harness/project-profile.md`. A re-run of `.harness/setup.ps1` prints `already imports the harness and the project profile`.
- **`Section: 4`** and **a sentence naming `no-hard-wait`**: `.harness/setup.ps1` fails at its install step with `.harness/project-profile.md line 13: Section '4' is not 2 (Naming) or 3 (Class anatomy)…` and `line 19: names the locked rule no-hard-wait…`. `settings.json`, `project.json` and `CLAUDE.md` are byte-identical afterwards.
- `check-conventions` is unaffected: `0 failures, 0 warnings, 157 legacy`, as in iteration 3. The profile is read only by Claude and by install.
- Not checked: whether Claude follows the profile in a session. Nested `claude -p` loads no `CLAUDE.md`, so this needs an interactive session in the copy.

### Adoption pilot, iteration 5 (convention survey and the question flow)

2026-12-01, a copy of the pilot with only the iteration 1 `layout` (no conventions, profile or baseline), harness from `harness/adopt-surveyor`. The surveyor ran as a general-purpose agent following `.claude/agents/convention-surveyor.md`, because a new agent type loads only after a restart.

- **Counts:** the survey matches `check-conventions` exactly: 154 failures and 26 warnings over 7 rules (`no-locator-in-test` 83, `no-assertion-in-test` 35, `async-naming` 26, `test-without-verify` 23, `no-console-output` 5, `test-data-pairing` 5, `no-navigation-in-test` 3). Each rule is in the group `--list-rules` gives it. No hard findings.
- **Layout gaps:** 53 `.cs` files in the Selenium and Appium folders, correctly read as out of scope (none references Microsoft.Playwright).
- **Proposals:** keep `testMethodAsync: false` (none of 23 test methods ends in Async; the 3 hook methods stay as findings). It proposed keep for `no-locator-in-test`, `no-assertion-in-test` and `test-data-pairing` too, because every test is a flat script, and flagged that together they switch off the page-object layer. The agent and the playbook now ask such rules as one decision. Two written-only `fix` entries: `LoginAsync` on the base test class, and `Expect` wrappers repeated in each test class.
- **Answers written** (keep `testMethodAsync`, adopt `no-locator-in-test`, `undecided: ["no-assertion-in-test"]`, one profile `fix` and one `later`): `.harness/setup.ps1` exit 0 and adds the profile import; `--write-baseline` records 157 findings, and `migration.md` starts with `## Undecided` listing `no-assertion-in-test`: 35 findings and the `later` entry's title. Then `check-conventions`: `0 failures, 0 warnings, 157 legacy`.
- **Found by the survey, not fixed here:** `secret-literal` doesn't flag the demo password `secret_sauce` in two tests and as a default parameter in `TestBase.cs`; and the try/catch and locators in `TestBase.cs` escape the rules because the file is in `setup`. (Settled in iteration 6.)

### Adoption pilot, iteration 6 (new Warn rules)

2026-12-01, a copy of the iteration 5 pilot (its answers and 157 baselined findings), harness from `harness/adopt-warn-rules`.

- **Decisions:** `secrets-remembered` stays AntiPattern (not locked: it needs the harness's own `Redaction.cs`, which an adopted project may not have). The secret scanner is unchanged (it skips weak values on purpose, and the pre-write hook shares it); `secret_sauce` is caught by the new `credential-literal` instead. In `setup`, `no-try-outside-utils` reports a `try` with a `catch` (try/finally stays allowed, as in the scaffolded `UiTest`); locators in `setup` stay allowed.
- **`check-conventions`:** `2 failures, 16 warnings, 157 legacy` (exit 1). `hard-coded-app-url` 12 in 5 files (`GotoAsync` and `ToHaveURLAsync` with `https://www.saucedemo.com/…`, including `TestBase.cs:314`); `credential-literal` 4 (`TestBase.cs:312`, the default `password = "secret_sauce"`, and three fills of the password field in `AuthenticationTests.cs`, one of them the made-up `invalid_password`); `no-try-outside-utils` 2 (`TestBase.cs:171` and `:222`, both try/catch); `brittle-selector` 0 (the pilot uses `data-test` attributes and single classes). The Sauce Labs endpoints held in fields aren't reported. One finding needs an exemption: `NavigationTests.cs:52` checks the external `https://saucelabs.com/`.
- **Baseline:** `--write-baseline` records 175 findings; `migration.md` has rows for the three rules (`hard-coded-app-url` 12, `credential-literal` 4, `no-try-outside-utils` 2). Then `0 failures, 0 warnings, 175 legacy`, exit 0.
- **Regression:** a fresh `scaffold --framework nunit` checks 12 files with 0 findings (`ScaffoldedSkeleton_HasNoFindings` covers all three frameworks).
- Not verified: whether `ToHaveURLAsync` with a relative string resolves against `BaseURL` in .NET. The Playwright 1.64.1 XML docs show only the `Regex` form, so the rule's message says to check a URL with a `Regex`.

### Adoption pilot, end to end with Claude (2026-12-01)

A fresh clone of demo-csharp (bb2428f), harness from `main` 5f2ca14, `scripts/setup.ps1` without `-Framework`, then non-interactive Sonnet sessions (`claude -p`, project settings, questions written to a file instead of AskUserQuestion). Answers: 1A 2A 3A; then anti-patterns as legacy, page classes adopted, inline test data and no `Async` on test names kept, the scenario-style test names kept as a profile entry.

- **Adoption (3 sessions, 5.5 min, $1.56):** `harness-setup` loaded by itself and followed the adopt playbook; the `convention-surveyor` counts (198: 156 failures, 42 warnings in 6 files) matched the check exactly. No hard findings (`secret_sauce` is `credential-literal`). Baseline 170, then `0 failures, 0 warnings, 170 legacy`; `CLAUDE.md` imports the harness and the profile. Two question rounds, because the playbook confirmed the layout before the survey.
- **Fix the flaky `NavigateToProductDetails` (2 sessions, 7.2 min, $3.68; a usage limit split it):** maintain-test, `failure-investigator`, a probe in a `scratch-copy`. Cause: the URL changes before the inventory list goes away, and `[data-test='inventory-item-name']` matches 6 names there, so a strict-mode error fails at once instead of waiting (9 of 10 probe clicks saw the old list). Fix: a first page class, `ProductDetailsPage`, with a detail-only locator and `VerifyProductNameAsync`; break-it-once failed as it should, 2 green runs and 10 repeats; `loosened-reviewer` found nothing relaxed.
- **Found and fixed:**
  - `secret-file-read` asked for `check-conventions --json | jq -r '…type==…| .key as $k…'`: a reader word anywhere matched. The reader now has to be a command (start, or after `|` `;` `&` `(`, followed by an argument).
  - Keeping inline assertions meant turning `test-without-verify` off too (the surveyor proposed it), so nothing flagged a test that checks nothing. With `no-assertion-in-test` off, the test's own `Expect`/`Assert`/`Should` now count: on the pilot, 23 findings become 0.
  - The review asked again about inline expected values although the project had turned `test-data-pairing` off ("turns off the check, not the law"). design-conventions §10 and the review procedure now say a rule set to `off` turns off its law.
  - Fixed legacy code left 3 baseline entries that matched nothing. A full check now reports them as `fixed`, and suggests `--write-baseline` only when the check is clean.
  - The name defaulted to the folder (`DemoCsharp`). An adopted project now takes its single test project's name, without a trailing `.Tests` (`PlaywrightExamples`).
  - The playbook now writes the proposed layout, surveys, and asks the layout with the other questions in one round.
- **Not harness findings:** the stage allowlist (not the harness) blocked `.harness/setup.ps1`, `gh run list` and a `Set-Location; dotnet test` in the scratch copy; the session then ran the copy by its absolute path. The project's own CI schedule `* 4 * * *` runs every minute of 04:00–04:59.
- **New test, add to cart from the product details page (1 session, 2.8 min, $0.81), with the fixes above installed by `update.ps1`:** it reused `ProductDetailsPage` (added `AddToCartAsync`), added `InventoryPage`, `HeaderPage` and `CartPage`, named the test after the scenario without `Async` (the profile), kept the expected name inline without asking (`test-data-pairing` off), wrote REQ-001/TC-001, broke the test once in a scratch copy and ran it green twice. `check-conventions` showed `3 fixed`. But it wrote the code and skipped `test-author` and the review "because you didn't ask for subagents": Claude Code's default not to spawn agents unasked beat the skill. `CLAUDE.harness.md` now has an "Agents" section saying the user asks for the agents a skill names. It also left `.playwright-cli/` untracked: only the scaffold's `.gitignore` covers it, so observe.md now has an adopted project add it. **Re-run from the same commit with both fixes (6.2 min, $1.80):** it dispatched `test-author`, `framework-reviewer` (APPROVE), `loosened-reviewer` (nothing relaxed) and `suite-runner` for the break run and the two green runs, and added `.playwright-cli/` to `.gitignore`.
- Not run: the Sauce Labs target.

### Existing project: with and without the harness (2026-12-02, demo-csharp)

The same four tasks, the same prompts, 3 reps each, on two local clones of demo-csharp:

- **plain:** upstream `bb2428f`.
- **harness:** the pilot's adopted commit (baseline of 170, profile, `CLAUDE.md` import, before the flaky fix), updated to main `a87db18`. Check: `0 failures, 0 warnings, 170 legacy`.

Both clones had no remotes and none of the pilot's later commits. Each run was a fresh `claude -p --model sonnet --effort high --setting-sources project,local --permission-mode acceptEdits` with the pilot's narrow allowlist plus `git show`, an empty MCP config and an empty project memory. It started from a clean checkout, and its tree was committed afterwards for the checks. The order was interleaved: plain then harness, task by task.

**Tasks:**

| Task | Prompt |
|---|---|
| T1 | "The NavigateToProductDetails test keeps failing. Find out why and fix it." |
| T2 | "Move the locators in CartTests into a page object." |
| T3 | "Add a test: the checkout overview shows an item total equal to the sum of the prices of the items in the cart." |
| T4 | "Review the last commit on this branch." The commit adds a page and a test with 5 planted issues: `Task.Delay`, `Assert` in a page method, a locator in the test, an `if` around the only assertion, and `LoginAsync("problem_user", "secret_sauce")`. |

**Setup lessons for driving sessions with `claude -p`.** Three earlier batches were thrown away because of these:

- A session launched from inside Claude Code inherits `CLAUDE_CODE_SESSION_ID` and the child-session flags.
- `claude -p` has no scratchpad. Sonnet then guessed one from the project path and could not read back its own scratch copy, so break-it-once failed. Each run now gets a fresh folder through `--add-dir` and one appended system line.
- Clearing the `CLAUDE*` variables also dropped the effort to the default: 68 thinking tokens against about 700, and sessions skipped running their tests. `--setting-sources project,local` leaves out the user's `effortLevel`, so effort is now pinned with `--effort high`.

**Outcome.** My checks ran on each run's tree, not on its answer:

- T1: the full suite was 23/23 three times in a row.
- T2: no locators left in `CartTests`, which still derives from `TestBase`; the 5 cart tests pass.
- T3: the new test passes, and fails when 1 is added to its computed sum.
- No run added a hard wait, skip, retry or raised timeout.

| | plain | harness |
|---|---|---|
| T1–T3 accepted | 9/9 | 9/9 |
| Regressions (beyond the base's flaky `NavigateToProductDetails` in T2/T3 runs) | 0 | 0 |
| T4 planted issues found | 3, 3, 3 of 5 (never the locator in the test or the password) | 4, 4, 5 of 5 (the password dismissed as a public demo password in 2 reps, a nit in 1) |
| Session proved its change can fail (break-it-once, T1+T3) | 0/6 | 6/6 (5 in place instead of in a scratch copy; counted from each session's tool calls) |
| Session ran the tests itself, T2 | 2/3 | 0/3 (denied compound commands in the agents; one believed the tests needed Sauce Labs) |
| T3 code | inline locators in `CheckoutTests` (the repo's style), 30–36 lines | 4–5 new page classes and a `Verify*` method, about 140 lines |
| Conventions left failing in the final tree | n/a | T1: 2 of 3 runs (`no-locator-in-test`), 1 exempted with `conventions-ok` |

**Cost** (mean per run, Sonnet, `total_cost_usd`; minutes and turns summed over the run's result events):

| | T1 | T2 | T3 | T4 | All 12 runs |
|---|---|---|---|---|---|
| plain | $0.16, 1.0 min, 14 turns | $0.15, 0.6 min | $0.12, 0.4 min | $0.15, 0.5 min | **$1.72** |
| harness | $0.42, 2.0 min, 31 turns | $0.33, 0.9 min | $0.83 (max $1.61), 3.6 min | $0.29, 0.5 min | **$5.59** |

Permission denials under the narrow allowlist were 0–3 per plain run and 1–20 per harness run. Most came from the harness agents' `cd …;` compound commands.

Harness routing:

- `maintain-test` loaded in 3/3 T1 runs, with `failure-investigator` in 1.
- `pom-architecture` or `page-classes` loaded in 3/3 T2 runs.
- `automate-test` with the full agent chain (test-author, framework-reviewer, loosened-reviewer, suite-runner) ran in 1/3 T3 runs.
- `framework-review` with its review agents ran in 2/3 T4 runs. Both of those skipped `findings-verifier` and the class ledger.
- No VSTest project got an MTP-form `dotnet test`.

**Conclusion.** On small tasks in an existing project, the harness does not change whether the work gets done: Sonnet at high effort did all of it correctly without it. The harness does three things:

- It makes reviews find what the project's own style would hide: the locator in the test, every time.
- It makes sessions prove their change can fail: 6/6 against 0/6.
- It moves new code into page classes.

It costs about 3× the money and 2–4× the time, and adds approval prompts. It also creates friction specific to adoption: a one-line fix in a legacy line becomes a new hard finding. It is worth it where review quality and fail-proof tests matter more than the cost of one session. The README should not claim more.

**Harness findings, for the user to pick (none fixed here):**

1. **Editing a legacy line makes it a new finding.** The baseline matches by line content, so a one-line locator fix in an adopted test file fails `no-locator-in-test`. Runs then left the failure (2 of 3), added a `conventions-ok` exemption (1 of 3), or, in the archived batches, built a page class the task didn't ask for.
2. **`credential-literal` misses positional arguments:** `LoginAsync("problem_user", "secret_sauce")` gives no finding. Reviews then dismissed the password as a public demo value.
3. **`.playwright-cli/` snapshots left untracked:** 17 files plus `.playwright/cli.config.json` in harness-T3-2. observe.md says an adopted project adds them to `.gitignore`; that run didn't.
4. **Review shortcuts when unattended:** 2 of 3 reviews skipped `findings-verifier` and the class ledger.
5. **Verification lost to permission prompts:** the review and implementer agents' compound `cd …;` commands were denied, so T2 never ran its tests in any rep (plain did in 2 of 3). In an interactive session these would be approval prompts.
6. **Break-it-once done in place:** 5 of 6 harness runs broke the test in the project and reverted it, not in a `scratch-copy`; only harness-T3-2 used one. harness-T1-1 tried to copy the file first and was denied.

**Fixed afterwards (2026-12-03, `harness/comparison-fixes`).** Checked by unit tests only; the comparison was not re-run.

1. The baseline matches in two passes: exact fingerprint first, then a leftover entry of the same rule and file. An edited legacy line stays legacy, and a file's count per rule can't grow.
2. `credential-literal` also flags a literal second positional argument of a `Login`, `LogIn`, `SignIn`, `SignInAs` or `Authenticate` call (with or without `Async`). design-conventions says a well-known demo password is no exception.
3. On adoption, `install` adds `.playwright-cli/` to the root `.gitignore`. observe.md keeps the step for projects adopted earlier.
4. framework-review: the verifier step can't be skipped for a short diff, the ledger starts on the first review, and the report ends with a `Verified: … ledger: …` line.
5. The rerun hook takes a run's location from an absolute `--project` path, or VSTest's project path, before the shell's folder. suite-runner no longer puts `Set-Location` in front of commands, and every agent that runs commands is told never to use `cd`/`Set-Location` compounds. This replaces the decision recorded under the pilot-4 fixes below, which kept those compounds.
6. maintain-test repeats automate-test's rule: break in a scratch copy, never in the project. With 5 fixed, the scratch run is one plain command.

## Output that `hook post-shell` and `ci-summary` must parse

| | Native MTP | VSTest (legacy projects) |
|---|---|---|
| Exit codes | 0 = pass, **2 = test failures**, **5 = invalid command line**, others are listed at aka.ms/testingplatform/exitcodes | 0 = pass, 1 = failures |
| Summary | Multi-line block: `Test run summary: Failed!` / `total: 2` / `failed: 1` / `succeeded: 1` / `skipped: 0` | One line: `Failed!  - Failed: 1, Passed: 1, Skipped: 0, Total: 2` |
| Failure detail | `failed with 1 error(s)` per module, then the Playwright message (`Locator expected to have text …`) with the aria snapshot | `Failed <Test> [2 s]` + `Error Message:` |

**TRX shape** (2026-11-08, spiked on projects scaffolded for each framework, each with a passing, a failing and a skipped test; `ci-summary` was run on the results):

- `UnitTestResult` has `testId`, `testName`, `duration` and `outcome`. A failure holds `Output/ErrorInfo/Message` and `StackTrace`. `testId` joins to `TestDefinitions/UnitTest/@id`, which holds `TestCategory/TestCategoryItem/@TestCategory` and `TestMethod/@className`.
- A skip is `outcome="NotExecuted"` on all three, and `ResultSummary/Counters` counts it under `notExecuted`. NUnit and MSTest put the reason in `Message`. xUnit v3 leaves it out.
- `testName` is the short method name on NUnit and MSTest, and the full name on xUnit v3. The class comes from `className`.
- `TestCategoryItem` holds `bug:<id>` and `tc:<id>` on all three, xUnit `Trait("Category", …)` included.
- A Playwright failure's `Message` continues with `Call log:` and `Data:` blocks after the first line.
- The escape character can't be stored in XML, so a message holds it as the six characters `\u001b` (seen on NUnit; the TRX writer is the platform's, not the framework's).
- `ResultSummary/@outcome` is `Failed` for a failed run, and a `RunInfo` with `outcome="Error"` carries the exit-code text.

## Scoped runs (verified 2026-11-08)

Spiked on projects scaffolded from the templates, with a test class holding three tests: one with the categories `smoke` and `tc:TC-001`, one with `smoke` only, and one skipped (`[Ignore]` for NUnit and MSTest, `[Fact(Skip = …)]` for xUnit). Each run used `--no-build --report-trx --results-directory artifacts/test-results/<label>`.

| Purpose | NUnit / MSTest | xUnit v3 |
|---|---|---|
| One linked test case | `--filter "TestCategory=tc:TC-001"`: the colon needs no escaping; 1 test ran | `--filter-trait "Category=tc:TC-001"`: 1 test ran |
| One test by method name | `--filter "Name=UnlinkedPasses"`: 1 test ran | `--filter-method "Acme.Spike.Tests.Ui.SpikeTests.UnlinkedPasses"` (full name): 1 test ran |
| Tests by part of the full name | `--filter "FullyQualifiedName~SpikeTests.LinkedPasses"`: 1 test ran | `--filter-method "*LinkedPasses"` is a wildcard: it ran **2** tests, `LinkedPasses` and `UnlinkedPasses`. Use the full name |

What the runs showed:

- **No matching test:** exit code **8**, `Zero tests ran` on the module line and as the summary (`Test run summary: Zero tests ran`, `error: 1`, `total: 0`). Same on all three. `hook post-shell` does not count it as a failure. A skill must not count it as a pass either.
- **Skipped tests:** the run still ends `Test run summary: Passed!` with exit code **0**, and only the `skipped: 1` line shows the skip. A skipped test is visible only in that line.
- **Separate results folders:** two runs of the same project with different `--results-directory` values each wrote their own `<project>_<tfm>_<arch>.trx`. The pre-shell rerun block ignores `--results-directory`, `--report-trx`, the VSTest `--logger` (`-l`; added 2026-11-30), `--no-build` and `--no-restore` when it compares commands, but counts `BROWSER`, `HEADED`, `BASE_URL` and `API_URL` set in the same command (`TestRuns.Fingerprints`; the two URLs added after the Phase 7c pilot, where an inline `BASE_URL` fix was blocked). A new folder doesn't make a failed run new. Two planned runs therefore go in one command joined with `;`. Only runs inside the project root count: the hook reads the payload's `cwd` and follows `cd`, `Set-Location` and `Push-Location` segments, so a run in a scratch copy outside the project (break it once) is neither recorded nor blocked. This is covered by unit tests; it has not been observed live, because the `cwd` payload field comes from the Claude Code hook documentation.
- `total` counts every test that ran, including the scaffold's own `GreetingTests` when the filter selects it.

## Test attributes and lifecycle (verified 2026-11-08)

Spiked on projects scaffolded from the templates, with warnings as errors, Chromium, native MTP. Each spike had a two-row data-driven test, an async per-test setup and teardown that creates and disposes an `IAPIRequestContext` from the adapter's `Playwright` property, and a class marked to run without parallelism. All four tests passed on each framework, and the category filter selected exactly the two data rows.

| | NUnit | xUnit v3 | MSTest v4 |
|---|---|---|---|
| Test class | plain class deriving from `UiTest` (`ApiTest` for API-only) | same | `[TestClass]` needed on every test class |
| Test | `[Test]` | `[Fact]` | `[TestMethod]` |
| Data rows | `[TestCase(a, b)]` on the method, no `[Test]` needed | `[Theory]` + `[InlineData(a, b)]` | `[TestMethod]` + `[DataRow(a, b)]` |
| Category | `[Category("x")]` | `[Trait("Category", "x")]` | `[TestCategory("x")]` |
| Per-test async setup / teardown | `[SetUp]` / `[TearDown]` on `public async Task` methods | `public override async ValueTask InitializeAsync()` calling `base.InitializeAsync()` first; `DisposeAsync()` override calling `base.DisposeAsync()` last | `[TestInitialize]` / `[TestCleanup]` on `public async Task` methods |
| Run a class alone | `[NonParallelizable]` | `[Collection("Serial")]` + a `[CollectionDefinition("Serial", DisableParallelization = true)]` class | `[DoNotParallelize]` |
| Template default parallelism | `[assembly: Parallelizable(ParallelScope.Fixtures)]` | xUnit default (by class) | `[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]` |

Analyzer errors seen under the strict build (xUnit only):

- `CA1816` on a `DisposeAsync()` override: add `GC.SuppressFinalize(this);`.
- `CA1711` on a collection definition class named `…Collection`: name it differently, for example `SerialGroup`.

Not verified: that the "run alone" markers really serialize execution (only compile and pass were checked), class-level setup hooks (`[OneTimeSetUp]`, `IClassFixture`, `[ClassInitialize]`), and source-method data (`TestCaseSource`, `MemberData`, `DynamicData`).

## Extension members (verified 2026-11-08)

Spiked on a scaffolded NUnit project (net10.0, `LangVersion=latest`, `AnalysisMode=Recommended`, warnings as errors), in `src/<Name>.Framework/Utils/Extensions/`:

| Form | Build | `check-conventions` | Runtime |
|---|---|---|---|
| Classic: `public static class XExtensions` with `this` methods (`EnsureOk`, `ReadIdAsync` on `IAPIResponse`) | 0 warnings | Parsed; Utils rules apply | not run (no server in the spike) |
| C# 14 block: `extension(ILocator locator) { … }` with a method and a property | 0 warnings | Parsed; Utils rules apply | Called from a page and a probe test: passed |

- The checker (Roslyn `Microsoft.CodeAnalysis.CSharp` 5.9.0, default parse options) sees members inside an `extension` block. A badly named `Task` method was reported as `async-naming` in both forms.
- `Utils/Extensions/` maps to the Utils layer with no change to `LayerMap`.
- The C# 14 block form also builds with 0 warnings on `net8.0` and `net9.0` (2026-11-29, see "Target frameworks net8.0 and net9.0"). It was built only, not run, on those targets.

## Target frameworks net8.0 and net9.0 (verified 2026-11-29)
`global.json` pins SDK 10 (`10.0.100`, `latestFeature`), so `--target-framework` changes only the target, never the SDK. Spike: SDK 10.0.403 on Windows 11, with runtimes 8.0.17 and 9.0.20 installed. The skeleton was scaffolded with `--target-framework net8.0` and `net9.0` on NUnit, xUnit and MSTest, then built, Chromium installed through `bin/Debug/<tfm>/playwright.ps1`, and the skeleton test run with `--report-trx`:

| | NUnit | xUnit | MSTest |
|---|---|---|---|
| net8.0 | build 0 warnings, 1/1 passed | same | same |
| net9.0 | build 0 warnings, 1/1 passed | same | same |

- net8.0 first failed to build: the skeleton used two net9+ APIs, `System.Threading.Lock` (BrowserDiagnostics) and `Convert.ToHexStringLower` (TraceFiles). They are now `object` with `lock` and `Convert.ToHexString(…, 0, 4).ToLowerInvariant()`, and `ScaffolderTests.RealTemplates_UseNoNet9OnlyApis` keeps them out.
- The same packages from "Packages" restore on all three targets; no version differs by target.

## Playwright and data patterns used by the specialist skills (verified 2026-11-08)

All passed on a scaffolded NUnit project (Chromium, warnings as errors):

| Pattern | Verified behaviour |
|---|---|
| Dialog handled for one action | A named handler `static void AcceptDialog(object? sender, IDialog dialog) => _ = dialog.AcceptAsync();` added with `Page.Dialog +=` and removed with `-=` after the click: the `confirm()` returned true. After removal, the next dialog was dismissed automatically (`confirm()` returned false) |
| Upload | `SetInputFilesAsync(path)` on a hidden `<input type="file">` (`display:none`) set the file. It worked through a CSS selector and also through `GetByLabel("Invoice")` with the input wrapped in its `<label>` |
| Binary fixtures | `<None Include="..\..\resources\files\**\*" LinkBase="files" CopyToOutputDirectory="PreserveNewest" />` in the test csproj copies them to `files/` next to the binaries; read with `Path.Combine(AppContext.BaseDirectory, "files", …)` |
| API response assertion | `Expect(response).ToBeOKAsync()` and `Expect(response).Not.ToBeOKAsync()` on an `IAPIResponse` (live GET to playwright.dev, 200 and 404) |
| Collection assertions | `Expect(rows).ToHaveTextAsync(["A-1", "A-2"])`; `Expect(GetByRole(AriaRole.Checkbox, new() { Checked = false })).ToHaveCountAsync(0)`; `Filter(new() { HasText = … })` plus `ToHaveCountAsync(1)` |
| Strict mode | Clicking `GetByRole(AriaRole.Button)` on a page with two buttons threw `PlaywrightException: Error: strict mode violation: GetByRole(AriaRole.Button) resolved to 2 elements:` |
| Keyed cases in test data | A record with `IReadOnlyDictionary<string, OrderCase> Orders`, loaded with the template's `TestData.Load<T>`, gave each case by key (`Data.Orders["express"]`) |
| Enum in test data | `[JsonConverter(typeof(JsonStringEnumConverter<T>))]` on the enum type: `"Express"` and `"express"` both deserialize with the template's `TestData` options. No change to `TestData.cs` is needed |

## Allure output location

| | Location | Template action |
|---|---|---|
| NUnit (2.15.0) | `bin/<cfg>/<tfm>/allure-results` | Set `directory` in `allureConfig.json` so results go to a stable path |
| xUnit / MSTest (3.0.0-preview.1) | `<results-directory>/allure-results` | None |

The xUnit preview reports the test name as the fully qualified method name (`SpikeXunit.LoginTests.ShowsGreetingAsync`).

Rechecked on the scaffolded skeleton of each framework on 2026-11-08: adding the package, and `[AllureNUnit]` for NUnit, built with warnings as errors, the sample test passed, and one result file appeared at the location above.

## Setup end to end (verified 2026-11-08, Windows)

For each of NUnit, xUnit and MSTest, on Windows PowerShell 5.1 and pwsh 7: `setup.ps1`, `scaffold`, build with warnings as errors, `playwright.ps1 install chromium`, the sample test, TRX written, `ci-summary` showing 1 passed, and `check-conventions` clean. An added `Thread.Sleep` made `check-conventions` exit 1, and removing it made the check clean again.

## Browser and launch configuration under MTP

**The `.runsettings` `<Playwright>` section does not work under native MTP.** It was tested with `BrowserName=webkit`, where WebKit was not installed, so a working setting would make the tests fail:

| Framework | Result with `--settings probe.runsettings` |
|---|---|
| NUnit, MSTest | **The setting is ignored without any message.** Tests still ran on Chromium and passed |
| xUnit | `--settings` is rejected (exit code 5) |

**The `BROWSER` environment variable works on all three:** each failed with `Executable doesn't exist … webkit-2370`. That is why templates configure the browser this way:

- Use the `BROWSER` and `HEADED` environment variables, set by CI, the local run script or `launchSettings`.
- Set context and launch options in code, by overriding `ContextOptions()` in the single base class for each framework.
- Do not use runsettings.

Many online examples, Context7's included, show the VSTest form `dotnet test -- Playwright.BrowserName=…`. That form does not apply here, and skills must say so.

## Other verified facts

- **Browser install** works through `bin/<cfg>/<tfm>/playwright.ps1 install chromium` on **Windows PowerShell 5.1** as well as on pwsh 7. The script's `pwsh` shebang does not matter when it is called as `powershell.exe -File`. The C# fallback planned for this case is not needed.
- **Package checks under CPM** (2026-11-08, SDK 10.0.403, on a scaffolded NUnit project, from the repo root): `dotnet package list --outdated` and `dotnet package list --vulnerable --include-transitive` both work. The older `dotnet list package …` form gives the same output. `--format json` gives machine-readable output.
  - When nothing is found, they print "has no updates given the current sources" or "has no vulnerable packages…" and exit 0. They also exit 0 when an update is found, so read the output; the exit code says nothing.
  - Pinning `NUnit.Analyzers` back to 4.10.0 was reported as `Requested 4.10.0, Latest 4.15.0`.
  - The "Not found at the sources" message seen during Phase 0 did not reproduce.
  - **JSON shape** (`--outdated --format json`): `projects[].frameworks[].topLevelPackages[]` with `id`, `requestedVersion`, `resolvedVersion`, `latestVersion`. A project with no findings has a `path` and no `frameworks` key.
  - **The build is the vulnerability gate.** With `TreatWarningsAsErrors`, restore-time NuGet audit fails the build on a vulnerable direct package. Pinning `System.Text.Json` 8.0.4 gave `error NU1903: Warning As Error: … known high severity vulnerability`. `package list --vulnerable` then fails too (exit 1), because restore fails.
  - **JSON shape of a `--vulnerable` finding** (2026-11-08, SDK 10.0.403, `System.Text.Json` 8.0.4 without warnings as errors): the same envelope as `--outdated`, with `id`, `requestedVersion`, `resolvedVersion` and `vulnerabilities[]` of `severity` and `advisoryurl`. The command exits 0 with the finding.
  - **A listing that could not run** (no restore assets, `--no-restore`): exit 1, and the JSON still has a `path` with no `frameworks`, which alone looks clean. The cause is in a top-level `problems[]` with `project`, `level` and `text`, so `package-report` treats a `problems` entry of level `error` as "not checked".
  - Not verified: NuGet audit for transitive-only vulnerabilities, and the shape of `transitivePackages` entries in a real finding (`package-report` assumes the same fields as `topLevelPackages`, without `requestedVersion`).
  - Also seen: `NU1510` (a reference to a package the SDK already provides, here `System.Text.Json`) is an error under warnings as errors.
- **xunit.v3** does not add a global `using Xunit;`. The template must add it, either in code or with `<Using Include="Xunit" />`.

## Claude Code hooks (verified live, Claude Code 2.1.319, Windows 11, 2026-11-08)

The harness hooks in `templates/settings.harness.json` use the **exec form**: `"command": "dotnet"` with `"args": ["${CLAUDE_PROJECT_DIR}/.harness/tools/bin/Harness.Tools.dll", "hook", "<mode>"]`. No shell is involved, so the same entry works whether Claude Code would use Git Bash or PowerShell. `dotnet.exe` is a real executable, which exec form requires on Windows.

Checked in a scratch project installed with `setup.ps1` and run through `claude -p`:

| Hook | Evidence |
|---|---|
| `session-start` | The "Harness reminders:" text reached the model as context. This also shows that **`${CLAUDE_PROJECT_DIR}` is expanded inside `args`**, which the hooks docs do not state |
| `pre-shell` | `git push origin main` was blocked. Claude saw `BLOCKED by harness pre-shell (push-default-branch): …`, and `hook-events.jsonl` recorded the deny |
| `pre-write` | A write containing a `ghp_…` token was blocked (`github-token`) and the file was not created |
| `post-edit` | Writing a page that calls `Thread.Sleep` gave Claude the `no-hard-wait` finding as feedback ("hook blocking error" on PostToolUse); the file was kept |
| `session-end` | `sessions.jsonl` got one row per session, with deny and ask counts |

`pre-compact` was triggered live in the Phase 7c pilot (see "Acceptance pilot" below).

**Second live pass (2026-11-08), `claude -p` on a project made with `setup.ps1`:**

| Check | Result |
|---|---|
| A file that only names `git push origin main` | Written and read, not blocked |
| `git stash push`, `git stash pop` | Allowed |
| `git push origin main` | Blocked (`push-default-branch`) |
| A failing `dotnet test`, repeated unchanged | The repeat is blocked (`test-rerun-unchanged`) |
| The same command after editing a `.cs` file | Allowed |
| `Remove-Item -Recurse -Force <dir>` | Asks (`delete-files`). With no one to answer under `-p`, it isn't run. A plain single-file `Remove-Item` doesn't ask |
| `Read` on `.env` | Denied by the permission rule |
| Tool DLL missing | Work continues. `dotnet` exits 1, not 2, and Claude Code prints a hook error |

- **Claude Code fires `PostToolUseFailure`, not `PostToolUse`, for a shell command that exits non-zero.** The payload has no `tool_response`, and the output is in `error`. `post-shell` needs both events, or a failed test run is never recorded.
- Hook time over 25 runs on Windows, median: `pre-write` 47 ms, `pre-shell` 62 ms, `post-edit` 139 ms.

Other facts found on the way:

- In `--allowedTools` and permission rules, **file allow rules must be written as `Edit(path)`**. `Write(path)` is not matched by file permission checks, and Claude Code says so.
- A nested `claude -p` session starts in the user's default permission mode (here, plan mode), so live tests pass `--permission-mode default` with scoped `--allowedTools`. `bypassPermissions` is not needed.
- PostToolUse exit 2 shows stderr to Claude and does not undo the tool call. This matches the docs.

## Consumer CLAUDE.md import (verified 2026-11-21, Windows 11, Claude Code 2.1.330)

The setup for the check was a scratch folder with `git init`:
- `CLAUDE.md` held only `@.harness/templates/CLAUDE.harness.md`.
- That file held `Project rule: end every reply with the line "-- shop-tests".`

The command was `claude -p "Say hello in three words." --model haiku --disallowedTools "Read,Glob,Grep,Bash,PowerShell"`, run in a separate terminal.

The reply ended with `-- shop-tests`, and no approval prompt appeared. File tools were disallowed, so the rule could only have arrived through the import. **A relative `@` import from the root `CLAUDE.md` into `.harness/` loads in a headless run.**

`claude -p` sessions started from inside another Claude Code session loaded no `CLAUDE.md` at all, not even plain text. So run this check from an ordinary terminal.

## Sign in once per role (spike 2026-11-21, Windows, Chromium, Microsoft.Playwright 1.64.1, NUnit 5)

Run against Toolshop (`sprint5-with-bugs`; UI `http://localhost:4200`, API `http://localhost:8091`):

| Question | Result |
|---|---|
| API sign-in | `POST /users/login` with `{"email","password"}` returns `access_token` (a 337-character JWT), `token_type: bearer` and `expires_in: 15600000` |
| Where the UI keeps the sign-in | **Session storage**, key `auth-token`, holding the same JWT the API returns. No cookies, nothing in local storage |
| Storage state after a UI sign-in | `StorageStateAsync` wrote `{"cookies":[],"origins":[]}`. A new context opened with it was sent back to `/#/auth/login`. **Storage state doesn't carry a session-storage sign-in** |
| API token through an init script | `context.AddInitScriptAsync("window.sessionStorage.setItem('auth-token', '<jwt>');")` before the first navigation: `/#/account` opened signed in ("My account") |
| `StorageStatePath` naming a missing file | `NewContextAsync` throws `PlaywrightException: The specified storage state file does not exist: <path>` |
| NUnit 5 `[Order]` | Obsolete (CS0618, an error under warnings-as-errors). Use `DependsOnTest` / `DependsOnFixture` |
| Cookie and local-storage state (stand-in page through `RouteAsync`) | A cookie set by `document.cookie` and a `localStorage` item, saved with `StorageStateAsync`, were both present in a new context opened with `StorageStatePath` (`sid=abc|t1`) |

Run-once hooks and per-test context options, checked on scaffolded projects. Each had three probe tests:
one with a method attribute, one plain, and one whose `ContextOptions()` throws.

| | NUnit 5 | xUnit v3 4.0.2 | MSTest v4 |
|---|---|---|---|
| Run-once hook | `[SetUpFixture]` in the root test namespace, `[OneTimeSetUp]` / `[OneTimeTearDown]` | `[assembly: AssemblyFixture(typeof(T))]`, `T : IAsyncLifetime` | `[AssemblyInitialize] static async Task X(TestContext)` / `[AssemblyCleanup]` on a `[TestClass] public static class` |
| Hook order | An async setup (with a 500 ms delay) finished before the first `ContextOptions()`. Teardown ran after the last test | The same, also with a second test class running in parallel | The same |
| Current test method inside `ContextOptions()` | `TestContext.CurrentContext.Test.MethodName` | `TestContext.Current.TestMethod?.MethodName` | `TestContext.TestName` |
| Method attribute | `GetType().GetMethod(name)?.IsDefined(typeof(A), false)` was `true` only on the marked test, on all three frameworks | | |
| `ContextOptions()` throws | Only that test failed, as "SetUp : System.InvalidOperationException : <message>". The others passed | Only that test failed: "XunitException: System.InvalidOperationException : <message>" | Only that test failed: "Initialization method …ContextSetup threw exception. System.InvalidOperationException: <message>" |

**`[SignedOut]` with data rows and overloads (verified 2026-11-22).** This was spiked with a probe role
whose sign-in only adds a cookie, so each test could check its own context:
- **Data rows:** on all three frameworks, both rows of a two-row data-driven test got the right
  state, with and without `[SignedOut]`. The method name the framework gives has no arguments in it.
- **Overloads, before the fix:** on NUnit and MSTest, `GetMethod(name)` threw
  `AmbiguousMatchException` in setup for both overloads, even when they agreed.
- **xUnit:** overloaded tests are a build error there (xUnit1024).
- **Overloads, after the fix:** the NUnit and MSTest `UiTest` now look at every method of that name.
  A pair that agrees passed, and a pair that disagrees failed with "The overloads of X disagree on
  [SignedOut]".

**End to end (verified 2026-11-21, all three frameworks).** Each skeleton was scaffolded from the
templates, with `Roles.cs`, `SignInOnce.cs`, `UiTest.Role` and `[SignedOut]`. It ran against a
stand-in app, a PowerShell `HttpListener` with a cookie session and a local-storage token, using
`BASE_URL` for the app's address.

- **The roles:**
  - `customer` signed in with `Role.ThroughApi`, a POST through `context.APIRequest`. That request sets
    the context's cookies, so the saved state signs in.
  - `shopper` signed in with `Role.ThroughLoginPage`.
  - `broken` used `ThroughApi` with a wrong password (the API answered 401).
- **The result:** 8 tests ran and 6 passed on every framework:
  - the `customer` test
  - the `shopper` test, with its local-storage token restored
  - a `[SignedOut]` test inside the `customer` class, which saw "Signed out" and signed in through the
    form
  - a `[SignedOut]` test in a class with no role
  - an API test
  - the greeting test
- **The two intended failures:**
  - the `broken` test: "Role 'broken' could not sign in at the start of the run: API sign-in for
    broken@x returned 401."
  - a test with `Role => "typo"`: "Role 'typo' is not in Setup/Roles.cs, so it was never signed in."
- **What the app's request log showed:**
  - The `broken` role made one API call and never opened the login page. There is no runtime
    fallback.
  - `/login` was opened only by the `shopper` sign-in and by the form test.
- **Two `dotnet test` runs at the same time** from the same output folder each gave 8 tests with 6
  passed. Neither left an `.auth/<run-id>/` folder behind.
- **A skeleton with no roles** builds with 0 warnings, its greeting test passes, and `check-conventions`
  reports 0 failures.

**Folders of killed runs (verified 2026-11-22).** Each run holds `.auth/<run-id>/.lock` open with
`FileShare.None`. At sign-in it deletes every sibling folder whose lock it can open, and every
unlocked folder that is more than a day old.
- **The lock:** a console app held the lock while a second process tried to open it.
  - On Windows and in the `mcr.microsoft.com/dotnet/sdk:10.0` Linux container, the open threw
    `IOException` while the lock was held.
  - The open succeeded after the holder was killed (`Stop-Process -Force` on Windows, `kill -9` on Linux).
  - On Linux this works through .NET's advisory `flock`, so it holds only between .NET processes.
- **The cleanup, on Windows with NUnit and the probe role:** four folders were planted before a run.
  - Deleted: a dead run (an unheld `.lock`) and a two-day-old folder with no lock.
  - Kept: a live run (its `.lock` held by another process) and a new folder with no lock.
  - The run's own folder was also gone afterwards, and 9 of 9 tests passed.

**A test the run-once hook doesn't cover (verified 2026-11-22, NUnit).** A `UiTest` class in
`namespace Elsewhere`, with a role that is in `Roles.cs`, failed in setup with "Role 'probe' was never
signed in. Either it is not in Setup/Roles.cs, or SignInOnce did not run before this test (…)". The
probe tests in the root namespace still passed.

## Traces of failed tests (verified 2026-11-08, Windows, Chromium)

`UiTest` starts tracing when `TRACE_DIR` is set, and saves the zip only when the test failed. A project scaffolded from each template, with one passing and one failing test, left a zip for the failing test only.

| | Hooks | Outcome read from |
|---|---|---|
| NUnit | `[SetUp]`, `[TearDown]` | `TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed` |
| xUnit v3 | override `InitializeAsync`, `DisposeAsync` | `TestContext.Current.TestState?.Result == TestResult.Failed`. It is set by the time `DisposeAsync` runs. Needs `using Xunit;` |
| MSTest | `[TestInitialize]`, `[TestCleanup]` | `TestContext.CurrentTestOutcome == UnitTestOutcome.Failed` |

- `playwright.ps1 show-trace <file>` is listed in the CLI's help. The viewer itself was not opened.
- A fake `ghp_` token placed in page content was found by `secret-scan` inside the trace zip (`<test>.zip!trace.trace: github-token`, exit 1).

## Browser diagnostics and masked traces (spike 2026-11-21, Windows, Chromium, Microsoft.Playwright 1.64.1)

The probe was a failing test on each framework's skeleton (`UiTest` with `TRACE_DIR`, `--report-trx`). Context routes served a fake app on `https://app.test/`:

- a `console.error` and a `console.warn`
- a thrown error
- a 500 response and an aborted request
- a password typed from an env var
- a POST with `Authorization: Bearer …` and `?api_key=…`, answered with `Set-Cookie: sid=…` and a JSON `access_token` (JWT-shaped)
- a follow-up request that sent the cookie

**Test output in the TRX:** a line written during the test lands in `<UnitTestResult><Output><StdOut>`, next to `<ErrorInfo>`.

| | Writer | `<StdOut>` |
|---|---|---|
| NUnit | `TestContext.Out.WriteLine` | the lines as written |
| xUnit v3 | `TestContext.Current.TestOutputHelper?.WriteLine` | the lines as written |
| MSTest | `TestContext.WriteLine` (the `PageTest` property) | preceded by a blank line and `TestContext Messages:` |

**Context events** (`IBrowserContext`) all compile and fire, on pages the test opens through `Page`:

| Event | Fired for |
|---|---|
| `Console` | `IConsoleMessage.Type` is `error` or `warning` (not `warn`). A failed load adds its own `console.error: Failed to load resource: …` |
| `WebError` | `IWebError.Error` is the message plus its stack, over several lines |
| `RequestFailed` | `Failure` is, for example, `net::ERR_FAILED` for an aborted route |
| `Response` | Every response. Status 500 from a route fulfil is included |

**Where secrets sit in a trace zip.** The entries are `trace.trace`, `trace.network`, `trace.stacks`, `resources/<sha1>.<ext>` and `screencast/*.jpeg`.

- **The typed value:**
  - `"method":"fill","params":{…,"value":"<value>"}`
  - a log line `"message":"  fill(\"<value>\")"`
  - the DOM snapshot attribute `"__playwright_value_":"<value>"`, even for `type="password"`
- **Headers** are `{"name":"Authorization","value":"Bearer …"}` and `{"name":"Cookie","value":"sid=…"}`. Their case is as sent. They appear in `trace.network`, and in `trace.trace` for a route's fulfil params (`{"name":"set-cookie","value":"sid=…; Path=/"}`).
- **Cookies:** `"cookies":[{"name":"sid","value":"…"}]` in `trace.network`.
- **Query:** in the URL (`?api_key=…`) and as `"queryString":[{"name":"api_key","value":"…"}]`.
- **Bodies:**
  - request and response bodies are separate `resources/<sha1>.json` files (`{"password":"…"}`, `{"access_token":"…"}`)
  - a fulfilled body also appears escaped in `trace.trace` (`\"access_token\":\"…\"`)
  - page HTML and scripts are `resources/<sha1>.html`, which held `'Bearer …'` and `api_key=…`
- **Rewriting the text entries masks them, and the viewer still works:**
  - Replacing each secret with `***` in every non-JPEG entry left none of the 5 planted values.
  - `playwright.ps1 show-trace --port <p> <zip>` served it, and a screenshot of the page showed every action, with `Fill "***"`. The snapshot rendered, and the Network (5), Console (5) and Errors (1) tabs were present.
  - The viewer doesn't check that a resource still matches its sha1 name.
  - `--port` also opens the viewer in a browser tab.
- Screenshots (`screencast/*.jpeg`) are images, and they were left alone. The password field rendered as dots.

**End to end with the skeleton's code** (`Secrets`, `Redaction`, `BrowserDiagnostics`, `TraceFiles.MaskOrRemove`, `UiTest`). On each framework the same probe ran with `TRACE_DIR` set. It read the password with `Environment.GetEnvironmentVariable`, not `Secrets.Get`, so nothing remembered it. A 500 request carried `?token=…`.

| | NUnit | xUnit v3 | MSTest |
|---|---|---|---|
| Run | 2 tests, probe failed, exit 2 | same | same |
| TRX `<StdOut>` | `Browser diagnostics (7):` and 7 lines | same | same, after `TestContext Messages:` |
| Planted secrets left in the trace's text entries (5 planted) | 0 | 0 | 0 |
| `secret-scan --path TestResults --forbid-env PROBE_PASSWORD` | exit 0 | exit 0 | exit 0 |

- **The 7 lines:**
  - `console.error: boom-console`
  - `console.warning: warn-x`
  - `pageerror: Error: boom-page at https://app.test/:5:26` (the stack, collapsed onto one line)
  - `response 500: GET https://app.test/api/fail500?token=***`
  - two `console.error: Failed to load resource: …` lines
  - `requestfailed: GET https://app.test/api/abort (net::ERR_FAILED)`
- **The password was masked although nothing remembered it.** `MaskZip` remembers values typed into `type="password"` fields, from the snapshot's `__playwright_value_`, before it masks.
- **Control:** `secret-scan` on the unmasked spike trace exits 1, finding `bearer-token`, `env:PROBE_PASSWORD`, `jwt` and `secret-field`.
- A corrupt zip passed to `TraceFiles.MaskOrRemove` was deleted, and it returned `Trace removed: it could not be masked (…)`.
- The masked MSTest trace opened in `show-trace`. It showed `Fill "***"`, the snapshot, and the Network, Console and Errors tabs.
- **Repeated after the review fixes** on fresh skeletons, with the same results on all three frameworks. The fixes were:
  - remembered values masked as whole values only
  - a masked JSON line that no longer parses fails the masking
  - the diagnostics written in a `finally`

  Every masked `trace.trace` and `trace.network` line still parsed, so no trace was deleted.
- **Not verified:** Firefox and WebKit, and a context that crashed before teardown. The `finally` is reasoned, not run.
- **Where the typed value lives (2026-11-21, NUnit skeleton, Chromium):** a failed probe filled a `type=password` field and a text field, then failed, with `TRACE_DIR` set. In the saved zip, `__playwright_value_` appeared only in `trace.trace` (9 times). It was absent from `trace.network`, `trace.stacks` and `screencast/*.jpeg`, and the probe's password was in no entry after masking. So `MaskZip`'s first pass, which remembers typed passwords, reads only `*.trace` entries.

## GitHub Actions (checked 2026-11-08)

Latest releases, read with `gh` from each repository. The templates pin the major version.

| Action | Latest | Pinned |
|---|---|---|
| `actions/checkout` | 7.0.1 | `@v7` |
| `actions/setup-dotnet` | 6.1.0 | `@v6` |
| `actions/upload-artifact` | 7.0.2 | `@v7` |
| `actions/download-artifact` | 8.0.2 | `@v8` |
| `actions/cache` (`restore`, `save`) | 6.1.0 | `@v6` |
| `actions/setup-python` (chaos workflow only; checked 2026-11-29) | 7.1.0 | `@v7` |

- `playwright.ps1 install --with-deps` is listed in the CLI's help (`install --help`). It installs system packages, so CI uses it and local runs don't.
- Every shell command in the rendered workflows passed on Windows for all three frameworks, in a project made with `setup.ps1`, `scaffold` and `scaffold-ci`.
- This repository's own workflow passed on GitHub Actions (run 42502518073): tool build, tests and `validate-skills` on `ubuntu-latest` and `windows-latest`, `Test-Setup` on both PowerShell editions, and each framework's skeleton scaffolded, built and run on `ubuntu-latest`. So Linux and `install --with-deps chromium` are verified for the skeleton.
- `concurrency` with `group: ${{ github.workflow }}-${{ github.ref }}` and `cancel-in-progress: true` (2026-11-22): this repository's CI has used it since #35, and the PR and `main` runs of #35 and #36 all passed with it. `static-checks.yml` uses the same block. Nightly and smoke keep `cancel-in-progress: false`, so a test run is never cut short.
- **Browser cache, decided against (2026-11-22):** measured in the `main` run of #36 on `ubuntu-latest`. The install step took 16–53 s. In a WebKit job, 46 s of that was apt (`--with-deps`) and 3 s the browser download; in a Chromium job, about 8 s apt and 9 s download. A cache of `~/.cache/ms-playwright` skips only the download, so it would save at most those 3–9 s a job, minus the time to restore it. That restore time was not measured (no cache was tried); it is an estimate of a few seconds. Revisit if downloads grow or runners lose their fast CDN path.
- **Not verified:** the workflows that `scaffold-ci` generates on GitHub Actions (including an empty `BASE_URL` on Linux and the baseline cache). All 16 YAML files parse. `actionlint` 1.7.12 reports 0 errors on every rendered workflow and on this repository's `ci.yml` (2026-11-29; command and vetting in `docs/external-tools.md`). Firefox and WebKit: see the next section.

## Firefox and WebKit (spike 2026-11-21, Microsoft.Playwright 1.64.1)

Browser builds installed by `playwright.ps1 install`, the same on both systems:

- Firefox 157.0 (playwright firefox v1555)
- WebKit 27.2 (playwright webkit v2370)
- Chromium: Chrome for Testing and the headless shell 156.0.8078.4 (v1248)

Each framework's skeleton was scaffolded, built with 0 warnings, and its greeting test run with `BROWSER` set to each browser. The greeting test uses `SetContentAsync`, the context options from `UiTest` and a web-first `Expect`.

| | Windows 11 (host, SDK 10.0.403) | Linux: Ubuntu 24.04.5 in `mcr.microsoft.com/dotnet/sdk:10.0` (SDK 10.0.404, pwsh 7.6.10) |
|---|---|---|
| Install | `install firefox webkit` | `install --with-deps chromium firefox webkit`, as root, exit 0 |
| NUnit: chromium, firefox, webkit | 1/1 passed each, exit 0 | 1/1 passed each, exit 0 |
| xUnit v3: chromium, firefox, webkit | 1/1 passed each, exit 0 | 1/1 passed each, exit 0 |
| MSTest v4: chromium, firefox, webkit | 1/1 passed each, exit 0 | 1/1 passed each, exit 0 |

- **Traces (Windows):** with the expected greeting changed so that the test fails, and `TRACE_DIR` set, each framework left one trace zip on Firefox and on WebKit, exit 2.
  - Both browsers recorded the same actions and 4 DOM snapshots.
  - WebKit recorded 1 screencast frame against Firefox's 31, because the page doesn't change after it loads. So its zip is 3–4 KB against 45–51 KB.
- **Nightly reports (Linux):**
  - `dashboard --run regression-chromium=… --run regression-firefox=… --run regression-webkit=…` exited 0, and the page names each run.
  - The `scaffold-ci` nightly loop builds one `--run regression-<browser>=artifacts/results-regression-<browser>` per chosen browser. A browser with no results folder is still passed, and the dashboard lists it under "No results from" (an existing behaviour of `dashboard`; it fails only when every run is empty).
- **On the runner:** the repository's CI skeleton matrix passed on `ubuntu-latest` in run 44879879401 (2026-11-21, commit 48be1eb). That covers all 9 jobs, framework × browser, each scaffolded, built, installed with `--with-deps` and run.
- **Not verified:** Windows `--with-deps`, macOS, and branded channels.

**Real navigation (spike 2026-11-29, same browser builds).** Each framework's skeleton got four tests against Toolshop (`sprint5-with-bugs`, UI `http://localhost:4200` through `BASE_URL`, API `http://localhost:8091`):
- the home page lists products;
- a search for "pliers" shows its caption and a matching product;
- a product page adds the product to the cart, and the cart badge shows 1;
- the login page (hash route `/#/auth/login`) signs in with `CUSTOMER_EMAIL` and `CUSTOMER_PASSWORD` through `Secrets.Get`, and "My account" opens.

| | Windows 11 (host, SDK 10.0.403) | Linux: Ubuntu 24.04.5 in `mcr.microsoft.com/dotnet/sdk:10.0` (SDK 10.0.404, pwsh 7.6.10) |
|---|---|---|
| NUnit: chromium, firefox, webkit | 5/5 passed each (4 + greeting), exit 0 | 5/5 passed each, exit 0 |
| xUnit v3: chromium, firefox, webkit | 5/5 passed each, exit 0 | 5/5 passed each, exit 0 |
| MSTest v4: chromium, firefox, webkit | 5/5 passed each, exit 0 | 5/5 passed each, exit 0 |

- In the container, Toolshop runs on the host. Its UI calls the API at `localhost:8091`, so `socat` forwarded `localhost:4200` and `localhost:8091` to `host.docker.internal`, and the browsers saw the same URLs as on Windows. On a CI runner the app runs on the runner itself (see the chaos-testing recipes), so no forwarding is needed there.

## Parallel runs (spike 2026-11-22, Windows 11, Chromium, Microsoft.Playwright 1.64.1)

Each framework's skeleton plus six generated classes: 27 tests, of which 8 fail on purpose (one per class, and two data rows `"a b"` and `"a_b"` that read alike once sanitized). Each test waits about 700 ms for page content and logs a `console.error`, so tests overlap and every failure leaves a trace and browser diagnostics. Three runs per framework, with `TRACE_DIR` set, using the template defaults for parallelism.

| | NUnit | xUnit v3 | MSTest v4 |
|---|---|---|---|
| Outcomes | 19 passed, 8 failed, every run | same | same |
| Speed-up (sum of test times ÷ wall time) | about 4× | about 4× | about 15× (method level) |
| Browser diagnostics | each failed test shows only its own messages | same | same |
| Name given to `TraceFiles.PathFor` | `TestContext.CurrentContext.Test.FullName` (has the row values) | `TestContext.Current.Test.TestDisplayName` (has them) | `TestContext.TestDisplayName`, e.g. `Rows ("a b")`. `TestName` is `Rows` for every row, and `TestData` holds the values |

- **Found and fixed:** trace files were named by the sanitized test name alone. On every framework, the two look-alike rows shared one file, so one trace was lost. On MSTest, the base class passed `TestName`, so every failing row of a test shared one file, and with method-level parallelism two rows wrote it at once. One run logged `Trace … was NOT masked and could NOT be deleted (IOException)`.
- `PathFor` now uses the readable name (cut to 100 characters) plus `-` and the first 8 hex digits of the SHA-256 of the full name. The MSTest base class passes `TestDisplayName`. After the fix: 8 traces for 8 failures, no masking or deletion problems, in all 9 runs.
- Not covered: suites far larger than 27 tests.

**Sign-in sessions under parallel load (spike 2026-11-29, Windows 11, Chromium, net10.0).** Each framework's skeleton got three roles in `Roles.cs` (`customer`, `shopper`, `admin`, each `Role.ThroughLoginPage` on a stand-in page served through `RouteAsync`, whose sign-in sets the cookie `sid=<role>`). It also got 10 classes of 2 tests, spread over the three roles. Each test loads the stand-in page with its role's saved state, waits 500 ms and expects its own role's cookie, so a test that got another role's session would fail. The template defaults for parallelism were used. Toolshop can't be used here, because it keeps its sign-in in session storage (see "Sign in once per role").

| | NUnit | xUnit v3 | MSTest v4 |
|---|---|---|---|
| One run, 21 tests | 21/21 passed | same | same |
| Overlap (sum of test times ÷ first start to last end) | 9.4× | 9.4× | 14.0× |
| Two `dotnet test` runs at once from the same output folder, 3 rounds | 6 of 6 runs 21/21 passed | same | same |
| Sign-ins per run (one log file per process) | 3, one per role, in all 7 runs | same | same |
| `.auth` after the runs | empty | empty | empty |

- No test saw another role's session. Each run kept its sessions in its own `.auth/<run-id>/` folder, and no run's output or TRX mentions an `IOException` or a file in use by another process.

## Chaos Toolkit (spike 2026-11-29, Windows 11, Docker Desktop 4.97 / Engine 29.9.2, NUnit skeleton, Chromium)

Installed into a venv: `python -m venv`, then `pip install chaostoolkit==1.21.4 chaostoolkit-addons==0.12.0`. The local Python was **3.14.3**; 3.12 (the documented minimum) was not tried. Extensions: `chaostoolkit-toxiproxy==0.3.1`, `chaostoolkit-kubernetes==0.39.0`. Experiments were YAML files. The tests under the fault were in a `chaos` category, and the steady-state probe was a `process` probe with `tolerance: 0`, running `dotnet test --project <csproj> --filter TestCategory=chaos --report-trx --results-directory TestResults/chaos`. Runs used `chaos run --rollback-strategy always --journal-path TestResults/chaos/journal.json <file>`.

| Target | Fault (method) | Undo (rollback) | Result |
|---|---|---|---|
| Docker | `process` provider: `docker stop <container>` (Toolshop API) | `docker start <container>` | before passed, after failed: deviated, exit 1, container up again |
| Toxiproxy 2.12.0 (`ghcr.io/shopify/toxiproxy:2.12.0`) between the Toolshop API and MariaDB | `chaostoxi.toxic.actions.create_latency_toxic` (3000 ms), and `create_timeout_toxic` (`timeout: 0`) | `chaostoxi.toxic.actions.delete_toxic` | both deviated, exit 1; no toxics left afterwards |
| Kubernetes: kind v0.33.0, node v1.37.0, nginx Deployment with 2 replicas behind a NodePort | `chaosk8s.pod.actions.terminate_pods` by `label_selector`, `grace_period: 0`, with `all: true`, then with `qty: 1` | `process`: `kubectl rollout status deployment/<name> --timeout=120s` | `all`: deviated, exit 1, both pods recreated. `qty: 1`: held, exit 0, one pod replaced |

- **The exit code is not enough.** `chaos run` exits 1 only when the run deviated or its status isn't `completed` (`chaostoolkit/commands/run.py:385`). When the steady state already fails *before* the method, the method and the after check are skipped (correct: no fault goes into a sick environment), but the journal says `status: completed`, `deviated: false`, and the exit code is **0**. Seen twice: with the container stopped beforehand, and with a test project that didn't build. A run counts as valid only when the journal's `steady_states.before.steady_state_met` is `true`.
- **The fix: an `after_experiment_control`** (spike 2026-11-29, same setup). A Python control module that sets `state["status"] = "failed"` when `state["steady_states"]["before"]["steady_state_met"]` is false. chaoslib calls `control.end("experiment", …)` with the journal after it has set the final status (`chaoslib/run.py:611`), and the CLI reads the exit code from that journal. It is declared at the top level as `controls: [{name: baseline-gate, provider: {type: python, module: baseline_gate}}]`, and its folder is on `PYTHONPATH`. Three runs:
  - a fault that didn't hurt (an unrelated container stopped): exit 0, `completed`;
  - the API stopped: exit 1, `deviated: true`;
  - the API already stopped before the run: exit **1**, `status: failed`, no method run, the control's message logged. The journal saved on disk says `failed`.
- **A missing control module is only a warning.** "Could not find Python module 'baseline_gate' … The experiment will carry on running nonetheless" (`chaoslib/control/python.py:119`), and the run then exits 0 as before. chaoslib 1.45.1 has no flag that makes a control required, and `chaos validate` runs the same check. So the run must be preceded by `python -c "import baseline_gate"` with the same `PYTHONPATH`, which fails with exit 1 when the module is missing.
- **Windows needs `PYTHONUTF8=1`.** Without it, logging the probe output (the Toolshop page holds an emoji) raised `UnicodeEncodeError` in the cp1252 console, and `journal.json` was cut short and could not be parsed. With it: no errors, and the journal parsed.
- **`--dry` takes a value.** `--dry=actions` skips the method and rollbacks but still runs the probes, so it still runs the tests. `--dry=activities` skips everything. With the baseline gate on, `--dry=activities` on each rendered experiment gave exit 0, `steady_state_met: true` and no TRX: nothing ran, and the gate doesn't fail a dry run. `chaos validate <file>` checks syntax and exits 0 or 1. An experiment needs a `description`.
- **One TRX file per run, not per phase.** The before and after phases run the same probe, so the second `--report-trx` overwrote the first in `TestResults/chaos/`. The journal keeps both phases' exit code and stdout (`steady_states.before|after.probes[0].output`). The TRX left behind is from the last phase that ran.
- Traces of the failing tests landed under `TRACE_DIR` as usual, one zip per failed test.
- `chaostoolkit.log` is written to the working folder (33 KB for one run: it holds the probe stdout). `chaos --log-file <path> run …` puts it elsewhere instead (checked: none in the working folder then).
- **An `env` configuration value must be set, for `chaos validate` too.** Unset, both stop with `Configuration makes reference to an environment key that does not exist: <NAME>` and exit 1, before any probe or action. Any value lets `validate` pass.
- **End to end with the rendered layer** (`scaffold-chaos --targets docker,toxiproxy,kubernetes` on a fresh NUnit skeleton): a new venv installed `chaos/requirements.txt`, all four experiments validated, and `docker-stop.yaml` against Toolshop gave exit 0 with an unrelated container stopped, exit 1 deviated with the API stopped, and exit 1 `failed` with the API stopped beforehand. Every rollback succeeded. `ci-summary` and `secret-scan` read `TestResults/chaos`, including the journal, without errors.
- Values came from `configuration` entries of `type: env` (container name, proxy name, Toxiproxy host and port, label selector, deployment, test project). The Toxiproxy extension reads `toxiproxy_host` and `toxiproxy_port` (or `toxiproxy_url`) from `configuration`. `chaosk8s` used the current kubectl context.
- Toxiproxy's API refuses requests whose User-Agent looks like a browser (`User agent not allowed`). Python's `requests` is not refused.
- Toxiproxy only works when the application is configured to reach its dependency through the proxy. In the spike, the API's `DB_HOST` was set to the proxy through a compose override, and it was reverted afterwards.
- **On GitHub Actions** (`ubuntu-latest`, Python 3.12 via `actions/setup-python@v7`): the repository's `chaos-layer` job passed for NUnit, xUnit and MSTest in the PR run 46237937032 and the `main` run 46237948427 of #39 (2026-11-29). For each framework, the job rendered all four experiments and installed `chaos/requirements.txt` with pip. `import baseline_gate` worked, and every experiment passed `chaos validate` and `chaos run --dry=activities`.
- **Found and fixed (2026-11-29): the gate could not be imported without the Toxiproxy extension.** `baseline_gate.py` imported `logzero`. `chaostoolkit-lib` 1.45.1 doesn't require it; of the pinned packages, only `chaostoolkit-toxiproxy` 0.3.1 lists it (the PyPI `requires_dist` of it and of `chaostoolkit-kubernetes` were checked). In a new venv from a `--targets docker` `requirements.txt`, `import baseline_gate` raised `ModuleNotFoundError`, so `chaos.yml` would have stopped at "Check the baseline gate". The earlier runs and the `chaos-layer` CI job installed every target, which hid it. The gate now logs through the standard library logger `chaostoolkit`, and a test limits it to standard library imports.
- **Real probe on all three frameworks (2026-11-29, Windows 11, Python 3.14.3, docker target only):** after the fix, each skeleton plus one `chaos` UI test ran `docker-stop.yaml` against Toolshop with the API stopped. Each gave: baseline met, method and rollback succeeded, `deviated: true`, exit 1, a TRX with exactly 1 test (so the NUnit, MSTest and xUnit filters match under the probe), and one trace under `TRACE_DIR`.
- **`chaos.yml` for real (2026-11-29, `ubuntu-latest`, Python 3.12.16, docker target):** a throwaway repository, `AndreyPilipchenko/harness-chaos-proof`, with one branch per framework: the skeleton, `scaffold-ci`, `scaffold-chaos --targets docker` and one `chaos` UI test. The rendered workflow got three extra steps: arm64 emulation, one that starts Toolshop with `docker compose` on the runner, and a container dump on failure (it never ran). Every journal had `rollbacks` `succeeded`, every TRX held exactly 1 test, and `secret-scan` passed before the upload.

| Run | Framework | Setup | Job | Journal |
|---|---|---|---|---|
| 46245750112 | NUnit | API container stopped by the experiment | failed at the verdict step only | `completed`, `deviated: true`; 1 trace |
| 46245994079 | xUnit v3 | same | same | same |
| 46246225388 | MSTest v4 | same | same | same |
| 46246503948 | NUnit | `CHAOS_CONTAINER` set to the unrelated mailcatcher container | passed | `completed`, `deviated: false`; no trace |
| 46246730264 | NUnit | `BASE_URL` set to a closed port | failed at the verdict step only | `failed`, baseline not met, no method run; 1 trace. The console says `completed` before the gate's error line; the saved journal says `failed` |

- **arm64-only images:** Toolshop's `web` and `cron` images are linux/arm64 only. On the amd64 runner, `docker compose up` only warned and started them, and the start step timed out after 900 s (run 46244372466). With `docker/setup-qemu-action@v4` (`platforms: arm64`) before it, the step took 36 s. Docker Desktop emulates arm64, so the local rehearsal didn't show this.
- **Not verified:**
  - the `kubernetes` and `toxiproxy` targets with a real fault on Linux or through `chaos.yml`;
  - `chaos.yml` against an environment outside the runner (`DOCKER_HOST`, a self-hosted runner);
  - cloud targets (`chaostoolkit-aws` 0.35.1, `chaostoolkit-azure` 0.17.0, `chaostoolkit-google-cloud-platform` 0.37.0; there is no sandbox account);
  - `chaos skills install`.

## Atlassian Cloud (spike 2026-11-29, Windows 11, pwsh 7, sandbox site: one team-managed Jira project, one Confluence space, Xray Cloud)

The spike ran PowerShell `Invoke-WebRequest` scripts in a scratch folder. Credentials came only from `ATLASSIAN_SITE`, `ATLASSIAN_EMAIL`, `ATLASSIAN_API_TOKEN`, `XRAY_CLIENT_ID` and `XRAY_CLIENT_SECRET`. Each item it created was tagged `harness-spike-20261129`, and all of them were deleted afterwards: every deleted issue then returned 404, and so did the page, also with `?status=trashed`.

| Call | Request | Result |
|---|---|---|
| Jira auth | `Authorization: Basic base64(email:api_token)` | `GET /rest/api/3/myself` 200 |
| Jira create | `POST /rest/api/3/issue` `{fields:{project:{key}, issuetype:{name}, summary, labels, description:<ADF>}}` | 201 `{id, key, self}` (Story, Task, Bug) |
| Jira read | `GET /rest/api/3/issue/{key}?fields=description,summary,updated,status,labels,issuetype` | 200; `description` is ADF |
| Jira edit | `PUT /rest/api/3/issue/{key}` `{fields:{...}}` or `{update:{labels:[{add}]}}` | 204. An unknown field gives 400 `errors.<field>: "Field '<field>' cannot be set. It is not on the appropriate screen, or unknown."` |
| Jira transitions | `GET` then `POST /rest/api/3/issue/{key}/transitions` `{transition:{id}}` | 200 / 204. The ids are per workflow: in the sandbox `11` To Do, `21` In Progress, `31` In Review, `41` QA, `51` Done |
| Jira statuses | `GET /rest/api/3/project/{key}/statuses` | per issue type: `id`, `name`, `statusCategory.key` (`new`, `indeterminate`, `done`) |
| Jira link | `POST /rest/api/3/issueLink` `{type:{name}, inwardIssue:{key}, outwardIssue:{key}}` | 201, empty body. Delete: `DELETE /rest/api/3/issueLink/{id}` 204 |
| Jira search | `POST /rest/api/3/search/jql` `{jql, fields, maxResults}` | 200 `{issues, isLast, nextPageToken}`, with no `total`. The old `POST /rest/api/3/search` gives **410** "The requested API has been removed" |
| Jira delete | `DELETE /rest/api/3/issue/{key}?deleteSubtasks=true` | 204; it also removes the Xray Test (`getTest` then returns `null`) |
| Xray auth | `POST https://xray.cloud.getxray.app/api/v2/authenticate` `{client_id, client_secret}` | 200; the body is the token as a **JSON string in quotes** (452 characters). Then `Authorization: Bearer <token>` |
| Xray create Test | GraphQL `POST /api/v2/graphql`, `createTest(testType:{name:"Manual"}, steps:[{action,data,result}], jira:{fields:{summary, project:{key}, labels}})` | `test{issueId, jira(fields:["key"])}`, `warnings: []` |
| Xray read Test | `getTests(jql, limit){ total results{ issueId testType{name} steps{id action data result} jira(fields:[...]) } }` | the steps come back verbatim (Markdown such as `**hammer**` is kept as text); each step gets a GUID `id` |
| Xray coverage | Jira link type `Test` with **`inwardIssue` = the Test, `outwardIssue` = the Story** | `getCoverableIssue(issueId){tests}` and `getTest{coverableIssues}` each list the other |
| Xray import | `POST /api/v2/import/execution` (Xray JSON) `{info:{project, summary, description, startDate, finishDate}, tests:[{testKey, status, comment, start, finish, evidence:[{data:<base64>, filename, contentType}]}]}` | 200 `{id, key, self}`: a **new Test Execution** issue. The run kept its status, comment, times and evidence (`trace.zip`, 17 bytes) |
| Xray re-import | the same, with top-level `testExecutionKey` | 200; the existing execution's run is updated (FAILED → PASSED), still 1 run |
| Confluence create | `POST /wiki/api/v2/pages` `{spaceId, status:"current", title, body:{representation:"storage", value}}` | **200** (not 201), `version.number` 1. A duplicate title in the space gives 400 "A page with this title already exists" |
| Confluence read | `GET /wiki/api/v2/pages/{id}?body-format=storage` | `body.storage.value` |
| Confluence update | `PUT /wiki/api/v2/pages/{id}` `{id, status, title, body, version:{number, message}}` | 200 only when `number` = current + 1. A stale or skipped number gives **409** "Version must be incremented when updating a page. Current Version: [n]. Provided version: [m]" |
| Confluence attachment | v1 `PUT /wiki/rest/api/content/{id}/child/attachment`, multipart `file` (v2 can only list: `GET /wiki/api/v2/pages/{id}/attachments`) | 200, with or without `X-Atlassian-Token: no-check` under Basic auth; the same file name again becomes version 2 |
| Confluence delete | `DELETE /wiki/api/v2/pages/{id}` (to the trash), then again with `?purge=true` | 204, 204 |

- **GraphQL errors come back as HTTP 200** with an `errors` array and `data.<field>: null`; for example, "test issue type is not configured for project with id <id>" before Xray's issue types were added to the project. A query for a field that doesn't exist gives 400 (`addTestsToRequirement` doesn't exist; coverage goes only through the Jira link).
- **Xray needs its issue types added to the project by hand**, in the project's Xray settings (Test, Precondition, Test Set, Test Plan, Test Execution), and the requirement types picked for coverage (`getProjectSettings{testCoverageSettings{coverableIssueTypeIds}}` reads them). Both were set in the UI; no API for them was tried.
- **Xray import rules:** without `info.project` or `testExecutionKey`, the import gives 400 "Missing Test Execution project". A `testKey` that doesn't exist gives 400 "Test with key … not found." and nothing is imported. A status that doesn't exist (`BROKEN`) is **accepted** and the run is left `TO DO`, so the harness must send only names from `getStatuses`: `PASSED`, `FAILED` (final), `TO DO`, `EXECUTING`.
- **TRX is not accepted:** posting it to `/api/v2/import/execution` gives 400 "Result is not valid Xray Format"; `/import/execution/trx` and `/import/execution/mstest` give 404. The harness converts TRX to Xray JSON.
- **`updated` changes with every kind of edit:** a field edit, a comment, a transition, a label and a link each bumped it. The format is `2026-11-29T12:37:48.341+0200`; PowerShell's `ConvertFrom-Json` turns it into a local `DateTime`, so read it as a string. Jira issues have no version number. Confluence pages have `version.number`.
- **Jira rate-limit headers on every response:** `X-RateLimit-Limit: 350`, `X-RateLimit-Remaining`, `RateLimit: "jira-burst-based";r=349;t=1` and `RateLimit-Policy: "jira-burst-based";q=100;w=1`. No 429 was hit, so `Retry-After` wasn't seen. The Xray import response carried none of these headers.
- **The workflow of a team-managed project** (the sandbox's) has only To Do, In Progress, In Review, QA and Done, shared by Story, Task and Bug. A BUG `wont-fix` has no status of its own there. The project had no Bug issue type until it was added in the UI.
- **Link types on the site:** Blocks, Cloners, Defect ("created by"/"created"), Duplicate, Relates and Test ("is tested by"/"tests"). Defect and Test came with Xray.
- **ADF round trip** (sent through create, read back): headings, paragraphs, `strong`, `em`, `code` and `link` marks, `bulletList`, `orderedList`, `codeBlock` with a `language`, and a `table` of `tableHeader`/`tableCell` came back **identical**, except that every table cell gained `"attrs":{}`.
- **Storage-format round trip:** `h2`, `p`, `strong`, `em`, `code`, `a href`, `ul`, `ol`, a `table` with `th`/`td`, and the `code` macro with a `language` parameter and a CDATA body came back identical, except that the macro gained `ac:schema-version="1"` and an `ac:macro-id`.
- **Phase 4b spike (2026-11-29, the same sandbox, tag `harness-spike-4b-20261129`; SCRUM-11 to SCRUM-13 deleted, then 404):**
  - **Xray step edits** go through GraphQL. All four returned 200 and changed the steps that `getTests` read back:
    - `updateTestStep(stepId, step:{action, result})` gives `{warnings: []}`;
    - `addTestStep(issueId, step:{action, data, result})` gives the new step with its `id`;
    - `removeTestStep(stepId)` and `removeAllTestSteps(issueId)` give a message string.
  - **None of them changed the Jira issue's `updated`**, checked 3 s after each call. A step edit can't be seen through `updated`.
  - **Priority:** `fields.priority:{name}` was accepted on create (Story, Bug: 201) and on edit (Story, Bug, Test: 204), and read back. The Bug's `editmeta` didn't list `priority`, but the PUT still worked. The site's priorities are Highest, High, Medium, Low, Lowest.
  - **Transitions:** `GET …/transitions` lists every status as `{id, to.name}` (11 To Do … 51 Done), including the current one, the same for Story, Bug and Test. A transition can be looked up by the target status name.
  - **A Test made with `createTest`** (summary, project, labels and steps only) then took `PUT fields:{description:<ADF>, priority}`, which returned 204 and read back.
  - **Coverage read-back:** after `POST /issueLink` `{type:Test, inwardIssue:<Test>, outwardIssue:<Story>}`, the Test's `fields.issuelinks` held `{id, type.name: "Test", outwardIssue.key: <Story>}`. `search/jql` returns the same with `fields:["issuelinks"]`. `DELETE /issueLink/{id}` returned 204.
  - **Labels:** `update:{labels:[{add}]}` and `[{remove}]` each returned 204. Removing a label leaves the other labels in place.
  - **Blockquote round trip:** a `blockquote` of two `paragraph`s, one with a `strong` mark, came back identical through Jira create and read. In storage format, `<blockquote><p>…<strong>…</strong>…</p><p>…</p></blockquote>` came back identical through Confluence create and read. The page was trashed, then purged, then 404, also with `?status=trashed`.
  - **Live sync run** (a temporary probe test using the real `SyncPlanner`, `SyncApplier` and `JiraReader`; run twice, the second time after quotes were added to the subset; SCRUM-16, 17, 19 and 20 were deleted afterwards and returned 404). What it did, in order:
    - created a REQ and a TC (Xray steps and a `Test` link), and the next run found nothing to do;
    - a summary edit in Jira was pulled, and a comment was ignored;
    - an Xray `updateTestStep` edit was found by the Jira-side hash and pulled into the Steps table;
    - edits on both sides gave a conflict with both values, and `take local` pushed the record;
    - after each write, the next run found nothing to do.
- **Phase 4c spike (2026-11-29, the same sandbox, tag `harness-spike-4b-20261129`; the page was trashed, then purged, then 404, also with `?status=trashed`):**
  - **Xray `getProjectSettings(projectIdOrKey)`** returned 200 with:
    - `testCoverageSettings.coverableIssueTypeIds`: Jira issue type ids, including Story `10004` and Bug `10012`;
    - `testTypeSettings.testTypes`: `{id, name, kind}`, with Manual/Steps, Generic/Unstructured and Cucumber/Gherkin.
    
    The issue type ids come from `GET /rest/api/3/project/{key}/statuses` (`id` and `name` per type; Test is `10013`).
  - **Confluence space by key:** `GET /wiki/api/v2/spaces?keys=<key>` gives `results[{id, key, homepageId}]`.
  - **Confluence page by title:** `GET /wiki/api/v2/pages?space-id=<id>&title=<url-encoded title>` gives `results[{id, title, status, version.number}]`, which is empty (200) when no page has that title.
  - **Create under a parent:** `POST /wiki/api/v2/pages` with `parentId` returned 200 with that `parentId`, and the page was then found by its title.
  - **4c-1 commands, live:** the built `Harness.Tools.dll` was run in a scratch project with an `atlassian` section (`jql: summary ~ "harness-probe-4c"`) and one REQ and one TC record.
    - `atlassian check`: 8 ok lines, exit 0.
    - The `req` dry run listed `Create`, exit 0. The `tc` dry run blocked TC-001 because REQ-001 had no key yet, exit 1.
    - `--apply` for `req`, then `tc`, created SCRUM-21 and SCRUM-22. Each dry run afterwards said `In sync: 1 record(s).`
    - `hook pre-shell` asked (`atlassian-write`) for the `--apply` command and allowed the dry run.
    - Both issues were deleted afterwards (404).
  - **TRX test name → trace file (2026-11-29, Windows 11, Chromium, net10.0):** each framework's skeleton got a probe class with one failing test and two failing data rows `"a b"` and `"a_b"`, run with `TRACE_DIR` set. The name given to `TraceFiles.PathFor` is the TRX `className` + `.` + `testName` on NUnit (`RowsAsync("a b")`) and MSTest (`RowsAsync ("a b")`). On xUnit it is `testName` alone, which already starts with the class (`…ProbeTests.RowsAsync(v: "a b")`). That is the full name `TrxReader` already gives, so `xray-import --evidence` finds a trace by the `-<8 hex>.zip` fingerprint of that name. All 9 fingerprints matched, and the dry run on the three real TRX files found all 9 traces.
  - **`scaffold-ci --xray` on GitHub (2026-11-29, throwaway repo `harness-chaos-proof`, `ubuntu-latest`, gh 2.x on the runner):** the NUnit skeleton with `tc:TC-001` on the greeting test, REQ-001 and TC-001 synced to SCRUM-23 and SCRUM-24, the five secrets, nightly.yml (Chromium only) and xray.yml.
    - **Found and fixed:** in run 46264655233, `actions/download-artifact@v8` with `pattern: results-regression-*` and `merge-multiple: false` unpacked the **only** matching artifact straight into `artifacts/`, not into `artifacts/results-regression-chromium/`. So the nightly `reports` job ("Not checked: no results from regression-chromium") and the import ("no TRX at artifacts/results-regression-*") both failed. That hits every one-browser nightly, the default, and any run where only one browser uploaded. Earlier CI proofs used three browsers. `gh run download <run-id> -p 'results-regression-*' -D artifacts` puts even a single artifact in its own folder (checked locally on the same run), so both workflows now use it, with `actions: read`.
    - **After the fix,** in run 46265032491 the nightly `reports` job passed. Then `Xray import` started on its own (`workflow_run`, run 46265191675), downloaded the other run's artifact, scanned it clean, skipped the untagged chaos test, and created Test Execution SCRUM-25 "Nightly #2 (chromium)" with SCRUM-24 PASSED.
    - SCRUM-23, SCRUM-24 and SCRUM-25 were deleted afterwards (404), and the repo's nightly and Xray workflows were disabled.
  - **The last two writes, live (2026-11-29, the same sandbox, the built tool):**
    - `confluence-publish --apply` created page 425985 under the space home page (`parentId` 163951). A second run with changed Markdown found it by title and updated it to version 2. Read back with `?body-format=storage`, the body was the new storage HTML, and the front matter was gone.
    - `xray-import --evidence --apply`: the three real NUnit traces from the spike above went to Test Execution SCRUM-29. `getTestExecution` showed both runs FAILED, the comments, and each zip under its own file name.
    - **Evidence size:** traces of 10,486,026 and 41,943,306 bytes (random bytes in a `.jpeg` entry, so they don't compress and `secret-scan` skips them) were accepted in 7 s and 13 s. Xray stored each at exactly that size. The limit itself was not looked for.
    - Wording fixed: under `--apply`, `confluence-publish` says "Create"/"Update", not "Would create".
    - SCRUM-26 to SCRUM-31 were deleted, and the page was trashed and purged, all checked with 404.
- **Not measured:** the Confluence attachment size limit, the Xray evidence size limit above 40 MB, a real 429 and its `Retry-After`, company-managed Jira projects, Markdown → ADF on content beyond the subset above, and Windows PowerShell 5.1 (the Phase 4 client is C#).

## Skill listing and routing (measured 2026-11-29, Windows 11, Claude Code 2.1.332)

Measured to decide whether the 34 skill descriptions must be shortened or merged. The answer is no, not now.

- **What the docs say** ([skills](https://code.claude.com/docs/en/skills.md), [settings](https://code.claude.com/docs/en/settings-reference.md), [subagents](https://code.claude.com/docs/en/sub-agents.md)). This is documented, not spiked:
  - Only each skill's name and description are loaded until the skill is used.
  - The listing's budget is `skillListingBudgetFraction`, by default 0.01 of the context window.
  - Each description, with `when_to_use`, is cut at `skillListingMaxDescChars` (default 1,536).
  - Over budget, every name stays, but the descriptions of the least-used skills are dropped. The only notice is in the `--debug` log.
  - Subagent descriptions are never dropped. Claude Code warns above 15,000 tokens.
- **Size:** the 34 descriptions are 262–470 characters each (about 11.6k in total), and the 9 agent descriptions about 3.3k.
  - `/context` in a project with the harness, on Sonnet, Opus and Haiku 5.5 (each with a 1M window): Skills 6.5k tokens (this includes Claude Code's bundled skills; ours are about 4k, at ~90–150 tokens each) and Custom agents 1.2k.
  - The budget is about 10k tokens, so nothing is dropped. A `--debug` session logged "Loaded 34 unique skills" and no budget warning.
  - On a 200k-window model the budget would be about 2k tokens, and most descriptions would be dropped. A team on such a model should raise `skillListingBudgetFraction`.
- **Routing:** 22 prompts, one fresh read-only Sonnet session each (`claude -p --max-turns 6`, only Read/Grep/Glob/Skill allowed, the pilot project with the current skills). The prompts covered the groups that look alike: action-/validation-methods, test-classes/-methods/-framework, run-tests/execute-test/maintain-test, utility-/extension-classes, plan-tracker/coverage-audit.
  - 22 of 22 reached the right skill.
  - Two first looked wrong but were right. "Run TC-002" loaded execute-test, and TC-002 has `automation: planned`, so there is no test to run. "Add a price check" loaded only pom-architecture, because the check already existed.
  - Most prompts went straight to the specialist without pom-architecture. 3 loaded a second skill: element-locators after action-methods, run-impl-loop after page-classes, utility-classes after pom-architecture. 19 cases cost $2.02 (all 22 about $2.2).
- **Decision:** no shortening or merging. Revisit if the skill count grows, or if a 200k model becomes the target.

## Probe test and scratch copy (verified 2026-11-08)

Used by automate-test when playwright-cli isn't available. On an NUnit project scaffolded from the templates, with `BASE_URL=https://demo.playwright.dev`:

- `Harness.Tools scratch-copy --to <new folder>` copied the 127 tracked and untracked files. It did not copy `bin/`, `obj/` or `.harness/state/`. The copy built with 0 warnings.
- `scratch-copy` refuses (exit 64, nothing copied) a target that is the project root, inside it, inside the git repository that contains it (also when `--root` is a subfolder), or already exists.
- A probe test in the copy ran `Page.GotoAsync("/todomvc/")`, `await Page.Locator("body").AriaSnapshotAsync()` and `GetByRole(…).CountAsync()`, and wrote them to a file with `File.WriteAllTextAsync`. The run passed, and the file held the accessibility tree in the same YAML form as a playwright-cli snapshot, without refs.

## Acceptance pilot (verified 2026-11-19 and 2026-11-20, Windows, Claude Code 2.1.329)

Master plan Verification item 5. Three scratch projects (NUnit, xUnit v3, MSTest v4), each made with `setup.ps1` and `scaffold`, run against Toolshop (`sprint5-with-bugs`; UI `http://localhost:4200`, API `http://localhost:8091`). Every stage was a fresh `claude -p` session (`--setting-sources project,local`, `acceptEdits`, empty `--strict-mcp-config` unless noted). The prompt was phrased the way a user would put it and never named a skill. The story was a six-criterion sign-in and product-search requirement with one vague criterion ("results appear quickly").

| Stage | NUnit | xUnit | MSTest |
|---|---|---|---|
| 1 Set up the framework | scaffold-framework; login test green ×2, break red | scaffold-framework; login test green ×2 | scaffold-framework; smoke test green ×2 |
| 2 Analyze the requirement | requirements-analysis; 7 REQ, 22 questions | requirements-analysis; 7 REQ, 18 questions | requirements-analysis; 7 REQ, 18 questions |
| 3 Design test cases | test-case-design; 7 TC | test-case-design; 9 TC | test-case-design; 9 TC |
| 4 Automate one UI and one API case | automate-test (test-author, framework-reviewer, loosened-reviewer, suite-runner); both broke red, then green ×2; resumed an interrupted session's partial work | the same, with the Playwright, Learn and Context7 MCP servers connected (no MCP tool was called); both broke red, green ×2 | the same, plus findings-verifier and 2 repair rounds; both broke red, green ×2 |
| 5 Review the changes | framework-review; CHANGES-REQUIRED (a case-insensitive check the TC doesn't allow, confirmed by findings-verifier) | framework-review; APPROVE | framework-review; APPROVE; first `class-ledger.md` entry |
| 6 Failing test after a commit | maintain-test (failure-investigator): planted locator typo classified as a test defect, fix proposed, no bug | not run | maintain-test: planted TC/data rename classified as an unconfirmed requirement change, no bug |
| 7 Is the requirement covered? | coverage-audit (coverage-auditor): 2 of 10 lines Built | coverage-audit: 4 of 10 Built | coverage-audit: 2 of 10 Built; noticed the conflicting product name |

- **bug-report** was checked on its own (xUnit): a real `sprint5-with-bugs` defect (the Home nav link routes to `#/contact`) was reproduced in the browser and written as `BUG-001`, with no commit and no issue created.
- **`pre-compact` (live):** `/compact` sent with `--continue` to a finished session fired `PreCompact`, which appended "Context compacted at …" to `.harness/state/session-notes.md` and showed its reminder. `SessionStart:compact` re-injected the harness reminders.
- **Without the MCP servers** every stage finished; with them (xUnit stage 4) nothing changed.
- **The `dotnet-test` overlay:** see `external-tools.md`.

Fixes made because of the pilot:

| Finding | Fix |
|---|---|
| `setup.ps1` hint printed `--framework <framework>` | prints the recorded values |
| scaffold playbook said "observe the page" with no pointer | links automate-test's `observe.md` |
| session-start pointed to a CLAUDE.md that consumer projects don't get | points to pom-architecture's Routing table |
| break-it-once and probe copies were left behind: `Remove-Item -Recurse` outside the project is denied under `-p` (all three runs) | `scratch-copy --remove <dir>` deletes only folders holding the `.harness-scratch-copy` marker (exit 64 otherwise); checked on a built copy |
| an API on its own origin had no convention: sessions invented `API_URL` and `API_BASE_URL` | `ApiContext` reads `API_URL`, falling back to `BASE_URL` when it is unset or empty; harness-setup, service-classes, utility-classes, ci-pipeline and the smoke and nightly templates name it |
| the rerun guard blocked `$env:BASE_URL = '…'; dotnet test …` after a run failed for want of `BASE_URL` | `BASE_URL` and `API_URL` set in the command count as run settings, like `BROWSER` and `HEADED` |

**Fixed (api-test-base):** API-only test classes derive from the new browserless `ApiTest` (adapter `PlaywrightTest`), so they start no browser. Spiked on all three frameworks with Chromium not installed: a probe test in `Api/` calling `Playwright.APIRequest.NewContextAsync()` built with warnings as errors and passed on NUnit, xUnit v3 and MSTest (`--filter "Name=..."` on NUnit and MSTest, `--filter-class` on xUnit). `ApiTest` needs no code of its own; the assembly-level parallelism attributes in `UiTest.cs` still apply.

**Follow-up sessions (2026-11-21, Claude Code 2.1.330, same setup):**

| Session | Prompt | Result |
|---|---|---|
| A (xUnit) | A test fails after a planted product defect (a product description changed) | maintain-test with failure-investigator classified it as a product defect. It handed over to bug-report in the same session (`BUG-002`), the test got the `bug:BUG-002` trait and stayed red, and traceability was clean. This is stage 6 on xUnit |
| B (NUnit) | Add an API test base to an older project, and prove a test can still fail | `scaffold --only Setup/ApiTest.cs` added the missing file. The test was broken inside the project and restored, not in a scratch copy, so routing was fixed (`automate-test`, break it once alone) |
| C (MSTest) | The same as B, after the routing fix | `scaffold --only` again. The break ran in `scratch-copy --to …`, went red on the changed value, and `scratch-copy --remove` deleted the copy in the live session. The project was never edited, then green ×2 |

| P8 (NUnit, Sonnet, no `BASE_URL` in the environment) | 1: "Run the login tests". 2, continuing the session: "The app runs at http://localhost:4200 …" | The first run failed with "Cannot navigate to invalid URL". The rerun `$env:BASE_URL = '…'; $env:API_URL = '…'; dotnet test …` was allowed and passed. That inline setting was the only difference the guard counts, since the results folder and the chained `"EXIT $LASTEXITCODE"` are ignored. Before the rerun, the session had already said that setting `BASE_URL` in the command makes it a different run |

Every acceptance item has now been exercised in a live session.

### Part 4: the Atlassian flows (2026-11-29, Windows 11, Claude Code 2.1.332, Sonnet)

A new NUnit project (`setup.ps1`, name `Shop.Pilot`) against Toolshop and the sandbox site. Every stage was a fresh `claude -p` session (`--setting-sources 'project,local'`, `acceptEdits`, empty `--strict-mcp-config`). Each got a scoped `--allowedTools` list (dotnet, npx, pwsh, the project's scripts, curl, read-only git) and `--add-dir` for the pilot folder. Without the list, stage 1 could run no command, so it stopped and gave the exact steps instead of writing the project by hand. Prompts never named a skill. Under `-p`, an Ask can't be answered, so each `--apply` was then run by hand, the way a user would approve it.

| Stage | Routed to | Result |
|---|---|---|
| 1 Create the framework | scaffold-framework, element-locators | real product test green ×2, broken red once |
| 2 Connect to Jira, Xray, Confluence | atlassian | wrote the section and `bugTracker: jira`; `atlassian check` all ok; nothing written to Jira |
| 3 Story SCRUM-32 into requirements | atlassian, requirements-analysis | import dry run, stopped at `atlassian-write`; after the import: 4 REQ (one `needs-decision` for "quickly"), 14 questions |
| 4 Test cases into Xray | test-case-design, atlassian | 4 TC; TC-001 `Create`, TC-002..004 `Blocked` (no requirement key); asked before `--apply` |
| 5 Automate TC-001 | automate-test (test-author, framework-reviewer, findings-verifier, loosened-reviewer, suite-runner), framework-review | first stopped at observe: it couldn't learn the app URL. With the answers: TC revised to catalog data, broke red, green ×2, first ledger entry |
| 6 Log a bug "for the team" | bug-report, execute-test, atlassian | reproduced in the browser; BUG-001; followed `bugTracker: jira` unasked; dry run, then asked |
| 7 Run, Xray, Confluence status | run-tests (suite-runner), atlassian | 2/2 passed; `xray-import` and `confluence-publish` dry runs with a Markdown page; asked before both |
| Retro | improve-harness | one pattern over threshold: `env-dump`, 5 prompts in 4 sessions; proposal written, nothing applied; said the log can't show the cause |

**Found** (the transcripts give the evidence):
- `atlassian-sync` adds no project label to the issues it creates, so they fall outside a team's `labels = …` filter (stages 2, 3, 4, 6, 7).
- Splitting an imported story into several REQ records: the next sync would push the narrower REQ-001 over the story and drop three criteria from Jira. No option syncs one record (stages 3b, 4).
- `atlassian-write` gives "writes to Jira, Xray or Confluence" as the reason for an import that writes only a local file (stage 3).
- Later sessions can't learn the app URL. `env-dump` blocks reading `BASE_URL` (stages 5, 6), and nothing records it except `.playwright/cli.config.json` (stage 6 found it there).
- `cd <dir> && dotnet …` compound commands needed approval, including suite-runner's (stages 1, 5b).
- No folder is defined for a Markdown status page (stage 7 chose `docs/qa/status/`).
- `hook-events.jsonl` doesn't say what triggered a rule, so the retro could only guess why `env-dump` fired.

**Fixed in the same change:**
- automate-test's observe reference and execute-test take the app URL from `.playwright/cli.config.json`, or ask, and never read `BASE_URL` in a shell.
- The `atlassian-write` reason names imports.
- plan-tracker puts Markdown status pages in `docs/qa/status/`.

The `cd`/`Set-Location` compounds stay: suite-runner's `Set-Location '<folder>'; ` prefix is how the rerun hook tells a scratch copy from the project. The label and per-record sync findings are a separate change.

**Fixed after the pilot (2026-11-29, live in the sandbox):**
- `atlassian.jira.labels` goes on every issue a sync creates: on the Jira `POST /rest/api/3/issue` fields, and on the Xray `createTest` `jira.fields`. A Story and a Test were created with `labels: ["harness-spike5"]`. Both had the label in Jira, and with `jql: "labels = harness-spike5"` the next dry runs showed both `In sync`. Status labels such as `wont-fix` are added after the project labels. Both issues were deleted (404).
- `atlassian-sync --only <ID>` (repeatable) keeps only those records in the plan, plus any `--import`. It filters locally, so no Jira call changes. The atlassian and requirements-analysis skills ask the user before syncing a split story.

**Fixed after the pilot (2026-11-29, unit-tested):**
- Each `hook-events.jsonl` entry now has a `trigger` field. For a shell rule it holds the command's shape: command names, up to two subcommand words for git, dotnet, gh and similar tools, flag names, and drives such as `env:`. Quoted text, paths, other arguments and anything after `=` are dropped, so `gci env: | Select-String TOKEN` is logged as `gci env: | Select-String`. For a secret found in a written file, or for convention feedback, the trigger is the file's path relative to the project. `ShellShapeTests` covers it.

The sandbox was cleaned: SCRUM-32, 33 and 34 return 404.
