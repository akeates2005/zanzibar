# Proposal

## Why

Every start of the API deletes all relationships, clears the database and reseeds the demo scenario, and the same
sequence runs on a system reset and whenever SpiceDB reports no schema. No real data can live in this system until
start-up can keep what it finds, and `NEXT-STEPS.md` items 2.1 and 2.2 block the multi-team work (item 7) for that reason.

## What Changes

- Add a start-up mode setting with two values. **Demo** stays the default and behaves exactly as today. **Preserve**
  never wipes, seeds or writes the SpiceDB schema.
- In preserve mode, the application database is a file that survives a restart.
- In preserve mode, the API serves only when the schema is present and both stores hold data. If one store is empty and
  the other is not, it stays unready, says why, and changes nothing.
- In preserve mode, losing the schema or the engine's data while running makes the API unready. It no longer triggers a
  rebuild.
- Add a one-off command that creates the first platform administrator on an empty system.
- In preserve mode, refuse the system reset, and refuse a reconciliation repair while either store is empty.
- In preserve mode, a failed outbox message no longer stops the API from starting.
- `GET /health` gains a reason when the system is not ready, and the System screen hides the reset in preserve mode.

Not in this change: the schema deployment pipeline, Postgres, a way to add further users, and detecting a partial loss
of grants.

## Capabilities

### New Capabilities

- `startup-lifecycle`: how the system decides it may serve, what start-up and loss recovery may change in each mode, and
  how it reports that it is not ready.
- `system-bootstrap`: how an empty system gets its first platform administrator.
- `drift-repair`: when an administrator may repair drift between the database and SpiceDB.

### Modified Capabilities

None. The project has no specs yet.

## Impact

- **PRD:** preserve mode departs from "Restart behaviour" and "Start-up and reconciliation". Demo mode still meets both.
  The deviation needs an entry in `DECISIONS.md`.
- **Code:** `StartupSequence`, `SchemaRecovery`, `PocDatabase`, `PocOptions`, `RuntimeState`, `SystemEndpoints`,
  `ReadinessMiddleware`, `Program.cs`, the relationship reader port and its SpiceDB adapter, and `SystemPage.tsx`.
- **API contract:** additive fields on the health and outbox responses, so `web/openapi.json` and the generated client
  types change.
- **Operations:** in preserve mode someone must deploy the schema with `zed` before the API can serve.
- **Dependencies:** none added.
