# Zanzibar authorisation PoC

- If notes or plans misstate a fact about the app (a path, a version or a command), trust the app and point out the
  mismatch in your reply. The exception is a plan marked "in progress": that's where the app is going, so follow the
  plan. When you finish a plan, change its status to done.
- Where the app breaks the PRD or a rule in this file, report the app as the defect, unless `DECISIONS.md` records the
  deviation.
- Leave notes, TODOs and plans you weren't asked about alone. If you notice one that looks relevant, list it at the end of
  your reply instead of acting on it.

A .NET 10 modular monolith with SpiceDB, a stub OIDC issuer and a React client. `PRD.md` is the specification,
`DECISIONS.md` records every choice and deviation (the numbered D-items), and `LESSONS.md` is the retrospective. Read those files for
detail; this file holds the rules that must hold in every session. **Beads (`bd ready`) decides what to build
next**; `NEXT-STEPS.md` is background only. A SessionStart hook prints git state, open deviations,
whether `verify.sh` has passed on the current tree, and any leftover processes or ports.

## Plans and task tracking (agreed 2027-01-01; where the Beads section below differs, this wins)

- **Beads (`bd`) is the only source for what comes next** (Andrew): what is open, its priority, what blocks it, who has claimed
  it, and its status. Do not take order or status from `NEXT-STEPS.md`. It stays as background: issues cite it for evidence and
  design detail, and it is no longer kept up to date.
- **Labels hold the agreement.** `decided`: build it. `proposed` or `open`: it still needs Andrew's agreement first, even when
  `bd ready` lists it, because that only means nothing blocks it. Change the label when Andrew agrees.
- File an issue before starting new work, and for anything found on the way. Do not use TodoWrite, TaskCreate or Markdown TODO
  lists. An OpenSpec change still holds the design and `tasks.md` for one piece of work; do not copy its lines into `bd`.

## Decision rights (scoped override of the global CLAUDE.md)

Andrew has delegated **design** authority for this codebase. Where the PRD is silent or ambiguous, decide, record the
choice in `DECISIONS.md` with one line of reasoning, and continue. Do not stop at a phase boundary just to ask permission
to continue a task you were given.

Still stop and ask (with `AskUserQuestion` and a recommendation) for:
- the PRD contradicting itself or the real engine (PRD rule 2), or any change to the access matrix (rule 4);
- facts you have not verified: an API, a version or a behaviour. Look it up or run it first; if you can't, ask;
- outward-facing or irreversible actions: push, publishing, deleting data, adding a dependency with advisories.

## Words for status

- **Accepted:** the PRD's exit criterion passed as written inside `./verify.sh`.
- **Complete except Dn:** built and green, but a criterion is unmet or unverified. Phases 5 and 6 were in this state
  until CI proved Compose from a clean checkout (D3, D6, D7; 2027-01-01). Never call the project or a phase "complete" while a D-item it touches is open.
- Every report states what was **not** verified next to what was.

## Claims

- Cite `file:line` for claims about this code, and a URL or doc for claims about SpiceDB, .NET or packages. Label
  anything else "from memory, not checked".
- Before presenting a design proposal, check each claim against the code and docs. Spike anything load-bearing.
- Assert what the engine was observed to do, never what you assume (it answers a bad key with `PermissionDenied`).
- Where to look things up: .NET, ASP.NET Core and EF Core docs and breaking changes through the Microsoft Learn MCP
  tools; package versions at `https://api.nuget.org/v3-flatcontainer/<id-lowercase>/index.json`, and a package's
  dependencies and target frameworks in `.../<id>/<version>/<id>.nuspec`; third-party changes in the project's
  `CHANGELOG.md` on GitHub (raw.githubusercontent.com).

## Commands (copied from verify.sh; paths are case-sensitive: `src/Poc.Api`, not `Poc.API`)

- Full gate: `./verify.sh` (the only definition of passing). It takes minutes, so run it with `run_in_background`
  and wait for the notification. Never use `sleep` to wait.
- Build: `dotnet build Poc.sln -c Release --nologo -v quiet`. Format: `dotnet format Poc.sln`.
- Schema: edit `authz/core/core.zed` or `authz/teams/<team>/<team>.zed`, then `zed schema compile authz/root.zed --out
  authz/schema.zed`, and commit both. `authz/schema.zed` is generated; `verify.sh` fails when it is out of date.
- Constants: `src/Poc.Application/Authorization/Schema/*.g.cs` are generated from `authz/schema.zed`, and `verify.sh` fails when they are out of
  date. After a schema change and a build: `dotnet src/Poc.Api/bin/Release/net10.0/Poc.Api.dll schema-constants --schema authz/schema.zed
  --team commerce --namespace Poc.Application.Authorization.Schema --out src/Poc.Application/Authorization/Schema/Commerce.g.cs`, and the same
  with `--shared` and `Shared.g.cs`. Shipping has its own two: `--namespace Poc.Shipping.Schema`, with `--team shipping` or `--shared`, into
  `src/Poc.Shipping/Schema/`. To remove a name that code uses, generate first and then fix the code.
- One test class: `dotnet test tests/Poc.IntegrationTests -c Release --filter 'FullyQualifiedName~X'`. Use
  `--no-build` only chained after a successful `dotnet build ... &&` (the hook enforces this). Never pipe the build
  into `grep` before the `&&`: the `&&` then tests grep's exit, and `grep " error "` succeeds when the build fails.
  Send the build to a log instead:
  `dotnet build Poc.sln -c Release --nologo -v quiet > "$S/build.log" 2>&1 && dotnet test ... --no-build; grep -E " error " "$S/build.log"`.
- After an intentional API change: `POC_UPDATE_OPENAPI=1 dotnet test tests/Poc.IntegrationTests -c Release --filter
  'FullyQualifiedName~OpenApiContractTests'`, then `npm run gen:api` in `web/`, and commit both files.
- SDK: no `global.json`, so the newest installed SDK builds the project. A newer SDK brings newer analyzers, which have
  broken the build on an unchanged target before (SDK 10 with net9, CA1873). The SessionStart hook warns when the SDK
  is newer than the target.
- Web (in `web/`): `npm run typecheck`, `npm run lint`, `npm test`, `npm run gen:api`, `npx playwright test`. Against a
  running Compose stack: `npm run e2e:compose`, which resets its data.
- Ports: API 5080, platform service 5070, shipping 5081, issuer 5090, Vite 5173, SpiceDB 50051; verify uses 50061/9091 and e2e uses 9092.

## Hard rules (each cost real time; LESSONS.md section 5)

- Edit source with Edit/Write only. No `sed -i`, `perl -pi` or heredoc writes into `src/`, `tests/`, `web/src`,
  `web/e2e` or `authz/`. Confirm an edit applied before reading a test result.
  Exception (agreed 2026-11-17): a purely mechanical rename across many files may use a throwaway script that applies
  each pattern only if it matches an expected count taken from an independent `grep -o`, and writes nothing otherwise.
  Review the full diff, then search for what the patterns missed (a wildcard `type:*` was missed the first time).
- Never `pkill -f`/`pgrep -f` with an unanchored pattern; it matches your own shell. Kill by PID. The processes are named
  `Poc.Api`, `Poc.AuthzService`, `Poc.Shipping` and `Poc.DevIssuer`, not `dotnet`.
- `rm -rf` only on `"${VAR:?}"` or a literal project path.
- Filter long output to failures. Silence the stdout of helper processes (SpiceDB's request log buries the real error).
  For repeated or load runs, save each run's full output to a file and grep the files: a filtered pipe loses the message.
- Never `dotnet build` while a background test run is using `bin/`.
- Anchor validation regexes with `\z`, not `$` (in .NET, `$` also matches before a trailing newline).
- Fix analyzer errors at the cause; never suppress. These recurred: CA1861 (constant array argument: use a
  `static readonly` field), CA1716 (a name that is a keyword: `error`, `Public`), CA1710/CA1711 (`Collection` suffix
  rules), CA1822 (make it `static`), CA1826 (index, not `First()`), CA1847 (`Contains(char)`), CA1707 (underscores are
  allowed in `tests/` only), CA1873 (costly argument to a log call: give the `[LoggerMessage]` method the object, such
  as a `ResourceRef` rather than `ref.ToString()`, and let the generated code format it. An `IsEnabled` guard around the
  call does not satisfy it).

## Tests

- A test that has never failed is unproven. Mutation-check new behaviour: break it, watch the test fail, restore.
  Mutations must compile: CS0162 rejects `return;` before code, so use a condition the compiler can't fold.
- Assert invariants by name, never counts. Wait for an observable effect (`EventuallyAsync`), never sleep.
- Statics are shared across parallel test hosts (`ActivitySource`, loggers): key lookups on something unique per test.
- After one flaky test, run the suite 3 to 5 times plus once concurrently. If it will not reproduce, run three copies at
  once. When you fix a race, find and fix every copy of its pattern.

## Closing a phase or a change (LESSONS.md section 11)

A Markdown-only change needs only steps 4 and 5, without the `verify.sh` runs they mention.

1. `./verify.sh` green, and any new gate shown able to fail.
2. New behaviour mutation-checked; suite repeated 3 to 5 times, once under load.
3. No leftover processes or ports. The SessionStart output is from before your work, so check again with
   `bash .claude/hooks/session-status.sh`.
4. `DECISIONS.md` updated; the report says what was not verified. Write the docs before the final `verify.sh`: the
   recorded pass covers Markdown too, so a later doc edit means running it again. If the change alters a fact the docs
   state (a version, a port, a command, a count), grep every `*.md` and `.claude/` file for the old value first:
   `git grep -n "<old value>" -- '*.md' .claude`.
5. Commit with the `verify.sh` summary in the message. The commit hook refuses any non-Markdown commit unless
   `verify.sh` passed on exactly this working tree (it records `.verify/last-pass`).
6. Clean clone, after the commit because `git clone` copies only commits, and before any push. Run it in the background:
   `git clone . "${D:?}" && (cd "$D" && ./verify.sh)` with `D` set to a fresh scratch directory. If it fails, fix the
   cause and go through these steps again. No hook enforces this step; it is your responsibility.

Push only when asked. `gh` is authenticated as the repository owner.

<!-- BEGIN BEADS INTEGRATION v:1 profile:minimal hash:6ffdf896 -->
## Beads Issue Tracker

This project uses **bd (beads)** for issue tracking. Run `bd prime` to see full workflow context and commands.

### Quick Reference

```bash
bd ready              # Find available work
bd show <id>          # View issue details
bd update <id> --claim  # Claim work
bd close <id>         # Complete work
```

### Rules

- Use `bd` for ALL task tracking — do NOT use TodoWrite, TaskCreate, or markdown TODO lists
- Run `bd prime` for detailed command reference and session close protocol
- Use `bd remember` for durable project facts — not per-tool memory files, which fragment across accounts; keep per-operator preferences in your harness's own memory

**Architecture in one line:** issues live in a local Dolt DB; sync uses `refs/dolt/data` on your git remote; `.beads/issues.jsonl` is a passive export. See https://github.com/gastownhall/beads/blob/main/docs/core-concepts/sync-concepts.md for details and anti-patterns.

## Agent Context Profiles

The managed Beads block is task-tracking guidance, not permission to override repository, user, or orchestrator instructions.

- **Conservative (default)**: Use `bd` for task tracking. Do not run git commits, git pushes, or Dolt remote sync unless explicitly asked. At handoff, report changed files, validation, and suggested next commands.
- **Minimal**: Keep tool instruction files as pointers to `bd prime`; use the same conservative git policy unless active instructions say otherwise.
- **Team-maintainer**: Only when the repository explicitly opts in, agents may close beads, run quality gates, commit, and push as part of session close. A current "do not commit" or "do not push" instruction still wins.

## Session Completion

This protocol applies when ending a Beads implementation workflow. It is subordinate to explicit user, repository, and orchestrator instructions.

1. **File issues for remaining work** - Create beads for anything that needs follow-up
2. **Run quality gates** (if code changed) - Tests, linters, builds
3. **Update issue status** - Close finished work, update in-progress items
4. **Handle git/sync by active profile**:
   ```bash
   # Conservative/minimal/default: report status and proposed commands; wait for approval.
   git status

   # Team-maintainer opt-in only, unless current instructions forbid it:
   git pull --rebase
   bd dolt push
   git push
   git status
   ```
5. **Hand off** - Summarize changes, validation, issue status, and any blocked sync/commit/push step

**Critical rules:**
- Explicit user or orchestrator instructions override this Beads block.
- Do not commit or push without clear authority from the active profile or the current user request.
- If a required sync or push is blocked, stop and report the exact command and error.
<!-- END BEADS INTEGRATION -->
