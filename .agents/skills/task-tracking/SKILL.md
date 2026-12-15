---
name: task-tracking
description: Delivery phases, tasks, task and bug specs and summaries, and bugs, all tracked as GitHub issues and milestones on the bizzehdee/dotOS repository - phases are milestones, tasks are issues labelled task, bugs are issues labelled bug, a spec is a comment posted on the issue before any work and a summary is a comment posted when the work ends - and where user feedback goes, feature requests into a phase and bugs into the bug list. USE FOR planning, adding, reordering, or dropping a delivery phase. USE FOR starting, finishing, or adding a task, or writing a task or bug spec or summary. USE FOR recording a bug the user reports or a feature request the user feeds back. USE FOR deciding whether a phase is done. DO NOT USE FOR describing what the project is for or which features it has - see project-planning. DO NOT USE FOR diagnosing a bug - see elimination-debugging. DO NOT USE FOR a session-only to-do list that nothing reads afterwards.
---

<!-- Generated from the agent-framework repository (standards version ff46f3c4,
     stacks: dotnet), then LOCALLY MODIFIED for this repository: task tracking uses
     GitHub issues and milestones on bizzehdee/dotOS instead of task.md, tasks/,
     specs/, summaries/ and tasks/bugs.md. Regenerating the framework overwrites
     this file; re-apply the change, or make it upstream. -->

# Task tracking

All delivery tracking lives on GitHub, in the repository **`bizzehdee/dotOS`**.
There are no task, spec, summary, or bug files in the repository.

| Thing | Lives in |
|---|---|
| Delivery phase | A **milestone** |
| Task | An **issue** labelled `task`, in its phase's milestone |
| Bug | An **issue** labelled `bug` |
| Spec | A **comment** on the issue, posted before any work, headed `## Spec` |
| Summary | A **comment** on the issue, posted when the work ends, headed `## Summary` |

Use the GitHub CLI and always name the repository: `gh ... --repo bizzehdee/dotOS`.

## Public by default

`bizzehdee/dotOS` is a **public** repository: every issue, comment, and milestone is
visible to anyone and is indexed.

- Never put a secret, credential, token, personal datum, private host name, or
  internal path into an issue, comment, or milestone, including in pasted logs,
  stack traces, or reproduction data ([[secure-engineering]]). Redact first.
- Creating, editing, or closing an issue or milestone publishes it. Do it only as
  this standard directs, for work the user asked for.

## Labels

| Label | Meaning |
|---|---|
| `task` | A planned unit of delivery work. |
| `bug` | Behaviour that contradicts the plan or the user's stated expectation of delivered work. |
| `in progress` | Work on the issue has started and hasn't ended. |
| `wontfix` | A bug the user decided not to fix. |
| `question` | An open question that blocks a phase or task decision. |

`bug`, `wontfix` and `question` are GitHub defaults. If `task` or `in progress` is
missing, create it before first use:
`gh label create task --repo bizzehdee/dotOS --description "Planned unit of delivery work"`.

## Delivery phases

Each phase is a milestone. The repository's milestone list, in delivery order, is
the single source of truth for which phases exist and their status. The plan's
Documents index links to the milestones page
(`https://github.com/bizzehdee/dotOS/milestones`) instead of a `task.md`
([[project-planning]]).

- **Title:** `<phase id>: <name>`. Phase ids follow the project plan; for DotKernel
  they are the plan's milestone ids (`M0`, `M0-RV`, `M1`, …, see `docs/PLAN.md` §6).
  Never rename a phase id or reuse one: links to it would break. A phase added
  later takes the next unused id.
- **Description**, in this order:

  ```markdown
  Status: planned
  Order: 3

  ## Goal
  One paragraph. Link the plan section that defines the phase; do not restate it.

  ## Done when
  - Measurable conditions that end the phase.

  ## Open questions
  - Every undecided item in the phase, who must decide it, and its `question` issue if one exists. Or "None."
  ```

  `Status` is `planned`, `in progress`, `done`, or `dropped`. `Order` is the
  phase's position in delivery order (GitHub sorts milestones by due date or title,
  not by plan order).
- A `done` or `dropped` milestone is closed; a `planned` or `in progress` one is
  open. Keep a dropped milestone and its issues; never delete one.
- Derive phases and tasks only from a plan that has passed its review for
  ambiguity, contradiction, and missing context ([[project-planning]]). Never
  create a phase, or a task from a plan change, before that review passes.
- Phases and their goals are the user's decision. Propose them; do not add,
  reorder, or drop one on your own initiative.
- `gh` has no milestone subcommand; use the API:

  ```sh
  gh api repos/bizzehdee/dotOS/milestones -f title="M5: Threads, all CPUs and the fair scheduler" -F description=@milestone.md
  gh api "repos/bizzehdee/dotOS/milestones?state=all&per_page=100"
  gh api -X PATCH repos/bizzehdee/dotOS/milestones/<number> -f state=closed -F description=@milestone.md
  ```

  Write descriptions and issue bodies to a scratch file and pass the file, never
  inline text in a shell command (quoting, and it keeps the text reviewable).

## Tasks

A task is an issue labelled `task`, in its phase's milestone.

- **The issue number is the task number.** Refer to a task as `#<n>`. GitHub never
  reuses issue numbers, so a number names one task in the whole project.
- **Title:** what the task delivers, as an outcome:
  `Schedule exports from the admin screen`.
- **Body:** one paragraph on what it delivers, a link to the plan section and
  features it serves, and its own Done when list. Each task is small enough to
  finish and commit alone ([[git-and-commits]]).
- Create the issue before starting the task. Show the user the tasks you drafted
  for a phase before creating them or working through them.
- Add `in progress` when work starts; remove it when the work ends.
- **Close a task as completed** only when it is done and its tests pass
  ([[testing-standards]]). Close a dropped task as **not planned**
  (`gh issue close <n> --repo bizzehdee/dotOS --reason "not planned"`) with a
  comment giving the reason. Never delete a task issue.
- Set the phase `in progress` when its first task starts, and `done` (and close
  the milestone) only when every task in it is closed and every Done when
  condition holds.
- Changing a phase's goal, Done when conditions, or task set is the user's
  decision; GitHub keeps the edit history, so no revision table is kept for
  phases or tasks.

## Specs

Before producing any work on a task or a bug, post its spec as a comment on the
issue, headed `## Spec`
(`gh issue comment <n> --repo bizzehdee/dotOS --body-file spec.md`).

Reading code and investigating come first; for a bug, so does its diagnosis,
including a temporary change made to test a named candidate
([[elimination-debugging]]). No other code, test, configuration, or file change
for the work comes before its spec.

Specs and summaries are documentation. They record the work; neither is an
approval step, and neither is a condition for closing a task or fixing a bug.

- You always write them for your own work. They are your duty, not a gate on
  anyone else's.
- A missing spec or summary never blocks work. When a human worked on a task or
  bug without one, carry on: post the spec before your own work on it, and the
  summary when it ends. Never require a human to write one.
- When the user tells you not to write a spec or a summary, do not write it, and
  carry on without it.
- **When GitHub can't be reached** (no network, `gh` not authenticated), tell the
  user, carry on with the work, and post the spec, summary, or issue as soon as
  GitHub is reachable again. Don't create tracking files in the repository as a
  substitute.

A spec comment holds, in this order:

| Section | Holds |
|---|---|
| `## Spec` | The heading, so specs are easy to find on the issue. |
| Source | A task: its milestone, and the plan sections and features it serves. A bug: its confirmed root cause and the evidence that confirmed it. |
| Scope | Two lists: in scope, and explicitly out of scope. |
| Units of work | Numbered. Each names what changes, the files or modules it touches, the tests that prove it, and its own Done when. Each is small enough to commit alone ([[git-and-commits]]). For a bug, the first unit is the regression test that fails for the reported reason ([[testing-standards]]). |
| Done when | Measurable conditions that end the work. |

- A spec is fully scoped and refined: a reader could carry out every unit without
  asking. No unit says "etc.", "as needed", "and so on", or "TBD".
- A spec holds no open question. Ask the user about anything undecided before
  writing the spec, and record the answer in the plan document that owns it
  ([[project-planning]]).
- A spec covers its task or bug and nothing more. Work beyond it becomes a new
  task, proposed to the user, or a new bug.
- **Never edit a spec comment** once its first unit of work has begun (GitHub shows
  edits, and an edited spec no longer records what was planned). Where the work
  differs from it, record the deviation in the summary.
- Never delete a spec comment, including on a dropped task or a `wontfix` bug.

## Summaries

When work on a task or a bug ends, post its summary as a comment on the issue,
headed `## Summary`, then close the issue.

Work ends when a task is completed or a bug fixed, or when a task is dropped or a
bug set to `wontfix` after work began. Work that never began gets no summary.

A summary comment holds, in this order:

| Section | Holds |
|---|---|
| `## Summary` | The heading. |
| Spec | A link to the spec comment. |
| Work carried out | One entry per unit of work in the spec, by its number: what was done, the files changed, the tests added, and the commits (by hash). |
| Deviations from the spec | Every deviation, or `None.`, or `No spec.` when the work had none. |
| Verification | The tests and checks run, and their observed results ([[testing-standards]]). |
| Follow-up | Every task or bug raised by the work, by its `#<n>`, or `None.` |

- A deviation is any difference between the spec and the work done: a unit,
  scope item, or Done when condition added, dropped, or done differently. Name
  each one explicitly: what the spec said, what was done instead, and why.
- Never leave a deviation out, and never describe one as if the spec had said it.
  `None.` is a claim that the work matched the spec exactly.
- Report results as observed. An unverified result is labelled unverified.
- Post a summary once. Never edit it afterwards: a later change to the work is a
  new task or bug, with its own spec and summary.

## Linking commits

- Reference the issue in every commit for it: `Refs #<n>` in the commit body
  ([[git-and-commits]]).
- The commit or pull request that completes the work may use `Fixes #<n>`, which
  closes the issue when it reaches `main`. Use it only when the tests pass and the
  summary is posted, because closing is the claim that the work is done.

## Feature requests and bugs

Classify each change the user feeds back before recording it. A bug is behaviour
that contradicts the plan or the user's stated expectation of delivered work. A
feature request asks for behaviour the plan does not describe. When the user's
description fits both, ask which it is.

- A feature request becomes a `task` issue in the current phase's milestone, or
  the milestone the user names. The current phase is the first milestone in
  delivery order whose status is neither `done` nor `dropped`. When every phase
  is `done` or `dropped`, propose a new phase. Agree the feature entry in the plan
  first ([[project-planning]]).
- Every bug is an issue labelled `bug`, never a `task`. A defect in a task not yet
  closed is part of that task: comment on the task instead of opening a bug.
- Record a bug before starting to fix it. Diagnose it by elimination
  ([[elimination-debugging]]), post its spec (see Specs), then fix it with a
  regression test ([[testing-standards]]).

## Bugs

A bug is an issue labelled `bug`. Its number is the bug number; refer to it as
`#<n>`. GitHub records the reported date and every status change.

```markdown
**Observed:** The export returns a 500 error.
**Expected:** An export containing only the header row.
**Reproduce:** Schedule an export of a report filtered to no rows.
```

- **Title:** the misbehaviour, specific enough to find later:
  `Export fails for a report with no rows`.
- **Body:** Observed, Expected, and Reproduce, as above. Add the milestone of the
  phase that will fix it once that's decided.
- **Status:** open → `in progress` label while being fixed → closed as completed
  when fixed, or closed as not planned with the `wontfix` label when the user
  decides not to fix it, with a comment giving the reason. Close as fixed only
  when the regression test fails without the fix and passes with it. `wontfix` is
  the user's decision.
- Never delete a bug issue, fixed or not. Deleting one loses the record that it
  happened.

## Checklist

- [ ] Every phase and task derives from a plan that passed its review.
- [ ] Every phase is a milestone titled `<phase id>: <name>`, with `Status` and `Order` lines that match reality, and closed if `done` or `dropped`.
- [ ] Every task worked on is an issue labelled `task`, in its phase's milestone.
- [ ] Every started task and every bug fix had its `## Spec` comment before any other work on it.
- [ ] Every spec is fully scoped, holds no open question, and was not edited after work began.
- [ ] Every ended task or bug has its `## Summary` comment, naming every deviation from the spec or stating `None.`
- [ ] Every task closed as completed is done and its tests pass.
- [ ] Every feature request is a `task` issue in the current phase or the phase the user named.
- [ ] Every bug the user reported is an issue labelled `bug`, and no bug is a `task` issue.
- [ ] Every bug closed as fixed has a regression test that fails without the fix.
- [ ] Every commit for an issue references it (`Refs #<n>` or `Fixes #<n>`).
- [ ] Nothing posted to GitHub contains a secret, credential, or personal datum.
