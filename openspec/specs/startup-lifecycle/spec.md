# startup-lifecycle Specification

## Purpose

Defines when the system may serve requests, what start-up and loss recovery are allowed to change in each start-up mode,
and how the system explains that it is not ready.

## Requirements

### Requirement: Start-up mode
The system SHALL support a demo mode and a preserve mode, selected by configuration, and SHALL use demo mode when none is
configured.

#### Scenario: No mode configured
- **WHEN** the API starts with no start-up mode configured
- **THEN** it runs in demo mode

#### Scenario: Unknown mode
- **WHEN** the API starts with a start-up mode it does not recognise
- **THEN** it refuses to start and names the invalid setting

### Requirement: Mode and database settings agree
The system SHALL refuse to start when the start-up mode and the database location contradict each other, before it reads
or changes either store.

#### Scenario: Preserve mode without a database file
- **WHEN** the API starts in preserve mode with no database file configured
- **THEN** it refuses to start and names the missing setting

#### Scenario: Database file configured in demo mode
- **WHEN** the API starts in demo mode with a database file configured
- **THEN** it refuses to start, and neither the file nor any relationship is changed

### Requirement: Demo start-up rebuilds both stores
In demo mode, start-up, a system reset and recovery from schema loss SHALL write the schema, delete every relationship,
clear the database and load the demo scenario.

#### Scenario: Restart in demo mode
- **WHEN** a user has created a group and the API restarts in demo mode
- **THEN** the group is gone and both stores hold exactly the demo scenario

#### Scenario: Schema lost in demo mode
- **WHEN** SpiceDB loses its schema while the API is serving in demo mode
- **THEN** the API becomes unready, rebuilds both stores and becomes ready again without anyone asking

### Requirement: Preserve start-up keeps existing data
In preserve mode, start-up SHALL NOT delete any relationship or database row, load demo data, or write the SpiceDB schema.

#### Scenario: Restart in preserve mode
- **WHEN** a user has created a group and been granted a role, and the API restarts in preserve mode
- **THEN** the group, the grant and the grant audit are all still there and the API becomes ready

#### Scenario: Schema owned by someone else
- **WHEN** the deployed schema contains definitions this application does not know and the API starts in preserve mode
- **THEN** the deployed schema is unchanged after start-up

### Requirement: Preserve mode needs a usable schema
In preserve mode, the system SHALL stay unready while SpiceDB has no schema, or while the schema lacks a type, relation or
permission the application depends on, and SHALL name what is missing.

#### Scenario: No schema deployed
- **WHEN** the API starts in preserve mode against a SpiceDB with no schema
- **THEN** it stays unready, reports that the schema is missing and writes no schema

#### Scenario: Schema lacks a permission
- **WHEN** the deployed schema lacks a permission the application checks
- **THEN** the API stays unready and names that permission and its type

#### Scenario: Schema deployed later
- **WHEN** the API is unready because the schema is missing, both stores hold data, and an operator deploys the schema
- **THEN** the API becomes ready without a restart

### Requirement: Mismatched stores are never served
In preserve mode, the system SHALL stay unready and change neither store when exactly one of the database and SpiceDB
holds data. SpiceDB holds data when any relationship exists on a type this application uses.

#### Scenario: SpiceDB is empty
- **WHEN** the API starts in preserve mode with data in the database and no relationships in SpiceDB
- **THEN** it stays unready, reports that SpiceDB is empty while the database is not, and changes neither store

#### Scenario: Database is empty
- **WHEN** the API starts in preserve mode with relationships in SpiceDB and an empty database
- **THEN** it stays unready, reports that the database is empty while SpiceDB is not, and changes neither store

#### Scenario: Operator restores the missing data
- **WHEN** the API is unready because one store is empty and an operator restores that store
- **THEN** the API becomes ready without a restart

#### Scenario: Smaller drift
- **WHEN** both stores hold data and one parent relationship is missing from SpiceDB
- **THEN** the API becomes ready and reconciliation reports the missing relationship

### Requirement: An empty system waits for bootstrap
In preserve mode, the system SHALL stay unready while both stores are empty, and SHALL report that it has not been
bootstrapped.

#### Scenario: First start
- **WHEN** the API starts in preserve mode with the schema deployed and both stores empty
- **THEN** it stays unready, reports that it needs bootstrapping, and adds no data

### Requirement: Loss while running stops service
In preserve mode, the system SHALL become unready when SpiceDB loses its schema or its data while the API is serving, and
SHALL NOT rebuild or clear either store.

#### Scenario: Schema lost while serving
- **WHEN** SpiceDB restarts and loses its schema and data while the API is serving in preserve mode
- **THEN** API requests are refused with 503 and every database row is kept

#### Scenario: Data lost but schema put back
- **WHEN** SpiceDB loses its data and the schema is deployed again before the next check
- **THEN** the API still becomes unready and reports that SpiceDB is empty while the database is not

### Requirement: Pending structural changes are applied at start-up
In preserve mode, start-up SHALL apply waiting structural changes before the API becomes ready, and SHALL stay unready
while SpiceDB cannot be reached.

#### Scenario: Changes waiting from before the restart
- **WHEN** the API stopped after saving a new wallet and before writing its relationship, and starts again in preserve mode
- **THEN** the wallet's relationship exists in SpiceDB when the API becomes ready

### Requirement: Failed changes do not block start-up
In preserve mode, a structural change that has permanently failed SHALL NOT stop the API from becoming ready, and SHALL
stay visible to a platform administrator.

#### Scenario: Restart with a permanently failed change
- **WHEN** one structural change has used all its attempts and the API restarts in preserve mode
- **THEN** the API becomes ready and the System screen lists the failed change

### Requirement: Unready systems say why
While the system is not ready, `GET /health` and refused API requests SHALL return 503 with a reason. The reason SHALL
NOT contain object names, user details or credentials.

#### Scenario: Health while a store is empty
- **WHEN** anyone requests `/health` while SpiceDB is empty and the database is not
- **THEN** the response is 503 and its reason identifies which store is empty

#### Scenario: API request while unready
- **WHEN** a signed-in user calls an `/api` endpoint while the system waits for bootstrap
- **THEN** the response is a 503 problem whose detail gives the same reason as `/health`

### Requirement: Reset is refused in preserve mode
In preserve mode, the system SHALL refuse the system reset and change neither store.

#### Scenario: Administrator calls reset
- **WHEN** a platform administrator calls the reset endpoint in preserve mode
- **THEN** the response is 409 with a stable code and both stores are unchanged

#### Scenario: System screen in preserve mode
- **WHEN** a platform administrator opens the System screen in preserve mode
- **THEN** the screen offers no reset
