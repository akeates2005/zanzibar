# Proposal

## Why

In preserve mode the API never writes the SpiceDB schema, so someone runs `zed schema write` by hand (`README.md`,
"Keeping data"). That command accepts changes that remove another team's type, remove a permission the API checks, or give
people more access, and it reports success each time. `NEXT-STEPS.md` item 2.2 leaves this step open.

## What Changes

- Add a one-off `deploy-schema` command that checks a schema, compares it with the live one, and writes it.
- The command refuses a schema that fails its validation files, or that lacks something this application uses. No approval
  overrides either refusal.
- New types, relations, permissions and caveats deploy straight away, unless an existing rule already points at the new
  name. Any other difference needs an approval code that the command prints beside the list of changes. The code is good
  only for that file, that live schema and that SpiceDB.
- A check-only option reports the same result and writes nothing.
- Add a second validation file which proves that a wallet viewer cannot spend. Today a schema that lets viewers spend
  passes every assertion in `authz/validation.yaml`. The PRD matrix file does not change.
- `README.md` replaces the manual `zed schema write` step with the command.

Not in this change: a directory per team, ownership files and the registry, checks between teams, running the command from
GitHub Actions, and any change to what the running API does with the schema.

## Capabilities

### New Capabilities

- `schema-deployment`: how a SpiceDB schema is checked, compared, approved and written, and what is refused.

### Modified Capabilities

None. `startup-lifecycle` still forbids start-up from writing the schema in preserve mode; this command is not start-up.

## Impact

- **Code:** a new command beside `BootstrapCommand`, a schema comparison on `ISchemaStore` and its SpiceDB adapter, and
  `Program.cs`.
- **Schema tests:** one new file in `authz/`, which `verify.sh` must also run.
- **Operations:** whoever deploys needs `zed` on their machine and SpiceDB's preshared key, as they do today.
- **API contract, PRD matrix and `authz/schema.zed`:** unchanged.
- **Dependencies:** none added.
