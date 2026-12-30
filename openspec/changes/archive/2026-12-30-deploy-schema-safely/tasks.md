# Tasks

Follow the repository's rules for each group: mutation-check new behaviour, and edit source with Edit/Write only.

## 1. The missing assertion

- [x] 1.1 Add `authz/roles.validation.yaml` with one wallet viewer who can view and cannot spend, and verify that `zed validate --fail-on-warn` passes on today's schema and fails on a scratch copy where viewers may spend
- [x] 1.2 Run every `authz/*validation.yaml` in `verify.sh`, and verify that the stage fails when the new file has a wrong assertion

## 2. Comparing schemas

- [x] 2.1 Move the schema write to its own `ISchemaWriter` port with no change to demo behaviour, and verify that the existing start-up and schema store tests pass
- [x] 2.2 Add a comparison to `ISchemaStore` over `DiffSchema`, and verify with adapter tests for an empty engine, no difference, and each kind of difference listed in the design's context
- [x] 2.3 Classify differences with the allow list in design decision 5, and verify with unit tests for each safe kind, for an unknown kind, and for an added name that a live `->`, `.any(...)` or `.all(...)` already follows, where the last two must need approval
- [x] 2.4 Work out the names the new schema will hold and check them with `SchemaRequirements`, and verify with tests that remove a permission in use on an empty engine and on one that has the current schema

## 3. Validation

- [x] 3.1 Run `zed validate` on a private copy of the schema and its validation files, and verify with tests for a failing assertion, no validation file, a file that names another schema, and `zed` missing from the path
- [x] 3.2 Verify with a test that the temporary directory is deleted after a pass, a failure and a timeout

## 4. The command

- [x] 4.1 Add the approval code from design decision 6, and verify with unit tests that changing the endpoint, the live text or one byte of the file each changes the code
- [x] 4.2 Add the `deploy-schema` verb with the order in design decision 2 and the exit codes in decision 7, and verify with an integration test for each scenario in `schema-deployment` that needs no fault
- [x] 4.3 Add the re-read before the write and the confirmation after it, and verify with fault-injected tests for a schema changed during the run, one overwritten after the write, a lost answer and an engine that cannot be reached afterwards
- [x] 4.4 Verify with a test that neither the output nor the logs contain the preshared key, including when the connection fails
- [x] 4.5 Extend `LayeringTests` so that only the demo start-up and the command depend on `ISchemaWriter`, and verify that adding the dependency to `PreserveStartup` fails the test
- [x] 4.6 Mutation-check the command by skipping the approval check, the arrow check, the requirements check and the re-read in turn, and verify that a test fails for each

## 5. Documentation

- [x] 5.1 Replace the `zed schema write` step in `README.md`, add approval, undoing a deployment, the order of schema and API releases, and the one-person-at-a-time limit, and verify by running the documented commands as written
- [x] 5.2 Record the decisions in `DECISIONS.md` and update item 2.2 in `NEXT-STEPS.md`, leaving the multi-team pipeline open, and verify that no Markdown file still tells an operator to run `zed schema write`

## 6. Integration

- [x] 6.1 Repeat the integration suite three times plus once under load, and verify that every run passes
- [x] 6.2 Run `./verify.sh`, commit, then run it on a clean clone, and verify that both report no failed stage and that any skipped stage is the known Docker one
- [x] 6.3 Check for leftover processes and ports with `bash .claude/hooks/session-status.sh`, and verify that it reports none

## Workflow follow-up

- Archive the change once Andrew has accepted it, which creates the `schema-deployment` main spec.
