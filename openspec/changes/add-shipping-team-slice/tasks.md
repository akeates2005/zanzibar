# Tasks

Follow the repository's rules for each group: mutation-check new behaviour, and edit source with Edit/Write only.

## 1. Try what the design rests on

- [x] 1.1 Add preconditions to the relationship store and verify with adapter tests on a real SpiceDB what "must match" and "must not match" do on a first write, a repeat and a conflicting parent
- [x] 1.2 Add service tokens to the stub issuer for configured client ids, and verify with tests that the token has the service audience, names the client and carries no user id, and that an unknown client gets none

## 2. Schema

- [x] 2.1 Add `customer#create_child = admin` with its constant, and verify that the constants test and `zed validate` pass and `authz/validation.yaml` is unchanged
- [x] 2.2 Add `authz/teams/shipping/shipping.zed`, its validation file and a compose script, validate the composed schema as a `verify.sh` stage, and verify the stage fails on a wrong assertion

## 3. Platform: identity and questions

- [x] 3.1 Add the service scheme, team registration and the `/platform/v1` group with readiness gating, and verify each scenario of "Services authenticate as themselves", plus 503 while not ready and that the endpoint declaration tests cover the new routes
- [x] 3.2 Add check and lookup limited to the caller's scope, and verify with integration tests for each remaining scenario in `platform-service-access` except "Platform failure denies"

## 4. Platform: objects

- [x] 4.1 Add register and remove as outbox messages applied by the projector, and verify each scenario in `team-object-registration` except customer deletion, including a fault-free concurrent registration under two customers that leaves one parent
- [x] 4.2 Refuse deleting a customer that any type names as parent, and verify both scenarios and that the PRD's existing 409 behaviour is unchanged
- [x] 4.3 Update the OpenAPI file and generated client types, and verify the contract test and `npm run typecheck` pass

## 5. Client library and shipping service

- [x] 5.1 Add `Poc.Platform.Client`, and verify with tests that an unreachable platform, a timeout and a 5xx all surface as "no answer" and never as allowed
- [x] 5.2 Add the shipping service with its database and parcel endpoints, and verify each scenario of the first three requirements in `shipping-parcels` with both services against a real SpiceDB
- [x] 5.3 Add shipping's outbox, and verify with fault-injected tests both scenarios of "Registration survives a platform outage" and "Platform failure denies"
- [x] 5.4 Add an architecture test that shipping references no platform project but the client library, and verify it fails when a reference to `Poc.Application` is added

## 6. Record what was learned

- [x] 6.1 Document how to run both services in `README.md`, and verify by running the documented commands as written
- [x] 6.2 Record in `DECISIONS.md` the decisions, known limits, and every place a real team would have been stuck or had to copy platform code, and update `NEXT-STEPS.md` steps 6 and 7
- [x] 6.3 Repeat the integration suite three times plus once under load, run `./verify.sh`, commit, run it on a clean clone, and verify no leftover processes or ports

## Workflow follow-up

- Archive the change once Andrew has accepted it, which creates the three main specs.
