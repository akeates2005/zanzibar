# Proposal

## Why

The aim is for development teams to use this solution for their own access control while a platform team runs the
infrastructure. No second team exists, so what a team needs from the platform is guesswork: a new type already works in the
Access tab (`NewTeamTypeTests`), but no service outside this app can check a permission or record where its objects sit.
Building one thin second team shows the gaps through use before the platform is built out.

## What Changes

- A new **shipping service** with its own database and one type, `shipping/parcel`, whose parent is a customer.
- The platform (today's API) gains **service endpoints** to check permissions, look up resources, and register or remove a
  team's objects. A team's service never holds the SpiceDB key.
- A team's service authenticates with **its own service token** and names the user in the request. The stub issuer learns to
  issue one.
- A small **client library** is the only platform code the shipping service may reference.
- `customer` gains a `create_child` permission, so a new team type needs no new permission per team.
- Deleting a customer is refused while **any** team's objects sit under it, not only this app's.

Not in this change: cross-team references and the same-customer rule, the `authz/*` ownership registry, the multi-team
schema gate and deploy pipeline, a shipping user interface, Docker, Postgres.

## Capabilities

### New Capabilities

- `platform-service-access`: how a team's service identifies itself to the platform and asks who may do what.
- `team-object-registration`: how a team's service records and removes its objects in the shared hierarchy, and what that
  protects.
- `shipping-parcels`: what the shipping service does with parcels, as the first consumer of the two above.

### Modified Capabilities

None. The existing specs cover drift repair, schema deployment, start-up and bootstrap, and none of their requirements
change.

## Impact

- `src/Poc.Api`: new route group, a second authentication scheme, readiness gating for the new routes, OpenAPI file and
  generated client types.
- `src/Poc.Application`: `CustomerSchema` constants, customer deletion, object registration.
- `src/Poc.DevIssuer`: service tokens.
- New projects for the client library and the shipping service; `authz/schema.zed` and `authz/teams/shipping/`.
- `verify.sh`: validates the shipping schema file. The PRD access matrix is unchanged.
