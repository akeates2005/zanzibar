# Next steps (handover, 2026-11-17)

What to build next, in order, for the agent that picks this up. Read `CLAUDE.md` first (rules, commands, hooks), then
the D8 section of `DECISIONS.md`. This file says *what* and *why*; `DECISIONS.md` holds the evidence.

## Where things stand

- **The PoC is built and green.** `./verify.sh` passes 12 stages at commit `69cf107`. A clean clone passed on the same
  code just before the last `DECISIONS.md` notes were added. Phases 1-4 are accepted, with the agreed deviations D2
  and D4 (D1 was resolved on 2026-11-20); phases 5 and 6 are **complete except D3/D7**, because Docker has never run here.
- **Direction (Andrew's working assumptions, 2026-11-15):** the PoC grows into a reusable authorisation layer for several
  .NET app teams that serve the same customers. One shared SpiceDB; a platform team owns `user`, `platform`, `customer`,
  `group`, every grant and a central Access Management service; app teams own their resource types and get NuGet
  packages. He chose these from options offered as recommended; treat them as working assumptions, not commitments.
- **D8 is done:** team-prefixed types (`commerce/wallet`), and every API route names its object in the query string.

## How to read the status labels

| Label | Meaning |
|---|---|
| **Decided** | Andrew agreed. Implement it. |
| **Proposed** | Designed and checked, not agreed. Confirm with Andrew (`AskUserQuestion`, with a recommendation) before building. |
| **Open** | Needs a design decision first. Bring options, don't build. |
| **In progress** | Being built now. This is where the app is going: where it disagrees with the app, follow the plan. |
| **Done** | Finished. Change the status from In progress to Done when the work is complete. |

## Environment limits that shape the order

- **No Docker, no Postgres, no CockroachDB on this machine.** Anything that needs a durable datastore, a container or two
  SpiceDB processes sharing one database cannot be proven here. That is why step 1 is CI.
- SpiceDB v1.57.1 and zed v1.2.1 are in `~/.local/bin`. .NET SDKs 10.0.115 and 9.0.119 (apt); the project targets net10.0 (D1 resolved 2026-11-20). Google Chrome is installed (Playwright).
- `git push` needs gh as a one-off credential helper:
  `git -c credential.helper= -c credential.helper='!gh auth git-credential' push origin main`. Push only when asked.

## The plan, in order

### 1. CI on GitHub Actions: Proposed, the enabler

Run `./verify.sh` on every push, plus a job that runs `docker compose up --build` from a clean checkout and waits for
`/health`. This finally tests D3 and D7 (the only acceptance criteria never verified), and gives later steps a place with
Postgres.
- The workflow must install the pinned SpiceDB and zed (checksums as in `DECISIONS.md`, "Tool versions"), .NET 10, Node and
  Chrome or Playwright's Chromium.
- Not checked: that GitHub's hosted Ubuntu runners ship Docker Compose. I believe they do, but look it up before relying on it.
- **Ask first:** pushing a workflow is outward-facing, so show Andrew the file before pushing it.
- **Done when:** both jobs are green on GitHub, and D3, D6 and D7 in `DECISIONS.md` are updated with the result.

### 2. Harden the app in place: 1 done, 2 done for one team, 3 and 4 Proposed (2026-11-15 production design, step 1)

Each of these is its own increment, ending green:
1. **Start-up stops wiping: Done (2026-12-30).** `Poc:StartupMode=Preserve` keeps the data it finds, and `bootstrap-admin`
   creates the first administrator. Demo mode stays the default and still wipes. See `DECISIONS.md` D10.
2. **The app stops writing the schema: Done in preserve mode, with a safe deploy command for one schema (2026-12-30); the
   multi-team pipeline is Proposed.** `deploy-schema` validates, compares, asks for approval of anything risky, and writes
   (`README.md`, "Keeping data"). Running it from GitHub needs step 1. On a shared engine a write from the app would delete other teams' definitions: a
   schema write replaces the whole schema and refuses only where data exists (proven 2026-11-15 and 2026-11-17). The
   pipeline step: compile the per-team files, run `zed validate` on each
   team's `validation.yaml`, then one serialised write.
3. **Durable stores.** Postgres for the app database (today SQLite, in memory or one file, `PocDatabase.cs`), with migrations,
   and for SpiceDB's datastore. CockroachDB is a poor fit while the app relies on full consistency: its docs say
   `fully_consistent` does not guarantee read-after-write there.
4. **A consistency policy** instead of `FullyConsistent` on every call (`SpiceDbAuthorizer.cs`). Use at-least-as-fresh with
   the stored ZedToken by default, and full consistency for access-management screens.
- **Ask first:** items 3 and 4 change PRD decisions (in-memory stores, fully consistent everywhere), so record them as
  deviations.
- **Needs step 1** to prove anything that touches Postgres.

### 3. Read types, roles and id rules from the deployed schema: Done (2026-11-18; see DECISIONS.md, "Steps 3 and 4 finished")

Nothing is left to build. `DECISIONS.md` has the result, from "Access model read from the engine" onwards.

### 4. Remove the group-scope duplication: Done (2026-11-18; engine walk, single scope rule, two-way test, single platform-admin rule)

Nothing is left to build. See `DECISIONS.md`, "Steps 3 and 4 finished".

### 5. Cross-team references across customers: Decided (2026-11-29), not built

Proven on 2026-11-17: a `shipping/parcel` under customer C2, paid from a `billing/wallet` under C1, is viewable by C1's
administrator through `payer->spend`. SpiceDB does not prevent this; each team's schema decides it.

**Andrew's decision: same customer at write.**
- The write gateway (step 7) refuses a reference tuple from one team's object to another team's object unless both
  have the same root customer.
- It finds each root by walking `parent` in the engine (`ObjectHierarchy.PlaceAsync`).
- Exceptions are added only when a real case needs one. See `DECISIONS.md`, "Multi-team service design".

**Not yet designed:**
- A move that changes an object's root customer (a parent change) would break the rule for references already
  written in its subtree. Either refuse such moves or re-check the subtree.
- References to objects with no root customer (platform-level) need a rule of their own.

**Reproduction:** the test is not in the repository. Its 2026-11-17 rebuild is a temporary scratchpad script that will
be cleared, and the original commands are in the 2026-11-15 session transcript. Commit a reproduction under `spikes/`
as part of this item.

### 6. Later phases (production design, steps 2-4): Proposed outline

- **Extract packages inside this repo**, with this app as the first consumer: ports and reference types, the SpiceDB
  adapter, the endpoint filter and error mapping, the outbox projector, flush worker and reconciliation, and the test
  fixtures and `validation.yaml` runner. The projector names `SubscriptionCreated` and `DefaultGrantPolicy` directly
  (`OutboxProjector.cs:110`); that becomes a mapper interface and a post-apply hook.
- **Split out the Access Management service:** `AccessService`, `AccessQueryService`, `GrantRules`, the group endpoints
  and `GrantAudit`. Default grants become a call to it.
- **Engine access on open-source SpiceDB: Decided 2026-11-29, a central check API.** Every preshared key has full read
  and write access (confirmed in the docs on 2026-11-15).
  - Teams' services hold no SpiceDB key. They call one platform service for checks and lookups, and for structural
    writes (step 7).
  - The read-only cluster proposed earlier is dropped, and with it the ZedTokens-across-clusters question.
- **Onboard one second team** and write the contract and onboarding guide from what they hit. Not reusable until then.
  **A thin stand-in is done (2027-01-01):** shipping and parcels, built inside this repo, not by a second team. What it hit
  is in `DECISIONS.md`, "Second team slice". The contract and onboarding guide are still to write.

### 7. Multi-team schema, ownership registry and the platform authz service: Proposed (2026-11-29)

This refines steps 2.2 and 6. The evidence and Andrew's three decisions are in `DECISIONS.md`, "Multi-team service
design". **Built so far (2027-01-01), for one team with no cross-team references:** check, lookup and object registration
for services under `/platform/v1`, registration of a team in configuration, and one schema file per team composed by
concatenation. The ownership registry, the schema gates and the separate service are not built.

**Schema repository layout.** Each team owns its own directory:

```
authz/root.zed                                   # platform-owned, imports only
authz/core/{core.zed, contract.yaml, validation.yaml}
authz/teams/<team>/{<team>.zed, team.yaml, validation.yaml}
CODEOWNERS                                       # core → platform, teams/<t> → team t
```

- `contract.yaml` lists the core permissions any team may arrow into.
- `team.yaml` holds the team's prefix, owners, clients, deployers, `exports` and `uses`.

**Schema gate in CI and the pipeline,** in this order:
1. `zed schema compile`.
2. `zed validate --fail-on-warn` on each `validation.yaml`.
3. Each definition sits under its team's prefix.
4. Each resource type meets the type contract (the `AccessModel.cs:81-92` rules).
5. Arrows into other teams' types stay within the contract and the declared exports, checked with
   `DependentRelations` on a scratch engine.
6. No breaking change against production, found with `DiffSchema`.
7. No change breaks another team's permissions, found with `ComputablePermissions`.
8. One serialised write of the full composed schema.

Checks 3 to 8 must be built. Zed provides only checks 1 and 2.

**Ownership registry.** The pipeline syncs each `team.yaml` into `authz/*` tuples (variant A), and the service checks
them at run time.
- An emergency revocation goes in by hand and must be followed by a pull request, or the next sync restores the
  access.
- Team ids are never reused.
- Decommissioning a team deletes its `owner` tuples.

**Platform authz service.** It is the only holder of a SpiceDB key, and it serves the following:
- **Checks and lookups,** limited to the caller's namespace, the shared types and the types it declares under `uses`.
  ZedTokens pass through.
- **Structural writes.** The service refuses these before any ownership check:
  - any `authz/*` type;
  - any grantable role (grants go through Access Management);
  - any type not in the schema.

  It then runs an ownership check at full consistency with `MustMatch` preconditions, and applies the same-customer
  rule (step 5).
- **Access Management**, split out as in step 6. The access model must reload when a schema is deployed: today it
  loads once, at start-up (`StartupSequence.cs:48`, `PreserveStartup.cs`).

**SDK.** It keeps today's `IAuthorizer` and `IRelationshipStore` ports (`src/Poc.Application/Authorization/`), but
implements them as clients of the service. It also generates typed permission constants from each team's own `.zed`
file.

**Prerequisites:**
- Run the app in preserve mode (steps 2.1 and 2.2). In demo mode the start-up wipe deletes the registry (observed), and the
  start-up schema write would delete other teams' types.
- `PermissionConstantsTests.cs:36-40` requires a C# class for every type in the schema, so it must be limited to this
  app's prefix plus the core types.
- Moving `validation.yaml` into `authz/core/` changes the path of the PRD matrix file. Its content is unchanged.
  `verify.sh:25` and `:36` must follow it, and Andrew must sign off (PRD rule 4).

**Open:**
- How the token issuer maps workload identity to `authz/client`.
- The service's SLO and its deployment as a dependency on every team's hot path.
- The cache lifetime for read-scope lookups.

## Smaller items

| Item | Status | Notes |
|---|---|---|
| Inherited grants sorted nearest-ancestor-first | Proposed | `AccessQueryService` sorts by type name; since D8 that happens to read well for a wallet. |
| BFF between the client and the API | Proposed, not scheduled | Validated 2026-11-15 with a spike: YARP 2.3.0 builds on net9.0. Corrections: no shared contracts project (the DTOs embed Application types); aggregation is worth little. The cookie also needs an "expected user" header, or tabs act as each other. Re-check against the D8 query-string routes. |
| Security headers / CSP on the static client | Open | Known gap (Phase 6 decisions). |
| Image tags pinned, container healthchecks | Open | Needs step 1. |

## Process tooling not yet built (proposed in the 2026-11-17 review)

Andrew chose `CLAUDE.md` and the hooks; these remain options:
- **Scripts:** `scripts/close-phase.sh` (the `CLAUDE.md` checklist as one command), `scripts/test.sh <filter>`
  (build, then test, failures only), `scripts/stack.sh up|down` (PID files, no `pkill`).
- **Repeatable mutation testing:** recover the ~50 mutations listed in `DECISIONS.md` into a committed catalogue and
  `scripts/mutate.py`, as an optional `verify.sh` stage.
- **Clean-clone helper:** today's scratchpad `gate.sh` verified the *uncommitted* tree from a clean clone, using a
  temporary index and ref. It lives in a temporary scratchpad that will be cleared, so rewrite it into `scripts/`.
- **Agents:** a phase-gate reviewer (checks report claims against evidence), a mutation tester, a design claim-checker.
- **A status table** at the top of `DECISIONS.md`: one row per phase, accepted or blocked by which D-item.

## Rules that matter most for this work

- Ask Andrew about anything marked Proposed or Open, PRD conflicts, matrix changes, and anything outward-facing.
  Decide and record everything else (`CLAUDE.md`, "Decision rights").
- Look up versions and API behaviour; never recall them. Assert what the engine was observed to do.
- Close every change with the `CLAUDE.md` checklist: `verify.sh` green, mutation-checked, `DECISIONS.md` updated, commit
  with the summary, then a clean clone of that commit. The commit hook enforces the `verify.sh` part.
