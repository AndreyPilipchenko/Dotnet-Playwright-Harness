---
name: atlassian
description: Use when connecting a Playwright C# framework built with this harness to Jira, Xray or Confluence - setting up the Atlassian variables and the atlassian section of project.json, atlassian check, syncing REQ, BUG or TC records with Jira stories, bugs and Xray tests, settling a sync conflict, importing a Jira issue as a record, importing test results into Xray, or publishing a test plan or report to Confluence.
---

# Atlassian: Jira, Xray and Confluence

The QA records under `docs/qa/` stay the source the other skills read. These four commands
link them with Jira Cloud, Xray Cloud and Confluence Cloud:

| Command | What it does | Writes |
|---|---|---|
| `atlassian check` | checks the variables, the settings and what has to be set up by hand in Jira, Xray and Confluence | never |
| `atlassian-sync --kind req\|bug\|tc` | two-way sync: REQ ↔ Story, BUG ↔ Bug, TC ↔ Xray Test | only with `--apply` |
| `xray-import --results <trx>` | a TRX run → an Xray Test Execution | only with `--apply` |
| `confluence-publish --source <file.md> --title <t>` | a Markdown file → the page with that title | only with `--apply` |

Every command is `dotnet .harness/tools/bin/Harness.Tools.dll <command> …`. **Run it without `--apply`
first, show the user what it would do, and add `--apply` only after they say yes.** `hook pre-shell`
asks before every `--apply` run (rule `atlassian-write`), because other people see what it writes.

## 1. Set up

1. **Variables.** Ask the user to set them and never ask for, read or print a value:
   `ATLASSIAN_SITE` (`https://<site>.atlassian.net`), `ATLASSIAN_EMAIL`, `ATLASSIAN_API_TOKEN`,
   and for Xray `XRAY_CLIENT_ID` and `XRAY_CLIENT_SECRET` (an Xray API key).
2. **Settings.** Add an `atlassian` section to `.harness/project.json`. Ask for each value:

   ```json
   "atlassian": {
     "jira": { "project": "SCRUM", "issueTypes": { "req": "Story", "bug": "Bug", "tc": "Test" }, "jql": "labels = qa", "labels": ["qa"] },
     "status": {
       "req": { "accepted": "Done", "proposed": "To Do", "needs-decision": "In Review" },
       "bug": { "open": "To Do", "fixed": "Done", "wont-fix": { "status": "Done", "label": "wont-fix" } }
     },
     "priority": { "high": "High", "medium": "Medium", "low": "Low" },
     "severity": { "critical": "Highest", "high": "High", "medium": "Medium", "low": "Low" },
     "confluence": { "space": "SCRUM", "parentPage": "QA" }
   }
   ```

   Every record value needs a Jira value. An entry `{status, label}` is for a workflow with no
   status of its own, such as `wont-fix`. `jql` is optional and limits which issues are listed as
   "In Jira only". `labels` is optional and goes on every issue a sync creates. When `jql` filters
   on a label, put that label in `labels` too, or the new issues fall outside the filter.
3. **`atlassian check`**: each line is `ok` or `FAIL`. Exit 0 means ready, 1 means a check failed,
   2 means nothing could be checked. A FAIL line names the setting or the hand-made step: a missing
   issue type or status (Jira project settings), a type Xray can't cover (Xray settings, Test
   Coverage), or a missing space or parent page.

## 2. Sync records

Sync `req` before `tc`, because a TC's Xray coverage needs its requirements' keys.

1. `atlassian-sync --kind req` prints the plan in groups:
   - Create, Push, Pull and Import;
   - Conflict, with the differences under it;
   - In Jira only;
   - Deleted (in Jira);
   - Blocked, with the reason;
   - and the number in sync.
2. Show it to the user. Then `--apply`. The first error stops the run, and a rerun goes on from there.
   A push that failed half-way shows as a conflict next time. Tell the user that is the likely cause and offer `--take <ID>=local`, as the error says.
3. **Conflict** (both sides changed): never pick a side yourself. Show the differences and ask.
   Then `--take <ID>=local` or `--take <ID>=jira`.
4. **In Jira only**: add `--import <KEY>` only for the issues the user names. A new record gets
   the next id.
5. **Only some records**: `--only <ID>` (repeatable) keeps just those records in the plan, plus any
   `--import`. Use it when the user wants one change in Jira and the plan has others.
6. **Deleted in Jira**: the record is kept. Ask whether to delete it, or to remove its `jira:`
   line so the issue is created again.

The tool writes `jira:`, `synced-hash:` and `jira-hash:`. Never edit them by hand.
A TC's `## Steps` table is the Xray manual steps, and its `requirements:` are the coverage links.
**A split story:** when an imported record becomes several REQ records, the next sync would push
the narrower first record over the whole story. Before any `--apply`, ask the user how Jira should
look: one story per record (push and create), or the story left as it is (`--only` the new records,
or no req sync).
**Never synced:** deletions, comments, attachments, and fields outside the records.

## 3. Import results into Xray

```powershell
dotnet .harness/tools/bin/Harness.Tools.dll xray-import --results TestResults/<label> --summary "<text>"
```

- A test reaches Xray through its `tc:` category and that TC's `jira:` key. The dry run lists every
  test it skips: no `tc:`, an unknown TC, or a TC with no key (sync `tc` first). Never guess a key.
- When several tests cover one TC, the worst result wins (FAILED, then TO DO, then PASSED).
- `--execution <KEY>` adds to an existing Test Execution instead of making a new one.
- `--evidence <trace folder>` attaches failed tests' traces. It runs `secret-scan` on the folder
  first and stops if anything is found. Ask before attaching, since a trace shows the pages.
- A secret in a failure message stops the run. Fix the test's message; never strip the check.

## 4. Publish to Confluence

`confluence-publish --source docs/qa/test-plans/<plan>.md --title "<title>"` updates the page with that
exact title in the configured space, or creates it under the parent page. A front-matter block is left
out. The title is the page's identity, so renaming it creates a new page. Only Markdown files are
published. The tracker and the dashboard are HTML, so share their CI artifact instead.

## 5. CI

`scaffold-ci --xray` adds `xray.yml`. It imports each nightly run, one Test Execution per browser
(ci-pipeline).

## Boundaries

- Writing REQ, TC and BUG records → requirements-analysis, test-case-design, bug-report
- Which bug tracker a project uses (`bugTracker`) → bug-report
- TRX, traces and `secret-scan` → reporting
- The workflows and repository secrets → ci-pipeline
- Setting variables on a machine → harness-setup
