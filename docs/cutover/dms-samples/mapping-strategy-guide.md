# DMS Mapping Strategy Guide for AdventureWorks v1

## Philosophy

AWS DMS is excellent at moving rows from SQL Server to DynamoDB. It is **not** good at the complex transformations required by the locked single-table design in `docs/12-single-table-design-v1.md`.

**Recommended approach**:
- Use DMS for **base data movement** (full load + CDC of raw rows).
- Use post-processing (the C# data loader from Phase 2, Glue, or Lambda) for:
  - Building `Path` / `PathPrefix` hierarchies
  - Populating GSI keys
  - Performing denormalization (CustomerName, ProductName, etc.)
  - Handling temporal logic for BOM

This hybrid approach gives the best combination of reliability and design fidelity.

---

## Recommended Table Grouping

### Group 1: Good DMS Candidates (Direct or Light Transformation)

These tables can be loaded relatively cleanly by DMS:

- `Product`
- `ProductInventory` (good fit for GSI4)
- `SalesTerritory`
- `WorkOrder` (can feed GSI5)
- `Department`

### Group 2: Moderate Complexity (DMS + Light Post-Processing)

- `SalesOrderHeader`
- `SalesOrderDetail`
- `Person`
- `Employee`

### Group 3: High Complexity (Prefer Custom Loader / Repair)

- `BillOfMaterials` (temporal + hierarchy paths)
- `EmployeeDepartmentHistory`
- Any tables requiring heavy denormalization or GSI summary items

**Strategy**: Use DMS for Groups 1 & 2. Use the C# data loader + background repair jobs for Group 3 and for enriching GSI keys / denormalized fields.

---

## Example Mapping Approaches

### Approach 1: Staging Tables (Recommended for most teams)

1. DMS loads into staging tables (e.g. `SalesOrderHeader_Staging`).
2. A separate process (the data loader or Glue jobs) reads the staging tables.
3. The process transforms the data and writes into the final `AdventureWorks-Core` and `AdventureWorks-Party` tables with correct PK/SK/GSI keys.

This is the safest and most maintainable approach.

### Approach 2: Direct to Final Tables (Advanced)

Only attempt this for simple tables (Group 1) where:
- No denormalization is required
- GSI keys can be derived directly from source columns using DMS transformation rules or a Lambda

Example transformation rule for a simple GSI key:

```json
{
  "rule-type": "transformation",
  "rule-id": "101",
  "rule-name": "add-gsi4pk",
  "rule-target": "column",
  "object-locator": {
    "schema-name": "dbo",
    "table-name": "ProductInventory"
  },
  "rule-action": "add-column",
  "value": "GSI4PK",
  "expression": "\"PRODUCT#\" || \"ProductID\"",
  "data-type": { "type": "string", "length": 50 }
}
```

---

## Practical Table Mapping Examples

See the files in this folder for starting templates:

- `table-mappings-core.json` – Focuses on transactional tables with staging approach
- `table-mappings-party.json` – Focuses on people/HR tables

### Tips for Writing Good Mappings

1. **Always use explicit selection rules** rather than wildcards during initial migration.
2. **Add a CDC operation column** (`dms_cdc_operation`) so downstream processes know insert/update/delete.
3. **Rename tables** to `_Staging` suffix so it's obvious these are not the final tables.
4. **Filter columns** aggressively — only bring what you actually need in DynamoDB.
5. **Handle LOBs carefully** — set `LimitedSizeLobMode` unless you truly need full LOBs.

---

## When to Use Lambda Transformations

Use a Lambda function in the DMS task when you need:

- Complex calculations
- Conditional logic
- Lookup against other tables (limited)
- Custom formatting

**Warning**: Lambda transformations add latency and cost. Use them sparingly.

Example use case: Generating a composite GSI key that combines multiple source columns with formatting.

---

## Recommended Phased Approach

**Phase A (Initial Migration)**
- Use DMS to load Groups 1 & 2 into staging tables.
- Run the C# data loader to shape the data into final Core/Party tables.

**Phase B (Ongoing CDC)**
- Keep DMS CDC running for high-volume tables.
- Have the application dual-write handle new data.
- Run periodic repair jobs for any drift in denormalized fields or GSI keys.

**Phase C (Post-Cutover)**
- Turn off DMS CDC for tables that are fully managed by the new system.
- Keep DMS running in validation-only mode for a period as a safety net.

---

## References

- `docs/cutover/04-dms-cdc-setup.md`
- `docs/15-data-loading-strategy.md` (the custom loader that complements DMS)
- `docs/12-single-table-design-v1.md` (the target data model you are mapping to)