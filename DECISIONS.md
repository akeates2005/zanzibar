# Decisions

Choices made where PRD.md is silent or where the environment forced a deviation. One line of reasoning each (PRD rule 1).

## Deviations from the PRD (agreed with Andrew, 2026-11-12)

| # | PRD says | We do | Reason |
| --- | --- | --- | --- |
| D1 | .NET 10 (LTS) | **Resolved 2026-11-20: target `net10.0`.** Until then, `net9.0` | Only SDK 9.0.119 was installed at first, and Andrew chose .NET 9 rather than install .NET 10. SDK 10.0.115 was installed on 2026-11-20 and the project moved; it took more than a `TargetFramework` change (see ".NET 10 upgrade" below). |
| D2 | SpiceDB in Docker, Testcontainers, Compose | Native `spicedb` binary (memory datastore) for Phases 1-4 | Docker is not installed in this WSL environment. Andrew chose a native binary for now. |
| D3 | Phase 5 Playwright against Compose; Phase 6 "`docker compose up` from a clean clone" | **Resolved 2027-01-01: passes in CI.** Until then, blocked by the lack of Docker | Cannot be accepted without Docker. `docker-compose.yml` can be written and reviewed but not run. Phases 5-6 stay open on those criteria. **2027-01-01:** the CI `compose` job did this on GitHub, from a clean checkout with no workaround (see "CI on GitHub Actions"). |
| D4 | "Lookups page through the cursor until exhausted" (Ports) | `LookupResources` pages through the cursor; `LookupSubjects` reads one unpaged stream | SpiceDB v1.57.1 rejects `optional_concrete_limit` on LookupSubjects (`Unimplemented: concrete limit is not yet supported`), so cursor paging cannot be used. Verified directly against the engine: unpaged LookupSubjects returned all 1500 of 1500 subjects (no 1000 cap, unlike LookupResources). Raised under PRD rule 2 and agreed by Andrew 2026-11-12. Revisit if a permission could have tens of thousands of holders or when the engine adds concrete limits. |
| D5 | Pause scenario: "SpiceDB container is paused and Alice creates a wallet: 202 with the pending flag" | With the engine unreachable **before** the request, a create is **503**; **202** is returned only when the engine fails **after** the permission check and before the tuple write | The PRD's own rules make the literal scenario unreachable: every request first checks the caller's permission through the engine, fully consistent, and a failed check never falls back to allow (rules 3 and 5), so a paused engine fails that check and the request is refused with 503. Rather than weaken fail-closed, I implemented 202 for the window the PRD's design genuinely allows and test both paths for real: the engine process is frozen with SIGSTOP (503, bounded by the deadline, nothing created, reads fail closed too, recovery on thaw), and an injected write failure after the check gives 202, invisible until the background worker catches up, then visible, with reconciliation reporting no drift. Raised under PRD rule 2 and resolved by Andrew's standing delegation of design authority (2026-11-12). |
| D6 | Phase 5 exit: "The five Playwright journeys pass against Compose" | **Resolved 2027-01-01: all ten journeys pass against Compose in CI.** In `verify.sh` the five journeys pass against the **native stack** (SpiceDB, stub issuer, API, built client) in the installed Google Chrome; Playwright starts and stops all four processes and never reuses a running one | Docker is unavailable (D2, D3), so Compose cannot run. The journeys, the browser and every process are the real ones; only the way the four services are started differs. Running them against Compose once Docker exists is a change to `playwright.config.ts`'s `webServer` block, not to any journey. **2027-01-01:** that change is made (`npm run e2e:compose`); see D3. |
| D7 | Phase 6 exit: "`docker compose up` from a clean clone reaches a working application with no manual step" | **Resolved 2027-01-01: passes in CI.** Before that: the Dockerfiles and the full Compose file are written and pass static checks, and everything about them except the container runtime is exercised natively, but no image has ever been built or run | Docker is unavailable (D2, D3). What *is* proven: `scripts/check-compose.py` enforces the file's invariants (localhost-only ports, pinned SpiceDB, telemetry off, no baked secrets, non-root images, the API's authority equal to the name tokens carry), and `npm run e2e:published` runs ten browser journeys against the same `dotnet publish` output the image contains, serving the built client, in Production, with every setting from the environment and the issuer reached by a different name than its tokens carry. What is **not** proven: that the images build, that the base-image tags resolve as expected on the target, that the container user can read its files, and that service start order and networking behave. These are the first things to check when Docker is available. **2027-01-01:** the CI `compose` job did this on GitHub, from a clean checkout with no workaround (see "CI on GitHub Actions"). |
| D8 | Object types `domain`, `wallet`, `subscription`; the API names the object in the path (`/access/{type}/{id}/grants`, `/{parentType}/{id}/children`) | **`commerce/domain`, `commerce/wallet`, `commerce/subscription`**; the API names the object in the query string (`/access/grants?type=&id=`, `/children?type=&id=`) | Agreed with Andrew on 2026-11-17, as preparation for a shared, multi-team engine. Access values are unchanged; the matrix cells are renamed, not altered (PRD rule 4). See "Team-prefixed object types" below. |
| D9 | Groups is a screen of its own at `/customers/{id}/groups` and `/platform/groups` (Screens table), reached by a link | Groups is a **tab** on the customer and on the platform, beside Details and Access, at `/resources/customer/{id}/groups` and `/resources/platform/main/groups`. The PRD's URLs redirect there and keep `?group=` | Asked for by Andrew on 2026-11-19. The screen's content and its permissions (`view` on the owner; edit controls need `manage`) are unchanged. See "Groups as a tab" below. |
| D10 | "Restart behaviour" (the API wipes and reseeds at start-up) and "Start-up and reconciliation" (start-up writes the schema and deletes all relationships; schema loss triggers a rebuild) | **Demo mode, the default, does exactly that. Preserve mode does none of it:** it never wipes, seeds or writes the schema, and it stops serving instead of rebuilding when a store is lost | The PRD's reason is that both stores are in memory. Real data needs the opposite. Andrew chose on 2026-12-30 that a mismatch leaves the API unready with the reason, and that a one-off command creates the first administrator. See "Preserve mode" below. |
| D11 | "Structural tuples are written by the projector from outbox events. [...] No other code writes to SpiceDB" (Tuple lifecycle) | **For this application's own types, exactly that. Another team's structural tuples are written by the platform service,** straight to the engine, when that team's program asks | Andrew chose on 2027-01-02 to build shipping on the platform service. The projector reads this application's outbox, and another team's objects are not in it. The service checks the registry and the same-customer rules on every write. See "Second team: shipping and parcels" below. |

The integration test fixture will sit behind an interface so it can start a native SpiceDB process now and swap to Testcontainers later without changing tests.

## Tool versions (checked against upstream on 2026-11-12, per PRD rule 3)

| Tool | PRD cites | Latest stable | Pinned | Notes |
| --- | --- | --- | --- | --- |
| SpiceDB | v1.54.0 (pkg.go.dev link) | v1.57.1 (2026-11-10) | v1.57.1 | Installed to `~/.local/bin/spicedb`; sha256 verified against the release `checksums.txt`. |
| zed | "zed 1.0" | v1.2.1 | v1.2.1 | Installed to `~/.local/bin/zed`; sha256 verified. |
| Authzed.Net | 1.5.0 | 1.6.0 | 1.6.0 (to confirm when the adapter is built) | net8.0 target; depends on Grpc.Net.Client 2.80.0 and Google.Protobuf 3.34.1. API names are still unverified against a compiled build. |

## Environment

- git repository initialised in place on `main`.

## Phase 1 decisions (PRD silent)

- **SpiceDB telemetry off.** SpiceDB reports usage to `telemetry.authzed.com` by default, and checks for new releases. Every invocation (native script, Compose) passes `--telemetry-endpoint=` and `--skip-release-check=true`. A proof of concept should make no unrequested outbound calls.
- **No Compose healthcheck on SpiceDB.** `spicedb` has no health-probe subcommand and I have not confirmed one is available in the image. The API waits for SpiceDB at start-up (PRD), so a container healthcheck is not needed. **Changed 2027-01-02:** see "Container images and healthchecks".
- **Compose holds only SpiceDB in Phase 1.** `api`, `issuer` and `web` services need Dockerfiles that arrive in Phases 4-6; adding them now would break `docker compose config`. The file binds SpiceDB to 127.0.0.1 only.
- **`verify.sh` reports skipped stages explicitly.** A skip is listed in the summary and is not a pass. Skips for .NET and web stages are removed as those phases land, at which point their absence becomes a failure.
- **Matrix presence guard.** `verify.sh` checks that each of the 70 PRD matrix cells is asserted by name, because a count threshold let a thinned matrix pass. Values are checked by `zed validate`.
- **Extra assertions beyond the matrix.** `validation.yaml` adds 18 assertions (9 true, 9 false) under separate comments, covering group membership, nested groups, support reaching a subscription, wallet `create_subscription`, customer `delete` being platform-admin only, and cross-customer isolation. They are derived from the schema's stated rules and do not alter any PRD matrix cell.
- **`validation.yaml` is generated once, then hand-owned.** The generator was a throwaway script; the YAML is the source of truth from here.
- **Validator confirmed able to fail.** Flipping a matrix assertion and weakening a schema rule each made `zed validate` and `verify.sh` exit 1 (tested on scratch copies).
- **Native SpiceDB helper.** `scripts/spicedb-local.sh start|stop|status` runs the pinned binary with the memory datastore; it is the stand-in for Compose (D2).

## Phase 2 decisions (PRD silent)

- **Solution shape.** `Poc.sln` with `src/Poc.{Domain,Application,Infrastructure}` and `tests/Poc.{UnitTests,IntegrationTests}`. `Directory.Build.props` sets `net10.0` (`net9.0` until 2026-11-20, D1), nullable, implicit usings, warnings as errors and `AnalysisLevel=latest-recommended` for every project. Architecture tests live in `Poc.UnitTests/Architecture` because the PRD layout has only two test projects.
- **Extra port `ISchemaStore`.** The PRD lists a "schema writer" in Phase 2 and a health probe that reads the schema, but names no interface. `ISchemaStore { WriteAsync, ReadAsync }` returns `null` from `ReadAsync` when the engine holds no schema (SpiceDB answers `NotFound`), which is the signal for the schema-loss recovery in Phase 6.
- **One exception for every engine failure.** Every `RpcException` (unreachable, deadline, bad key, rejected request, per-item bulk error) becomes `AuthorizationUnavailableException` carrying the original as `InnerException`. The PRD names only "failure"; collapsing them guarantees there is no branch that can fall through to allow. Caller cancellation stays `OperationCanceledException`.
- **Wrong preshared key returns `PermissionDenied`** (observed on v1.57.1), not `Unauthenticated`. Tests assert the observed code.
- **Conditional results count as denied.** The schema defines no caveats, so none are expected; if one ever appears it fails closed.
- **`LookupResources` page size defaults to 500**, below the engine's default 1000-result cap (`--max-lookup-resources-limit`). The option is validated to 1..1000. The cap is real: a 1200-resource lookup is a test, and the pager is mutation-tested (stopping after page one fails 3 tests).
- **Delete loops over partial deletions** (1000 per request, partial allowed) until the engine reports `Complete`, and throws if a partial response deletes nothing, so it cannot spin.
- **`RelationshipFilter` requires a resource type** so an unconstrained delete cannot be built by accident. Start-up wipes one object type at a time.
- **Empty `WriteAsync` throws `ArgumentException`.** There is no ZedToken to return for no write; callers (the projector) must not make one.
- **Plain HTTP to SpiceDB is refused unless `AllowInsecureTransport` is set**, so the preshared key is never sent in clear by accident. Local development and the Compose network set it.
- **Permission constants layout.** One `static class {Type}Schema` per object type in `Poc.Application.Authorization.Schema`, each with `Type` plus nested `Relations` and `Permissions` classes. A unit test parses `authz/schema.zed` and fails on any difference in either direction (mutation-tested both ways). The suffix avoids clashing with Domain aggregate names.
- **Observability groundwork.** Each engine call opens an `ActivitySource` span (`Poc.SpiceDb`), and each check logs subject, permission, resource, result and duration at debug level. No token is ever logged.
- **Integration test host.** `ISpiceDbHost` is implemented by `NativeSpiceDbHost` (free loopback port, memory datastore, telemetry off). Tests share one engine and isolate themselves with unique ids. A missing `spicedb` binary fails the run; it never skips. A Testcontainers host can replace it without touching tests (D2).
- **Test naming.** CA1707 (underscores in names) is disabled for `tests/` only, in `.editorconfig`, so test names can read as sentences.
- **Gate checks proved able to fail.** Each of these was broken on a scratch copy and made `verify.sh` exit 1: a failing unit test, a formatting violation, a constant missing from the schema, a schema permission with no constant, `Authzed.Net` referenced from Application, and a pager that stops early.

## Phase 3 decisions (PRD silent or ambiguous)

**Domain and persistence**
- **`CustomerDomain`, not `Domain`.** A type named `Domain` inside the `Poc.Domain` namespace is ambiguous with the namespace itself. The table is still `Domains` and the events are still `DomainCreated`/`DomainDeleted`.
- **Ids are validated** to `^[a-z0-9][a-z0-9_-]*$`, at most 128 characters (`EntityId`). Ids are used verbatim as database keys and tuple object ids with no translation layer (PRD), so a user-supplied id such as `a#member` or `*` must never reach a tuple. This is stricter than the engine's own rule, on purpose.
- **Audit columns.** `CreatedAt`, `CreatedBy`, `RowVersion`, `AuthzToken` are on Customers, Domains, Wallets, Subscriptions and Groups. `Users` is a directory, not a business table, and has none. `GrantAudit` gains a `SubjectRelation` column (`member` for `group#member` subjects), which the PRD's column list lacks but the tuple needs.
- **Foreign keys use Restrict.** FK failures arrive from SQLite as extended code 787 on insert but as plain error 19 ("FOREIGN KEY constraint failed") for `ON DELETE RESTRICT`; both map to `ConflictException`.
- **No application-level write gate on SQLite.** The PRD warns that shared-cache SQLite allows one writer at a time. Tested empirically: 40 concurrent writers + readers pass in the suite, and 300 + 300 passed five times in a row as an ad-hoc stress run, with no `database table is locked` errors (Microsoft.Data.Sqlite waits on SQLite's unlock notification). The rule "never hold a transaction across a SpiceDB call" is still observed.
- **`AuthzToken` is stamped with `ExecuteUpdate`,** so a stamp never bumps `RowVersion` and cannot conflict with a user's edit. A stamp failure after a successful grant is logged, not surfaced: the tuple is already written.
- **Reset deletes rows** (children first, identity counters reset) instead of dropping tables, so the keep-alive connection and schema are untouched.
- **Seed values the PRD leaves open:** product names, quantities and balances are invented; user emails use the reserved `zanzibar.example` domain.

**Outbox and projector**
- **Attempts count only failures a retry cannot fix.** The PRD says a message "that fails five times" is left unprocessed, but its own pause scenario (SpiceDB paused, then unpaused) needs messages to survive any outage. `AuthorizationUnavailableException.IsTransient` (gRPC `Unavailable` or `DeadlineExceeded`) distinguishes the two: an outage records `LastError`, stops the flush to keep order, and never increments `Attempts`; a rejection (bad request, bad key, unknown event) increments it. Tested with a 12-flush outage.
- **A failed message blocks later messages for the same object** (its `Target`), within the flush and afterwards; other objects proceed. A dead message (5 attempts) stays unprocessed and visible through `IOutboxInspector` for the System screen. There is no per-message retry yet; the System reset rebuilds both stores.
- **`Attempts` also counts the successful attempt,** so a processed message shows `Attempts = 1`.
- **Uninterpretable messages** (unknown type, bad payload) fail visibly like any other; they are never skipped.
- **Order within a flush** is sequence order; only one flush runs at a time (semaphore), and the start-up reset takes the same gate (`RunExclusiveAsync`) so the background worker cannot project into a store that is being rebuilt.
- **Default grant condition.** The PRD says "when the creator lacks `admin`". The policy grants `operator` when the creator holds neither `admin` nor `change_quantity`, which equals the PRD rule on first processing and makes a replayed message a no-op instead of writing a second audit pair. Seed and other system-made subscriptions get no default grant (there is no real creator).
- **Subscription creation by a non-admin spender** is the only creation with a default grant, as the PRD states.

**Access Management**
- **`Actor.System` is the only authorisation bypass** and exists for the seeder and the default-grant policy. It skips the engine permission check but not the service rules or the audit. `Actor.ForUser("system")` throws, so a token cannot claim it; the API will build actors only through `ForUser`.
- **Permission is checked before validation,** so an unauthorised caller learns nothing from a validation message. A user granting on a non-existent object gets 403, not 404, for the same reason; the system actor gets `NotFound`.
- **Revoking a platform group's grant is also restricted to platform administrators,** matching the PRD rule for granting. The PRD is silent on revoke; the conservative reading avoids a customer admin removing platform support access.
- **The cycle check is a relation check** (`group:B#member` with subject `group:A#member`), as the PRD specifies. It is the one place a relation is checked rather than a permission, because `group` has no permission equal to membership.
- **Group create/delete do not check permissions inside the service;** the endpoint filter does (`create_group` on the owner, `manage` on the group), as for every create and delete route. Grants and membership changes check internally, as the PRD's grant sequence requires.
- **Application has no logging dependency,** so grant/revoke logging goes through an `IAccessLog` port implemented in Infrastructure at information level (user ids and objects only).
- **The audit store uses its own `DbContext`,** so an audit write can never commit another command's half-finished changes.

**Reconciliation and start-up**
- **Grants are out of scope for reconciliation.** It covers parent and owner references only (PRD); a test pins that boundary.
- **Objects with unprocessed outbox messages are skipped** and counted in `SkippedPending`, because their tuples are in flight. The pending set is read before the expected set so an object created in between is skipped, not misreported.
- **Start-up waits for the engine** (500 ms polling, 60 s default). A transient failure is retried until the timeout (`TimeoutException`); a non-transient one (wrong preshared key) fails at once.
- **Start-up leaves the system not ready on any failure** and the next run recovers; concurrent runs are serialised.
- **Carry-over for Phase 4:** deleting a customer that still owns groups should be refused with 409 like other deletions with children, because a group's owner edge would otherwise dangle. The PRD lists only domains, wallets and subscriptions as children.

**Quality gates added**
- Architecture: only the projector, `AccessService`, reconciliation, the start-up reset and the adapter may depend on `IRelationshipStore` (PRD rule 6); a deliberately added rogue writer fails the test.
- Fitness: every domain event has a tuple mapping and survives the outbox round trip; the grantable-relations table equals the schema's non-structural relations.
- Mutation-checked on scratch edits (all caught, all restored): transient failures counting as attempts, a move that forgets the old parent, group deletion skipping subject cleanup, rule 1 disabled, the cycle check disabled, the default grant disabled, grants skipping the permission check, reconciliation ignoring unexpected tuples, the outbox not written with the aggregate, a seed grant omitted, the row version not bumped, and a per-item bulk error read as "deny".

## Phase 4 decisions (PRD silent or ambiguous)

**Shape of the API**
- **Type names in routes are singular** (`/api/access/{type}/{id}/grants`, `/api/{parentType}/{id}/children`, `type=wallet`) because they are object-type names shared with the schema; collection routes keep the PRD's plurals (`/api/customers/{id}`). `{type}` accepts only `platform`, `customer`, `domain`, `wallet`, `subscription`; groups have their own routes.
- **No-view means 404 on creates too.** A create route checks `view` and the create permission on the parent (PRD rules 3 and 4). So `POST /api/customers` is 404 for a user who cannot view `platform:main` (Alice, Frank) and 403 `create_customer` for one who can (Sam).
- **Malformed ids and unknown types are 404 without asking the engine.** `ResourceLocator` rejects anything `EntityId` would reject, so a path such as `a%23member` or `%2A` never reaches the engine as a tuple.
- **Revoke names its grant in the query string** (`DELETE …/grants?relation=&subjectType=&subjectId=`, and `DELETE …/members?type=&memberId=`), so no client or proxy has to send a body on DELETE. A group grantee is `{type: "group", id}` in the API; the service turns it into `group#member`.
- **Two checks cannot be declared in metadata** because the second object is in the body: a wallet move's target domain (`create_wallet`) and the explorer's resource (`manage_access`). The route declares what it can (`move` on the wallet; `HandlerChecked` for explain) and the handler checks the rest through the same `ResourceAccess` rule, so the 404/403 logic exists once. A test lists the handler-checked endpoints, and another proves each refuses.
- **Write responses.** Create returns 201 with the object and its permission map; delete returns 204; move and create return 202 `{id, authorisationPending: true}` when authorisation could not land. Renames, top-ups, quantity changes and cancellation raise no authorisation event, so they never return 202.
- **Object responses carry `ancestors`** (root first): ones the caller cannot view have `id: null` and `viewable: false`, so a client can label but never link (PRD open question 2, default yes). The tree uses the same shape.
- **Customer viewers see an empty children list, not a 404,** when they can view the parent but nothing under it.
- **The user directory returns emails to any signed-in user** (PRD open question 7 default). Emails are never logged.

**Security**
- **One enforcement filter on the `/api` group; no declaration means refusal (500), never allow.** Filters are not endpoint metadata, so the filter's presence is proven by behaviour: every `/api` route returns 401 anonymously, and every resource route returns 404 for a user with no access, aimed at real seeded objects of the right type. A second sweep proves a view-only user gets 403 naming the declared permission on every mutating route.
- **Only `/health` and `/openapi/{documentName}.json` are anonymous,** and a test pins that list. The API description contains no data.
- **Token validation:** signature, issuer, audience and lifetime, 30 s clock skew, claims kept as issued (`MapInboundClaims = false`). The `extension_userId` claim must be present, a valid id, and not `system`, checked at validation (401) and again when the caller is resolved. `sub` is never a fallback (tested with a token whose `sub` says `priya`). Tokens claiming roles or groups gain nothing (tested).
- **No internal detail reaches callers.** Engine failures are a generic 503 with `Retry-After`; unexpected errors are a generic 500 with a trace id; the exception is logged, never echoed.
- **While start-up or a System reset rebuilds the stores, `/api` returns 503 with `Retry-After`** (a readiness gate), so nothing reads a half-built database. `/health` reports not ready.
- **The API has no default preshared key** (PRD rule 8: the development default lives in Compose only). `Authentication:Authority` is mandatory and start-up fails without it.
- **Start-up runs in a hosted service that retries every 5 s,** so the API can come up before SpiceDB does.

**Architecture**
- **`IRelationshipReader` split from `IRelationshipStore`.** `AccessQueryService` (grant listings, group detail) only reads tuples; giving it the reader means it cannot write one. The architecture test's writer allow-list is unchanged, and a new test asserts the read side does not depend on the store.
- **The stub issuer and the seeder share `SeedUsers`** (in `Poc.Domain`, which references nothing), so they cannot disagree about who exists. The issuer refuses to start outside Development, binds loopback by default, and its `TokenFactory.Issue` (used by tests to mint tokens a user could never get) is never exposed over HTTP.
- **`/health` reads the schema on every probe** (PRD) and reports `ok`, `schema-missing` or `unreachable`; automatic recovery from schema loss is Phase 6.
- **Explain returns the engine's trace** (this SpiceDB version does return one), flattened to at most 500 nodes. The trace names objects on the resolution path; it is available only to holders of `manage_access` on the resource.
- **Dockerfiles and the `api`, `issuer` and `web` Compose services are deferred to Phase 6** (Docker is unavailable; D2, D3).

**Quality gates added**
- **Fitness function: no drift after every HTTP test.** `ApiTestBase` flushes the outbox and runs reconciliation when each test ends and fails the test if the stores disagree (the PRD's "reconciliation reports no drift after the full integration run", asserted continuously). Proven able to fail with a throwaway test that deleted a tuple.
- **The OpenAPI document must describe exactly the routes the application has,** with unique operation ids and the bearer scheme.
- **Mutation-checked (all caught, all restored):** no-view answered 403, missing permission treated as allowed, the enforcement filter removed, audience not validated, `sub` accepted as a fallback, the readiness gate removed, engine failure mapped to 404, children and the tree showing what the caller cannot view, deleting a customer that owns groups, cross-customer moves, the explorer and the grant listing skipping their checks, and a move skipping `create_wallet` on the target.
- **Test harness hygiene.** A mutation round left two orphaned SpiceDB test engines. Causes found in the harness: xunit never calls `DisposeAsync` when `InitializeAsync` throws, and a crashed or aborted test run leaves children behind. Fixed: `ApiHost` and `PocHost` dispose what they started when start-up fails, and `NativeSpiceDbHost` keeps a registry of live engines that a process-exit hook kills. Both were proven with throwaway tests (and the reaper shown to matter: without it one engine survives). `verify.sh` now has a stage that fails the gate if any test engine (identified by `--metrics-enabled=false`) is still running.

## Phase 5 decisions (PRD silent or ambiguous)

**Tooling**
- **TypeScript is pinned to 5.9, not the current 7.x.** `typescript-eslint` supports TypeScript below 6.1 and `openapi-typescript` needs 5.x, so 7.x would break lint and type generation. Revisit when both support it. Everything else is current: React 19.3, Vite 8, Mantine 9, TanStack Query 5, React Router 7, ESLint 10, Vitest 5, Playwright 1.65.
- **`npm audit` reports 10 moderate findings, all dev-only:** a `minimatch` denial-of-service reached through ESLint's own glob handling on our repository's files. `npm audit --omit=dev` reports 0, so nothing in the shipped bundle is affected. Accepted; cleared by upgrading ESLint when a fixed `minimatch` is available.
- **Strict everywhere:** TypeScript `strict`, `noUncheckedIndexedAccess`, `verbatimModuleSyntax`, no unused locals or parameters; ESLint `strictTypeChecked` and `stylisticTypeChecked` plus the React hooks rules, `--max-warnings 0`. The lint caught real issues (refs read during render, loose `||` on strings). Generated `schema.ts` is excluded from lint only.
- **The bundle is not code-split** (660 kB, advisory warning only). Routes are few and this is a proof of concept.

**The API contract**
- **`web/openapi.json` is committed and is the contract.** `OpenApiContractTests` fails if it differs from what the running API serves (run it with `POC_UPDATE_OPENAPI=1` after an intentional change), and `verify.sh` fails if `web/src/api/schema.ts` differs from what `openapi-typescript` generates from it. API types are generated, never hand-written (PRD). Error shapes are in the document: every `/api` operation describes its 400/401/403/404/409/422/503 as an RFC 9457 `Problem` carrying `permission` or `code`.
- **API additions the UI needed:** `GET /api/me` now returns `platformPermissions` (drives the System link, platform groups and "New customer"); `GET /api/access/{type}/{id}/grantable-groups` returns exactly the groups the service rules allow, because a domain admin such as Bob cannot view the customer's group list and would otherwise be offered none; group detail returns the caller's `permissions` so edit controls can be disabled; the explain trace is a **flat pre-order list with a depth**, because the generator turned the recursive type into a nullable type plus a numbered copy that no client wants.
- **A platform page exists** (`/resources/platform/main`) though the PRD's screen list omits it: platform-wide roles are granted on `platform:main`, so its Access tab needs somewhere to live.

**Client design**
- **The token lives only in memory, inside an API client bound to it.** `createApi(token)` captures the bearer token, so a query cached under one user's key could only ever have been fetched with that user's token. Tests assert that no storage or cookie ever holds it. Only the chosen user's *id* is remembered (localStorage), as a demo convenience.
- **Every query key starts with the user id; switching cancels in-flight queries, replaces the session and clears the cache.** After every successful command *all* of the current user's queries are invalidated, which is coarser than the PRD's list (tree, object, access data) but cannot forget a part of it. A 401 (the one-hour token expired) triggers one re-issue and a refetch.
- **Disabled, not hidden.** `ActionButton` shows a missing permission as a disabled control with a tooltip naming it (the tooltip sits on a wrapper because a disabled button gets no pointer events). A cancelled subscription blocks Change quantity and Cancel with its own reason. The permission map only enables controls; the server never trusts it, and a journey proves a direct API call is refused with 403 naming the permission.
- **The tab, nav links and pickers follow the PRD's visibility rules:** the Access tab only for `manage_access`; System and Platform groups only from `platformPermissions`; the Explorer link is always shown and its screen reports a refusal in place. The group picker uses the server's grantable list; nested-group choices are limited to the same owner.
- **Ancestors the user cannot view are plain text and merge by (type, name).** The API gives the client nothing else about them (PRD open question 2), so two different unviewable customers with the same name would show as one label.
- **The user switcher is a native select** (instant, and reliable under test); the searchable user picker uses Mantine's `Select` with server-side search and client filtering turned off.
- **Move targets are narrowed client-side** to other visible domains under the same customer; the server remains the only judge (it also needs `create_wallet` on the target and refuses cross-customer moves with 422).

**Found by the journeys, fixed**
- **The API read its schema relative to the working directory,** so under `dotnet run` from another directory (or a container with a different `WORKDIR`) start-up never wrote the schema and the API stayed unhealthy forever. A relative `Poc:SchemaPath` now resolves against the application's base directory, where the build copies the schema.
- **A number field rejected normal input.** Mantine reports `250.50` as a string, which the dialogs treated as "not a number", leaving the Top up button disabled. One tested helper (`toNumber`) now reads both forms.
- **Two bugs in my own journey helper, caught because an assertion looked vacuous:** an init script reset the remembered user on every navigation, silently signing the page back in as someone else. `openAs` now seeds the user only on first load, and `switchTo` waits until the shell shows the new person.

**Quality gates added**
- `verify.sh` runs, for the client: generated-types freshness, `tsc --noEmit` (strict), ESLint, Vitest (43 tests: tree building, move targets, problem handling, the permission-aware button, session and token handling, the browser's label-versus-link rule), the production build, and the five Playwright journeys in Chrome. The hygiene stage now also fails if the end-to-end stack leaves a SpiceDB, API or issuer process running, with patterns anchored to the executable so the invoking shell can never match.
- **Mutation-checked on scratch edits (all caught, all restored):** actions ignoring permissions (2 unit tests and 3 journeys), unviewable ancestors rendered as links (a journey, then a unit test added because only the slow journey caught it), and a stale generated-types file.

## Phase 6 decisions (PRD silent or ambiguous)

**Schema-loss recovery and health**
- **One recovery path, two triggers.** `SchemaRecovery.ProbeAsync` reads the schema; if it is gone *while the system believes it is ready*, it marks the system unready, runs the full start-up sequence again in the background (retrying every 5 s until it succeeds) and logs the reset at warning level. The health probe calls it (as the PRD says) and so does `EngineWatchdog` every 10 s, so recovery does not depend on anyone asking for health. A missing schema while *not* ready (start-up, a System reset) is expected and triggers nothing; a test proves a deliberate reset is not mistaken for loss.
- **What recovery costs:** both stores are rebuilt to the seed scenario, so changes made since start-up are lost. The PRD accepts this (both stores are in memory and only a joint rebuild keeps them aligned); the log line says so.
- **Fail closed throughout.** Between the engine restarting and the rebuild finishing every answer is a 503; tests hammer the API through a real engine restart and assert it never returns a wrong deny or a stale allow. If the rebuild itself fails it is retried, not abandoned.
- **Fault injection grew** to the shapes real failures take: a response lost *after* the write landed (replay must be harmless and burn no attempt), a multi-step plan (group deletion) that breaks part way, an engine that flaps at 50% with a fixed seed, a burst of concurrent creates during an outage, default grants applied exactly once on recovery, and a real engine freeze and restart.

**Observability**
- **Every check's debug log now carries the request's trace id,** so a log line joins its trace. Spans come from an `ActivitySource` (`Poc.SpiceDb`, a span per engine call, errors marked) exported through OpenTelemetry alongside the ASP.NET span. Health probes are not traced. Exporters are opt-in: OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, console with `Telemetry__Console=true`.
- **OpenTelemetry is on 1.15 deliberately.** 1.21 (the newest) pulls `Microsoft.Extensions.*` 11.0, which does not support net9.0; 1.13 (the newest on 9.0 dependencies) has three known advisories in the OTLP exporter, which the build's vulnerability audit rejected (warnings are errors). 1.15.3 is the first patched release and its 10.0 dependencies do target net9.0. `dotnet list package --vulnerable` reports nothing across the solution.
- **Framework request logging is forced to Warning in code.** ASP.NET logs the full URL, and the user search puts what someone typed (possibly an email address) in the query string, so with the default Information level an email would be logged. The filter is in code rather than configuration so a config change cannot undo it, and a test checks the effective level.
- **"No token and no email address is ever logged" is tested, not asserted.** A session that exercises successes, refusals, validation errors, bad tokens (carrying a marker string), an engine failure and recovery is run with every one of our own log categories, authentication, EF Core and gRPC captured at trace level; the test then searches everything for any issued token, JWT-shaped text, the marker, `zanzibar.example`, the SpiceDB key, and a token following the word Bearer.

**Deployment shape**
- **The API serves the built client** (the PRD's "static build served by the API container"), so there is no separate `web` service and the Compose app lives on **:5080**, not 5173. The fallback to `index.html` uses `{*path:nonfile:regex(...)}`: without `nonfile` the fallback route matches asset paths first and ASP.NET's static-file middleware, which skips any request that already matched an endpoint, never serves them (found by a failing test). The regex keeps `/api`, `/health` and `/openapi` out of the fallback so they stay JSON. The fallback declares its access (anonymous, no data) like every other endpoint.
- **Two settings make a container network work.** `Authentication:MetadataAddress` lets the API fetch discovery and keys from `http://issuer:5090` while `Authority` stays the public name tokens carry; and the stub issuer's discovery document points `jwks_uri` at the address the document was *requested* on, not at its public name. Both are tested with a public issuer name that does not resolve at all.
- **The API image runs in Production** with everything from the environment (nothing from `appsettings.Development.json`); the issuer image must run in Development (it refuses otherwise). Images run as the base image's non-root `app` user, use the floating `9.0` tags (to be pinned to a digest once they have been built), and bake in no secret. There are no container healthchecks: the runtime image has no curl, and `/health` is available to an orchestrator. **Changed 2027-01-02:** see "Container images and healthchecks".
- **No security headers or CSP are set** on the static client (Mantine injects inline styles, which would need a considered policy). Recorded as a known gap for anything beyond a demonstration. **Closed 2027-01-02:** see "Security headers on the web client".
- **The README's ten-minute demonstration is itself a test.** Its steps 2, 4, 5, 6 and 7 are Playwright journeys (`e2e/demo.spec.ts`), run against both the dev stack and the published build, so the script cannot drift from the application. Steps 1 and 8 need a person or a stopped engine and are covered by other tests.

**Quality gates added**
- `verify.sh` gains: the Compose/Dockerfile static checks (always run; proven able to fail on six planted defects), the published-build rehearsal (ten journeys against the production shape), and OpenTelemetry/vulnerability hygiene through the existing warnings-as-errors build.
- **Mutation-checked on scratch edits (all caught, all restored):** schema loss never triggering a rebuild, a missing schema reported as fine, `jwks_uri` using the public name, the SPA fallback swallowing API paths, SpiceDB calls not being spans, an email reaching a log, request logging left on, and the outbox marking a message done *before* the engine write.
- **A flaky test, found by running from a clean clone.** The first clean-clone `verify.sh` failed one tracing test that had always passed in the working tree. `ActivitySource`s are process-wide, so every test host in a test process also receives the spans of the hosts running in parallel; a test that found "the" server span by request path could pick up another test's request. Tracing tests now send a W3C `traceparent` with a trace id of their own, and find the server span as the one whose parent is the caller span they sent. That also surfaced that a first token validation makes the API call the issuer, and the trace context propagates, so the issuer's own server spans are part of the same trace (propagation works across the discovery and key fetch). The full integration suite was then run three times to look for other order- or timing-dependent tests: none.
- **A second harness race, found the same way.** `CapturingLoggerProvider.Entries` copied its `ConcurrentQueue` with a collection spread, which reads the count and then copies, so a log line arriving in between threw `IndexOutOfRange`; it only showed on the slower clean-clone run. It now uses `ToArray()`, the thread-safe snapshot. To look for others, the whole integration suite was run five times and then twice concurrently (halving the CPU each gets): 372 of 372 every time. Running `verify.sh` from a clean clone is now part of how a phase is closed, because it is slower and colder than a working tree and shakes out timing-dependent tests that never fail where they were written.

## Team-prefixed object types (D8, 2026-11-17)

Preparation for the production direction: one shared SpiceDB, with the platform team owning `user`, `platform`, `customer`
and `group`, and each app team owning its own resource types (see the 2026-11-15 design discussion).

**What was decided**
- **The shared types stay unprefixed; each team's types carry a one-level team prefix.** The PoC's business objects become
  `commerce/domain`, `commerce/wallet` and `commerce/subscription`. A type name is stored in every tuple, so adding a
  prefix after go-live means rewriting every tuple; starting with one costs a few characters. A prefix is the form SpiceDB
  documents for "multiple products within your organization", it makes "team X defines only `x/` types" a mechanical check,
  and it lets two teams each have a `wallet`.
- **Naming rule:** one prefix level, lowercase letters, digits and underscores, at least 3 characters per part. Observed
  on SpiceDB v1.57.1 on 2026-11-17: `bl/wallet` and `ab` are rejected (too short), `Billing/wallet` (uppercase) and
  `billing-wallet` (hyphen) are rejected, and `billing/sub/wallet` is accepted, but nesting is not used.
- **The API names an object in the query string, never in the path.** A path segment cannot carry `commerce/wallet`. The
  five access routes and the children route moved to the form `/access/audit` already used: `/access/grants`,
  `/access/grantable-groups`, `/access/effective` and `/children`, each with `?type=&id=`. A raw or `%2F`-encoded slash both
  resolve (unit-tested). Encoding the slash into the path was rejected: it depends on routing, the generated client and
  every proxy treating `%2F` the same way. `ResourceLocator.RouteTyped` was removed so a route-typed object cannot come
  back by accident.
- **The client has one catch-all page route, `/resources/*`.** `parseResourcePath` matches the path against the known types,
  so `commerce/wallet/uk-ops/access` and `customer/acme` both parse, and an object whose id is `access` is no longer
  mistaken for the Access tab. Links keep their shape (`/resources/{type}/{id}`).
- **Code names types through the schema constants.** Two API files had literal type strings (`ObjectViews`, the not-found
  messages); they now use `*Schema.Type`, and the unit-test schema parser accepts a prefixed definition name (a `\w+`
  pattern would have skipped them).

**Not changed, and needed for a central Access Management service**
- **The set of known types is still hard-coded** (`ResourceLocator.NamedTypes`). A central service would need every team's
  release to change and redeploy it; it should load the types from the deployed schema at start-up instead.
- **The grantable roles per type are a hand-written table too** (`GrantableRelations`). It feeds the Access tab's Role
  list (through `grantableRelations` in the grants response) and the server's `unknown_relation` check on grant, and a
  unit test keeps it equal to the schema's relations minus the structural ones (`parent`, `owner`, `member`). A central
  service cannot hand-maintain every team's roles. Two ways out: derive the list from the deployed schema at start-up
  using that same rule, which needs every team to agree which relation names are structural; or have each team declare
  its grantable roles as metadata beside its schema file, which the schema pipeline checks.
  - **Proposed answer (2026-11-17, not implemented): classify by subject type, not by name.** A relation is a grantable
    role when every subject it allows is a "people" type (`user`, `group#member`), and structural when it points at an
    object. In today's schema this gives exactly the hand-written table on every grantable type (`member` on `group` is
    person-shaped but groups are not grant targets; membership has its own command). It cannot drift: a team cannot add a
    structural relation that turns up as a role, because it points at an object. Teams agree only on the people types,
    which the platform already owns; a new kind of person (say `serviceaccount`) is added to that list once. The service
    can read subject types at start-up: `SchemaService/ReflectSchema` is in the SpiceDB v1.57.1 binary and in Authzed.Net
    1.6.0 (found in both binaries, not yet called); parsing `schema read` text is the fallback.
  - **A naming convention on top, enforced by the schema pipeline:** relations that point at objects use reserved names
    (`parent` for the hierarchy, `owner` for ownership); roles never use those names; every team resource type has a
    `parent`, so inheritance works the same way everywhere.
  - **Rejected, checked against SpiceDB v1.57.1 on 2026-11-17:** marking structural relations with an underscore (`_parent`
    and `parent_` are refused by the engine); a word prefix (`struct_parent` is accepted, but it lands in every tuple and
    arrow, and renaming means rewriting tuples); a doc-comment marker (comments survive a write and read-back, but nothing
    enforces them and it is not known whether `ReflectSchema` returns them); a reserved-name list alone (a convention
    nothing enforces).
  - **To adopt it here:** compute `GrantableRelations.For(type)` from the schema, and change the unit test to assert that
    the subject-type rule gives today's table.
- **Ids are still checked against this PoC's id format** (`EntityId.Validate`). Other teams' ids need SpiceDB's own id rules.
- **Cross-team references can cross customer boundaries.** In the 2026-11-17 namespace experiment, a `shipping/parcel`
  under customer C2, paid from a `billing/wallet` under C1, was viewable by C1's administrator through `payer->spend`.
  SpiceDB does not prevent this; each team's schema decides it. It needs a design rule, or a check in the schema pipeline,
  before teams reference each other's types.

**How it was done and checked**
- The mechanical rename (about 370 occurrences in 40 files) ran through a throwaway script that applied each pattern only
  if it matched an expected count taken from an independent `grep -o`, and wrote nothing otherwise; the full diff was then
  reviewed. Routes, the locator, the client routing and the constants were edited by hand. A follow-up search found what
  the patterns missed: wildcard filters (`domain:*`), three not-found messages and `verify.sh`'s schema read-back.
- The access matrix in `authz/validation.yaml` and the guard in `verify.sh` name the prefixed cells; all 88 assertions
  still pass with the same expected values.
- **Visible side effect: inherited grants are listed in a different order.** The API sorts them by source type name
  (`AccessQueryService.GrantsAsync`), so `commerce/domain` now comes before `customer`, and the Access tab shows a
  domain's administrators above the customer's. The order was always alphabetical by type, never by hierarchy; sorting
  nearest-ancestor-first would be the better order and is left as a separate change. **Changed 2027-01-02 (`zanzibar-tbs`):** the API now
  lists the nearest ancestor first, then by role and name, for every team's types. 3 deliberate breaks each failed a test.

**A third harness race, found by the full gate during this change (unrelated to it)**
- One `verify.sh` run failed a test because its engine could not bind its port (`bind: address already in use`).
  `NativeSpiceDbHost.FreePort` finds a free port and releases it before the engine binds it, so in a parallel run another
  process can take it in between (outbound connections draw from the same port range). Readiness was a bare TCP connect,
  which would also succeed against whatever process had taken the port.
- **Fix:** readiness now also requires the engine's own `grpc server started serving` log line (observed on v1.57.1; it
  is written only after the bind), and a randomly chosen port that is taken is retried on a new one, up to three
  attempts. A port the caller fixed (the restart tests) is never moved.
- **Proven by two tests that take the port on purpose** (`NativeSpiceDbHostTests`). Mutation-checked: with one attempt
  the retry test fails; with connect-only readiness both fail, the fixed-port test because the harness reported the
  thief's listener as a ready engine.

## Access model read from the engine (NEXT-STEPS step 3, first increment, 2026-11-18)

**What changed.** The object types a request may name (`ResourceLocator.NamedTypes`) and the grantable roles per type
(`GrantableRelations`) were hand-written tables. Both are gone. At start-up, right after writing the schema, the app calls
SpiceDB `SchemaService/ReflectSchema` (fully consistent) and derives an `AccessModel` from what the engine holds
(`src/Poc.Application/Access/AccessModel.cs`, adapter in `SpiceDbSchemaStore.ReflectAsync`). Access values are unchanged:
the derived table equals the old one exactly, asserted against the engine (`SchemaReflectionTests`) and in unit tests.

**The rules (decided under delegated design authority; refine the 2026-11-17 proposal above):**
- A **resource type** is `platform`, or a definition with a `parent` relation and a `manage_access` permission.
- A **grantable relation** is a relation *of a resource type* whose every allowed subject is `user` or `group#member`,
  with no wildcard and no caveat. Restricting it to resource types is what keeps `group#member` out: that relation is
  person-shaped, but groups take no grants (membership has its own command). The 2026-11-17 note says this; the
  `NEXT-STEPS.md` summary ("It does") left it out.
- **Wildcards and caveats are not roles** (fail closed): the grant command writes a concrete subject with no caveat
  context, so offering such a relation would produce grants that do not mean what the screen says.
- **Before the model is loaded it is empty**, so no named type resolves (404) and nothing is grantable (422). The API is
  not served before then anyway: `ReadinessMiddleware` answers 503 until start-up finishes. Recovery after schema loss
  reruns start-up, which reloads the model.
- **An injected singleton (`AccessModelSource`), not a static**: statics are shared across parallel test hosts.

**Observed on SpiceDB v1.57.1 with Authzed.Net 1.6.0 (spike and tests, 2026-11-18):** ReflectSchema returns every
definition with relations, their subject types (`optionalRelationName`, `isPublicWildcard`, `optionalCaveatName`) and
permissions, in declaration order; a wildcard and a caveated subject type are reported as such; an engine with no schema
reflects no definitions. The test suite's schema reader now also parses subject types, and a test proves it reads
`schema.zed` exactly as the engine reflects it, so engine-free tests can use it.

**Checked by mutation:** wildcards counted as people (unit theory fails), the adapter dropping caveats (the
private-engine reflection test fails), start-up not loading the model (start-up's seed grants are refused, so no API
test host starts; that run hung rather than failing fast and was stopped, with no processes left behind).

**Not done or not verified:**
- Still hard-coded elsewhere, so "add a type to `schema.zed`, no C# change" is **not yet true** at the API: the
  permission catalogue (`SchemaCatalog`, read from the C# constants), `AccessService.PermissionFor` (a switch per type),
  `AccessQueryService.InheritedRelations`, and `StartupSequence.ObjectTypes`. The model-level version is proven
  (`A_type_added_to_the_deployed_schema_appears_in_the_model...`, against a real engine).
- Ids are still checked with `EntityId.Validate`. The SpiceDB binary contains several id patterns, and which one governs
  object ids was not confirmed; they accept `*`, which the API must never accept as an object id.
- Not tested: whether ReflectSchema returns doc comments (`schema.zed` has none), and how relations with SpiceDB's
  expiration trait are reflected (this proto has no field for it).

## A new team's type works through the API and the Access tab (step 3, part 2, with step 4's engine walk; 2026-11-18)

**Agreed with Andrew on 2026-11-18:** keep step 3's Done-when as written. That needed step 4's engine walk, so step 4 is
unpaused and done here in part.

**What changed**
- **Hard-coded type lists removed, now read from the access model:** the permission catalogue (`SchemaCatalog`, deleted),
  `AccessService.PermissionFor` (now `manage_access`, which every resource type has by definition),
  `StartupSequence.ObjectTypes`, and `EventTupleMapper.AllResourceTypes`. A deleted group's grants are now removed from
  every type that accepts `group#member`, including other teams' types; with the old list they would have survived.
- **Engine walk (`ObjectHierarchy`):** whether an object exists, and its ancestors and root customer, now come from `parent`
  tuples in the engine instead of this app's database (`IDirectoryStore.DescribeAsync` and `ObjectInfo` are deleted). The
  grant command, the group picker, the grants view and the new Access endpoint all use the same walk. The scope rule is
  stated once (`GrantRules.IsGroupInScope`), and the picker filters through it.
- **New endpoint `GET /api/access/object?type=&id=`** (`manage_access`): the name (the id where this app has no record), the
  caller's permission map for the type, and the ancestors. **New client route `/access?type=&id=`** shows the existing
  Access tab for any type. Links to another team's object go there; links to this app's types go to their own pages.

**Decided under delegated design authority**
- A **resource type must also have `view`**: the endpoint filter checks `view` on every resource route (`PRD.md:293`), so a
  type without it would fail at the engine rather than be refused cleanly.
- An object **exists if it has exactly one `parent` tuple** (`platform:main` always exists). Two parents is corrupt data and
  is refused; a chain that breaks partway up stops there, so no customer scope applies (customer groups are refused,
  platform groups are still allowed).
- **Inherited access stays as the PRD defines it** (`PRD.md:379`: each ancestor's administrators, plus the platform's support
  subjects). It is not derived from permission expressions (ReflectSchema returns permission names only); an ancestor type
  with no `administrator` relation contributes nothing.
- **A group's owner is still checked in this app's database** (`CustomerExistsAsync`): customers are platform-owned
  records, and checking the engine there would turn the PRD's "pending" (202) during an outage that starts after the
  permission check into a 503 (D5).
- **If the model is not loaded, a grant reports "engine unavailable"** (503) rather than "takes no direct grants" (422).
- **The resource tree still lists only this app's types:** it intersects the engine with this app's tables (PRD rule 5).
  Another team's objects are reached by link or URL, not by browsing.

**Behaviour changes**
- **The engine fails between the permission check and the structure read:** the grant is refused with 503 and **no audit
  row**, because nothing was attempted. A failure at the tuple write itself still records a Failed row, as the PRD
  requires. The fault injector gained `WritesDown` so that the write-failure tests keep testing the write; a new test
  covers the structure-read case.
- **Order of a group's deletes:** they now run in ordinal type order. `A_group_deletion_that_breaks_part_way...` now fails
  the 7th of 7 deletes instead of the 4th, so it still checks a part-way failure after the nesting step.

**Proven**
- **`NewTeamTypeTests`:** the API runs `schema.zed` plus a `shipping/parcel` type that has no C# anywhere, and parcels exist
  only as `parent` tuples. The Access endpoint, grantable roles, inherited administrators, grant, effective access, revoke,
  the group scope across customers, and 404 for a parcel with no parent all work.
- **`ObjectHierarchyTests`:** the engine walk against a real engine.
- **`GroupScopeAgreementTests`:** for every seed object and group, the picker offers a group if and only if granting it
  succeeds, for priya and for alice.
- **Vitest:** the Access page for an unknown type, and link routing.
- **Mutation-checked:**
  - the scope rule always passing (caught by the agreement and parcel tests);
  - a missing parent counted as existing;
  - group deletes limited to resource types;
  - links always pointing at `/resources`.

**Not verified or not done**
- **No Playwright journey opens the Access page for another team's type in a browser.** The client part is proven by
  component tests only: the e2e stack runs the real `schema.zed`, and has no way to add a type or write a parcel's parent
  tuple.
- **Not tested:**
  - a deletion race: between this app deleting an object and the projector deleting its tuples, the engine still says it
    exists, so a grant could be written;
  - `ObjectHierarchy.MaxDepth`: the current schema cannot form a cycle.
- **Still to do in steps 3 and 4:**
  - the platform-admin condition is still written twice (`AccessService`, `AccessQueryService.GrantableGroupsAsync`);
  - ids are still checked with `EntityId.Validate`.

## Steps 3 and 4 finished: one platform-admin rule, and the engine's id rule for any team's type (2026-11-18)

**What changed**
- **The platform-admin condition is stated once.** `GrantRules.RequiresPlatformAdministrator` says which groups need one,
  and `GrantRules.IsGroupGrantableBy` combines it with the scope rule. `PlatformAdministrator` is the only place that
  asks the engine (`admin` on `platform:main`; the system actor counts as one). The grant command and the group picker
  both use them. The picker now always loads platform groups and lets the rule filter them.
- **Ids follow the engine's rule where the type can be any team's:** the query-string locator (`ResourceLocator.QueryTyped`,
  used by every `/api/access/*` route and `/api/children`) and the resource named in the explain body. The new
  `EngineObjectId` holds the rule. This app's fixed-type routes and its domain keep `EntityId`'s stricter rule.

**Decided under delegated design authority**
- **Two id rules, not one.** `EntityId` is stricter than the engine on purpose (its comment), and this app makes the ids
  of its own types, so it keeps that rule. Other teams' ids are not this app's to restrict: a central service that
  refused ids the engine accepts would make other teams' objects unmanageable.
- **`*` is refused** as a resource id, as the engine refuses it.

**Evidence: what SpiceDB v1.57.1 accepts as a resource id** (observed through the HTTP gateway, so the engine and not
zed's parser decided; zed rejects many of these strings client-side before sending them)
- **Accepted** for write and check: `A|b=c+d/e_f-g`, `UPPER`, `/lead`, `-lead`, `_`, `=`, and 1024 characters.
- **Refused:**
  - 1025 characters ("must be at most 1024 bytes");
  - `*` ("alphanumeric value is required");
  - `a.b`, `a:b`, `a#b`, `a@b`, `a b`, `é`, `a%2Fb`, and the empty string (regex mismatch).
- This matches `ObjectReference.object_id` in https://github.com/authzed/api/blob/main/authzed/api/v1/core.proto
  (`^(([a-zA-Z0-9/_|\-=+]{1,})|\*)$`, `max_bytes: 1024`). That is the main branch, not a tag pinned to v1.57.1, which is
  why the engine was tested directly.

**Proven**
- **`EngineObjectIdTests`:** every observed case, both ways.
- **`ResourceLocatorTests`:** ids the engine accepts but `EntityId` refuses resolve on the query locator and not on a
  fixed-type route. Ids the engine refuses resolve on neither.
- **`NewTeamTypeTests.Another_teams_id_needs_only_to_satisfy_the_engines_id_rule`:** a parcel with id `PCL|2026/0001+x=`
  works through the Access endpoint, grant, effective access and explain. An id with `:` gets 404.
- **Mutation-checked:**
  - the picker ignoring the admin flag (caught by `GroupScopeAgreementTests`);
  - the command never requiring a platform administrator (caught by the agreement test and
    `Rule1_a_platform_group_can_be_granted_anywhere_but_only_by_a_platform_administrator`);
  - the query locator using `EntityId` (caught by the locator and parcel tests);
  - explain refusing an engine-only id (caught by the parcel test);
  - the length limit one too high;
  - the regex ending in `$` instead of `\z`. A .NET regex ending in `$` also matches before a trailing newline, and the
    test caught it.

**Changed test**
- `ResourceLocatorTests.A_malformed_id_cannot_exist_so_it_never_resolves` asserted that the query locator refuses
  `Bad_Upper` and `-leading`. The engine accepts both, so that theory is split into ids the engine refuses (neither
  locator resolves them) and ids only the engine accepts (only the query locator resolves them).

**Not verified**
- **No browser test** opens the Access page for an id with `/`, `|`, `+` or `=`. The client builds that link with
  `encodeURIComponent` (`web/src/lib/resourcePath.ts:17`), but no test sends such an id through the router.
- **Subject ids are unchanged.** User and group ids in a grant body are not format-checked. They must be present
  (`Results2.Require`), and a grant needs the user or group to exist in this app's database (`AccessService`).

**A third harness race, found under load**
- **How it showed up:**
  - The changed classes passed 3 times in a row. Then the whole suite ran alongside a second copy, and one test failed
    after 1 ms (`GroupScopeAgreementTests`, priya). Its message was filtered out of the log, so its cause is inferred,
    not observed.
  - Two more paired runs passed.
  - Three suites at once, three times, gave 2 failures in 9 runs (`SystemApiTests`, two different tests). Both were
    `address already in use` from the stub issuer's `StartAsync` in `ApiHost`.
- **The cause** is the one fixed for the engine on 2026-11-17. `FreePort` releases the port before the issuer binds it,
  and the issuer never got the retry. It cannot bind port 0 instead, because its own URL goes into the tokens before it
  starts.
- **The fix:** `ApiHost.StartIssuerAsync` retries a taken port on a new one (3 attempts), as `NativeSpiceDbHost` does.
- **Proven:**
  - `ApiHostIssuerPortTests` takes the first port on purpose, and asserts that the issuer moved and still answers discovery.
  - Mutation-checked: with the retry disabled, that test fails with the same error seen under load.
- The other `FreePort()` uses never bind the port; they are addresses meant to have nothing listening.
- **After the fix:** three suites at once, three times, 9 runs. No port failures. 8 of 9 runs passed all 396 tests; the
  ninth had the open flake below.

**Open: a negative outbox lag under load (recorded, not fixed; Andrew chose this on 2026-11-18)**
- **Seen once,** in 1 of those 9 runs:
  - test: `SystemApiTests.Health_shows_outbox_lag_while_authorisation_is_pending`;
  - assertion: `outboxLagSeconds >= 0` (`SystemApiTests.cs:185`).
- **The lag is "now" minus the time the outbox row was written, and both come from the system clock.**
  - The row is stamped with `TimeProvider.System` (`PocDbContext.cs:121`; registered in
    `InfrastructureServiceCollectionExtensions.cs:30`).
  - `/health` subtracts it from `DateTimeOffset.UtcNow` (`SystemEndpoints.cs:38`).
  - So a negative lag means the wall clock went backwards between the write and the read.
- **Likely cause, not proven:** this WSL2 machine's clock steps backwards. journald logged "Time jumped backwards" ten
  times since boot, the last at about 19:26, but the failed run ended at 19:40 and no jump was tied to it.
- **Options left open:**
  - clamp the reported lag at 0 and read "now" from the same `TimeProvider`;
  - or log both timestamps when the lag is negative and reproduce under load.

## Client restyle: theme, sidebar and resource tree (2026-11-19)

**Asked by Andrew:** "more modern". He chose the scope (theme, sidebar, tree; tables and pages unchanged), the look
(clean SaaS in indigo, with dark mode) and the icon library, subject to a clean audit.

**What changed**
- `web/src/theme.ts`: a Mantine `createTheme` with an indigo `brand` scale, the Inter font, `md` radius and soft shadows.
  Before this, `MantineProvider` had no theme. The unit-test renderer uses the same theme.
- `Shell.tsx`: a left sidebar (`AppShell.Navbar`) with an icon per section, a burger menu below `sm`, and a light/dark
  toggle in the header. The signed-in user is shown with initials above the switcher. Content is capped at 1200px.
- `ResourceBrowser.tsx`: each row has a tinted icon and a coloured type badge, with indent guide lines and a hover
  highlight. Indents are narrower on a phone.
- `web/public/favicon.svg`: Vite answered `/favicon.ico` with 404, which showed up as a console error.
- `scrollbar-gutter: stable` on the root (`index.css`). Andrew saw the content shift when switching tabs. Measured in
  headed Chrome at 1400x900: the Access tab is taller than the window, so a 15px scrollbar came and went, the content
  width changed between 1112 and 1097px, and every right-aligned control moved. With the gutter reserved, the width stays
  1097px, and the page actions and header toggle stay put across Details, Access and Groups, for the platform (priya)
  and a customer (alice).

**Decided under delegated design authority**
- **The user switcher stays a native `<select>`.** `e2e/support.ts:56` drives it with `selectOption`, and a select is the
  plainest control for a demo.
- **Link names, the `signed-in-name` test id, `tree-*` test ids and the nested `li` structure are kept**, because the
  journeys and unit tests select by them.
- **A type the client does not know gets a grey cube, never an error** (`typeVisuals.tsx`). Types come from the engine's
  schema (step 3), so another team's type reaches the client unannounced.
- **New dependencies, pinned exactly:** `@tabler/icons-react@3.50.0` (released 2026-10-27; 3.52.0 was five days old, so
  not taken) and `@fontsource-variable/inter@5.3.0` (the font is served by the app, with no third-party font request).
  `npm audit` showed the same 9 moderate findings before and after the install. All 9 come from `minimatch`
  (GHSA-g3hv-75wg-m249), reached through eslint and typescript-eslint dev tooling, not from these packages.

**Proven**
- `typeVisuals.test.tsx`: an unknown type renders the fallback. Mutation-checked: with the fallback removed, the test
  fails with `TypeError: Cannot read properties of undefined`.
- Screenshots of the tree (light, dark, 390px wide) and of a domain's Access tab, with no console errors.

**Not verified**
- The ObjectDetail, Groups, Explorer and System pages were checked only in the earlier screenshots (Explorer) or not at
  all. They inherit the theme but their layout is unchanged.
- No accessibility audit (contrast of the light badges in dark mode was judged by eye only).

## Groups as a tab of their owner (2026-11-19, D9)

**Asked by Andrew:** move "Groups of this customer" and "Platform groups" from links on the Details tab to tabs on the
customer and platform pages.

**What changed**
- `parseResourcePath` reads a `groups` tab, but only for the types that own groups (`GROUP_OWNER_TYPES`: `platform` and
  `customer`). On a domain, wallet or subscription, `/groups` is "Not found".
- `ObjectDetail` (customer) and `PlatformPage` have a Groups tab. Its body is `GroupsTab` (renamed from `GroupsPage`),
  which no longer has its own page title or back link. The links on the Details tabs are gone.
- `/customers/:id/groups` and `/platform/groups` are `GroupsRedirect`s to the tab, keeping the query string.
- The sidebar's "Platform groups" item is removed (Andrew, same day): it is now the platform's Groups tab, reached
  through Resources. This replaces the Phase 5 note above that Platform groups is a nav link shown only with platform
  `view`. The tab itself needs platform `view`, because the platform page does.
- `e2e/demo.spec.ts` step 4 clicks the Groups tab instead of the removed link.

**Decided under delegated design authority**
- **The Groups tab shows for anyone who can open the owner.** That matches the PRD's rule for the screen (`view` on the
  owner); the list itself shows only the groups the API returns.
- **The old URLs redirect rather than 404,** so links and bookmarks to the PRD's routes keep working.

**Proven**
- `resourcePath.test.ts`: the tab is read for customer and platform and refused for domain and wallet.
  Mutation-checked: allowing it for any type fails that test.
- In Chrome against the running app:
  - Alice: the customer's tabs are Details, Access, Groups, with no "Groups of this customer" link. A group created and
    then deleted from the tab leaves her on the Groups tab.
  - `/customers/acme/groups?group=uk-it` lands on `/resources/customer/acme/groups?group=uk-it`, with UK IT open.
  - Priya: the sidebar lists Resources, Explorer and System. On `/resources/platform/main/groups` "Resources" is the
    current item, and the platform's Details tab has no groups link.
  - `/platform/groups` redirects to the same place.
  - Domain tabs are Details and Access.

  - At 390px wide the three tabs and the page actions fit, and the page does not scroll sideways.

**Seen, not changed**
- Deleting a group triggers one `GET /api/groups/{id}` that answers 404, because the deleted group is refetched. The
  previous commit (`b1d5715`) does the same through the old route, so this is not new.
- At 390px a long "Remove …" button in the group's Members table runs past the card's edge. The table's layout is
  unchanged by this work.

## SDK pinned to 9.0.119 until the .NET 10 upgrade (2026-11-20)

- **Why:** SDK 10.0.115 was installed side by side with 9.0.119 (Ubuntu `noble-updates`), so that the move to
  `net10.0` can start. The repo had no `global.json`, so SDK 10 became the default for the `net9.0` tree, and the
  build failed. SDK 10 adds analyzer CA1873 ("evaluation of this argument may be expensive"), and with warnings as
  errors it fails 12 log calls that build their arguments eagerly (`SpiceDbAuthorizer.cs:31`, `:80`, `:194`;
  `AccessLog.cs:13`). Observed 2026-11-20.
- **Decision (Andrew):** `global.json` pins SDK 9.0.119 with `rollForward: latestFeature`: any 9.0 SDK at or above
  it, never 10. The upgrade is a change of its own: target framework, packages, the OpenAPI transformer
  (`Program.cs:104`, Microsoft.OpenApi 2.0), CA1873 fixed at the cause, and this pin removed.
- **Not affected:** the Dockerfiles do not copy `global.json`; they keep the `sdk:9.0` images.
- **Note:** .NET 9 left support on 2026-11-10, so this pin is a stopgap, not a resting state.
- **Removed the same day** by the .NET 10 upgrade below.

## .NET 10 upgrade (2026-11-20, resolves D1)

Target `net10.0` (`Directory.Build.props`), Microsoft packages 10.0.15 (the installed runtime is 10.0.15), SDK
10.0.115, and the `sdk:10.0` and `aspnet:10.0` images. `global.json` is gone. The other packages (OpenTelemetry 1.15,
Authzed.Net 1.6.0, IdentityModel 8.23, xunit) are unchanged and build and pass on net10.0. What else the move needed:

- **CA1873 fixed at the cause.** The check log in `SpiceDbAuthorizer` (three call sites) and all three `AccessLog`
  methods built their arguments eagerly; they now pass the values to the generated log methods, which format them only when the level is enabled. The analyzer does not accept an
  `IsEnabled` guard around a generated method (observed), so passing values is the fix. The log text is unchanged:
  it is the values' `ToString()`. One small difference: a check logged outside any trace now prints its trace id as
  the formatter's null text instead of `none`. Not observed; no test or document reads it.
- **OpenAPI transformer rewritten for Microsoft.OpenApi 2.x** (2.13.0 resolved). It has no `Nullable` flag (the
  type includes `Null`), types are an enum, and references are `OpenApiSchemaReference` and
  `OpenApiSecuritySchemeReference` ([what's new](https://learn.microsoft.com/aspnet/core/release-notes/aspnetcore-10.0#openapi)).
- **The document stays OpenAPI 3.0.** .NET 10 defaults to 3.1, which would rewrite every nullable in
  `web/openapi.json` and the client's types. Moving to 3.1 is a change of its own.
- **JSON numbers are strict** (`JsonNumberHandling.Strict`). The web defaults have always accepted `"5"` for a number,
  and .NET 10's generator now describes that, so all 21 numbers in the document became "integer or string" and the
  client's number fields would have widened. Nothing sends numbers as strings (searched the tests, client and
  journeys). Refusing them is tighter input handling, and the document says `integer` again. Tested by
  `ObjectApiTests.A_number_sent_as_a_string_is_a_400…`; mutation-checked (with `AllowReadingFromString`, that test
  and the contract test both fail).
- **What changed in the document anyway:** schemas are reordered, .NET 9's duplicate `SubjectRequest2` and
  `ReconciliationDto2` are gone, and two nullable objects are written as `oneOf` with `null` at the place they are
  used. The regenerated `schema.ts` means the same: nullability moved from the type to its uses. `tsc` passes.
- **The issuer's `Program` is declared `internal`.** .NET 10 generates a public `Program` for every web project that
  declares none ([source](https://learn.microsoft.com/aspnet/core/release-notes/aspnetcore-10.0#miscellaneous)). The
  integration tests reference both web projects, so two public `Program` types were ambiguous (CS0433). The tests host
  the issuer through `DevIssuerApp`, so its `Program` need not be public.
- **Accepted as is:** when `ApiExceptionHandler` handles an exception, the framework no longer logs it or tags the
  request metric with `error.type` ([source](https://learn.microsoft.com/aspnet/core/breaking-changes/10/exception-handler-diagnostics-suppressed)).
  Our handler already logs every 500 and 503 itself. Restore the metric tag with `SuppressDiagnosticsCallback` if a
  dashboard needs it.
- **Not verified:** the 10.0 images, which are Ubuntu-based ([source](https://learn.microsoft.com/dotnet/core/compatibility/containers/10.0/default-images-use-ubuntu)),
  still provide the non-root `app` user that both Dockerfiles switch to. Docker has never run here (D2, D3, D7).

## Multi-team service design: schema ownership, registry, check path (2026-11-29)

Two read-only spikes, run on SpiceDB v1.57.1 and zed v1.2.1 with the memory datastore and scratch ports. Their files
are in the session scratchpad and will be cleared; nothing was committed. The plan is `NEXT-STEPS.md` step 7.

**Engine facts observed:**
- **The schema is one document, and a write replaces it.** WriteSchema "overwrites the current Object Definitions"
  ([schema_service.proto](https://github.com/authzed/api/blob/main/authzed/api/v1/schema_service.proto)). It takes no
  revision or precondition.
  - A type left out that holds no data is deleted silently.
  - A removed type or relation that holds data is refused with `InvalidArgument`.
- **A renamed permission that another team arrows into is accepted.** `commerce/wallet#spend` was renamed while
  `shipping/parcel` used `payer->spend`. The parcel's `view` went from true to false under full consistency.
  `zed validate --fail-on-warn` catches this; `zed schema compile` does not, and `zed schema diff` exits 0.
- **`--schema-prefixes-required` did not refuse unprefixed types.** Observed in one run, and the flag was checked in
  one source file only.
- **Composable schemas work.** `zed schema compile` accepts `use import` and `use partial`
  ([docs](https://authzed.com/docs/spicedb/modeling/composable-schemas)).
  - Today's schema, split into core and commerce files, compiles to an identical schema.
  - Import paths may not contain `..`.
- **The schema APIs work and are in Authzed.Net 1.6.0.**
  - `DiffSchema` returns structured changes.
  - `ComputablePermissions` lists the permissions in other teams' types that depend on a relation.
  - `DependentRelations` returns the transitive dependency set.
- **Open-source keys cannot be scoped.** Scoped API access is an AuthZed Cloud, Dedicated or Enterprise feature
  ([fgam](https://authzed.com/docs/spicedb-dedicated/fgam)).

**Ownership registry stored as `authz/*` tuples (spike):**
- **The model.** The types are `authz/client`, `authz/team`, `authz/namespace` and `authz/type`. The shared types map
  to the namespace object `_shared`.
- **Tests.** 35 `zed validate` assertions pass. Three mutants each failed, and the original was restored.
- **Cost.** One ownership check took about 0.8 ms (p50), the same as a business check. Laptop and memory datastore,
  so the figure is indicative only.
- **Revocation.**
  - A revoked client was still allowed for up to about 2.5 s under `minimize_latency`.
  - It was never allowed under full consistency or `at_least_as_fresh` with the delete's token.
  - A `MustMatch` precondition on the client and owner tuples made a revoked client's write fail with
    `FailedPrecondition`.
- **Hazards observed.**
  - The start-up wipe (`StartupSequence.cs:51-52`) deleted the registry.
  - A Check alone does not protect `authz/` from the platform's own client.
  - A team id that was reused inherited the old team's surviving `owner` tuple.

**Decisions (Andrew, 2026-11-29):**
1. **Same customer at write.** A team may write a reference tuple from its object to another team's object only if
   both objects have the same root customer.
   - The write gateway refuses any other, finding each root by walking `parent` tuples in the engine
     (`ObjectHierarchy.PlaceAsync`).
   - Exceptions are added only when a real case needs one.
   - This settles step 5.
2. **Ownership is YAML in Git, synced to `authz/*` tuples.**
   - Each team's `team.yaml`, reviewed in pull requests, is the source of truth.
   - The pipeline writes it into `authz/*` tuples, using variant A: no `authz/*` type is a resource type, so
     membership is not managed in the Access tab.
   - The gateway checks those tuples at run time.
3. **Teams check through a central check API.** The read-only cluster is dropped.
   - Teams' services never hold a SpiceDB key. One platform service holds the key and serves both checks and lookups
     and the structural write gateway.
   - This answers the cross-team read question: reads are scoped per team.
   - It also removes the untested question of ZedTokens across two clusters.
   - The price is a network hop on every check, and the platform service's availability becomes every team's.
   - I had recommended the read-only cluster for latency.

**Design choices made under delegated authority (Proposed until built):**
- **Read scope.** A client may check or look up its own namespace's types, the shared types, and the types its
  `team.yaml` lists under `uses`. It may read raw tuples of its own namespace only.
- **Hard refusals.** The gateway refuses these before any ownership check:
  - any `authz/*` type;
  - any grantable role;
  - any type not in the reflected schema.
- **Write consistency.** Ownership checks for writes are fully consistent and are backed by `MustMatch` preconditions.
- **Team ids.** Team ids are opaque and never reused. Decommissioning a team deletes its `owner` tuples.

**Not verified:**
- Postgres.
- Latency under concurrent load.
- Any gateway or check-API code: none exists.
- Mapping workload identity from the token issuer.
- Whether the live engine refuses a `_shared/` type: only zed's offline validator was run.

## OpenTelemetry 1.20 (2026-11-30)

- **Why:** the pinned `OpenTelemetry.Instrumentation.AspNetCore` 1.15.2 is in the affected range of
  [GHSA-6xq4-gr25-qg2x](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/security/advisories/GHSA-6xq4-gr25-qg2x)
  (high; memory exhaustion through a route value named `page` on an endpoint with no route template). The app did not
  appear affected: a search of `src/` found no such route. The NuGet vulnerability feed did not list the advisory when
  searched on 2026-11-30.
- **Versions:** the instrumentation is 1.20.2, the first fixed release. Extensions.Hosting and the OTLP, console and
  in-memory exporters are 1.20.1.
- **Not 1.21.0, deliberately (Andrew):** `OpenTelemetry.Api` 1.21.0 requires `System.Diagnostics.DiagnosticSource`
  11.0.0 even for `net10.0` ([nuspec](https://api.nuget.org/v3-flatcontainer/opentelemetry.api/1.21.0/opentelemetry.api.nuspec)).
  1.20.1 has no `net10.0` dependencies. This replaces the version, not the reasoning, in the Phase 6 note that kept
  OpenTelemetry on 1.15.
- **Behaviour changes accepted,** from the core changelogs: the OTLP exporter no longer follows redirects (1.20.1),
  its default maximum request is 64 MiB instead of 128 MiB (1.18.0), and some attribute limits changed (1.20.0). The
  app sets none of those options.
- **Checked by running** 1.15 and then 1.20 against local SpiceDB: one unauthenticated request's server span had the same
  tags and values (apart from ids and times) in a different order, and the OTLP exporter posted a request over
  `http/protobuf` to a local listener containing the service name, the route and a `spicedb.` span name.
- **Not verified:** a real collector, the OTLP gRPC protocol, and spans for authenticated or failed requests beyond
  what `ObservabilityTests` asserts. No automated test covers the OTLP or console exporter.

## Patched Microsoft.Bcl.Cryptography, and a forced audit in verify.sh (2026-12-11)

- **Why:** [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) (high; denial of service; published
  2026-12-10) covers `Microsoft.Bcl.Cryptography` 10.0.0 to 10.0.15. `Microsoft.IdentityModel.Tokens` 8.23.0 asks for
  10.0.2, so the build's vulnerability audit (NU1903) failed every fresh restore, including the clean clone of `63cae69`.
- **The fix:** `Poc.Api` and `Poc.DevIssuer` reference `Microsoft.Bcl.Cryptography` 10.0.16, the first fixed release,
  directly. Upgrading IdentityModel would not help: 8.25.0, the newest, still asks for 10.0.2. Remove the two references
  once IdentityModel asks for 10.0.16 or later.
- **The gate missed it.** `verify.sh` passed in the working tree because an up-to-date restore is skipped, and the audit
  with it. `verify.sh` now starts its .NET stages with `dotnet restore --force`. Shown able to fail: before the reference
  was added, the new stage failed with NU1903 in the working tree where a plain restore had passed.
- **The gate now needs network access.** Without it the audit fails (NU1900) instead of being skipped, unless NuGet's
  cached advisory list is fresh: a new one was accepted and a 40-minute-old one was not. So an advisory can go unseen
  for up to about that long.
- **The runtime too:** the advisory also covers the .NET 10.0.15 runtime, which the package reference does not change.
  The installed runtime is now 10.0.16.
- **Not verified:** whether the app reaches the vulnerable code.

## OpenSpec added (2026-12-30)

- **What:** `openspec init --tools claude --scope project` with CLI 2.5.0, following
  [its install guide](https://raw.githubusercontent.com/Fission-AI/OpenSpec/main/install.md). It created `openspec/` and
  seven skills in `.agents/skills/`, which `.claude/skills/` links to.
- **Skills in the repository, not machine-wide (Andrew):** cloud containers are temporary, so machine-wide skills would be
  lost. After upgrading the CLI, run `openspec update` here and commit the result.
- **The CLI is a separate install** on each machine or container: `npm install -g @fission-ai/openspec@latest`.
- **Telemetry:** the CLI collects anonymous usage statistics by default. `OPENSPEC_TELEMETRY=0` turns it off.
- **Not verified:** the links on a Windows checkout, and a change taken through the propose, apply and archive skills.

## Preserve mode: start-up that keeps data (2026-12-30, D10; NEXT-STEPS 2.1 and 2.2)

Specified and planned as the OpenSpec change `preserve-data-on-startup`, whose design holds the alternatives considered.

**Decided by Andrew**
- When one store has data and the other is empty, the API stays unready, says why and changes nothing.
- An empty system gets its first platform administrator from a one-off command that names them.

**Decided here**
- **Demo stays the default,** so the PRD's behaviour, the matrix and the journeys are untouched. `Poc:DatabasePath` in demo
  mode is refused, which catches a lost mode setting on a system with real data. Losing both settings is not caught.
- **A relative database path is refused.** It would name a different file in each working directory, so the API and
  `bootstrap-admin` could disagree.
- **Separate classes, not a branch.** In preserve mode `StartupSequence` and `Seeder` are not registered, and an architecture
  test stops `PreserveStartup` and `StoreAssessment` from depending on them or on `IRelationshipStore`.
- **"Holds data" is any row in any table, or any tuple on a type this application uses.** Another team's tuples on a shared
  engine don't count. Only a store that lost everything is detected, not one that lost a part.
- **The deployed schema must hold every type, relation and permission our constants name.** Extra types are fine.
- **A message that failed for good does not stop a restart** in preserve mode. Its object stays denied, and it stays on the
  System screen. In demo mode any unprocessed message still fails start-up.
- **Repair is refused while a store is empty** (409 `store_empty`). Against an empty database every parent and owner tuple
  looks unexpected, and a repair would delete them all. Reset is refused too (409 `reset_disabled`).
- **`bootstrap-admin` may finish its own interrupted run,** for the same user id. Otherwise a crash between the user row and the
  grant would leave a system that neither serves nor bootstraps. It keeps the name and email address already stored.
- **Not-ready answers give a reason** in `/health` and in the 503 problem, whose title is now "Not ready" (was "Starting").

**Known limits**
- After a loss, the API can serve from an empty engine until the next check (10 s by default). People may be wrongly refused
  in that time, but not wrongly allowed.
- `EnsureCreated` never alters an existing file, so a change to the tables needs a new one until migrations arrive.
- Only the bootstrap command and the demo seeder create users.

**Not verified:** a SpiceDB with a durable datastore (the tests keep one memory engine running across API restarts), restoring
real backups, several API instances on one file, and preserve mode in Docker (D3, D7).

## Safe schema deploy command (2026-12-30; NEXT-STEPS 2.2)

Specified and planned as the OpenSpec change `deploy-schema-safely`, whose design holds the alternatives considered.

**Decided by Andrew**
- One command for today's single schema file. Per-team directories, ownership files and the registry come later.
- A risky change needs approval of that exact change, not a general override.

**Observed on SpiceDB v1.57.1 and zed v1.2.1 (memory datastore)**
- `zed schema write` accepts, without a warning, a schema that drops another team's empty type, drops a permission the
  application checks, or lets wallet viewers spend. The last also passes all 88 assertions in `validation.yaml`.
- `DiffSchema` answers for an engine with no schema, and names every difference tried, but not whether a changed rule gives
  more or less access.
- An addition alone can give access. With `manage = owner->assist` live and `assist` on only one of the owner types, adding
  `assist` to the other turned a check from false to true. `zed validate --fail-on-warn` passed before and after.
- zed refuses a validation file that holds both `schema` and `schemaFile`.

**Decided here**
- **A verb on `Poc.Api`,** `deploy-schema`, that reads only the SpiceDB settings. It needs no database and no start-up mode.
- **Only additions are safe,** and an added name that a live arrow already follows is not. Everything else needs approval,
  changed comments and unknown kinds of difference included.
- **Validation and what the application uses cannot be overridden.** `zed` runs on a private copy of the bytes that are deployed.
- **The code is a hash** of the address, the live schema and the file. It shows that someone saw the list; it is not a secret.
- **`ISchemaWriter` is split from `ISchemaStore`,** so an architecture test can list everything able to write a schema.
- **`authz/roles.validation.yaml` is new** and asserts that a wallet viewer cannot spend. `validation.yaml` holds the PRD's seed
  and matrix, which the .NET tests read, so it is unchanged. `verify.sh` runs both.

**Known limits**
- Two deployments in the same moment can overwrite each other. The command that finishes first may report success.
- Nothing stops someone with the preshared key from using `zed schema write`.
- An expiry on a subject is reported as a change, but the list cannot show the expiry itself.
- The running API reads its access model once, so it needs a restart after a change to types or relations.

**Not verified:** a SpiceDB with a durable datastore or several nodes, a schema shared with a real second team, TLS to SpiceDB,
and running the command from GitHub or in Docker (D3, D7).

## Beads added (2027-01-01)

- **What:** `bd init` and `bd setup claude` with CLI 1.5.1 and their defaults (Andrew ran these by name). They added `.beads/`,
  a skill, session and git hooks, Codex and Cursor files, `AGENTS.md` and a managed section in `CLAUDE.md`.
- **Beads alone decides what comes next (Andrew, later on 2027-01-01).** At first `NEXT-STEPS.md` stayed the plan and `bd` tracked
  the work in progress. `NEXT-STEPS.md` is now background, kept because issues cite it. OpenSpec is unchanged. `CLAUDE.md`,
  "Plans and task tracking", holds the rule. The open `NEXT-STEPS.md` items were loaded as 25 issues, labelled by status.
- **Decided here:** the priorities, and the dependencies that `NEXT-STEPS.md` implies but does not state.
- **The CLI is a separate install** on each machine or container: `npm install -g @beads/bd`.
- **Issues are not in the Git commits.** They live in a local database until `bd dolt push` sends them to the Git remote.
- **Telemetry:** the CLI sends anonymous usage metrics by default. `bd metrics off` turns them off.
- **Not verified:** `bd dolt push` and restoring the issues in a fresh clone, the Codex and Cursor files, and `verify.sh` with the
  files `bd init` committed.

## CI on GitHub Actions (2027-01-01; NEXT-STEPS step 1)

`.github/workflows/ci.yml` has two jobs on every push: `verify` runs `./verify.sh`, and `compose` runs `docker compose up --build`
from a clean checkout, waits for `/health` and runs the Playwright journeys against it. Andrew agreed the step on 2027-01-01.

**Decided here**
- **The journeys run against Compose too,** through a new `E2E_MODE=compose`. `/health` alone would not settle D3 or D6.
- **.NET 10 goes in a directory of its own.** The `ubuntu-24.04` runner also has SDK 11, which would build the project because
  there is no `global.json`. This keeps the SDK choice in CI and leaves local builds as they are.
- **Actions are pinned to commits, and SpiceDB and zed to the sha256 in their release's `checksums.txt`.** The job's token can
  only read the repository.
- **Push only, no `pull_request` trigger.** Branches here are covered by the push. A fork's pull request would not be.

**Observed in a cloud container**
- Both images built, `/health` answered, the API ran as the non-root `app` user, and all ten journeys passed against Compose.
- The base images were replaced by copies that trust that network's certificates. The Dockerfiles themselves were unchanged.
- The gates can fail: the journeys with no stack running, the health check with the stack down, and a wrong checksum.
- `actionlint` 1.7.12 accepts the workflow.

**Result on GitHub:** both jobs passed on the [first run](https://github.com/akeates2005/zanzibar/actions/runs/53208999863) (commit `df57e22`): `verify.sh` 14 of 14 with SDK 10.0.405 in
4.5 minutes, and ten journeys against Compose in 2.5 minutes. This resolves D3, D6 and D7.

**Not verified:** Compose on a developer's own machine, and the failure path on GitHub (container logs and report upload), which
no run has needed yet.

## Cross-customer reference reproduced in the repository (2027-01-01; NEXT-STEPS step 5)

`spikes/cross-customer-reference/` rebuilds the 2026-11-17 finding, whose original script was never committed.

**Observed on SpiceDB v1.57.1 (memory datastore) and zed v1.2.1**
- The engine accepts `shipping/parcel:p#payer@billing/wallet:w` when the parcel belongs to customer `c2` and the wallet to `c1`.
  `c1`'s administrator could not view the parcel before that write and can after it, under full consistency.
- **Wider than recorded before:** anyone with `spend` on the wallet sees the parcel, not only the customer's administrator.
- A parcel with no payer, or paid by its own customer, is not visible to `c1`.
- With `payer->spend` removed from the schema, both the `zed validate` half and the live half fail, each on its own.

**Decided here:** it is not a `verify.sh` stage. It shows a problem in types this app does not have, and will keep reproducing
after the fix, because it writes straight to the engine. The write gateway's own tests must prove the refusal.

**Not verified:** the fix, which is not built (step 5), and the same case on a durable datastore.

## Moves and platform-level references (2027-01-01; NEXT-STEPS step 5)

These complete the same-customer rule in "Multi-team service design". They bind the write gateway, which is not built.

**Decided (Andrew, on cards)**
1. **A move that changes an object's root customer is always refused.** An object's customer then never changes while it exists,
   so a reference that was valid when written stays valid, with no subtree to re-check and no lock against a move made at the
   same moment. The app already refuses this for wallets (`CommerceService.cs:83-84`). Changing customer means a new object.
2. **No cross-team references to or from platform-level objects until a real case needs one.** Both objects need a root customer,
   and the same one. No such type exists today apart from `customer`, which is its own root.

**Design choices under delegated authority (Proposed until built)**
- **The gateway refuses to create an object whose id is already named as the subject of a tuple.** Deleting an object and reusing its
  id under another customer is a move by another name. Refusing at creation, not at deletion, means one team's reference cannot
  stop another team deleting its own object.
- **A broken parent chain is refused, never treated as platform-level.** `ObjectPlacement.RootCustomerId` is `null` for both
  (`ObjectHierarchy.cs:9`), so the gateway must check that the chain ends at `platform:main`.

**Observed on SpiceDB v1.57.1 (memory datastore, full consistency; scratch schema, not committed).** `a1` administers customer
`c1`; the parcel belongs to `c2`. The engine accepted every write.
- The parcel's `payer` is a wallet of `c2`. `a1` cannot view the parcel. With the wallet's `parent` changed to `c1`, `a1` can.
- The same wallet deleted instead: `a1` cannot. A wallet with the same id created under `c1`: `a1` can.
- The parcel points to a platform-level tariff: `a1` cannot. The tariff then points to a wallet of `c1`: `a1` can.
- A user given `viewer` on the tariff alone can view the parcel, so allowing references one way only would still widen access.

**Not verified:** any gateway code, and how to make the id check atomic with the create (a write precondition is the candidate).

## Same-customer rules built (2027-01-01; NEXT-STEPS step 5)

`src/Poc.Application/Access/StructuralRules.cs` decides whether a structural tuple may be written. **Nothing enforces it yet:** it
has no caller and is not registered, because the platform service that will call it (step 7) is not built. Andrew asked for it
ahead of that service.

**Decided here**
- **One entry point** for references and `parent` tuples, so a caller cannot send a tuple to the wrong rule.
- **"Another team's object" means a different type prefix.** References inside one team's types are not checked, as decided on
  2026-11-29. The platform's own types (`customer` and so on) count as one team.
- **A new object's id must be unused on both sides of a tuple.** This widens "already named as the subject" above: a reference or
  role left on a deleted object would cross customers in the same way when its id is reused.
- **A chain must end at `platform:main`.** Two objects under the same missing customer would otherwise look like the same customer.
- **Moving an object inside itself is refused.** It would cut the subtree off from its customer.

**Proven:** 13 tests on a real SpiceDB with three teams' types, including the engine giving the access when the rule is bypassed.
Each of 11 deliberate breaks of the rules failed a test.

**Limits for the platform service to handle**
- **The check and the write are separate requests.** An object deleted, or an id created, in between is not seen. Write
  preconditions are the candidate fix; `IRelationshipStore` does not offer them yet.
- **One tuple at a time.** A new object and its references cannot be checked as one write: create the object first.
- **Creating an object costs one read per type with relations,** to find tuples that name the id.
- **Roles and unknown types** are refused elsewhere, by the service's own hard refusals (step 7).

## Constants are checked for this application's types only (2027-01-01; zanzibar-n1k.1)

- **What:** the two checks that every schema type has a C# constants class and is required at start-up now cover the types this
  application owns (`commerce/`) and the shared types, which have no prefix. Another team's type needs no C# here
  (`SchemaModel.ApplicationTypes`). Only tests changed.
- **Shown able to fail:** a new `commerce/` type, a new shared type, and a new permission on an existing type are each still caught.
  A `logistics/route` type added to `authz/schema.zed` is not.
- **Still tied to exactly today's types:** eight other tests fail when another team's type is added to `authz/schema.zed`. They are
  agreed tables of types and roles, and endpoint tests whose sample objects list every type. They are left alone: whether they
  should load the composed schema or this application's part of it depends on how the schema is split (`zanzibar-n1k.2`). Settled
  in the next section.

## Schema split into shared and per-team folders (2027-01-01; zanzibar-n1k.2)

Andrew agreed the split and moving the PRD's matrix file (PRD rule 4) on 2027-01-01.

- **Layout:** `authz/root.zed` imports `authz/core/core.zed` (the shared types) and `authz/teams/commerce/commerce.zed`. The matrix
  is now `authz/core/validation.yaml`; `authz/roles.validation.yaml` is now `authz/teams/commerce/validation.yaml`.
- **Deviation from `PRD.md:51`:** the matrix's path. Its tuples and assertions are unchanged; only its `schemaFile` line and the
  path in its first comment follow the move. `authz/schema.zed` stays where `PRD.md:50` puts it.
- **`authz/schema.zed` is the compiled output, committed.** The app, the image, `deploy-schema` and the tests keep reading one file,
  and a pull request shows exactly what would be deployed. The alternative, compiling at build or deploy time, would need `zed`
  in the image build. `verify.sh` fails when the file is not what `root.zed` compiles to, or when a schema file is not imported.
  The compiled text differs from the old file in white space only.
- **`deploy-schema` also runs the validation files in the folders below the schema,** and each must point at that schema.
  Otherwise a team's rules would have been skipped without a word.
- **Tests load the whole composed schema,** because that is what the engine holds. The eight that fix a list of types now compare
  only this application's types (`SchemaModel.IsApplicationType`).
- **`contract.yaml`, `team.yaml` and `CODEOWNERS` are descriptions so far.** No check reads the first two (`zanzibar-n1k.3`,
  `zanzibar-n1k.4`), and GitHub enforces the third only with branch protection, which is not set up. The contract lists the two
  customer permissions that commerce uses; `team.yaml` names no people or clients because none are agreed.
- **Shown able to fail:** a hand-edited or stale `schema.zed`, a team file that is not imported, a broken team rule, team folders
  skipped by `deploy-schema`, and a loose `schemaFile` check. With a trial `logistics/route` team added, every unit and
  integration test passed.

## Platform service: who calls it, how it runs, and its cache (2027-01-01; zanzibar-n1k.5, n1k.6, n1k.7)

Andrew chose, on cards:
- **Callers are recognised by the client id in the sign-in token.** Each program signs in to the token issuer as itself, and its
  client id must be listed in its team's `team.yaml`. Kubernetes service accounts and client certificates were the alternatives.
- **One central service, run as several copies.** Targets: 99.95% uptime, and 95% of checks under 20 ms. Both figures are proposals,
  not measurements. When the service is down, checks are refused.
- **What a program may read is remembered for 5 seconds.** A program that is cut off can read for about that much longer. Writes are
  always checked fresh.

## Rules between teams in the deploy command (2027-01-01; zanzibar-n1k.3)

`deploy-schema` now runs the eight checks of the multi-team design, in this order: the schema is what its sources compile to;
validation files; names; the contract for a team's type; what a rule may reach; differences from the live schema; other teams'
permissions affected; one write of the whole schema.

- **A reader of our own finds the arrows** (`SchemaText`). The design named the engine's `DependentRelations` for this. It follows
  a permission [all the way down](https://github.com/authzed/api/blob/main/authzed/api/v1/schema_service.proto), so it cannot tell a
  rule that uses `customer#admin` from one that uses what `admin` is made of. Text the reader does not understand is refused, and a
  test on a real engine shows that it reads the same definitions as the engine reflects.
- **The whole folder is needed.** A schema file on its own could skip the rules by leaving out the files that state them.
- **Every type a team declares must meet the contract,** not only those that look like resource types. Otherwise a misspelt `view`
  would quietly take a type out of Access Management.
- **A wildcard on a team's role is refused,** where it used to need approval: Access Management could not list or remove it. On the
  platform's own types it still needs approval.
- **A change that affects another team needs approval and names the permissions.** It is not refused outright: the other team may have
  agreed to it. Losing an exported permission that another team still uses is refused.
- **Writes are still not locked.** The engine offers no lock or precondition for a schema write
  ([API](https://github.com/authzed/api/blob/main/authzed/api/v1/schema_service.proto)). The command reads the live schema again just
  before and after. Whatever runs it must run one deployment at a time.
- **New package:** YamlDotNet 18.1.2, to read `team.yaml` and `contract.yaml`. An unknown or repeated key is refused. NuGet's audit in
  `verify.sh` covers it.
- **In `verify.sh`:** a new stage runs the command with `--check` against a scratch engine.
- **Shown able to fail:** 25 deliberate breaks of the rules, the folder reader and the deployer each failed a test.

**Not built:** a pipeline that deploys on merge. There is no shared engine to deploy to.

## Ownership registry in SpiceDB (2027-01-01; zanzibar-n1k.4)

`authz/core/registry.zed` adds four types under the platform's own prefix (`authz/client`, `authz/team`, `authz/namespace`,
`authz/export`). `sync-registry --schema <path> [--check]` makes their tuples equal to the `team.yaml` files.

- **A team has an `id` that is not its prefix.** The prefix can pass to another team; the id never does. Ids of teams that are gone go
  in `authz/core/retired-teams.yaml`, and the command refuses while the engine holds a team that is in neither place.
- **A client id belongs to one team.** One program acting for two teams could join their objects with neither team seeing it. A
  deployer may serve several teams.
- **Reading another team's type is granted per permission** (`authz/export:billing/wallet|spend#reader`), from the owner's `exports`
  and the reader's `uses`. A grant for the whole type would also show what the owner did not offer.
- **No approval code.** The pull request is the review. `--check` lists what would change.
- **Git always wins.** A client can be cut off at once by deleting its tuple by hand, but the next run restores it unless it has also
  been taken out of `team.yaml`.
- **The schema comes first.** The command refuses unless the live schema is the folder's.
- **Deletions come before additions.** One write holds up to 1,000 changes, the engine's default limit; a larger sync is several
  writes, so it is not atomic. Running it again finishes it.
- **The demo's start-up wipe now leaves `authz/*` alone,** because the application cannot put it back.
- **Shown able to fail:** 13 deliberate breaks each failed a test.

**Not built:** nothing reads the registry until the platform service (`zanzibar-n1k.9`), and no pipeline runs the command.

## Platform service for checks, lookups and structural writes (2027-01-02; zanzibar-n1k.9)

`src/Poc.AuthzService` is a second deployable, port 5070, and the only way another team's program reaches the engine. The PRD has one
deployable; Andrew chose a central service on 2027-01-01. It keeps nothing of its own, so copies can run side by side. The rules are
in `src/Poc.Application/Registry` (`ClientScope`, `TeamReads`, `TeamWrites`).

- **Callers.** A program signs in to the issuer as itself and sends a token for the audience `poc-authz`, with its id in `client_id`
  (the name in [RFC 9068](https://www.rfc-editor.org/rfc/rfc9068#section-2.2); `Authentication:ClientIdClaim` changes it). A token that
  carries a user id is refused: it names a program too, but the rights in it are the person's. The stub issuer gained the OAuth client
  credentials grant, with no clients configured.
- **Questions.** Own types, shared types, and permissions another team exports to the caller's team. Raw tuples: own types only. The
  subject of a question must be a shared type or the caller's own. Out of scope is one answer (403 `out_of_scope`), whether or not the
  type exists.
- **Permissions are remembered for 5 seconds, refusals are not.** A refusal can name anything, so storing those would let a caller
  fill the memory.
- **Answers are fully consistent,** or at least as fresh as the ZedToken a caller sends.
- **Writes carry what they were allowed on as preconditions:** the client's and the owner's registry tuples, the parents of both
  objects, and the absence of a new id or of children. If any changed first, the engine refuses and the caller gets 409
  `changed_meanwhile`. This closes the gap between check and write that the same-customer rules listed as a limit.
- **One tuple per write.** Each is checked against what is stored, so two in one request could each be right and wrong together.
- **A move replaces the old parent in the same write.** A parent cannot be removed on its own; deleting the object removes everything
  it holds, and is refused while it has children.
- **The service reads the schema again** before every write, and at most 5 seconds late for questions.
- **Shared web code** (tokens, errors, tracing) moved to `src/Poc.Hosting`, so both deployables treat a token and an error alike.

**Measured once, in the cloud container** (4 cores, memory datastore, seven tuples, everything on one machine): with 8 callers at once,
about 3,200 checks a second, 95% under 4.4 ms. The target is 20 ms. This says nothing about a network, Postgres or real data.

**Shown able to fail:** 26 deliberate breaks each failed a test.

**Not verified:** several copies at once, a real issuer, Postgres, and the 99.95% target. **Not built:** rate limits, paging of long
lists, and a pipeline that runs `deploy-schema` and `sync-registry`. In Compose the service starts but serves nobody until somebody
runs `sync-registry`.

## Access Management split out as a module (2027-01-02; zanzibar-n1k.8)

`src/Poc.AccessManagement` now holds `AccessService`, `AccessQueryService` and `GrantRules`. They are internal. The rest of the
application sees `IAccessCommands`, `IAccessQueries` and the refusal codes (`src/Poc.Application/Access/AccessManagementContract.cs`).

- **A module in the API, not a program of its own.** The PRD says "API is one process with three internal contexts", and this is one of
  them. A second program would need its own database for users, groups and the audit, and nobody needs it yet. Claude chose this as a
  default and **Andrew has not confirmed it**. Moving it out later means another implementation of the two interfaces, plus that database.
- **The default grant is a call through the interface,** as are seeding and `bootstrap-admin`.
- **The endpoints stay in `Poc.Api`.** They are HTTP over the two interfaces and share its access filter and its OpenAPI document.
- **The grant audit and the group directory are used by this module only.** Groups share the application database, because a group's
  owner is a customer and both reach the engine through one outbox.
- **A deployed schema is used within 10 seconds, with no restart** (`PocOptions.SchemaCheckInterval`): the watchdog that checks for a
  lost schema now reads the access model again too. A read that began earlier never replaces a later one.
- **Shown able to fail:** 5 deliberate breaks each failed a test.

## Client library and generated constants (2027-01-02; zanzibar-n1k.10)

`src/Poc.AuthzClient` is what another team's .NET program references. `AddAuthzClient` registers `IAuthorizer`, `IAuthorizerAtRevision`,
`IRelationshipStore` and `IRelationshipReader` as clients of the platform service. The request and response shapes live here too, and the
service uses the same ones.

- **The ports hold only what both sides can keep.** Two things moved off them, so that no method of the client exists only to throw:
  - `ExplainAsync` is now `ICheckExplainer`. A trace passes through every team's types, so only Access Management has it.
  - Preconditions are now `IConditionalRelationshipStore`. Only the platform service uses them, and it decides them itself.
- **One `WriteAsync` is one tuple or one move.** The service takes no more, and splitting a larger write could leave half of it done. Any other
  write, and a delete wider than one object or one tuple, throws before anything is sent.
- **`DeleteAsync` may return no ZedToken,** because the service gives none when there was nothing to delete. A revoke now goes through
  `WriteAsync`, which always returns one.
- **Signing in.** One token is shared by all calls and replaced a minute before it ends. A token the service refuses is replaced once. The
  addresses must be https unless a setting allows otherwise, and redirects are not followed, so the secret and the token stay put.
- **Nothing is retried** beyond that one sign-in. A failure says whether it is worth retrying (`IsTransient`), which is what an outbox needs.
- **Constants are generated** by `Poc.Api schema-constants` from the compiled schema, which holds each team's `.zed` file with its partials
  filled in. This application's own are generated too and replaced six hand-written files; `verify.sh` checks them.
- **It still references `Poc.Application`,** for the ports. A test keeps it to that one namespace, so that the ports can become a package
  (`zanzibar-2fv`).
- **This application does not use the client.** It holds the engine itself, as the PRD says.
- **Shown able to fail:** 23 deliberate breaks each failed a test.

**Not verified:** a real issuer, and a program outside this repository (`zanzibar-bil`).

## Security headers on the web client (2027-01-02; zanzibar-5wr)

Andrew chose the strict policy with a one-time code over relaxed styles or basic headers only.

- **The page runs only its own scripts and styles,** calls only its own origin and the token issuer's, and cannot be framed
  (`src/Poc.Api/Hosting/ClientPage.cs`). The issuer's origin comes from `Authentication:Authority`.
- **A nonce for styles, new on every load.** Mantine adds `style` elements while the page runs, and some depend on the screen, so a fixed list
  of hashes cannot cover them. `style-src 'self'` alone was tried and breaks the layout. The API therefore fills in the page for each request and
  sends it with `no-store`. Vite writes the placeholder (`html.cspNonce`), and the API refuses to start with a client built without it.
- **The client passes the nonce on in two places** (`web/src/main.tsx`): Mantine's `getStyleNonce`, and `__webpack_nonce__`, which is where the
  library behind a dialog's scroll lock looks.
- **Every response** also gets `nosniff`, `no-referrer`, and a policy that loads nothing, including answers from the exception handler.
- **No HSTS,** because this application serves plain HTTP; it belongs to whatever ends TLS in front of it.
- **The browser tests fail if anything is blocked,** and two more check that injected scripts and styles do nothing and that the colour switch
  works. They run where the API serves the client (`e2e:published`, `e2e:compose`); `vite dev` and `vite preview` send no policy.
- **Shown able to fail:** 11 deliberate breaks each failed a test.

**Not verified:** browsers other than Chrome, and a real issuer that signs people in by redirect.

## Container images and healthchecks (2027-01-02; zanzibar-hsd)

Andrew chose exact images with update requests over updating by hand or version numbers alone.

- **Every image is fixed by version and digest,** in the three Dockerfiles and for SpiceDB in `docker-compose.yml`. The version is there for
  people; the digest decides what is pulled.
- **Dependabot proposes newer ones weekly** (`.github/dependabot.yml`), without major versions. GitHub reads that file only on the default
  branch, so nothing is proposed until it is on `main`. An update to SpiceDB also needs `SPICEDB_VERSION` and its checksum changed in
  `ci.yml`, and `verify.sh` fails until the two versions match.
- **All four containers have a healthcheck,** and the API and the platform service start only when SpiceDB and the issuer are healthy. SpiceDB's
  image does contain `grpc_health_probe`. The .NET image has `bash` but no `curl`, so `bash` makes the request; nothing is added to the image.
- **Unhealthy is a label only.** Compose does not restart such a container, and the API recovers by itself when SpiceDB returns.
- **`scripts/check-compose.py` keeps these rules,** and 6 deliberate breaks each failed it.

**Not verified:** Dependabot itself, and the healthchecks under any orchestrator other than Compose (Kubernetes ignores them).

## Second team: shipping and parcels (2027-01-02; zanzibar-2vz, D11)

`src/Poc.Shipping` is a second team's service, port 5081. It is the first real user of the platform service and the client library.
It was first built on the branch `add-shipping-team-slice` with endpoints inside `Poc.Api`; `main` gained a platform service in the
meantime, so this is that work moved onto it. The first design stays on that branch.

**Andrew's choices**
- **Use the platform service on `main`** (2027-01-02). Parcels are written straight to the engine by that service. This replaces the
  earlier choice that registrations go through this application's outbox and projector, and is recorded as D11.
- Kept from the first design: a parcel's parent is a customer only, and a parcel the platform has not taken yet cannot be deleted
  (the answer is not found).

**Dropped from the first design,** because `main` already does it another way: `/platform/v1` in `Poc.Api`, `Poc.Platform.Client`,
the audience `poc-platform`, teams in configuration (`Poc:Teams`), `/dev/service-token`, `scripts/compose-schema.sh`, and the limit on
parallel tests (`xunit.runner.json`).

**Decisions**
- **`customer#create_child = admin`** is one shared permission for any team's child objects. No matrix cell changed.
- **Shipping keeps its own outbox,** so a parcel and the message about it are saved together, and sent in order.
- **It waits only where waiting can help:** no answer, `changed_meanwhile`, and `out_of_scope`. The last means that shipping is not in
  the registry, which `sync-registry` puts right. Any other refusal is final.
- **A parcel that is finally refused is removed.** It was registered nowhere, so nobody could ever have seen it. The first design left
  the row behind.
- **Nothing is deleted while another team's objects are directly under it** (`src/Poc.Application/Access/OtherTeamsChildren.cs`). Those
  objects are in no table here, so commerce asks the engine. Before this, a customer with only parcels could be deleted, which broke the
  PRD's "a child can never outlive the parent".
- **So a delete can now be refused with 503** when the engine fails after the permission check and before that question is answered.
  Nothing is deleted. It is still 202 when only the write fails (D5). `BehaviourScenarioTests` covers both, and its 202 test now breaks
  the engine's writes only.
- **Shipping has its own generated constants** (`src/Poc.Shipping/Schema`), because it may use nothing of `Poc.Application` but the ports.
  An architecture test holds it to that and to the client library; `verify.sh` checks the constants.
- **Sample teams in the tests are now called `logistics`,** because `shipping/parcel` is a real type.

**Where a real team would be stuck, or would copy platform code**
- Onboarding needs a pull request here (`authz/teams/<team>/`), then `deploy-schema` and `sync-registry`, run by hand.
- Shipping accepts the platform's user tokens (audience `poc-api`), so it holds tokens that it could send to the platform's user API. A
  real deployment needs an audience for each service.
- Shipping wrote its own token validation, its own "not found, then forbidden" checks, its own mapping of "no answer" to 503, and its
  own outbox.
- Its tests start the platform's API, platform service, issuer and engine.
- Grants on a parcel go through the platform's user API. The platform service never writes a role.

**Known limits**
- A customer deletion and a registration in the same moment can both succeed and leave an orphan.
- A registration answered 202 and finally refused later is logged and dropped. Nothing tells the user.
- A removal that is finally refused is logged, and the parcel's tuples stay in the engine.
- A demo-mode start or reset wipes the parcels' tuples, and shipping cannot send them again. Its database is in memory too.
- Registrations and removals are in the logs, not in the audit.

**Shown able to fail:** 7 deliberate breaks each failed a check: the question about other teams' objects, each of the two refusals that wait,
removing a refused parcel, `create_child`, the architecture rule, and an out-of-date constants file.

**Not verified:** a real issuer, TLS between the services, Postgres, more than one copy of either service, and Docker for shipping, which
has no Dockerfile and is not in Compose. The first design's branch recorded an occasional `DeadlineExceeded` while a test host starts.
