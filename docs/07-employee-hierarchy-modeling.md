# Employee Hierarchy Modeling in DynamoDB

**Status**: First Draft  
**Date**: 2026-05-24

---

## Context

We are now expanding the single-table design beyond Sales to include the **Human Resources / Employee** domain, specifically the hierarchical access patterns.

### Key Access Patterns to Support

From our catalog, the most important hierarchy-related patterns are:

- **H1**: Get full management chain **upward** for an employee (recursive)
- **H2**: Get all direct + indirect reports **downward** for a manager (recursive)
- **H3 / H9**: Get an employee + their manager + their direct reports (combined view)
- **H6**: List current employees in a specific department

These patterns map to the stored procedures:
- `uspGetEmployeeManagers`
- `uspGetManagerEmployees`

---

## Modeling Challenges

Hierarchies are one of the classic hard problems in DynamoDB because:

- DynamoDB has no native recursive queries (unlike SQL CTEs with `OrganizationNode`).
- We need efficient traversal both **up** (find my managers) and **down** (find my reports).
- The `Employee` table uses SQL Server `hierarchyid` (`OrganizationNode`), which we must translate into DynamoDB key structures.

---

## Core Entities Involved

| Entity     | Relationship to Hierarchy                  | Notes |
|------------|--------------------------------------------|-------|
| **Employee** | The node in the org tree                   | Contains `OrganizationNode`, JobTitle, HireDate |
| **Person**   | Linked to Employee via `BusinessEntityID`  | Contains name and contact info |
| **Department** | Current assignment via `EmployeeDepartmentHistory` | Secondary filter (H6) |

---

## Design Options for Hierarchy

Here are the main strategies we can use (drawn from *The DynamoDB Book* and common best practices). We will likely use a **hybrid** approach.

### Option 1: Materialized Path (Recommended Starting Point)

This is one of the most effective patterns for org charts.

**How it works**:
- Store the full path from root as part of the sort key.
- Use a delimiter (commonly `#` or `/`).

**Example PK/SK Design**:

- **PK**: `EMPLOYEE#<BusinessEntityID>`
- **SK**: `HIERARCHY#<FullPath>`

Where `<FullPath>` could look like:
- `1#2#34#178` (using the actual `BusinessEntityID`s in the path)

**Example Items**:

```json
{
  "PK": "EMPLOYEE#17893",
  "SK": "HIERARCHY#1#45#892#17893",
  "EntityType": "Employee",
  "BusinessEntityID": 17893,
  "JobTitle": "Sales Representative",
  "OrganizationNodePath": "1#45#892#17893"
}
```

**Query Patterns**:

- **Get all reports for a manager** (H2):
  - `PK = EMPLOYEE#<ManagerID>` is not enough.
  - Better: Use a **GSI** where:
    - GSI1PK = `HIERARCHY_PREFIX#<ManagerPath>`
    - Then query with `begins_with`

A cleaner variant many teams use:

- **SK** = `PATH#<ManagerPath>#<EmployeeID>`

This allows:
- `begins_with("PATH#1#45#892#")` → All descendants of that manager

**Get upward chain** (H1) is a bit harder with pure Materialized Path — usually requires either:
- Storing the path in reverse, or
- Using adjacency list in combination (see hybrid below).

### Option 2: Adjacency List + GSI (Simple but Limited)

Store only the direct parent.

- **PK**: `EMPLOYEE#<BusinessEntityID>`
- **SK**: `METADATA`
- Additional attribute: `ManagerID`

Then create a **GSI**:
- GSI1PK = `EMPLOYEE#<ManagerID>`
- GSI1SK = `EMPLOYEE#<BusinessEntityID>`

**Pros**: Very simple.
**Cons**: Only gives direct reports. To get the full subtree (H2) you must do recursive application-level queries (bad for deep hierarchies).

**Not recommended** as the only strategy for AdventureWorks, since H1 and H2 are explicitly recursive.

### Option 3: Hybrid Approach (Strongly Recommended)

Combine the strengths of both patterns:

- Use **Materialized Path** (or a variant) in the sort key for downward traversal.
- Use an **Adjacency List** attribute (`ManagerID`) + GSI for simple upward traversal and direct reports.
- Optionally store a reversed path for fast upward queries.

#### Proposed Design for AdventureWorks

**Main Table**

| Attribute              | Example Value                     | Purpose |
|------------------------|-----------------------------------|---------|
| PK                     | `EMPLOYEE#17893`                  | Employee lookup |
| SK                     | `METADATA`                        | Main employee record |
| ManagerID              | 892                               | Direct manager (Adjacency) |
| Path                   | `1#45#892#17893`                  | Full path from CEO (Materialized) |
| PathPrefix             | `1#45#892#`                       | For GSI begins_with queries |
| OrganizationNode       | (optional)                        | Keep original if needed for migration |

**GSI for Downward Traversal (Reports)**

- **GSI Name**: `GSI-Employee-Reports`
- **GSI1PK**: `PATH_PREFIX#<PathPrefix>`
- **GSI1SK**: `EMPLOYEE#<BusinessEntityID>`

Query for all reports of manager 892:
```python
GSI1PK = "PATH_PREFIX#1#45#892#"
GSI1SK begins_with "EMPLOYEE#"
```

**GSI for Upward Traversal (Managers)** — Alternative

Some teams also add a reversed path:
- `ReversedPath`: `17893#892#45#1`

Then query upward using a second GSI or by reading the reversed path attribute.

---

## Integration with Existing Sales Design

Because we are using a **single table**, the Employee items will coexist with Sales items.

### Shared `Person` Entity

This is powerful:

- Every `EMPLOYEE#<id>` item will have a `PersonID` attribute.
- We can do a `GetItem` on `PERSON#<PersonID>` to get name + contact info (as we already planned for Sales).

This aligns very well with patterns H3, H7, and H9.

---

## Recommended Approach for AdventureWorks

**Primary Recommendation**: Hybrid Materialized Path + Adjacency List

**Why**:
- Excellent support for both H1 (up) and H2 (down) with good performance.
- Works cleanly inside the existing single table.
- Scales to the depth of the AdventureWorks org chart (which is not extremely deep).
- Can still support department filtering via `EmployeeDepartmentHistory` items.

**Secondary Recommendation**:
- Start with the design above.
- Add a second GSI (or reverse the path) specifically for fast upward traversal if H1 queries are very frequent.

---

## Next Steps

1. Update the main Entity Chart to include the Employee hierarchy properly.
2. Decide on the final hierarchy strategy (I recommend the Hybrid approach above).
3. Design the exact GSI(s) needed for Employee.
4. Consider how Department membership fits in (H6).
5. Eventually map the remaining HR patterns (H3, H7, H9, etc.).

---

**Over to you.**

A few high-level questions to guide the next step:

- Do you want me to **strongly recommend one hierarchy strategy** and flesh it out in detail (with sample items and GSI design)?
- Would you prefer I show **multiple options side-by-side** with concrete examples so you can compare?
- Should we also bring in **Department** assignment at the same time, or keep it focused purely on the reporting hierarchy first?

Just let me know how you’d like to proceed. I’ll keep driving and explaining.