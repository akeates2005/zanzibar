# shipping-parcels Specification

## Purpose

A second team's service that creates, shows and deletes parcels, with every access decision made by the platform.

## Requirements

### Requirement: Creating a parcel needs permission on the customer
The shipping service SHALL create a parcel under a customer only for a user who may create children of that customer.

#### Scenario: Customer administrator
- **WHEN** a customer's administrator creates a parcel for it
- **THEN** the parcel is created and registered under that customer

#### Scenario: Viewer
- **WHEN** a customer's viewer tries to create a parcel for it
- **THEN** the request is refused as forbidden and nothing is stored

#### Scenario: Another customer
- **WHEN** a user with no access to a customer tries to create a parcel for it
- **THEN** the request is answered as not found and nothing is stored

### Requirement: Users see only their parcels
The shipping service SHALL list and return only parcels the caller may view, and SHALL answer not found for any other.

#### Scenario: Courier
- **WHEN** a user granted courier on one parcel lists parcels
- **THEN** the list holds that parcel only

#### Scenario: Hidden parcel
- **WHEN** a user asks for a parcel they may not view
- **THEN** the answer is not found, the same as for a parcel that does not exist

### Requirement: Deleting a parcel needs delete permission
The shipping service SHALL delete a parcel only for a user holding its delete permission, and SHALL then remove it from the
platform.

#### Scenario: Courier tries to delete
- **WHEN** a courier deletes a parcel they can view
- **THEN** the request is refused as forbidden

#### Scenario: Administrator deletes
- **WHEN** the customer's administrator deletes the parcel
- **THEN** it no longer appears and its courier loses access

### Requirement: Registration survives a platform outage
A parcel created or deleted while the platform cannot be reached SHALL be reported as pending and SHALL be applied, in
order, once the platform is back. A pending parcel SHALL grant no access.

#### Scenario: Platform returns
- **WHEN** the platform fails after permission was checked but before registration, and later recovers
- **THEN** the create request reports pending, and the parcel becomes viewable without being created again

#### Scenario: Deleted while pending
- **WHEN** the creator deletes a parcel the platform has not yet taken
- **THEN** the answer is not found, and the parcel is still registered once the platform returns

#### Scenario: Deleted before the reply to its registration arrived
- **WHEN** the platform took a registration, the reply was lost, and the parcel is then deleted
- **THEN** after recovery no relationship for the parcel remains
