# Design

## Context

See `proposal.md` for motivation. The facts that shape the approach, observed on 2026-12-30 on SpiceDB v1.57.1 with the
memory datastore, or read in the code:

- **A write replaces the whole schema and takes no precondition** (`DECISIONS.md`, "Multi-team service design").
- **`DiffSchema` compares a candidate with the live schema and names each difference.** Tried through the API:
  - With no live schema it answers with one `definition_added` per type, each listing its relations and permissions.
  - It reported a changed rule, a reordered rule, a removed permission, an added or removed subject type, a wildcard, an
    expiration trait, a changed caveat and a changed comment.
  - The difference has a kind but no direction. Letting viewers spend, and reordering a rule with no effect, both come
    back as `permission_expr_changed`.
  - An invalid candidate is refused with `InvalidArgument`.
- **An addition alone can widen access.** `group#manage = owner->assist` was live, `owner` could be a customer or a platform,
  and only customers had `assist`. Adding `assist` to `platform` turned a platform supporter's `manage` from false to true.
  The only difference reported was the added permission, and `zed validate --fail-on-warn` passed before and after.
- **`ReadSchema` returned the same text on two reads, but not the text of the file.** Compare live with live by text, and
  live with file by `DiffSchema`.
- **`zed schema diff` exits 0 whether or not the files differ,** and it compares two files, not a live schema.
- **`authz/validation.yaml` misses a widened rule.** With `viewer` added to `commerce/wallet#spend`, its 88 assertions pass,
  because no seeded user is a wallet viewer.
- **That file is also the source of the seed tuples for the .NET tests** (`ValidationYaml.cs`), and its seed and matrix come
  from the PRD.
- `BootstrapCommand` is the pattern for a one-off command: same configuration, no web server, results on standard output and
  logs on standard error.
- `SpiceDbConnection.RunAsync` marks `Unavailable` and `DeadlineExceeded` as transient. After either, a write may or may not
  have been applied.

## Goals / Non-Goals

**Goals:**

- Fail closed: a kind of difference the command does not recognise needs approval.
- The bytes that are validated, compared, approved and written are the same bytes.
- The same command works by hand now and in a pipeline later, with exit codes a script can use.

**Non-Goals:**

- Judging whether a changed rule gives more or less access.
- A lock between two people who deploy at the same moment.
- Making the running API reload its access model after a deployment.

## Decisions

### 1. A verb on `Poc.Api`, next to `bootstrap-admin`

`deploy-schema --schema <path> [--approve <code>] [--check]`. It reuses the API's SpiceDB settings and `SchemaRequirements`,
so "what this application uses" has one definition.

It reads only the `Poc:SpiceDb` settings. It does not touch the database, so it needs neither preserve mode nor
`Poc:DatabasePath`, and a pipeline does not have to invent a path.

The architecture test that stops `PreserveStartup` and `StoreAssessment` from depending on `IRelationshipStore` stays. Add
one which proves that only the demo start-up and this command can reach `ISchemaStore.WriteAsync`, by moving the write to
its own `ISchemaWriter` port.

*Alternative:* a shell script around `zed`. Rejected because `zed` cannot compare with the live schema or give a usable exit
code, and the script would need its own list of what the application uses.

### 2. Order of the steps

1. Read the schema file once, into memory. Everything after uses those bytes.
2. Validate (decision 3).
3. Read the live schema text, call `DiffSchema`, and read the live text again. If the two texts differ, start this step
   again, up to three times.
4. Work out what the new schema will hold, and refuse if `SchemaRequirements` finds a gap (decision 4).
5. List the differences. Stop here if there are none.
6. Decide whether approval is needed (decision 5) and check the code (decision 6). Stop here for `--check`.
7. Read the live text once more, refuse if it changed, and write.
8. Call `DiffSchema` again. No difference means success. This also settles a write whose answer was lost.

### 3. Validation runs `zed` on a private copy

Copy the bytes and every `*validation.yaml` beside the schema into a new temporary directory, run
`zed validate --fail-on-warn` on the schema and on each file, then delete the directory. Each validation file must contain
`schemaFile:` with the schema's file name, or it would test something else. Arguments go through `ArgumentList`, never a
shell string, and the run has a time limit.

*Alternative:* validate the files in place. Rejected because the file could change between the validation and the write.

### 4. What the new schema will hold

Start with the reflected live schema, then apply the differences: add what is added, remove what is removed. Only names
matter to `SchemaRequirements`, so changed rules need no handling. An empty engine starts from nothing.

*Alternative:* write the candidate to a scratch SpiceDB and reflect it. Rejected because the operator would need a second
engine.

### 5. An allow list of safe differences

Safe: `definition_added`, `relation_added`, `permission_added` and `caveat_added`. Everything else needs approval, including
kinds a later SpiceDB may add.

One addition is not safe: a relation or permission on an existing type whose name an existing arrow already follows, because
the arrow starts to work for that type. So an added name needs approval when the live schema text uses it after `->` or
inside `.any(...)` or `.all(...)`. This compares names only, so it sometimes asks without need and does not miss an arrow.

*Alternative:* ask SpiceDB with `ComputablePermissions`. Rejected because it answers about the live schema, where the new
name does not exist yet.

A changed comment therefore needs approval too. That is a small nuisance, and it keeps the rule simple: anything that touches
an existing item is looked at.

### 6. The approval code

The first 16 hexadecimal characters of a SHA-256 over the endpoint, the live schema text and the file's bytes, each preceded
by its length. The command recomputes it on every run, so nothing is stored, and any change to the three gives another code.
The code proves that someone saw this list. It is not a secret and not a permission: anyone with the preshared key can still
use `zed`.

### 7. Exit codes

| Code | Meaning |
|---|---|
| 0 | Deployed, nothing to deploy, or a check that found only new items |
| 1 | Refused or failed |
| 2 | Wrong usage |
| 3 | Approval needed; the output holds the list and the code |

### 8. The missing assertion goes in a new file

`authz/roles.validation.yaml` holds one wallet with one viewer and asserts that the viewer can view and cannot spend. A
scratch copy of these assertions passed on today's schema and failed on the widened one. Adding the viewer to
`validation.yaml` would change the PRD's seed, which the .NET tests read. `verify.sh` runs the new file beside the old one.

## Risks / Trade-offs

- **[Two people deploy within the same moment]** Between the last read and the write, another write can be lost.
  → Step 8 tells the operator whose schema was replaced, but not the one who replaced it. Until deployments go through one
  serialised pipeline, one person deploys at a time, and `README.md` says so.
- **[Someone still uses `zed schema write`]** Open-source SpiceDB keys cannot be limited to some calls.
  → Documentation only, until the key lives in the pipeline.
- **[The command and the running API are different versions]** The command knows only what its own build uses.
  → To add something, deploy the schema first and the API second. To remove something, deploy the API that no longer uses
  it first, and the schema second.
- **[The running API keeps its old access model]** It loads the model once, at start-up. → `README.md` says to restart the
  API after a deployment that changes relations.
- **[The first deployment beside another team]** This repository holds only its own types, so another team's types always
  show as removed, and approving that would delete them. → The list names them. Sharing an engine needs the multi-team
  layout in `NEXT-STEPS.md` item 7 first.

## Migration Plan

Nothing to migrate. To undo a deployment, run the command with the previous schema file; that is a change like any other and
needs its own approval. A type or relation that has gained relationships since cannot be removed until they are deleted.
