# platform-service-access Specification

## Purpose

Lets a team's service ask the platform who may do what, under its own identity, without holding the engine's key.

## Requirements

### Requirement: Services authenticate as themselves
The platform SHALL accept on its service routes only a token issued to a registered team service, and SHALL refuse such a
token on its user routes.

#### Scenario: Registered service
- **WHEN** the shipping service calls a service route with its own token
- **THEN** the platform treats the caller as the shipping team

#### Scenario: User token on a service route
- **WHEN** a signed-in user's token is presented to a service route
- **THEN** the call is refused

#### Scenario: Service token on a user route
- **WHEN** a service token is presented to a user route
- **THEN** the call is refused

#### Scenario: Unregistered service
- **WHEN** a validly signed service token names a service that is not registered
- **THEN** the call is refused

### Requirement: A service asks only about its own and shared types
A service SHALL be able to check permissions on types in its own namespace and on the shared types `platform`, `customer`
and `group`, and on no other types.

#### Scenario: Own type
- **WHEN** shipping asks whether a courier may view a parcel they are granted on
- **THEN** the answer is yes

#### Scenario: Another team's type
- **WHEN** shipping asks about a `commerce/wallet`
- **THEN** the call is refused and no answer is given

### Requirement: Lookup lists a service's own resources
A service SHALL be able to list the ids of resources of one of its own types that a named user holds a permission on.

#### Scenario: Two customers
- **WHEN** parcels exist under two customers and shipping looks up what one customer's administrator may view
- **THEN** only that customer's parcels are returned

### Requirement: Answers reflect the latest changes
A service check or lookup SHALL reflect every grant, revocation and registration completed before it was asked.

#### Scenario: Revocation
- **WHEN** a courier's role on a parcel is revoked and shipping then checks the courier's view permission
- **THEN** the answer is no

### Requirement: Platform failure denies
When the platform or its engine cannot answer, a team's service SHALL refuse the request and SHALL NOT treat it as allowed.

#### Scenario: Engine down
- **WHEN** SpiceDB is unreachable and a user asks shipping for a parcel
- **THEN** shipping answers that the service is unavailable and returns no parcel data
