# Tasks

Follow the repository's rules for each group: mutation-check new behaviour, and edit source with Edit/Write only.

## 1. Settings and the database file

- [x] 1.1 Add `StartupMode` and `DatabasePath` to `PocOptions`, with validation when options are bound, and verify with unit tests that an unknown mode, preserve without a path and demo with a path are each refused by name
- [x] 1.2 Make `PocDatabase` use the file when a path is set, and verify with an integration test that rows written by one host are read by a second host on the same file
- [x] 1.3 Let `PocHost` and `ApiHost` start against an existing engine and database file, and verify with a test that a second host sees the first host's relationships
- [x] 1.4 Document both settings in `README.md`, and verify each name against `PocOptions`

## 2. Assessing the stores

- [x] 2.1 Add `AnyAsync` to `IRelationshipReader` and the SpiceDB adapter with a limit of one, and verify with an adapter test on an empty type and on a populated type
- [x] 2.2 Add the check that the deployed schema has every type, relation and permission the application's constants name, and verify with a test that removes one permission and expects it to be named
- [x] 2.3 Add `StoreAssessment` returning the results in design decision 2, and verify with an integration test for each result, including relationships that exist only on another team's type
- [x] 2.4 Mutation-check the assessment by swapping the two mismatch results and by ignoring the schema check, and verify that a test fails for each

## 3. Preserve start-up

- [x] 3.1 Extract `IStoreStartup` from `StartupSequence` with no change to demo behaviour, and verify that the existing start-up, reset and recovery tests pass unchanged
- [x] 3.2 Add `PreserveStartup` in the order given in design decision 3 and register it by mode, and verify with a restart test that a created group, a grant and the audit survive
- [x] 3.3 Add tests for the remaining start-up scenarios in `startup-lifecycle`: no schema, each mismatch, not bootstrapped, a store restored later, smaller drift, a waiting change and a permanently failed change
- [x] 3.4 Extend `LayeringTests` so that `PreserveStartup` cannot depend on `IRelationshipStore` or `Seeder`, and verify that adding either dependency fails the test
- [x] 3.5 Make `SchemaRecovery` and the watchdog assess instead of rebuilding in preserve mode, and verify by restarting the engine with and without putting the schema back that the API goes unready and every database row is kept
- [x] 3.6 Record the PRD deviation and the design decisions in `DECISIONS.md`, and verify that the entry names both PRD sections it departs from

## 4. Reasons and refusals in the API

- [x] 4.1 Hold the reason in `RuntimeState` and return it from `/health` and `ReadinessMiddleware`, and verify with API tests that both give the same text and that it contains no object names
- [x] 4.2 Let a 409 problem carry a `code`, refuse reset in preserve mode with 409 `reset_disabled`, and verify with an API test that both stores are unchanged
- [x] 4.3 Refuse repair with 409 `store_empty` when either store is empty in preserve mode, and verify with an API test that every relationship is kept and that ordinary drift is still repaired
- [x] 4.4 Add `startupMode` to the outbox response, regenerate `web/openapi.json` and the client types, and verify that `OpenApiContractTests` pass
- [x] 4.5 Hide the reset in preserve mode and state on the System screen that repair does not restore grants or memberships, and verify with component tests for both modes

## 5. Bootstrap command

- [x] 5.1 Add the `bootstrap-admin` verb to `Poc.Api`, and verify with a test that it creates one user and one audited administrator grant on an empty system
- [x] 5.2 Add the refusals in `system-bootstrap`, and verify with a test for each that the exit code is not zero and that neither store changed
- [x] 5.3 Support resuming an interrupted run, and verify with a fault-injected grant failure that the same user succeeds and a different user is refused
- [x] 5.4 Verify with tests that a waiting API becomes ready after the command succeeds, and that the email address appears in neither the output nor the logs
- [x] 5.5 Document first-time setup, backups and the database file's table-change limit in `README.md`, and verify the setup by running the documented commands as written

## 6. Integration

- [x] 6.1 Repeat the integration suite three times plus once under load, and verify that every run passes
- [x] 6.2 Update the status of items 2.1 and 2.2 in `NEXT-STEPS.md`, leaving the schema pipeline open, and verify that no Markdown file still says the API always wipes on start
- [x] 6.3 Run `./verify.sh`, commit, then run it on a clean clone, and verify that both report no failed or skipped stage
- [x] 6.4 Check for leftover processes and ports with `bash .claude/hooks/session-status.sh`, and verify that it reports none

## Workflow follow-up

- Archive the change once Andrew has accepted it, which creates the three main specs.
