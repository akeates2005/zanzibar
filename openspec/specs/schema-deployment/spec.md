# schema-deployment Specification

## Purpose

Defines how a SpiceDB schema is checked, compared with the live schema, approved and written, so that nobody loses or
gains access through a schema change that no one looked at.

## Requirements

### Requirement: Schema must pass its validation files
The system SHALL refuse to deploy a schema unless every validation file beside it or in a folder below it tests that
same schema and passes with warnings treated as errors. An approval code SHALL NOT override this refusal.

#### Scenario: An assertion fails
- **WHEN** an operator deploys a schema that makes one validation assertion fail
- **THEN** the command refuses, shows the failure, and leaves the live schema unchanged

#### Scenario: No validation file
- **WHEN** an operator deploys a schema that has no validation file beside it or in a folder below it
- **THEN** the command refuses and says that a validation file is needed

#### Scenario: Validation file for another schema
- **WHEN** a validation file beside the schema or in a folder below it does not name that schema as the one it tests
- **THEN** the command refuses and names the validation file

#### Scenario: Validator not available
- **WHEN** the validation tool is not installed
- **THEN** the command refuses and names the missing tool

### Requirement: Schema matches its source files
The system SHALL deploy a schema only from its whole folder, and SHALL refuse one that its source files do not compile to.

#### Scenario: Compiled file edited by hand
- **WHEN** an operator deploys a schema file that differs from what the folder's source files compile to
- **THEN** the command refuses and leaves the live schema unchanged

### Requirement: Teams keep to their own types
The system SHALL refuse a schema in which a team's folder declares a name outside its prefix, a team's type breaks the contract for
types, or a team's rule depends on a permission that the platform's contract or the owning team's exports do not list. An
approval code SHALL NOT override this refusal.

#### Scenario: A rule reaches into another team
- **WHEN** a team's permission follows an arrow to a permission that the owning team does not export
- **THEN** the command refuses, and names the permission, the type and the owning team

#### Scenario: Everyone may hold a role
- **WHEN** a team's schema lets every user hold a role on its type
- **THEN** the command refuses and names the relation

### Requirement: Effects on other teams are named
The system SHALL name, with each changed or removed relation, permission or type, the permissions under another prefix that the
live schema computes from it.

#### Scenario: Another team depends on the changed rule
- **WHEN** a team changes a permission that another team's permission follows
- **THEN** the command lists the other team's permission with the change, and asks for approval

### Requirement: Schema must hold what the application uses
The system SHALL refuse to deploy a schema that lacks a type, relation or permission this application uses, and SHALL name
what is missing. An approval code SHALL NOT override this refusal.

#### Scenario: Permission in use is removed
- **WHEN** an operator deploys a schema without a permission this application checks, with or without an approval code
- **THEN** the command refuses, names that permission and its type, and leaves the live schema unchanged

### Requirement: Every difference is listed
The system SHALL list each difference between the live schema and the new one, naming the type and the relation, permission
or caveat concerned, before it writes anything.

#### Scenario: Several differences
- **WHEN** the new schema adds one permission and changes the rule of another
- **THEN** the output names both, and marks the changed rule as needing approval

#### Scenario: Nothing to deploy
- **WHEN** the new schema does not differ from the live one
- **THEN** the command succeeds, says that there is nothing to deploy, and writes nothing

### Requirement: New items deploy without approval
The system SHALL deploy without an approval code when every difference is a new type, relation, permission or caveat, and no rule in
the live schema already refers to the name of a new relation or permission through another object.

#### Scenario: First deployment
- **WHEN** an operator deploys a valid schema to a SpiceDB that has none
- **THEN** the schema is written without an approval code

#### Scenario: New permission
- **WHEN** the only difference is a new permission on an existing type
- **THEN** the schema is written without an approval code

### Requirement: Other differences need approval
The system SHALL refuse to write when any difference does not qualify to deploy without approval, unless the operator gives
the approval code for that deployment. The refusal SHALL print the code and SHALL be distinguishable from other failures by its exit code.

#### Scenario: Rule changed
- **WHEN** an operator deploys a schema that lets wallet viewers spend, without an approval code
- **THEN** the command lists the changed permission, prints an approval code, and leaves the live schema unchanged

#### Scenario: More subjects may hold a role
- **WHEN** the new schema lets every user hold an existing role on a platform type, and no approval code is given
- **THEN** the command lists the changed relation, prints an approval code, and leaves the live schema unchanged

#### Scenario: New permission that an existing rule already uses
- **WHEN** a live rule follows `owner` to `assist`, an owner may be a platform, platforms have no `assist`, and the new schema
  adds it to them
- **THEN** the command lists the new permission as needing approval, prints a code, and leaves the live schema unchanged

#### Scenario: Another team's type is missing
- **WHEN** the live schema holds a type with no data that the new schema leaves out, and no approval code is given
- **THEN** the command lists the removed type, prints an approval code, and the type is still in the live schema

#### Scenario: Approved
- **WHEN** the operator repeats the command with the code it printed, and nothing has changed since
- **THEN** the schema is written

### Requirement: Approval covers one exact deployment
An approval code SHALL be valid only for the schema file, the live schema and the SpiceDB address it was printed for.

#### Scenario: File edited after approval
- **WHEN** the schema file changes after the code was printed and the operator uses that code
- **THEN** the command refuses, lists the current differences and prints a new code

#### Scenario: Live schema changed after approval
- **WHEN** someone else changes the live schema after the code was printed and the operator uses that code
- **THEN** the command refuses, lists the current differences and prints a new code

#### Scenario: Code from another environment
- **WHEN** the operator uses a code that was printed for a different SpiceDB address
- **THEN** the command refuses

### Requirement: Live schema is checked again before writing
The system SHALL read the live schema again immediately before writing, and SHALL refuse to write when it is no longer the
schema that was compared.

#### Scenario: Changed during the run
- **WHEN** the live schema changes between the comparison and the write
- **THEN** the command refuses, says that the live schema changed, and does not write

### Requirement: Result is confirmed
After writing, the system SHALL compare the live schema with the deployed one, and SHALL report success only when they do
not differ.

#### Scenario: Written and confirmed
- **WHEN** the write succeeds and the live schema matches
- **THEN** the command reports success

#### Scenario: Overwritten by someone else
- **WHEN** the live schema differs from the deployed one straight after the write
- **THEN** the command fails and says that the live schema is not the one it wrote

#### Scenario: Answer to the write is lost
- **WHEN** the write times out but SpiceDB applied it
- **THEN** the command finds that the live schema matches and reports success

#### Scenario: SpiceDB cannot be read after the write
- **WHEN** the write was sent and SpiceDB then cannot be reached
- **THEN** the command fails, says that the result is unknown, and tells the operator to run it again

### Requirement: Data still in use is never dropped
The system SHALL fail and report SpiceDB's reason when SpiceDB refuses a schema because relationships still use something it
removes, even with a valid approval code.

#### Scenario: Removed type still holds data
- **WHEN** an approved schema leaves out a type that still has relationships
- **THEN** the command fails with SpiceDB's reason, and the live schema and the relationships are unchanged

### Requirement: Check without writing
The system SHALL offer a check that gives the same refusals, list and approval code as a deployment and never writes.

#### Scenario: Check of a safe change
- **WHEN** an operator checks a schema that only adds a permission
- **THEN** the command lists the addition, succeeds, and leaves the live schema unchanged

### Requirement: Output holds no credentials
The system SHALL name the SpiceDB address it is about to change, and SHALL NOT print or log the preshared key.

#### Scenario: Any run
- **WHEN** the command runs, whether it succeeds or fails
- **THEN** its output names the SpiceDB address and does not contain the preshared key
