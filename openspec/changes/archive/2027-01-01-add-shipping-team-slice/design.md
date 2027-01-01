# Design

## Context

- A type with no C# already works in the Access tab, provided its `parent` tuple exists (`NewTeamTypeTests`). Nothing
  outside this app can write that tuple or ask a check.
- The API has one JWT scheme and rejects a token with no `extension_userId` (`Program.cs`, `OnTokenValidated`). The stub
  issuer issues user tokens only (`DevIssuerApp.cs`).
- Readiness gating covers `/api` only (`ReadinessMiddleware.cs`).
- Customer deletion looks for children in this app's database only (`EfQueries.HasChildrenAsync`). The PRD says a child can
  never outlive its parent (`PRD.md:233`).
- The broader direction is `NEXT-STEPS.md` step 7 (Proposed) and `DECISIONS.md`, "Multi-team service design".

## Goals / Non-Goals

**Goals:** a second service that does one real job end to end using only what a real team would be given, and a written list
of what was awkward or missing.

**Non-Goals:** cross-team references, the ownership registry, schema gates and multi-team deployment, extracting the
application's ports into packages, audit of registrations, rate limits, a shipping UI, Docker, Postgres, moving a parcel
to another customer.

## Decisions

**1. The service endpoints live in `Poc.Api`, under `/platform/v1`.** A separate platform service is the designed end state,
but splitting first would move code without teaching us anything about consumers. A separate prefix keeps them out of the
`/api` group and its user filter. They get their own authentication policy, an access declaration like every endpoint, and
the same readiness gate.

**2. Two schemes told apart by audience.** User tokens keep audience `poc-api`. Service tokens get audience
`poc-platform` and a client id claim. Audience separation makes each scheme refuse the other's tokens without custom code.
The stub issuer issues service tokens for client ids in its configuration. Alternative rejected: forwarding the user's
token as well, which leaves background writes with no identity. How B2C or its successor issues such tokens has not been
checked.

**3. The platform trusts the service to name the user.** Chosen by Andrew. The exposure is bounded by the service's scope:
it can only ask about its own and the shared types.

**4. A team is registered in configuration** (`Poc:Teams:<namespace>:ClientId`). It stands in for the `authz/*` registry,
which is designed but not part of this slice.

**5. Services register objects; the projector writes them.** `PUT` and `DELETE` on `/platform/v1/objects` take a type, id
and parent. There is no relation parameter, so a grant cannot be expressed. The platform checks the type is in the caller's
namespace and a resource type, the parent type is allowed by the schema, the parent exists, and the object has no other
parent. It then adds an outbox message and flushes, so the projector stays the only writer of structural tuples
(`PRD.md:241`). Chosen by Andrew over a third writer recorded as a deviation.
- The projector writes with preconditions "no parent yet" and "the parent still exists". When one fails it writes nothing:
  the message is done, and the platform reads the engine to tell the caller whether its parent or another one holds.
- The answer is 200 when the requested parent is in the engine, 202 while the message is still waiting, and 409 otherwise.
- Removal is accepted without asking the engine, and answers 202 while waiting. Messages for one object apply in order.
- Preconditions on `IRelationshipStore`: tried on SpiceDB v1.57.1. A failed one is `FailedPrecondition` with the text
  "unable to satisfy write precondition", and "must not match" also refuses an identical repeat.

**6. Customer deletion asks the engine and the outbox.** Before raising the event, look for a registration still waiting
under the customer, and for a tuple with the customer as `parent` subject on every type whose `parent` allows a customer.
The database check stays.

**7. One generic `customer#create_child = admin`.** A `create_<type>` per team would make every onboarding a core change.
`create_domain` stays as it is. No matrix cell changes.

**8. Shipping's schema is a separate file, composed by concatenation.** `authz/teams/shipping/shipping.zed` is appended to
`authz/schema.zed` by a script, and the platform is pointed at the result with `Poc:SchemaPath`, as `NewTeamTypeTests` does
today. `authz/schema.zed` alone stays the default. Composable `use import` is better and belongs with the schema gate.

```
definition shipping/parcel {
    relation parent: customer
    relation courier: user | group#member

    permission admin = parent->admin
    permission support_view = parent->support_view
    permission view = courier + admin + support_view
    permission delete = parent->admin
    permission manage_access = admin
}
```

**9. The client library is new and small** (`Poc.Platform.Client`): check, lookup, register, remove, token handling, and one
exception for "no answer". It does not reuse `IAuthorizer`, which lives in `Poc.Application` and carries operations a team
has no use for. An architecture test keeps shipping's only platform reference to this library.

**10. Shipping keeps an outbox.** The same shape as this app's: save parcel and message together, flush at once, retry in
order per parcel, answer 202 while pending. This code will be duplicated; whether it belongs in the library is one of the
things this slice is meant to show.

**11. Shipping accepts the same user tokens as the platform** and runs on port 5081. A per-service audience is left for the
identity provider work.

## Risks / Trade-offs

- [A customer deletion and a registration at the same moment can both succeed, leaving an orphan] → Accepted for the slice,
  recorded in `DECISIONS.md`; closing it needs a lock or a deletion marker.
- [A demo-mode start or reset wipes parcels' tuples while shipping's database keeps the parcels] → Known limit; shipping has
  no republish. Tests start both together.
- [Deploying `authz/schema.zed` alone onto an engine with parcels] → The engine refuses to remove a type that holds data;
  with none it removes it silently. The multi-team gate is where this is solved.
- [A stolen service token can act as any user within shipping's scope] → Short token lifetime; revisit with the registry.
- [Shipping's lookup then database filter grows with what a user can see] → Same shape as this app today; measured later.

## Open Questions

- Should the outbox move into the client library? Answer after the slice, from the duplication it produces.
