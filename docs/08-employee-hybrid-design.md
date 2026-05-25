# Employee Hierarchy – Hybrid Design (Materialized Path + Adjacency List)

**Status**: Detailed Design  
**Date**: 2026-05-24  
**Decision**: Proceeding with the Hybrid approach as requested.

---

## Overview of the Hybrid Strategy

We are using a combination of two well-known patterns:

1. **Materialized Path** (in the Sort Key) — Best for **downward** traversal (find all reports of a manager).
2. **Adjacency List** (via a `ManagerID` attribute + GSI) — Best for **upward** traversal and simple direct reports.

This hybrid gives us clean, efficient support for both:
- H1: Get full management chain upward
- H2: Get all direct + indirect reports downward
- H9: Combined view (employee + manager + direct reports)

---

## Entity Design

### Main Table Keys for Employee

| Attribute       | Example Value                  | Purpose |
|-----------------|--------------------------------|---------|
| **PK**          | `EMPLOYEE#17893`               | Unique employee lookup |
| **SK**          | `METADATA`                     | Main employee record |
| **ManagerID**   | `892`                          | Direct manager (Adjacency List) |
| **Path**        | `1#45#892#17893`               | Full path from root (Materialized Path) |
| **PathPrefix**  | `1#45#892#`                    | Used for GSI `begins_with` queries |

**GSI for Downward Traversal (Reports)**

- **GSI Name**: `GSI-Employee-Reports`
- **GSI1PK**: `PATH_PREFIX#<PathPrefix>`
- **GSI1SK**: `EMPLOYEE#<BusinessEntityID>`

**Example**:
- To find all reports of employee 892:
  - `GSI1PK = "PATH_PREFIX#1#45#892#"`
  - `GSI1SK` begins with `EMPLOYEE#`

### Optional GSI for Upward Traversal (Managers)

For very fast upward chain queries (H1), we can add a second GSI using a reversed path:

- **GSI Name**: `GSI-Employee-Managers`
- **GSI2PK**: `EMPLOYEE#<BusinessEntityID>`
- **GSI2SK**: `MANAGER#<ReversedPath>`

Or simpler: Use the `ManagerID` attribute + a GSI on `ManagerID` for direct reports, and handle upward traversal by walking the `Path` attribute in the application (usually only 4–8 levels deep in real orgs).

**Current Recommendation**: Start with **one strong downward GSI** + use the `Path` attribute for upward traversal. Add the second GSI only if upward queries are extremely frequent.

---

## Sample Items (Hybrid Design)

### Employee Item

```json
{
  "PK": "EMPLOYEE#17893",
  "SK": "METADATA",
  "EntityType": "Employee",
  "BusinessEntityID": 17893,
  "PersonID": 17893,
  "JobTitle": "Sales Representative",
  "HireDate": "2018-03-15",
  "OrganizationNode": "/1/45/892/17893/",
  "Path": "1#45#892#17893",
  "PathPrefix": "1#45#892#",
  "ManagerID": 892,
  "DepartmentID": 3,
  "CurrentManagerName": "David Campbell",   // Denormalized (optional)
  "CurrentDepartment": "Sales"
}
```

### Person Item (linked)

```json
{
  "PK": "PERSON#17893",
  "SK": "METADATA",
  "EntityType": "Person",
  "FirstName": "Garrett",
  "LastName": "Vargas",
  "PersonType": "EM"
}
```

---

## Query Examples

### H2 – Get All Reports for a Manager (Downward)

```python
response = dynamodb.query(
    TableName="AdventureWorks-Sales",
    IndexName="GSI-Employee-Reports",
    KeyConditionExpression="GSI1PK = :prefix AND begins_with(GSI1SK, :emp)",
    ExpressionAttributeValues={
        ":prefix": "PATH_PREFIX#1#45#892#",
        ":emp": "EMPLOYEE#"
    }
)
```

This returns the manager + all descendants in one query.

### H1 – Get Management Chain Upward

**Option A (Recommended for most cases)**:
- Read the employee's `Path` attribute (`1#45#892#17893`).
- Split the path and issue a `BatchGetItem` for each ancestor ID.

Since org depth is small (usually < 10 levels), this is fast and simple.

**Option B (if upward queries are very hot)**:
- Use a second GSI with reversed path (as mentioned above).

---

## Integration with Existing Design

Because this is a **single table**, the Employee items live alongside Sales items with no conflict (thanks to prefixes).

### Shared Person Entity

- Every `EMPLOYEE#<id>` has a `PersonID`.
- We can do a cheap `GetItem` on `PERSON#<PersonID>` to get name + contact info.
- This supports patterns like H3, H7, and H9 very naturally.

### Future Extension

The same `Path` + `PathPrefix` technique can later be applied to the **Bill of Materials** hierarchy (Production domain) using a different prefix (e.g. `BOM_PATH#...`).

---

## Write Considerations

### Creating a New Employee

- Generate the new `Path` by taking the manager’s `Path` + appending the new employee’s ID.
- Write the `EMPLOYEE#` item with both `ManagerID` and `Path` / `PathPrefix`.
- Optionally update the manager’s item if we denormalize “number of direct reports”.

### Updating Reporting Structure (Re-orgs)

This is the hardest part of hierarchy modeling.

Common strategies:
- Use DynamoDB Transactions when moving a subtree.
- Accept eventual consistency and use a background process to repair paths.
- For AdventureWorks sample data, we can assume relatively stable hierarchy (fewer re-orgs).

---

## Current Recommendations

- Use the **Hybrid approach** as described.
- One strong GSI for downward traversal (`GSI-Employee-Reports`).
- Use the `Path` attribute + `BatchGetItem` for upward traversal (simple and sufficient for most org charts).
- Share the `Person` entity with the Sales design.
- Keep `Department` assignment as a separate attribute / item for now (can be added to H6 later).

---

## Open Questions / Decisions

1. Do you want a second GSI specifically optimized for upward traversal (reversed path), or are you comfortable with `BatchGetItem` on the path?
2. How important is real-time consistency after a re-org (moving someone in the hierarchy)?
3. Should we also model Department membership in this same pass, or keep it separate?

---

**Next Step**

Please let me know how you’d like to proceed. Common options:

- Flesh out the full GSI definitions + sample queries for H1 and H2.
- Update the main Entity Chart with this Hybrid Employee design.
- Show how this hierarchy design would coexist with the Sales items in the same table (example items side-by-side).
- Start mapping the remaining HR patterns (H3, H6, H7, H9) on top of this structure.
- Anything else.

Just say the word and I’ll keep going.