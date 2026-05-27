# Data Loading Strategy (v1 Design)

**Purpose**: Outline how to transform the existing AdventureWorks relational CSV data into the two-table DynamoDB v1 design.  
**Date**: 2026-05-24

---

## 1. Overview

The source data for AdventureWorks comes from the official install scripts, which include large numbers of CSV files (one per table) plus the T-SQL scripts that create the schema.

Our goal is to load this data into:

- **AdventureWorks-Core** (main transactional table)
- **AdventureWorks-Party** (people and HR data)

This is **not** a simple 1:1 CSV-to-item migration. We must:

- Perform denormalization
- Build hierarchy paths (Employee + BOM)
- Populate GSI keys
- Handle temporal data
- Maintain referential integrity across the two tables

---

## 2. Source Data Location

- **OLTP data**: `sql/adventure-works/oltp-install-script/`
  - ~69 CSV files (one per table)
  - `instawdb.sql` (contains schema + some stored procedures)

- **Data Warehouse data**: `sql/adventure-works/data-warehouse-install-script/` (optional for now)

The CSVs are clean and well-structured, making them relatively easy to parse in C#.

---

## 3. Recommended High-Level Approach

**Use a C# data loader** (recommended over Glue/Athena for this project because of the complexity of hierarchy building and denormalization).

### Phased Strategy

**Phase 1: Base Load (Raw + Minimal Transformation)**
- Load all entities into their primary form.
- Build `Path` and `PathPrefix` for hierarchies.
- Write items with correct PK/SK.

**Phase 2: Enrichment & Denormalization**
- Update items with denormalized names (CustomerName, ProductName, SalesPersonName, etc.).
- Populate GSI keys where not done in Phase 1.
- Handle cross-table references.

**Phase 3: Validation**
- Compare row counts and spot-check high-value patterns (S1, S2, H1/H2, P1).

**Phase 4 (Optional)**: Incremental / Delta loading pattern for future use.

---

## 4. Table-Specific Loading Strategy

### AdventureWorks-Party Table

**Entities to load**:
- Person
- Employee (with hierarchy)
- EmployeeDepartmentHistory
- Department
- JobCandidate

**Key Challenges**:
- Building the `Path` and `PathPrefix` for the Employee hierarchy (requires topological sort or recursive processing).
- Linking `Employee` → `Person`.

**Recommended Approach**:
1. Load all `Person` records first.
2. Load `Department` records.
3. Load `Employee` records while building the hierarchy path (see section 6).
4. Load `EmployeeDepartmentHistory`.
5. Load `JobCandidate`.

### AdventureWorks-Core Table

**Entities to load**:
- SalesOrderHeader + SalesOrderDetail
- Customer
- Product + ProductSubcategory + ProductCategory
- SalesPerson
- SalesTerritory
- BillOfMaterials
- WorkOrder + WorkOrderRouting
- ProductInventory
- Address (referenced by orders)

**Key Challenges**:
- Denormalizing names onto orders and order lines.
- Building the BOM `Path` / `PathPrefix` (structural only; temporal correctness requires date filtering at query time).
- Maintaining referential integrity via IDs (not DynamoDB foreign keys).

**Recommended Approach**:
1. Load reference data first: `Product`, `SalesTerritory`, `SalesPerson`, `Customer`.
2. Load `Address` records.
3. Load `SalesOrderHeader` + `SalesOrderDetail` (denormalize during this step).
4. Load `BillOfMaterials` (build paths + handle effective dates).
5. Load `WorkOrder` + `WorkOrderRouting`.
6. Load `ProductInventory`.

---

## 5. Handling Hierarchies During Load

### Employee Hierarchy (Hybrid)

This is the most complex part of the load.

**Steps**:
1. Load all employees into memory (or a staging table).
2. Build a lookup of `BusinessEntityID → ManagerID`.
3. Perform a topological traversal (or recursive function) starting from the CEO(s) to build the `Path`.
4. For each employee:
   - Compute `Path` (e.g., `1#45#892#274`)
   - Compute `PathPrefix` (e.g., `1#45#892#`)
5. Write the `EMPLOYEE#` item with `Path`, `PathPrefix`, and `ManagerID`.

**Tip**: Use a dictionary for fast parent lookups. The AdventureWorks org chart is small (~300 employees), so you can easily do this in memory.

### BOM Hierarchy (Pragmatic Temporal)

The loader builds structural `Path`/`PathPrefix` using a recursive graph (see `HierarchyBuilder.BuildBomPaths`).

**Important limitations (as of June 2026 revision)**:
- Paths are **not versioned per effective date range**. They represent the latest known structural relationships.
- `GSI6-ActiveBOM` should only be populated for rows where `EndDate IS NULL` (stable "current" relationships). Do **not** use `DateTime.UtcNow` for this decision during loading.
- True historical "as of" explosions must always apply a date filter after querying the base table, regardless of what is in GSI6.

**Recommendation**:
- Load all BOM relationships.
- Build best-effort structural paths (ignoring dates for simplicity on this dataset).
- Only write GSI6 keys for rows with `EndDate IS NULL`.
- Document clearly that historical P1 queries require application-side date filtering.

---

## 6. Denormalization During Load

Plan to capture the following denormalized fields at load time:

**On SalesOrder**:
- `CustomerName`
- `SalesPersonName`
- `TerritoryName`

**On SalesOrderLine**:
- `ProductName`
- `ProductNumber`

**On Employee**:
- `CurrentManagerName`
- `CurrentDepartment`

**On BillOfMaterials**:
- Component `ProductName` (optional but helpful)

**Strategy**:
- Load reference tables (Person, Product, SalesPerson, etc.) into in-memory dictionaries first.
- When loading orders, BOMs, or employees, look up the names from the dictionaries and embed them.

This is fast and reliable for the AdventureWorks dataset size.

---

## 7. GSI Population Strategy

There are two main approaches:

**Option A (Recommended for v1)**: Write GSI keys at load time
- When writing an item, also write the GSI1PK / GSI1SK (etc.) attributes on the same item.
- For GSI1 (Customer Orders), you may want to write a lightweight duplicate summary item under the customer’s key (as shown in the sample data).

**Option B**: Use DynamoDB Streams + Lambda after load
- Simpler initial load.
- More operational complexity.

**Recommendation for this project**: Use **Option A** during the initial load. It gives you full control and strong consistency from day one.

---

## 8. Recommended Loading Order (Dependencies)

1. **Party Table First**
   - Person
   - Department
   - Employee (with paths)
   - EmployeeDepartmentHistory
   - JobCandidate

2. **Core Table – Reference Data**
   - Product + Subcategory + Category
   - SalesTerritory
   - SalesPerson
   - Customer
   - Address

3. **Core Table – Transactional Data**
   - SalesOrderHeader + SalesOrderDetail (with denormalization)
   - BillOfMaterials (with paths + dates)
   - WorkOrder + WorkOrderRouting
   - ProductInventory

---

## 9. Technical Recommendations

- **Language**: C# (to stay consistent with your .NET goal)
- **Batch Writing**: Use `BatchWriteItem` (25 items per batch) with proper retry logic and exponential backoff.
- **Idempotency**: Make the loader safe to run multiple times (use conditional writes or clear the table first in dev).
- **Validation**: After loading, write simple validation queries or scripts that compare row counts and spot-check key patterns (e.g., “does order 43659 have the correct number of lines?”).
- **Tooling**: Consider using the AWS SDK’s `Document` model or a lightweight custom mapper for flexibility.

---

## 10. Challenges & Mitigations

| Challenge                        | Mitigation |
|----------------------------------|----------|
| Building correct `Path` values   | Load all employees/BOM rows into memory first, then compute paths |
| Denormalizing names correctly    | Pre-load lookup dictionaries for Person, Product, SalesPerson, etc. |
| Temporal BOM data                | Store `StartDate`/`EndDate` + `PathPrefix` on every relationship |
| GSI key population               | Compute GSI keys during the write phase (not after) |
| Large number of CSVs             | Create a simple mapping layer or configuration file that says “this CSV goes to this entity type” |

---

## 11. Recommended Next Steps After This Document

1. Build a small C# console app / loader that implements the strategy above.
2. Load a subset first (e.g., just one Sales Territory or one Department) for validation.
3. Compare results against the original SQL database (row counts, spot checks on S1/S2/H1/H2/P1).
4. Once stable, load the full dataset.

---

**This completes the three parts of Step 1** (Sample Data + .NET Examples + Data Loading Strategy).

---

Would you like me to:

- Start sketching the C# data loader structure (classes, interfaces, etc.)?
- Move on to producing the **.NET repository / data access examples** in more depth?
- Create the **Implementation Roadmap** document?
- Or something else?

Let me know how you want to proceed.