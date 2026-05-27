# AdventureWorks to DynamoDB – Entity Chart

**Current Phase**: Sales + Production (BOM) Focused Modeling  
**Date**: 2026-06 (updated after BOM deep dive)  
**Methodology**: Following *The DynamoDB Book* by Alex DeBrie

---

## Approach

We are now moving from the broad initial draft into focused modeling. 

Per your direction, we are starting with the **Sales domain** (highest business value). This version of the Entity Chart is deliberately scoped to the entities and relationships needed to support the key Sales access patterns we documented earlier (S1–S12 range).

Supporting entities (Person, Product, etc.) are included only to the extent they are required by Sales patterns.

---

## Sales Domain – Entity Chart (Proposed)

| Entity              | Description                              | PK Template                          | SK Template                     | Attributes to Store (Core + Denormalized)                          | Why This Structure?                                                                 | Access Patterns Primarily Served          | Notes / Open Questions |
|---------------------|------------------------------------------|--------------------------------------|---------------------------------|--------------------------------------------------------------------|-------------------------------------------------------------------------------------|-------------------------------------------|------------------------|
| **Person**          | Central party (Individual customers, Store contacts, SalesPeople, Employees) | `PERSON#<BusinessEntityID>`         | `METADATA`                      | FirstName, LastName, PersonType, Title, EmailPromotion            | Person is the universal hub. We will embed or reference it heavily.                | S2, S7, X1, S4                            | Will likely become a "fat" item with embedded contacts |
| **Customer**        | Customer record                          | `CUSTOMER#<CustomerID>`             | `METADATA`                      | AccountNumber, TerritoryID, StoreID, PersonID                     | Allows direct lookup + serves as anchor for customer order history via GSI        | S2, S7                                    | Strong one-to-many with Orders |
| **SalesOrder**      | Order Header                             | `ORDER#<SalesOrderID>`              | `METADATA`                      | OrderDate, Status, TotalDue, SubTotal, TaxAmt, Freight, SalesPersonID, CustomerID, TerritoryID, ShipToAddressID, BillToAddressID, OnlineOrderFlag | Core transactional entity. Designed for fast "Get full order" (S1)                | S1 (primary), S12                         | Very High priority |
| **SalesOrderLine**  | Line item                                | `ORDER#<SalesOrderID>`              | `LINE#<SalesOrderDetailID>`     | ProductID, OrderQty, UnitPrice, UnitPriceDiscount, LineTotal, SpecialOfferID | Lives in the same item collection as the header for single-query order details    | S1                                        | Classic 1:N relationship |
| **Product**         | Product master data                      | `PRODUCT#<ProductID>`               | `METADATA`                      | Name, ProductNumber, ListPrice, StandardCost, Color, Size, ProductSubcategoryID | Frequently needed on orders and reports. Will be denormalized into lines         | S1, S10, P3                               | High denormalization candidate |
| **SalesPerson**     | Sales rep performance & assignment       | `SALESPERSON#<BusinessEntityID>`    | `METADATA`                      | SalesYTD, SalesLastYear, CommissionPct, Bonus, TerritoryID        | Needed for performance dashboards and order attribution                           | S3, S4, S5, S11                           | Linked to Person |
| **SalesTerritory**  | Sales territory                          | `TERRITORY#<TerritoryID>`           | `METADATA`                      | Name, CountryRegionCode, Group                                    | Used for territory-level reporting                                                | S3, S5                                    | Reference data |
| **Address**         | Physical addresses (Ship-To, Bill-To)    | `ADDRESS#<AddressID>`               | `METADATA`                      | AddressLine1, AddressLine2, City, StateProvinceID, PostalCode     | Addresses are multi-valued. Will often be denormalized onto Orders                | S1, S7                                    | Candidate for embedding on Orders |

## Production Domain – Bill of Materials (Added June 2026)

| Entity                  | Description                                      | PK Template                     | SK Template                          | Attributes to Store                                      | Why This Structure?                                                                 | Access Patterns Primarily Served | Notes / Open Questions |
|-------------------------|--------------------------------------------------|---------------------------------|--------------------------------------|----------------------------------------------------------|-------------------------------------------------------------------------------------|----------------------------------|------------------------|
| **Product** (anchor)    | Product master (already in Sales)                | `PRODUCT#<ProductID>`           | `METADATA`                           | Name, StandardCost, ListPrice, etc.                      | Acts as the partition anchor for BOM relationships                                  | P1, P2, P3, P4, P7               | Shared with Sales |
| **BillOfMaterials**     | Component relationship with effective dating     | `PRODUCT#<ProductAssemblyID>`   | `BOM#<StartDate>#<ComponentID>`      | ComponentID, StartDate, EndDate, PerAssemblyQty, BOMLevel, UnitMeasureCode, Path, PathPrefix | Full history preserved. GSI6 only for currently active (`EndDate IS NULL`)         | P1 (current + historical), P2    | See revised design in docs/10 and roadmap in docs/16 |
| **ProductInventory**    | Inventory at a location                          | `PRODUCT#<ProductID>`           | `INVENTORY#<LocationID>`             | Quantity, Shelf, Bin, SafetyStockLevel, ReorderPoint     | Supports P4 (inventory by product) via GSI4                                         | P4, P8                           | Uses GSI4-ProductInventory |
| **WorkOrder**           | Manufacturing work order                         | `PRODUCT#<ProductID>`           | `WORKORDER#<DueDate>#<WorkOrderID>`  | OrderQty, StockedQty, StartDate, EndDate, Status         | Time-based queries per product via GSI5                                             | P6                               | Uses GSI5-ProductWorkOrders |

---

## Key Design Decisions & Rationale

### 1. SalesOrder + SalesOrderLine (Most Important Decision)

**Recommendation**: Use an **item collection** (`ORDER#<id>` as the PK for both header and lines).

**Why**:
- Perfectly supports **S1** (Get full order details) with a single `Query` operation.
- Simple and scalable.
- Avoids the complexity of maintaining a large embedded list if orders can have many lines.

**Trade-off**: Slightly higher item count vs embedding everything in one item. Acceptable for this workload.

### 2. Customer Order History (S2)

We cannot efficiently serve "Get all orders for a customer" from the base table above without a full table scan.

**Recommendation**: Use a **Global Secondary Index** (GSI1) with:
- GSI1PK = `CUSTOMER#<CustomerID>`
- GSI1SK = `ORDER#<OrderDate>` (or a composite date-based SK)

This is a very standard and effective pattern for one-to-many "history" queries.

### 3. Person as a Central Hub

**Recommendation**: Make `Person` items relatively rich. We will embed primary contact information (name + primary email/phone) directly into Customer, SalesOrder, and SalesPerson items.

**Why**: Reduces the number of extra reads in common flows (S1, S2, S7).

### 4. Product Denormalization

**Recommendation**: Store `ProductName`, `ProductNumber`, and key attributes directly on `SalesOrderLine` items.

This is a classic and safe denormalization that dramatically improves S1 and reporting patterns.

---

## Open Decisions (with my current recommendation)

| Decision | Options | My Recommendation | Reason |
|----------|---------|-------------------|--------|
| **Order Lines** | 1. Item collection (current)<br>2. Embed as List/Map inside SalesOrder | **Item collection** | Better for variable number of lines + easier updates |
| **Customer Order History** | 1. GSI with Customer as PK (recommended)<br>2. Duplicate order items under customer PK | **GSI** | Cleaner, lower storage cost, easier to maintain |
| **How much to embed on Orders** | Light / Medium / Heavy denormalization | **Medium** (Customer name, Product name, SalesPerson name, Territory name) | Big win on S1 and S2 with acceptable update complexity |
| **Hierarchy needs** | Not critical for pure Sales patterns yet | Defer for now | Will revisit when we bring in Employee (H1/H2) and BOM (P1) |

---

## Next Steps (Proposed)

1. **You review** this Sales-focused Entity Chart and the recommendations above.
2. Give high-level feedback (e.g. “Looks good”, “I’m concerned about storage cost with all the denormalization”, “Let’s try embedding lines instead”, etc.).
3. Once we’re reasonably aligned, we’ll move to:
   - Mapping the top 5–6 Sales access patterns explicitly to this design.
   - Designing the required GSIs.
   - Producing a first-cut single-table schema.

---

**Over to you.**

What are your initial thoughts or concerns on the direction above?

You can be as high-level or specific as you want. For example:
- “This looks reasonable, keep going”
- “I’m worried about denormalization causing update complexity”
- “Let’s reduce the amount we embed on orders”
- etc.

I’ll adjust based on your feedback.