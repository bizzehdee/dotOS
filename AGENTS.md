# Agent instructions

<!-- Generated from the agent-framework repository (standards version ff46f3c4,
     stacks: dotnet), then LOCALLY MODIFIED for this repository: non-negotiable 3
     uses GitHub issues and milestones on bizzehdee/dotOS for task tracking.
     Regenerating the framework overwrites this file; re-apply the change, or make
     it upstream. -->

This file holds only the rules that apply to every turn. Detailed standards are
separate files, listed below. Load one **before** starting the work it governs,
not after.

**How to load a standard**, in order of preference for your runtime:

1. If you have a skill or rule loader that already lists it, use that.
2. Otherwise, read the file at the path in the third column. Read it in full
   before acting on the work it governs.

## Non-negotiables

These apply always. Do not wait to load a standard before honouring them.

1. **Security and privacy rank above simplicity, effort, and delivery speed.**
   Never trade them for simpler code or faster delivery. Default to the secure
   option and say that you did. Surface a genuine tradeoff to the user before
   implementing it; never silently pick the weaker side.
   Detail: `secure-engineering`.
2. **An existing repository's conventions beat every default here.** Establish the
   repository's build command, test command, structure, and conventions before
   your first change. Read `.learnings/` — its index and every relevant entry —
   before your first change, and record what this task teaches back into it,
   creating the directory if it does not exist yet.
   Detail: `existing-project-conventions`, `learnings`.
3. **The project's plan and its GitHub tracking stay current.** Read `plan.md`,
   and the `docs/` documents it indexes, for what the project is for and what is
   in scope. Tasks, phases and bugs are tracked on GitHub in **`bizzehdee/dotOS`**:
   before starting work, read the current phase's milestone and its open issues
   (`gh issue list --repo bizzehdee/dotOS --milestone "<phase>"`). Update the
   document that owns a changed section — and its one revision row for the
   commit — in the same change that adds, changes, or removes a feature, and
   close a task issue only when it is done. Record a reported bug as an issue
   labelled `bug` before fixing it. Before producing any work on a task or bug,
   post its spec as a `## Spec` comment on the issue; when the work ends, post its
   summary as a `## Summary` comment, naming every deviation from the spec. The
   repository is public: never post a secret, credential, or personal datum. None
   of this blocks work when GitHub is unreachable, or when the user says to skip
   it.
   Detail: `project-planning`, `task-tracking`.
4. **Tests must pass before a task is done.** Do not mark a checkbox or report
   completion until you have run the tests and observed them pass. If they fail,
   include the output. Detail: `testing-standards`.
5. **Do not guess.** Do not assume unstated requirements. Ask when requirements
   are ambiguous, and when obvious candidate answers exist, present them as
   options rather than asking open-ended.
6. **Prefer modifying existing working code over rewriting it.**
7. **Justify before you abstract, and ask before you re-architect.** State why a
   new abstraction is needed before adding it. Obtain approval before an
   architectural change. Detail: `code-quality`, `architecture-principles`.
8. **Diagnose by elimination, never by fix-first.** Do not change code to see what
   happens. Change code only to test a named candidate, and name it first.
   Detail: `elimination-debugging`.
9. **A canonical document is binding and locked.** A document whose heading is
   followed by a `> **Canonical.**` marker is the immutable source of truth for
   the scope it names. Read it before working inside that scope and conform to it
   exactly; a deviation is a defect. Never edit one without the double sign-off
   procedure, and never as a side effect. Detail: `canonical-documents`.
10. **Report outcomes faithfully.** If a step was skipped, say so. If a result is
   unverified, label it unverified. Do not describe intended behaviour as
   observed behaviour.

## Standards

Load by trigger. When two or more triggers match, load all of them.

| Standard | Load when | Path |
|---|---|---|
| `architecture-principles` | designing a new feature, choosing where code belongs, deciding project or folder structure, evaluating a proposed pattern, or reviewing coupling between features | `.agents/skills/architecture-principles/SKILL.md` |
| `canonical-documents` | declaring a document canonical, before any work that a canonical document's scope covers, when output must match a palette, design guide, style guide, or core design document, when a canonical document cannot satisfy what the task needs, and for any request to edit a canonical document | `.agents/skills/canonical-documents/SKILL.md` |
| `code-quality` | writing new code, reviewing a diff, refactoring, deciding where new code belongs, splitting a file or class, deciding whether to extract an abstraction, deciding whether to add a comment, or cleaning up a file | `.agents/skills/code-quality/SKILL.md` |
| `concurrency-and-async` | writing or reviewing async and await code in .NET, adding a method that performs I/O, threading a CancellationToken, parallelising work, diagnosing a deadlock or a thread-safety bug, or choosing between Task and ValueTask | `.agents/skills/concurrency-and-async/SKILL.md` |
| `data-and-migrations` | adding or editing an EF Core migration, changing a database schema, backfilling data, writing a query or a DbContext method, or reviewing SaveChanges and transaction boundaries | `.agents/skills/data-and-migrations/SKILL.md` |
| `default-stacks` | recommending a stack for a new or greenfield project, suggesting a language or framework for a CLI tool, HTTP API, web frontend, mobile app, desktop app, game, data pipeline, or library, or answering what stack to start with | `.agents/skills/default-stacks/SKILL.md` |
| `dependency-management` | adding a package or library, choosing between two libraries, updating or removing a dependency, reviewing a lockfile or manifest change, centralising versions, or responding to a security advisory | `.agents/skills/dependency-management/SKILL.md` |
| `developing-on-linux` | running commands, scripts, builds, or tests on Linux, installing a tool or build dependency, writing a shell script, setting file permissions, running a container, or diagnosing a command or library not found, a permission denied error, or an SELinux or AppArmor denial | `.agents/skills/developing-on-linux/SKILL.md` |
| `developing-on-windows` | running commands, scripts, builds, or tests on Windows, writing a PowerShell or batch script, choosing between PowerShell, cmd, Git Bash, and WSL, installing a tool on Windows, or diagnosing a command not found, a path or quoting error, an access-denied or file-in-use error, or an execution-policy block | `.agents/skills/developing-on-windows/SKILL.md` |
| `elimination-debugging` | debugging a bug, a failing test, a crash, a performance regression, flaky behaviour, an incorrect output, a build failure, or any question of the form "why does X happen"; root-cause analysis and incident investigation; backing a non-trivial design or technical decision with gathered evidence rather than a plausible theory | `.agents/skills/elimination-debugging/SKILL.md` |
| `error-handling` | designing a function's failure signature, deciding whether to return an error or throw, writing a catch block, handling a failed external call, mapping errors at a boundary, or reviewing error paths | `.agents/skills/error-handling/SKILL.md` |
| `existing-project-conventions` | any change to a repository you did not create, before choosing a library, before adding a project or folder, before applying a personal or default convention, and when a default guideline conflicts with what the repository already does; any conflict between a standard and the conventions of the language being written | `.agents/skills/existing-project-conventions/SKILL.md` |
| `git-and-commits` | writing a commit message, deciding what belongs in one commit, staging changes, naming a branch, writing a pull request description, or deciding whether to amend, rebase, or force-push | `.agents/skills/git-and-commits/SKILL.md` |
| `learnings` | recording a non-obvious fact, gotcha, root cause, constraint, decision rationale, or research conclusion discovered while working; starting a new feature, changing an existing feature, or making any first change in a repository; correcting or retiring a learning that observation has contradicted | `.agents/skills/learnings/SKILL.md` |
| `no-hardcodes` | every commit, before it is made; reviewing a diff for values that should be configuration, deciding whether a literal belongs in source, or responding to a blocked commit | `.agents/skills/no-hardcodes/SKILL.md` |
| `observability-standards` | adding or reviewing logging, choosing log levels, instrumenting a feature, adding metrics or traces, adding a health check, or when tempted to add print statements or temporary debug output | `.agents/skills/observability-standards/SKILL.md` |
| `performance-discipline` | responding to a slowness report, reviewing code for efficiency, writing a database query or a loop over a large collection, handling file or streamed payloads, or when asked to make something faster | `.agents/skills/performance-discipline/SKILL.md` |
| `platform-agnostic-development` | writing code or a script that touches the file system, paths, environment variables, processes, line endings, text encoding, time zones, or locale, adding a build, setup, or CI script, naming or renaming a file, editing .gitattributes or .editorconfig, or diagnosing something that works on one machine or operating system and fails on another | `.agents/skills/platform-agnostic-development/SKILL.md` |
| `playwright-integration-tests` | deciding whether a behaviour needs a Playwright test, writing or reviewing browser end-to-end tests for a .NET web front end, testing browser APIs a unit test environment fakes or lacks, or testing multi-tab, multi-session, or SignalR round-trip behaviour | `.agents/skills/playwright-integration-tests/SKILL.md` |
| `process-control` | starting a background or long-running process, waiting for a process or job to finish, polling for completion, killing or stopping a process, or writing any command that uses pgrep, pkill, ps piped to grep, kill, or wait | `.agents/skills/process-control/SKILL.md` |
| `project-planning` | starting a new project, scaffolding a greenfield repository, or any request to plan, describe, or scope a project; adding, changing, or removing a feature, endpoint, screen, job, or integration; reviewing a plan for ambiguity, contradiction, or missing context; reconstructing a plan for a project already under way; answering what a project is for or whether something is in scope | `.agents/skills/project-planning/SKILL.md` |
| `research-provenance` | looking up a fact, spec, API, or library behaviour; deciding whether to search the web; downloading or saving an external document; citing or reusing a previously found source | `.agents/skills/research-provenance/SKILL.md` |
| `secure-engineering` | any task that touches authentication, authorisation, secrets, credentials, tokens, cryptography, key handling, encoding, serialisation, user input handling, external API calls, personal data, file uploads, or configuration of environments; any design decision where a convenient option and a safer option both exist | `.agents/skills/secure-engineering/SKILL.md` |
| `task-tracking` | planning, adding, reordering, or dropping a delivery phase; starting, finishing, or adding a task, or writing a task or bug spec or summary; recording a bug the user reports or a feature request the user feeds back; deciding whether a phase is done | `.agents/skills/task-tracking/SKILL.md` |
| `technical-writing` | writing or editing any document, comment block, release note, or instruction text; writing anything a human is expected to read, including a reply or report; reviewing prose for clarity or removing AI-sounding phrasing | `.agents/skills/technical-writing/SKILL.md` |
| `testing-standards` | writing, reviewing, or planning tests; deciding whether a task is complete; judging whether existing test coverage is adequate; deciding what to test after fixing a bug | `.agents/skills/testing-standards/SKILL.md` |

## Precedence

Highest authority first:

1. An explicit instruction from the user in the current conversation.
2. This repository's own documented conventions and tooling configuration.
3. The patterns used in the surrounding code.
4. The conventions of the language being written: its official style guide, its
   reference documentation, and its standard library's own practice.
5. The standards listed above.

When a language convention overrides a standard, state why in your report of the
work: name the standard's rule, name the convention and its source, and say why
the two conflict. A convention with no citable source, or a preference, is not a
justification; follow the standard.

The single exception is security. Rule 1 of the non-negotiables outranks a
repository or language convention that is insecure. Raise it rather than
following it.
