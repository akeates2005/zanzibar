# Zanzibar authorisation proof of concept

A working demonstration of **resource-level authorisation with a Zanzibar-style engine**. Who may do what to which customer,
domain, wallet or subscription is decided by [SpiceDB](https://authzed.com/spicedb), never by roles in a token. The point is
to show that a hierarchy, inheritance, groups and nested groups, isolation between customers, and instant revocation can all
be expressed in one small schema and kept correct by tests that run against the real engine.

- **Engine:** SpiceDB (memory datastore) with one schema, `authz/schema.zed`, compiled from a shared part and one folder per team.
- **API:** .NET 10 modular monolith, ASP.NET Core minimal APIs, SQLite in memory through EF Core.
- **Client:** React 19, TypeScript (strict), Vite, TanStack Query, React Router, Mantine.
- **Sign-in:** a stub token issuer that publishes OIDC discovery and keys, so the API validates tokens exactly as it would
  against Azure AD B2C. Moving to B2C is configuration.
- **Spec:** [`PRD.md`](PRD.md). Every choice the PRD left open, and every place reality disagreed with it, is in
  [`DECISIONS.md`](DECISIONS.md).

## What it demonstrates

| Idea | Where to see it |
| --- | --- |
| Admin inherits **downward**; viewer, spender and operator do not | Alice and Erin in the demo below |
| **Support** (platform) can read everything and change nothing | Sam |
| **Groups**, **nested groups**, and rules the schema cannot express (no cycles, same owner, no cross-customer grants) | Heidi, Bob, a customer's Groups tab |
| **Isolation**: one customer can never reach another's objects | Grace |
| **Instant revocation**: the next request already reflects a change | moving a wallet, removing a group member |
| **404, not 403**, for what you may not see (existence is never leaked) | any user, any URL |
| **Fail closed**: if the engine cannot answer, nothing is allowed | stop SpiceDB mid-demo |
| **Self-healing** (demo mode): an engine restart (which wipes a memory datastore) is noticed and both stores are rebuilt | restart SpiceDB mid-demo |

## Run it

### Prerequisites

.NET 10 SDK, Node 22, and the `spicedb` binary (v1.57.1) and `zed` (v1.2.1) on your `PATH`. Chrome is needed only for the
browser tests. Docker is **not** needed for any of this.

### Four terminals

```bash
# one-time
dotnet build Poc.sln
(cd web && npm ci)

# 1. SpiceDB, in memory, on :50051 (development key: zanzibar-dev-only-key)
scripts/spicedb-local.sh start

# 2. the stub token issuer, on :5090 (Development only)
dotnet run --project src/Poc.DevIssuer

# 3. the API, on :5080. It has no default SpiceDB key, so supply one.
export Poc__SpiceDb__PresharedKey=zanzibar-dev-only-key
dotnet run --project src/Poc.Api

# 4. the client, on :5173
cd web && npm run dev
```

Open **http://localhost:5173**. The API waits for SpiceDB, writes the schema and seeds both stores (about 15 seconds); until
then `/api` answers 503. `curl http://localhost:5080/health` says when it is ready.

Stop with `Ctrl-C` in each terminal and `scripts/spicedb-local.sh stop`.

### A second team's service: shipping

`src/Poc.Shipping` keeps its own parcels and asks the platform service who may do what. To run it, start SpiceDB and the API as above.
Start the issuer with a secret for shipping instead of the command in step 2. Any value will do, if both programs get the same one:

```bash
export SHIPPING_SECRET=dev-only-shipping-secret      # in each terminal that uses it

# 2. the issuer, letting shipping sign in as a program
dotnet run --project src/Poc.DevIssuer -- --Issuer:Clients:shipping-service="$SHIPPING_SECRET"

# once the API is ready: write who owns which types, from the team.yaml files
export Poc__SpiceDb__PresharedKey=zanzibar-dev-only-key
dotnet run --project src/Poc.Api -- sync-registry --schema "$PWD/authz/schema.zed"

# 5. the platform service, on :5070 (it needs the same SpiceDB key)
dotnet run --project src/Poc.AuthzService

# 6. shipping, on :5081
dotnet run --project src/Poc.Shipping -- --Platform:ClientSecret="$SHIPPING_SECRET"
```

Alice, as Acme's administrator, can then create a parcel with their own token:

```bash
TOKEN=$(curl -s -X POST http://localhost:5090/dev/token -H 'Content-Type: application/json' -d '{"userId":"alice"}' | jq -r .accessToken)
curl -i -X POST http://localhost:5081/parcels -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' -d '{"customerId":"acme","description":"A box of laptops"}'
curl -s http://localhost:5081/parcels -H "Authorization: Bearer $TOKEN"
```

Someone who manages a parcel grants a courier through the API: `PUT /api/access/grants?type=shipping%2Fparcel&id={id}` with
`{"relation":"courier","subject":{"type":"user","id":"frank"}}`. A request answers **202** while the platform has not taken a change,
and **503** when the platform cannot answer. Shipping is not in Docker Compose.

### Docker Compose

```bash
docker compose up --build        # then open http://localhost:5080
```

With it running and healthy, `npm run e2e:compose` (in `web/`) runs the browser journeys against it. They reset its data. CI
does the same from a clean checkout on every push (`.github/workflows/ci.yml`). If `docker compose up` misbehaves, compare it
with `npm run e2e:published`, which runs the same publish output natively.

In Compose the app is on **:5080** (the API serves the client), not :5173.

## The seed scenario

Two customers, ten users. Sign in as any of them with the selector in the header.

```
platform
 ├─ Acme Ltd
 │   ├─ Acme UK        ── UK Operations (wallet) ── Microsoft 365 E3, Azure Plan
 │   │                 └─ UK R&D (wallet)        ── GitHub Enterprise
 │   └─ Acme Ireland   ── Ireland Operations     ── Microsoft 365 Business Premium
 └─ Globex Corporation
     └─ Globex Main    ── Globex Operations      ── Dynamics 365 Sales
```

| User | How they got access | What it shows |
| --- | --- | --- |
| **priya** | platform administrator | everything, everywhere |
| **sam** | in platform group *Support team*, which holds *support* | read everything, change nothing |
| **alice** | administrator of Acme | admin inherits down, but not into Globex |
| **bob** | in Acme group *UK IT*, administrator of the Acme UK domain | access through a group, at domain level |
| **heidi** | in *UK contractors*, which is nested inside *UK IT* | access through a **nested** group |
| **carol** | in *Finance AP*, which is a spender on UK Operations | spender: may spend and add subscriptions, nothing else |
| **dave** | operator on one subscription | sees one subscription and nothing above it |
| **erin** | viewer of Acme | sees the customer and **nothing below it** (viewer does not inherit) |
| **grace** | administrator of Globex | the other customer: complete isolation |
| **frank** | nothing | the empty state |

The acceptance test for the whole build is this table: `authz/core/validation.yaml` asserts all 70 cells of the access matrix and
`zed validate` proves them before any application code runs.

## A ten-minute demonstration

Run the four terminals above. Reset to a clean slate at any point from **System → Reset data** (as Priya) or by restarting the
API. Times are rough.

**1. The whole picture (1 min).** Open the app. You start as **Priya**. *Resources* shows every object in the tree; the sidebar
has a **System** link that no one else gets. Open **Acme UK → UK Operations**. The *Your access* panel lists every permission of
a wallet with a tick or a cross.

**2. Inheritance and isolation (2 min).** Switch to **Alice** (the selector at the foot of the sidebar; it is instant and clears all cached data). She
sees Acme and everything under it, and nothing of Globex. Open **Acme UK → Access** tab: *Inherited access* lists the
administrators of the customer and the platform, each labelled with where it comes from. Now switch to **Grace** and paste
`/resources/commerce/wallet/uk-ops` into the address bar: *"This wallet does not exist, or you do not have access to it."* Not a 403: the
system will not even confirm the wallet exists.

**3. Viewer does not inherit; disabled, not hidden (1 min).** Switch to **Erin**. She sees *Acme Ltd* and nothing beneath it.
On the customer page *Rename*, *Add domain* and *Delete* are disabled; hover one and the tooltip names the missing permission.
Direct API calls for those actions are refused with a 403 that names it too.

**4. Groups, nested groups, and removing one (2 min).** Switch to **Heidi** and open **Acme UK**: she administers it, through
*UK contractors*, which is nested inside *UK IT*. Switch to **Alice**, open the customer page and its **Groups** tab,
and choose *UK contractors*. Try to add the group *UK IT* as a member: refused, because it would make a cycle.
Now open **UK IT** and remove its member **UK contractors**. Switch back to **Heidi**: everything is gone, on her very next
request. **Bob** is untouched, because he is in *UK IT* directly.

**5. A spender creates something, and gets just enough (1 min).** Switch to **Carol** and open **UK Operations**. *Top up* is
disabled; *Add subscription* is enabled. Add one. Carol can open it and *Change quantity*, but *Cancel subscription* is disabled:
the system gave her the **operator** role on the thing she created and nothing more. As **Alice**, open the new subscription's
**Access** tab: the audit shows the grant, by *system*.

**6. Moving things (1 min).** As **Alice**, open **UK R&D** and *Move to another domain* → **Acme Ireland**. Switch to **Bob**:
UK R&D and its GitHub subscription have vanished (his role is on Acme UK), while UK Operations is still his.

**7. Why? (1 min).** As **Alice**, open **Explorer**: user **Heidi**, object **Wallet: UK Operations**, permission **spend**,
**Check**. *Allowed*, with the trace the engine produced: the wallet's admin comes from its domain, whose administrators are the
members of *UK IT*, which include *UK contractors*, which Heidi belongs to.

**8. Fail closed, then heal (1 min).** Stop SpiceDB (`scripts/spicedb-local.sh stop`) and reload as anyone: every request is a
**503**, never an allow and never a stale answer. Start it again (`scripts/spicedb-local.sh start`). Within about ten seconds
the API notices the engine has lost its schema, rebuilds both stores and says so in its log. (Changes made since start-up
are lost; that is the memory datastore.) `curl localhost:5080/health` shows each stage.

Bonus, as **Priya**: **System** shows the outbox and reconciliation. *Run reconciliation* compares every parent and owner
reference in the database with SpiceDB; it never repairs on its own.

## How it works, briefly

- **The schema is the model.** `authz/schema.zed` defines five object types. Application code asks the engine about
  *permissions*, never relations. Relations are written in exactly two places: the projector and the grant commands.
- **Structure flows through an outbox.** Creating a wallet saves it and an outbox message in one transaction; a projector
  turns the message into the `wallet#parent` tuple. If SpiceDB is unreachable the API answers **202** with
  `authorisationPending`, the object stays invisible, and a background worker catches up (an outage never uses up retries).
- **Grants live only in SpiceDB**, written by Access Management with an audit row in the database. Three rules the schema
  cannot state (no cycles, nesting only within one owner, no granting another customer's group) are enforced there.
- **One enforcement filter** guards every `/api` route from per-endpoint metadata. A test fails if any route lacks a
  declaration, and the filter refuses an undeclared route rather than allowing it.
- **Two stores, rebuilt together in demo mode (the default).** Both are in memory, so start-up wipes and reseeds both, a
  reconciliation job compares them, and an engine restart is detected and healed. In preserve mode nothing is ever wiped
  or reseeded: see [Keeping data](#keeping-data-preserve-mode).

## Operating it

| | |
| --- | --- |
| **Health** | `GET /health` (anonymous, no data): `status`, `ready`, `engine` (`ok`, `schema-missing`, `unreachable`), outbox pending/failed/lag, and the `reason` while it is not ready. 503 until the system is genuinely ready. |
| **Logs** | Every permission check at *debug* (subject, permission, resource, result, duration, trace id); grants and revokes at *information*; recovery at *warning*. No token and no email address is ever logged (a test checks it across a busy session). |
| **Traces** | OpenTelemetry: an ASP.NET span per request and a `spicedb.*` span per engine call in the same trace. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to export, or `Telemetry__Console=true` to print them. |
| **Reset** | System screen → *Reset data*, or `POST /api/system/reset` as a platform admin. Demo mode only. |

### Keeping data (preserve mode)

By default the API runs in demo mode and rebuilds the seed scenario on every start. In preserve mode it never wipes, seeds or
writes the schema. It serves only when the schema is deployed and both the database file and SpiceDB hold data; otherwise it
answers 503, `/health` gives the reason, and it checks again every few seconds.

**First-time setup.** With SpiceDB and the issuer running as above:

```bash
export Poc__SpiceDb__PresharedKey=zanzibar-dev-only-key
export Poc__StartupMode=Preserve
export Poc__DatabasePath="$HOME/zanzibar-data/poc.db"   # an absolute path
mkdir -p "$HOME/zanzibar-data"

# 1. deploy the schema (the API never does in this mode)
#    use an absolute path: `dotnet run` starts the command in the project's directory
dotnet run --project src/Poc.Api -- deploy-schema --schema "$PWD/authz/schema.zed"

#    then write who owns which types, from the team.yaml files
dotnet run --project src/Poc.Api -- sync-registry --schema "$PWD/authz/schema.zed"

# 2. create the first platform administrator, once
dotnet run --project src/Poc.Api -- bootstrap-admin --id priya --name "Priya Patel" --email priya@zanzibar.example

# 3. start the API
dotnet run --project src/Poc.Api
```

If step 2 is interrupted, run the same command again. It refuses a system that already holds data.

**Changing the schema.** Edit `authz/core/core.zed` or `authz/teams/<team>/<team>.zed`, never `authz/schema.zed`, and compile:
`zed schema compile authz/root.zed --out authz/schema.zed`. Then run `deploy-schema` again with the new file. It needs `zed` on the
PATH, and works in this order:

1. It refuses a schema that its source files do not compile to, that fails a `*validation.yaml` in the folder, that breaks the rules
   between teams (`ARCHITECTURE.md` 3.4), or that lacks something the application uses. Nothing overrides these refusals.
2. It lists every difference from the live schema, with the other teams' permissions that each one changes. New types, relations, permissions and caveats are safe and deploy
   straight away, unless a rule already points at the new name.
3. Anything else needs approval. The command writes nothing, prints a code and exits with 3. Read the list, then run the
   same command with `--approve <code>`. The code stops working if the file, the live schema or the SpiceDB address changes.
4. It writes the schema and reads it back to confirm.

- **`--check`** does everything except the write.
- **Exit codes:** 0 done or nothing to do, 1 refused or failed, 2 wrong usage, 3 approval needed.
- **One person deploys at a time.** SpiceDB has no lock on schema writes, so two deployments in the same moment can overwrite
  each other.
- **To add something,** deploy the schema first and the API that uses it second. **To remove something,** deploy the API that
  no longer uses it first. Run the command from the version of the application you are deploying for.
- **Restart the API** after a change to types or relations. It reads them once, at start-up.
- **To undo a deployment,** deploy the previous file. That is a change like any other and may need its own approval.
- **Do not deploy this repository's schema to a SpiceDB that other teams share.** It holds only this application's types, so
  the others show as removed, and approving that deletes any that hold no data.

- **Use a SpiceDB with a durable datastore for real data.** `scripts/spicedb-local.sh` keeps everything in memory, so
  restarting it loses the grants, and the API then stops serving until SpiceDB is restored.
- **Back up both stores together.** Grants and group memberships exist only in SpiceDB, and the database cannot rebuild them.
  If the two backups are of different ages the API still serves: reconciliation reports missing or extra parents and
  owners, but not differences in grants.
- **Losing part of the grants is not detected.** Only a store that has lost everything stops the API.
- **A database file cannot follow a change to the tables.** There are no migrations yet, so a release that changes a table
  needs a new file.
- **Never point an API in demo mode at a SpiceDB that holds real data.** It wipes it. The API refuses to start in demo mode
  when `Poc__DatabasePath` is set, which catches a lost mode setting, but not the loss of both settings.
- **Only the first administrator can be created this way.** There is no way yet to add more users.

### Configuration

Everything environment-specific comes from configuration (environment variables use `__` for nesting).

| Setting | Meaning |
| --- | --- |
| `Poc__SpiceDb__PresharedKey` | **Required.** SpiceDB key. No default in the API; Compose and the dev helper supply a development one. |
| `Poc__SpiceDb__Endpoint` | SpiceDB gRPC address (default `http://localhost:50051`). |
| `Poc__SpiceDb__AllowInsecureTransport` | Permit plain HTTP to SpiceDB (local and private networks only). |
| `Poc__StartupMode` | `Demo` (default) wipes and reseeds on every start; `Preserve` keeps the data it finds. |
| `Poc__DatabasePath` | Absolute path of the database file. **Required** in preserve mode, refused in demo mode. |
| `Authentication__Authority` | **Required.** The issuer tokens name. |
| `Authentication__MetadataAddress` | Where to fetch discovery and keys, if different from the authority (containers). |
| `Authentication__Audience` | Expected audience (default `poc-api`). |
| `Cors__WebOrigin` | The single origin the API allows (default `http://localhost:5173`). |
| `VITE_API_URL`, `VITE_ISSUER_URL` | Client build-time addresses. Empty `VITE_API_URL` means "the origin I was served from". |

## Tests

```bash
./verify.sh      # the only definition of "passing"; CI runs the same script
```

It runs, in order: `zed validate` over the matrix and the role rules; the schema loaded into a live SpiceDB; format, build (warnings are
errors) and every .NET test; the generated client types; the client's type check, lint and unit tests; the browser journeys
in Chrome against the dev stack and again against the published build; and that nothing was left running.

The .NET integration tests run against a **real SpiceDB**, not a mock. Highlights: the full 10 × 7 matrix over HTTP; every
behaviour scenario; an architecture test listing who may touch tuples; fault injection (lost responses, a plan failing part
way, a flapping engine, a real engine freeze, a real engine *restart*); and, after every HTTP test, a reconciliation check
that the database and the engine agree.

## Layout

```
authz/            schema.zed, compiled from root.zed, which imports the two parts below
  core/           the platform's shared types, the matrix (validation.yaml) and the permissions teams may build on (contract.yaml)
  teams/<team>/   a team's types, its own rules (validation.yaml) and its ownership entry (team.yaml)
src/Poc.Domain    aggregates and events, references nothing
src/Poc.Application   use cases, ports, permission constants (generated from the schema)
src/Poc.AccessManagement  grants, groups and the grant audit, reached only through two interfaces in Poc.Application
src/Poc.Infrastructure  EF Core, outbox, projector, SpiceDB adapter, seeding, recovery
src/Poc.Hosting   tokens, error answers and tracing, shared by the two below
src/Poc.Api       endpoints, the enforcement filter, the deploy and registry commands
src/Poc.AuthzClient  the client library for those programs, and the platform service's contract
src/Poc.AuthzService  the platform service that other teams' programs call (port 5070)
src/Poc.Shipping  a second team's service, for parcels (port 5081)
src/Poc.DevIssuer the stub token issuer
web/              the React client, its generated API types, and the Playwright journeys
tests/            unit + architecture tests, and integration tests against a real SpiceDB
scripts/          the dev SpiceDB helper, the published-build runner, the Compose checks
```

## Known limits

- **Memory datastores in demo mode.** A restart of SpiceDB or the API loses all data by design; the system rebuilds the seed
  scenario. Preserve mode keeps it, with the limits listed under [Keeping data](#keeping-data-preserve-mode).
- **No real directory.** Users come from the seed scenario, or from the bootstrap command; there is no sign-up, invitation, time-bound grant or billing.
- **Docker images are unverified** (see above).
- **The client bundle is not code-split** and there is no response compression or caching: this is a demonstration, not a
  tuned service.
