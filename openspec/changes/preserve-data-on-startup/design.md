# Design

## Context

See `proposal.md` for motivation. The facts that shape the approach:

- One sequence, `StartupSequence.RunAsync`, does all the wiping. Three callers reach it: `StartupHostedService`,
  `POST /api/system/reset` and `SchemaRecovery`.
- `StartupHostedService` retries a failed sequence every 5 seconds, and `ReadinessMiddleware` answers 503 until
  `RuntimeState` is ready. An unready system that keeps checking therefore already exists.
- Grants and memberships live only in SpiceDB. The database holds an audit of them, but by design "the engine, not this
  table, is the source of truth" (`GrantAuditEntry.cs`).
- `SchemaRecovery.ProbeAsync` treats any schema as healthy, so it cannot see an engine that lost its relationships and
  had its schema put back.
- The database is in-memory SQLite (`PocDatabase.cs`) and is lost when the process ends.
- `FlushOutcome.FullyApplied` means nothing is unprocessed. A message that used its 5 attempts stays unprocessed for good.
- Only `Seeder` creates users, and `AccessService` refuses a grant to an unknown user.
- An architecture test lists the types allowed to depend on `IRelationshipStore` (`LayeringTests.cs`).

## Goals / Non-Goals

**Goals:**

- Demo mode keeps its current code path, so the existing tests and journeys keep their meaning.
- Preserve mode has no code path that can reach a wipe.
- One function decides whether the stores may be served. Start-up, the watchdog, bootstrap and repair all use it.

**Non-Goals:**

- Moving an existing database file to a new table layout. That comes with Postgres and migrations.
- Running more than one API instance on the same database file.
- Rebuilding grants from the audit.

## Decisions

### 1. A separate preserve sequence, chosen at composition

Add `PreserveStartup` beside `StartupSequence` behind a small `IStoreStartup` interface, and register one of them according to
`Poc:StartupMode` (`Demo` or `Preserve`). `PreserveStartup` takes no dependency on `PocDatabase.ClearAsync`, `Seeder`
or `ISchemaStore.WriteAsync`, and takes `IRelationshipReader` rather than `IRelationshipStore`.

*Alternative:* an `if` inside `StartupSequence`. Rejected because the wipe would stay one wrong condition away from real
data. With separate types an architecture test can prove that the preserve path cannot write or delete a relationship
directly; its only route to a write is the outbox projector.

### 2. One assessment of both stores

`StoreAssessment.RunAsync` returns one of these, with the reason text for each non-serving state:

| Schema | Database | SpiceDB | Result |
|---|---|---|---|
| missing | any | any | `SchemaMissing` |
| incomplete | any | any | `SchemaIncomplete` |
| usable | has data | has data | `Serve` |
| usable | empty | empty | `NotBootstrapped` |
| usable | has data | empty | `EngineEmpty` |
| usable | empty | has data | `DatabaseEmpty` |

- **Database has data** when any application table has a row.
- **SpiceDB has data** when any relationship exists on a type named by the application's own schema constants. Asking
  about every type in the engine would count other teams' data on a shared engine.
- The check needs existence, not contents. Add `AnyAsync(filter)` to `IRelationshipReader`, implemented with
  `optional_limit = 1` on `ReadRelationshipsRequest` ([API definition](https://github.com/authzed/api/blob/main/authzed/api/v1/permission_service.proto)),
  stopping at the first type that has one.
- **Schema is usable** when the reflected model contains every type, relation and permission in the application's schema
  constants. `AccessModel` already exposes the reflected relations and permissions.

*Alternative:* compare counts, or require reconciliation to be clean. Rejected because ordinary drift would then take the
whole system down, and Andrew chose to stop only on a mismatch.

### 3. Preserve start-up order

1. Open the database file and create its tables if it has none.
2. If the engine cannot be reached, record the reason, stay unready and try again later.
3. Load the access model and run the assessment. If the result is not `Serve`, record the reason, stay unready and try
   again later.
4. Flush the outbox. Stay unready only when `EngineUnavailable` is true.
5. Mark ready.

The assessment comes before the flush, so nothing is written to an engine that has lost its data. Ignoring messages that
have failed for good is safe because the objects involved stay denied, as they are today between restarts.

### 4. The watchdog assesses, and never rebuilds, in preserve mode

`SchemaRecovery` keeps its rebuild for demo mode. In preserve mode, the health probe and the 10-second watchdog run the
assessment. Any result other than `Serve` marks the system unready with its reason, and the preserve sequence is retried
until it passes. Between a loss and the next check, SpiceDB answers from an empty engine, so users can be denied wrongly
for up to one interval. They cannot be allowed wrongly, because an empty engine holds no grants.

### 5. A file-backed SQLite database

`Poc:DatabasePath` sets the file. `PocDatabase` builds a file connection string in place of the in-memory one, and the
keep-alive connection is needed only in memory. Validation happens when options are bound:

- Preserve without a path is refused, and so is a relative path, which would name a different file in each working
  directory.
- Demo with a path is refused. Demo is the default mode, so this catches the dangerous mistake of losing the mode setting
  on a system that holds real data.

EF Core turns on write-ahead logging for the databases it creates, and Microsoft.Data.Sqlite retries on a busy database
until the command times out ([async limitations](https://learn.microsoft.com/dotnet/standard/data/sqlite/async),
[locking and retries](https://learn.microsoft.com/dotnet/standard/data/sqlite/database-errors)). That is enough for the
bootstrap command to run beside a waiting API.

*Alternative:* wait for Postgres. Rejected because neither Postgres nor Docker is available where `verify.sh` runs, and
the start-up rules don't depend on which database is used.

### 6. Bootstrap is a verb on the API binary

`Poc.Api bootstrap-admin --id <id> --name <name> --email <address>` uses the API's own configuration. It is handled in
`Program.cs` before the web host is built, so no port, hosted service or token issuer is needed.

It runs the assessment, creates the user row, then calls `AccessService.GrantAsync` with the system actor. The grant is
therefore audited and follows the same rules as any other. It continues only when the result is `NotBootstrapped`, or
when it is `EngineEmpty` and the database holds nothing but this user and audit rows for their administrator grant.

*Alternatives:* a separate project (more to build and publish, for one command) and an HTTP endpoint (it would need a
caller with rights before anyone has any).

### 7. Refusals and reasons in the API

- `POST /api/system/reset` returns 409 with code `reset_disabled` in preserve mode.
- `POST /api/system/reconcile?repair=true` runs the assessment first in preserve mode, and returns 409 with code
  `store_empty` when either store is empty. An unready system already answers 503, so this covers the interval before the
  watchdog notices.
- Only 422 problems carry a `code` today (`ApiExceptionHandler.cs`, `Program.cs`). `ConflictException` gains an optional
  code, and the OpenAPI description of `code` is widened to cover 409.
- `HealthResponse` gains a nullable `reason`, and `ReadinessMiddleware` uses the same text. `OutboxDto` gains
  `startupMode`, which the System screen uses to hide the reset.

## Risks / Trade-offs

- **[The mode setting is lost and the default wipes the engine]** → Demo with a database path refuses to start. If both
  settings are lost, nothing in the application can detect it, and SpiceDB is wiped. Use a separate preshared key for real
  engines, and revisit the default when the first real system exists.
- **[Some grants are lost but not all]** → Not detected. The assessment sees data on both sides. This is a separate change.
- **[A model change makes an old database file unusable]** → `EnsureCreated` takes no action once tables exist
  ([docs](https://learn.microsoft.com/dotnet/api/microsoft.entityframeworkcore.infrastructure.databasefacade.ensurecreated?view=efcore-10.0)).
  Until migrations arrive with Postgres, a table change needs a new file. State this in the README.
- **[The first administrator's grant is revoked before anything else exists]** → SpiceDB becomes empty while the database
  has a user, so the system goes unready. Running bootstrap again for the same user must recover it, so audit rows for a
  revoke of that grant count as part of an interrupted run.
- **[The two stores are restored from backups of different ages]** → Both hold data, so the API serves. Reconciliation
  reports structural drift, but not grant differences. State this in the README.

## Migration Plan

1. Demo systems need no action, because the default mode is unchanged.
2. For a new preserved system: deploy the schema with `zed schema write authz/schema.zed`, set the mode and the database
   path, start the API, then run `bootstrap-admin`.
3. Rolling back to an older build is unsafe on a preserved system, because older builds always wipe. Take a backup of both
   stores first and point the older build at a different SpiceDB.
