# DMS Sample Configurations

This folder contains practical starting templates for AWS DMS when migrating/synchronizing AdventureWorks data into the two-table DynamoDB v1 design.

## Files

- `dms-task-settings.json` — Recommended base task settings for this workload.
- `table-mappings-core.json` — Example table mappings focused on transactional tables (Sales Orders, Products, Inventory, Work Orders).
- `table-mappings-party.json` — Example table mappings for people/HR data (Person, Employee, Department, etc.).

## Important Guidance

These mappings use a **staging approach**:

- DMS loads data into staging table names (e.g. `SalesOrderHeader_Staging`).
- A post-processing step (C# data loader from Phase 2, Lambda functions, or Glue jobs) is responsible for:
  - Transforming rows into the final DynamoDB item shapes (`ORDER#...`, `EMPLOYEE#...`, etc.)
  - Populating GSI keys
  - Performing denormalization
  - Building hierarchy paths (`Path` / `PathPrefix`)

This is strongly recommended over trying to do complex transformations inside DMS table mappings.

## Usage

1. Start with `dms-task-settings.json` as the base for your DMS task settings.
2. Customize the table mappings for your specific tables and transformation needs.
3. After the initial full load + CDC is stable, run the custom data loader / transformation jobs to shape the data into the final `AdventureWorks-Core` and `AdventureWorks-Party` tables.

See `docs/cutover/04-dms-cdc-setup.md` for architecture, mapping strategy, and cutover considerations.

## Limitations

DMS has limited ability to:
- Perform complex joins or denormalization
- Build hierarchical paths (Employee, BOM)
- Generate the synthetic GSI keys used in the v1 design

Plan to handle the above outside of DMS for best results.
