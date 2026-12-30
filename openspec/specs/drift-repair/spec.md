# drift-repair Specification

## Purpose

Protects relationships from being deleted by a reconciliation repair that compares SpiceDB with a database that has lost
its data, or the reverse.

## Requirements

### Requirement: Repair needs data in both stores
In preserve mode, the system SHALL refuse a reconciliation repair while either store is empty, and SHALL change neither
store.

#### Scenario: Database has lost its data
- **WHEN** a repair is requested in preserve mode while the database is empty and SpiceDB holds relationships
- **THEN** the repair is refused and every relationship is kept

#### Scenario: Ordinary drift
- **WHEN** a platform administrator requests a repair in preserve mode while both stores hold data and one parent
  relationship is missing
- **THEN** the missing relationship is written and reconciliation reports no drift

### Requirement: Repair does not claim to restore grants
Reconciliation SHALL compare only parent and owner relationships, and the System screen SHALL say that repair does not
restore grants or group memberships.

#### Scenario: A grant is missing
- **WHEN** a grant has been deleted directly from SpiceDB and a platform administrator runs a repair
- **THEN** the grant is not restored

#### Scenario: System screen
- **WHEN** a platform administrator opens the System screen
- **THEN** the repair section says that grants and group memberships are not restored
