# system-bootstrap Specification

## Purpose

Lets an operator give an empty system its first platform administrator deliberately, once, and with an audit record.

## Requirements

### Requirement: Bootstrap creates the first administrator
The system SHALL provide a command that, given a user's id, display name and email address, creates that user and grants
them platform administrator, and creates nothing else.

#### Scenario: Empty system
- **WHEN** an operator runs the command with the schema deployed and both stores empty
- **THEN** the command succeeds, the database holds that one user, and that user is a platform administrator

#### Scenario: API is waiting
- **WHEN** the API is running and waiting for bootstrap, and the command succeeds
- **THEN** the API becomes ready without a restart and the new administrator can use it

### Requirement: Bootstrap is audited
The grant made by the command SHALL appear in the grant audit as made by the system.

#### Scenario: Audit after bootstrap
- **WHEN** the command has succeeded
- **THEN** the platform's grant audit holds one applied grant, made by the system actor, naming the new administrator

### Requirement: Bootstrap refuses a system with data
The command SHALL refuse, exit with a non-zero status and change nothing when either store holds data, except when it is
resuming its own interrupted run.

#### Scenario: Already bootstrapped
- **WHEN** an operator runs the command on a system that has an administrator
- **THEN** the command fails, says the system already holds data, and changes neither store

#### Scenario: Only SpiceDB holds data
- **WHEN** the database is empty and SpiceDB holds relationships
- **THEN** the command fails, says SpiceDB already holds data, and changes neither store

### Requirement: Interrupted bootstrap can be resumed
The command SHALL complete when it is run again for the same user after an interruption left only that user, and audit
rows for their administrator grant, in the database.

#### Scenario: Interrupted before the grant
- **WHEN** an earlier run stopped after creating the user and before writing the grant, and the operator runs the same
  command again
- **THEN** the command succeeds and that user is a platform administrator

#### Scenario: Different user after an interruption
- **WHEN** an earlier run was interrupted and the operator runs the command for a different user
- **THEN** the command fails, says the database already holds data, and changes neither store

### Requirement: Bootstrap checks before it writes
The command SHALL fail with a non-zero status and change nothing when it is run in demo mode, when its input is invalid,
or when SpiceDB is unreachable or lacks a usable schema.

#### Scenario: No schema
- **WHEN** the command runs against a SpiceDB with no schema
- **THEN** it fails, says the schema is missing, and creates no user

#### Scenario: Demo mode
- **WHEN** the command runs with demo mode configured
- **THEN** it fails, says that bootstrap needs preserve mode, and changes neither store

### Requirement: Bootstrap keeps personal details out of logs
The command SHALL NOT write the email address to its output or its logs.

#### Scenario: Successful run
- **WHEN** the command succeeds
- **THEN** its output names the user's id and does not contain the email address
