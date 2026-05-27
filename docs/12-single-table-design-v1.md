# AdventureWorks – Single Table Design v1

**Status**: Consolidated Implementation-Ready Design  
**Date**: 2026-05-24  
**Scope**: Sales + Employee + Production (BOM)

---

## 1. Executive Summary

This document defines a **two-table DynamoDB architecture** for modernizing AdventureWorks from SQL Server to DynamoDB.

### Recommended Structure

| Table                    | Purpose                                      | Style                          | Primary Domains                  |
|--------------------------|----------------------------------------------|--------------------------------|----------------------------------|
| **AdventureWorks-Core**  | Main high-scale transactional table          | Single-table design            | Sales + Production + Purchasing  |
| **AdventureWorks-Party** | People, organizations, and HR data           | Mostly single-table design     | Person + HumanResources          |

This split provides a pragmatic balance between the benefits of single-table design and the natural domain boundaries present in the original AdventureWorks database.

---

## 2. Design Goals

- Support the highest-value access patterns efficiently (especially order management, customer 360, employee hierarchy, and BOM explosion).
- Minimize the number of tables while avoiding forcing unrelated domains into one table.
- Enable a realistic .NET implementation.
- Keep analytics/export paths feasible (via OpenSearch + S3/Athena where appropriate).
- Maintain consistency with proven DynamoDB single-table design patterns.

---

## 3. Table Overview

### AdventureWorks-Core

**Purpose**: Primary transactional table for business operations.

**Main Entities**:
- SalesOrder + SalesOrderLine
- Customer
- Product
- SalesPerson + SalesTerritory
- BillOfMaterials (with temporal support)
- WorkOrder + Inventory
- Purchasing entities (future)

**Primary Key**:
- `PK`: String (e.g. `ORDER#43659`, `PRODUCT#771`, `CUSTOMER#29825`)
- `SK`: String (e.g. `METADATA`, `LINE#1`, `INVENTORY#6`)

### AdventureWorks-Party

**Purpose**: Central store for people and organizations.

**Main Entities**:
- Person (the central "Party" entity)
- Employee (with hierarchy)
- Department assignments
- Job Candidates

**Primary Key**:
- `PK`: String (e.g. `PERSON#17893`, `EMPLOYEE#274`)
- `SK`: String (e.g. `METADATA`, `ADDRESS#1`, `PHONE#Work`)

---

## 4. Global Secondary Indexes

### AdventureWorks-Core – Recommended GSIs

| GSI                            | GSI PK                            | GSI SK                                      | Primary Patterns          | Projection | Priority | Notes |
|--------------------------------|-----------------------------------|---------------------------------------------|---------------------------|------------|----------|-------|
| **GSI1-CustomerOrders**        | `CUSTOMER#<CustomerID>`           | `ORDER#<OrderDate>#<SalesOrderID>`          | S2, S7                    | ALL        | High     | Core customer history pattern |
| **GSI2-SalesPersonActivity**   | `SALESPERSON#<BusinessEntityID>`  | `ORDER#<OrderDate>#<SalesOrderID>`          | S3, S4, S11               | ALL        | High     | Sales rep dashboards |
| **GSI3-TerritoryOrders**       | `TERRITORY#<TerritoryID>`         | `ORDER#<OrderDate>#<SalesOrderID>`          | S5                        | ALL        | Medium   | Can be deferred |
| **GSI4-ProductInventory**      | `PRODUCT#<ProductID>`             | `INVENTORY#<LocationID>`                    | P4                        | ALL        | High     | Inventory by product |
| **GSI5-ProductWorkOrders**     | `PRODUCT#<ProductID>`             | `WORKORDER#<DueDate>#<WorkOrderID>`         | P6                        | ALL        | Medium   | Work orders per product |
| **GSI6-ActiveBOM**             | `PATH_PREFIX#<PathPrefix>`        | `BOM#<ComponentID>`                         | P1 (current only)         | KEYS_ONLY or selective | High     | **Only rows where EndDate IS NULL**. Stable sparse GSI for operational "current" explosions. |
| **GSI7-BomWhereUsed**          | `COMPONENT#<ComponentID>`         | `ASSEMBLY#<ProductAssemblyID>#<StartDate>`  | P2 (current + historical) | INCLUDE                | High     | Reverse where-used. See dedicated design in `docs/17-gsi7-reverse-where-used.md`. |

### AdventureWorks-Party – Recommended GSIs

| GSI                              | GSI PK                           | GSI SK                              | Primary Patterns       | Projection | Priority | Notes |
|----------------------------------|----------------------------------|-------------------------------------|------------------------|------------|----------|-------|
| **GSI1-EmployeeReports**         | `PATH_PREFIX#<PathPrefix>`       | `EMPLOYEE#<BusinessEntityID>`       | H2, H9                 | ALL        | High     | Downward hierarchy (Hybrid) |
| **GSI2-DepartmentEmployees**     | `DEPARTMENT#<DepartmentID>`      | `EMPLOYEE#<BusinessEntityID>`       | H6                     | ALL        | Medium   | Current employees by dept |
| **GSI3-PersonSearch**            | `SEARCH#<Value>` (overloaded)    | `PERSON#<BusinessEntityID>`         | H4, H8                 | INCLUDE    | Medium   | Basic search (consider OpenSearch) |
| **GSI4-ManagerDirectReports**    | `MANAGER#<ManagerID>`            | `EMPLOYEE#<BusinessEntityID>`       | H2 (direct only)       | ALL        | Low      | Optional lightweight GSI |

**Current Recommendation**: Start with the 7 GSIs defined above (5 in Core + 2 in Party). GSI6 and GSI7 are the two BOM-specific indexes. Add more only after measuring real workload and cost. See `docs/17-gsi7-reverse-where-used.md` for the full reverse where-used design.

---

## 5. Denormalization Strategy

**Approach**: Moderate denormalization.

**What we denormalize**:
- Customer name, SalesPerson name, and Territory name on SalesOrder items
- Product name and key attributes on SalesOrderLine items
- Current Manager name and Department on Employee items
- Product name on BOM relationship items (where useful)

**What we keep as references**:
- Address details (referenced by ID)
- Full Product specifications (kept on Product item or as sub-items)

**Philosophy**: Denormalize for read performance on high-frequency paths. Accept some write complexity to reduce read complexity and latency.

---

## 6. Hierarchy Handling

### Employee Hierarchy (Hybrid Approach)
- **Materialized Path** (`Path` + `PathPrefix`) for downward traversal
- `ManagerID` attribute + GSI for direct reports and simple upward queries
- `GSI1-EmployeeReports` (using `PATH_PREFIX#`) for efficient subtree queries

### BOM Hierarchy (Pragmatic Temporal Hybrid)
- Materialized Path (`Path` + `PathPrefix`) for structural traversal (best-effort, not versioned per date range)
- `StartDate` / `EndDate` stored on every relationship item
- **GSI6-ActiveBOM** is a *stable sparse index* containing **only** relationships where `EndDate IS NULL`
- True historical "as of @CheckDate" explosions (P1) query the base table partition for the assembly + apply a date filter in the application (acceptable at AdventureWorks scale)
- Reverse where-used (P2) will use a lightweight reverse GSI (GSI7) when implemented

---

## 7. Write Strategy & Consistency

**Core Principles**:
- Strong consistency for primary entity writes (e.g. creating an order).
- Eventual consistency acceptable for most denormalized fields and GSI data.

**Key Write Patterns**:
- **Create Order (S8)**: Use `TransactWriteItems` to write header + lines + GSI1 summary item. Fetch denormalized names before the transaction.
- **Employee Hierarchy Changes**: Use transactions for small moves. Consider background repair for large subtree moves.
- **Denormalized Field Updates**: Capture current values at write time. Update existing records only when changes are material.

**Alternative**: Shift some GSI maintenance to DynamoDB Streams + Lambda if write transaction size or complexity becomes problematic.

---

## 8. Key Recommendations

| Area                        | Recommendation                                      | Confidence |
|-----------------------------|-----------------------------------------------------|------------|
| Number of Tables            | 2 (Core + Party)                                    | High       |
| GSIs in Core                | Start with 5                                        | High       |
| GSIs in Party               | Start with 2                                        | High       |
| Hierarchy Strategy          | Hybrid (Materialized Path + Adjacency)              | High       |
| Denormalization             | Moderate (names + key display fields)               | High       |
| Search & Analytics          | OpenSearch + S3/Athena for complex queries          | High       |
| Write Complexity            | Accept moderate complexity for better read performance | Medium     |

---

## 9. Locked Decisions (v1 Baseline)

These four decisions have been formally locked as of 2026-05-24:

1. **GSI Projection Strategy** — Start with `ALL` projection for v1. We will optimize later once we have real usage data and cost visibility.
2. **Strength of GSI1 consistency** — Use strong consistency. The GSI1 summary item will be written inside the same `TransactWriteItems` when creating an order.
3. **Historical BOM queries** — Accept base-table partition query + application-side date filter for historical “as of” BOM explosions in v1 (see revised BOM design in docs/10). GSI6 only supports current-state (EndDate IS NULL). This is an explicit, accepted trade-off for v1.
4. **Maximum acceptable GSIs** — Target a maximum of **5 GSIs in Core + 2 GSIs in Party** for v1. Workloads beyond this should trigger serious evaluation of OpenSearch or analytics paths.

Any future changes to these decisions will be explicitly versioned (e.g., v1.1 or v2).

---

## 10. Next Steps (Recommended)

The four open decisions have now been formally locked (see Section 9). The v1 design is considered stable.

Recommended next steps:
1. **Produce Supporting Artifacts**:
   - Full sample data set (realistic items across Sales + Employee + Production)
   - .NET data access layer examples for top patterns
   - Data loading strategy outline (transforming AdventureWorks CSV install scripts)
2. **Implementation Roadmap** — Decide what to build first in .NET.
3. Update supporting documents (Entity Chart, access pattern mapping, etc.) to align with the locked v1 decisions.

---

**This document is now the current reference point** for the AdventureWorks modernization to DynamoDB.

Let me know what you’d like to do next:

- Review and discuss any of the open decisions
- Move on to creating sample data
- Start producing .NET implementation examples
- Update the Entity Chart to match this v1 design
- Something else

Just tell me how you want to proceed.