# object-deletion Specification

## Purpose

Deleting a customer, domain, wallet or subscription without leaving behind anything that inherits its access from it.

## Requirements

### Requirement: An object with children is not deleted
The system SHALL refuse to delete an object while any team's object has it as its parent.

#### Scenario: Another team's object under a customer
- **WHEN** an administrator deletes a customer whose only children are another team's objects
- **THEN** the request is refused as a conflict and the customer remains

#### Scenario: The children are gone
- **WHEN** those objects have been deleted and the administrator deletes the customer again
- **THEN** the customer is deleted

### Requirement: An unanswered question refuses the deletion
The system SHALL delete nothing while the engine cannot say whether another team's objects are under the object.

#### Scenario: Engine fails after the permission check
- **WHEN** the engine allows the deletion but then cannot say what is under the object
- **THEN** the request is answered with 503 and the object remains
