# HR / Employee Patterns – Mapping to Hybrid Hierarchy Design

**Status**: First Draft  
**Date**: 2026-05-24  
**Context**: Hybrid hierarchy design (Materialized Path + Adjacency List) + single table with Sales data

---

## Purpose

We have chosen the **Hybrid approach** for the Employee hierarchy. This document maps the **remaining HR patterns** (beyond pure H1/H2 hierarchy traversal) onto the current single-table design.

This helps validate that the model supports the full set of documented HR access patterns efficiently.

---

## Current Design Recap (Hybrid + Single Table)

### Employee Items (Hybrid)

- **PK**: `EMPLOYEE#<BusinessEntityID>`
- **SK**: `METADATA`
- **Key Attributes**:
  - `ManagerID`
  - `Path` (e.g. `1#45#892#17893`)
  - `PathPrefix` (e.g. `1#45#892#`)
- **GSI-Employee-Reports**:
  - `GSI1PK`: `PATH_PREFIX#<PathPrefix>`
  - `GSI1SK`: `EMPLOYEE#<BusinessEntityID>`

### Person Integration

- Every employee has a `PersonID`.
- We reuse the rich `PERSON#<id>` items (already designed for Sales) for names and contact info.

### Other Relevant Entities

- `DEPARTMENT#<id>`
- `EmployeeDepartmentHistory` items (for point-in-time department assignments)

---

## Pattern Mapping

### H3 – Get Rich Employee Profile

**Pattern**: Employee core data + current department + current manager + basic contact info.

**Proposed Implementation**:

1. `GetItem` on `EMPLOYEE#<BusinessEntityID>` (gets hierarchy info + DepartmentID + ManagerID).
2. `GetItem` on `PERSON#<PersonID>` (gets name + contact info).
3. `GetItem` on `DEPARTMENT#<id>` for current department name (or denormalize it onto the Employee item).
4. Optionally: One `GetItem` on the manager’s `EMPLOYEE#` item if you want the manager’s name immediately.

**Alternative (better for H9)**: Denormalize `CurrentManagerName` and `CurrentDepartment` onto the Employee item at write time (similar to how we denormalize names on SalesOrder items).

**Status**: Well supported. Minor denormalization makes it very efficient.

---

### H6 – List Employees in a Specific Department (Current)

**Pattern**: Show all current employees assigned to a department.

**Proposed Implementation**:

**Option A (Simple)**:
- Add a GSI:
  - `GSI-DepartmentEmployees`
  - `GSI3PK`: `DEPARTMENT#<DepartmentID>`
  - `GSI3SK`: `EMPLOYEE#<BusinessEntityID>`
- Filter for current assignments by maintaining a separate `CurrentDepartmentID` attribute on Employee items (updated on transfers).

**Option B (Recommended for now)**:
- Keep `EmployeeDepartmentHistory` items.
- Query the history table/GSI for rows where `EndDate` is null for the given department.
- Then `BatchGetItem` the corresponding `EMPLOYEE#` items.

**Status**: Requires a new GSI (or application-side filtering if volume is low). We should add `GSI-DepartmentEmployees` if H6 is frequently used.

---

### H7 – Employee Full Contact Information

**Pattern**: Get all addresses, phones, and emails for an employee.

**Proposed Implementation**:

1. `GetItem` on `PERSON#<PersonID>` (base person record).
2. Query the main table for contact sub-items:
   - `PK = PERSON#<PersonID>`
   - `SK` begins with `ADDRESS#`, `PHONE#`, or `EMAIL#`

This reuses the multi-valued contact pattern we already planned for the `Person` entity in the Sales design.

**Status**: Excellent fit. No new GSIs needed.

---

### H9 – Employee + Manager + Direct Reports Context

**Pattern**: For a given employee, show:
- The employee’s own profile
- Their direct manager
- Their direct reports

**Proposed Implementation** (Hybrid shines here):

1. `GetItem` on the target `EMPLOYEE#<id>` → get `ManagerID` and `Path`.
2. `GetItem` on the manager’s `EMPLOYEE#<ManagerID>` (or use the `Path` to find the direct manager).
3. `Query` on `GSI-Employee-Reports` with:
   - `GSI1PK = PATH_PREFIX#<employee's PathPrefix>`
   - `GSI1SK` begins with `EMPLOYEE#`
   - This gives direct + indirect reports. Filter client-side or with a secondary sort key if you only want direct reports.

**Alternative for Direct Reports Only**:
- Maintain a simple GSI on `ManagerID` (pure Adjacency List) for fast direct reports.

**Status**: Very well supported by the Hybrid design.

---

### H8 – Find Employees by Attributes

**Pattern**: Search/filter employees by JobTitle, HireDate range, Department, etc.

**Proposed Implementation**:

This is a classic “flexible search” pattern.

**Recommended Options** (in order of preference):

1. **Add a GSI** for common filters:
   - Example: `GSI-Employee-JobTitle` or a more generic `GSI-Employee-Search` with overloaded attributes.
2. Use **DynamoDB + OpenSearch** (or similar) for full attribute + text search (recommended if search volume is high or filters are highly variable).
3. Scan + filter (only acceptable for small datasets or internal admin tools).

**Current Recommendation**: Plan for an OpenSearch integration for H8 (and H4) rather than trying to solve highly variable search with GSIs alone.

---

### H4 – Full-Text Search on Job Candidate Resumes

**Pattern**: Search resumes using full-text / thesaurus / inflectional search.

**Proposed Implementation**:

This pattern is **not well served** by DynamoDB on its own.

**Recommended Approach**:
- Store the `JobCandidate` items in the main table (for reference).
- Index the resume content (and other fields) into **OpenSearch** (or Amazon Kendra / other search service).
- Use OpenSearch for the actual search, then `BatchGetItem` the matching `CANDIDATE#` items from DynamoDB.

**Status**: Requires an external search service. This is a common and accepted pattern.

---

### H5 – Update Employee Information (Write Pattern)

**Pattern**: Update personal info, hire date, login details, etc.

**Proposed Implementation**:

- `UpdateItem` on the `EMPLOYEE#<id>` item.
- If the employee’s name or contact info changes, also update the linked `PERSON#` item.
- If the change affects denormalized fields elsewhere (e.g., `CurrentManagerName` on other employees), decide whether to:
  - Update them synchronously (via transaction), or
  - Accept eventual consistency.

**Status**: Straightforward for the core Employee item. Denormalization maintenance is the main complexity (same as we saw with Sales).

---

## Summary of Additional GSIs Needed for HR

| GSI                              | Purpose                              | Priority | Notes |
|----------------------------------|--------------------------------------|----------|-------|
| `GSI-Employee-Reports`           | Downward hierarchy traversal (H2, H9)| High     | Core to Hybrid design |
| `GSI-DepartmentEmployees`        | Current employees by department (H6) | Medium   | Recommended if H6 is common |
| `GSI-Employee-Search` (or OpenSearch) | Attribute + text search (H4, H8)    | High     | External search likely best |

---

## Open Decisions

1. **Direct Reports GSI** — Do we also want a simple `ManagerID` GSI purely for fast direct reports, or is the `GSI-Employee-Reports` sufficient?
2. **Department Modeling** — Should `CurrentDepartmentID` live on the Employee item, or should we rely entirely on `EmployeeDepartmentHistory` items?
3. **Search Strategy** — Commit to OpenSearch for H4 and H8 now, or try to solve more with GSIs first?
4. **Denormalization Level** — How aggressively do we denormalize manager name / department name onto Employee items?

---

## Next Steps

Possible directions:

- Finalize the GSI set for HR and update the overall table design document.
- Produce sample items that combine Sales + Employee data in the same table.
- Map the remaining lower-priority HR patterns (H10–H12).
- Begin write patterns for hierarchy changes (re-orgs).
- Start looking at how the Production/BOM hierarchy can reuse similar techniques.

---

**Your turn.**

What would you like to do next?

- “Go deeper on one of the open decisions”
- “Show sample items for Employee + hierarchy queries”
- “Start on the write patterns for re-orgs”
- “Bring in the Production/BOM hierarchy next”
- “Update the main Entity Chart with this HR design”
- Or anything else

Just let me know how you want to continue. I'm happy to keep driving.