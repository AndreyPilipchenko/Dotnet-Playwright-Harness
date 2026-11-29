---
name: chaos-testing
description: Use when asked about chaos or resilience testing in a Playwright C# framework built with this harness - adding the optional Chaos Toolkit layer, writing tests in the chaos category, running an experiment that stops a container, kills a Kubernetes pod or slows a dependency through Toxiproxy, the chaos CI workflow, or reading a chaos run's journal.
---

# Chaos testing (optional layer)

A chaos run checks that the application keeps doing what the `chaos` tests expect while part of a
test environment is broken on purpose. Chaos Toolkit runs it in four steps:
1. the tests on the healthy environment;
2. the fault;
3. the same tests under the fault;
4. the rollback, which always runs.

The layer is **optional**, and nothing in setup or scaffold adds it.

## 1. Offer it, then ask

**Ask before anything is installed or run.** Say what it costs:
- Python 3.12 or later, and a venv with Chaos Toolkit;
- a **shared test environment that will be broken** while a run lasts;
- a CI job that runs only by hand.

**Never point an experiment at production.** Ask which targets the environment has. Only these are verified:

| Target | Fault | Needs |
|---|---|---|
| `docker` | stops one container, starts it again | the Docker CLI reaching the environment's daemon |
| `kubernetes` | kills one pod by label, waits for the rollout | kubectl with the cluster as the current context |
| `toxiproxy` | adds 3 s of latency, or holds every connection | the application already reaching a dependency **through** a Toxiproxy proxy |

Cloud targets are in [recipes](references/recipes.md#cloud-not-verified) and are **not verified**.
Say so, and never present them as tested.

## 2. Add the layer

After a yes, with the user's targets:

```powershell
dotnet .harness/tools/bin/Harness.Tools.dll scaffold-chaos --targets docker,toxiproxy
python -m venv chaos/.venv
chaos/.venv/Scripts/python.exe -m pip install -r chaos/requirements.txt   # Linux and macOS: chaos/.venv/bin/python
```

It writes `chaos/requirements.txt` (pinned), `chaos/experiments/<target>-*.yaml`,
`chaos/controls/baseline_gate.py`, `chaos/.gitignore` and `.github/workflows/chaos.yml`. It never
overwrites. The workflow needs `scaffold-ci` first (ci-pipeline). Offer that only if it is missing.
Chaos Toolkit's own experiment-design skill is optional: `chaos skills install`, after asking.

The experiments hold nothing environment-specific. They read environment variables, listed in each
file's `description`: `CHAOS_CONTAINER`, `CHAOS_LABEL_SELECTOR`, `CHAOS_DEPLOYMENT`,
`CHAOS_PROXY`, `TOXIPROXY_HOST` and `TOXIPROXY_PORT`. Ask the user for the values, the same way as for
`BASE_URL`. A missing variable stops the run before anything happens.

## 3. Write the chaos tests

The tests in the `chaos` category state what must keep working under the fault: "the catalog still
lists products", "checkout shows a clear error, not a blank page". Every normal convention applies
(page classes, `Verify*`, test data). They must pass on a healthy environment, because that is the
first check. The nightly run is unfiltered, so it runs them too. Give a test
`[Category("chaos")]` (xUnit: `[Trait("Category", "chaos")]`). If the project has its own category
list in `.harness/project.json`, add `chaos` to it.

## 4. Run an experiment locally

Set `PYTHONUTF8=1` (Windows needs it, or logging the test output can crash and leave a broken
journal), and put `chaos/controls` on `PYTHONPATH`. Then:

1. `chaos/.venv/Scripts/python.exe -c "import baseline_gate"`: it must exit 0. Chaos Toolkit only
   *warns* about a missing control, and then a run whose tests failed before the fault reads as a pass.
2. `chaos validate chaos/experiments/<file>.yaml`.
3. `chaos run --dry=activities <file>` walks the experiment without running anything. (`--dry=probes`
   would still inject the fault.)
4. The real run, only after the user confirms the environment. `hook pre-shell` asks too:
   `chaos --log-file TestResults/chaos/chaostoolkit.log run --rollback-strategy always --journal-path TestResults/chaos/journal.json <file>`.
   Send its console output to `$null`, because the log and the journal hold everything.

## 5. Read the result

Read `TestResults/chaos/journal.json`, never the log, and only these fields:

| Exit | Journal | Meaning | Next |
|---|---|---|---|
| 0 | `deviated: false`, `status: completed` | the tests held under the fault | report it |
| 1 | `deviated: true` | the tests failed under the fault: a resilience finding | maintain-test classifies it; bug-report if the product is wrong |
| 1 | `status: failed`, `steady_states.before.steady_state_met: false` | the tests failed **before** the fault, so nothing was tested | fix the environment or the tests first (maintain-test) |

Also check that `rollbacks[0].status` is `succeeded`. If it isn't, tell the user right away that
the environment may still be broken, and name the target.

The TRX in `TestResults/chaos` is from the last check that ran. The journal keeps the exit code and
output of both checks (`steady_states.before|after.probes[0].output`). Traces of failed tests are
under `TRACE_DIR` as usual (reporting).

**Never weaken a chaos test, or widen a tolerance, to make a run pass.** A deviation is the finding.

## 6. CI

`chaos.yml` runs only through `workflow_dispatch`, one chosen experiment at a time. Its steps:
1. install Chaos Toolkit;
2. check the gate;
3. run the experiment with rollbacks always;
4. write the summary;
5. scan the results for secrets before upload;
6. give the run's exit code last.

The job must reach the environment, so a private one needs a self-hosted runner. The values are
repository variables. Running it (`gh workflow run chaos.yml`) needs the user's word.

## Boundaries

- Generating the other workflows → ci-pipeline
- A failing chaos test, under the fault or before it → maintain-test, then bug-report for product defects
- Categories, filters and the `dotnet test` command → test-framework
- Reading TRX, traces and summaries → reporting
