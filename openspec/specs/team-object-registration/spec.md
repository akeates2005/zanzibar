# team-object-registration Specification

## Purpose

Lets a team's service place its objects in the shared hierarchy and remove them, without letting it change anything it does
not own or grant anyone access.

## Requirements

### Requirement: A service registers its objects under a parent
A service SHALL be able to register an object of its own type under an existing parent that the schema allows. Repeating
the same registration SHALL succeed and change nothing.

#### Scenario: New parcel
- **WHEN** shipping registers a parcel under a customer
- **THEN** that customer's administrators hold the parcel's permissions and the Access tab offers its roles

#### Scenario: Repeated registration
- **WHEN** shipping registers the same parcel under the same customer again
- **THEN** the call succeeds and the parcel still has one parent

#### Scenario: Parent does not exist
- **WHEN** shipping registers a parcel under a customer that does not exist
- **THEN** the call is refused and nothing is written

### Requirement: A change the engine has not taken yet is reported as pending
When the platform has accepted a registration or removal that the engine has not yet applied, it SHALL say so, and SHALL
apply it later without being asked again, in the order received for that object.

#### Scenario: Engine fails at the write
- **WHEN** the engine fails after the registration was checked and before it was written, and later recovers
- **THEN** the caller is told it is pending, and the object is registered without another call

### Requirement: An object has one parent
The platform SHALL refuse to register a second parent for an object.

#### Scenario: Different customer
- **WHEN** shipping registers an existing parcel under another customer
- **THEN** the call is refused and the parcel keeps its first parent

### Requirement: A service changes only its own objects' place
A service SHALL be able to register and remove objects of its own namespace only, and SHALL have no way to write a grant.

#### Scenario: Another team's type
- **WHEN** shipping tries to register or remove a `commerce/domain` or a `customer`
- **THEN** the call is refused and nothing changes

### Requirement: Removal takes every relationship with it
Removing an object SHALL delete its parent and every grant on it.

#### Scenario: Removed and registered again
- **WHEN** a parcel with a courier is removed and a parcel with the same id is registered again
- **THEN** the former courier has no access to it

### Requirement: An object with children cannot be removed
The platform SHALL refuse to remove an object while another object has it as parent.

#### Scenario: Nested team types
- **WHEN** a service removes an object that another of its objects sits under
- **THEN** the removal is refused with a conflict and both keep their places

### Requirement: Group deletion reaches other teams' objects
Deleting a group SHALL remove its grants from every team's objects.

#### Scenario: Group granted on a parcel
- **WHEN** a group granted a role on a parcel is deleted
- **THEN** its members lose the access that grant gave

### Requirement: A customer with any team's objects cannot be deleted
The platform SHALL refuse to delete a customer while any object of any type has it as parent.

#### Scenario: Only parcels remain
- **WHEN** a customer has no domains or groups but has a parcel, and its deletion is requested
- **THEN** the deletion is refused with a conflict and the customer and parcel are unchanged

#### Scenario: Parcel removed
- **WHEN** the last parcel is removed and the deletion is requested again
- **THEN** the customer is deleted
