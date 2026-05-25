# Sales Domain – Access Pattern Mapping

**Status**: First Cut (based on the Sales-focused Entity Chart)  
**Date**: 2026-05-24

---

## Overview

This document takes the key Sales access patterns from our catalog and maps them to the proposed DynamoDB table design (including GSIs).

The goal is to validate that the current Entity Chart + table structure can efficiently support the most important Sales use cases.

### Assumed Table + GSI Structure (Current Proposal)

**Main Table**
- PK = `ORDER#<SalesOrderID>` for orders
- SK = `METADATA` (header) or `LINE#<LineID>` (line items)
- Also supports other entities using their own prefixes (Person, Customer, Product, etc.)

**Proposed GSIs**

| GSI | Purpose | GSI PK | GSI SK | Main Patterns |
|-----|---------|--------|--------|---------------|
| **GSI1** | Customer Order History | `CUSTOMER#<CustomerID>` | `ORDER#<OrderDate>#<SalesOrderID>` | S2, S7 |
| **GSI2** | SalesPerson Activity | `SALESPERSON#<BusinessEntityID>` | `ORDER#<OrderDate>#<SalesOrderID>` | S3, S4, S5, S11 |

---

## Access Pattern Mapping

### S1 – Get Full Sales Order Details (Highest Priority)

**Pattern Description**: Retrieve one complete order including header + all line items + basic product info.

**Proposed Implementation**:

- **Operation**: `Query`
- **Table**: Main table
- **Key Condition**: `PK = ORDER#<SalesOrderID>`
- **Sort Key**: No filter needed (returns header + all `LINE#` items)
- **Projection**: Most attributes (or use `ProjectionExpression` if we want to be selective)

**Result**:
- One round trip returns the entire order.
- Line items come back sorted naturally by `SalesOrderDetailID`.

**Assumptions**:
- Product name is denormalized onto each line item (recommended).
- No extra reads needed for basic order view.

**Status**: Well supported by current design.

---

### S2 – Get All Orders for a Specific Customer

**Pattern Description**: List a customer’s order history (usually most recent first), often with pagination.

**Proposed Implementation**:

- **Operation**: `Query`
- **Index**: GSI1
- **Key Condition**: `GSI1PK = CUSTOMER#<CustomerID>`
- **Sort Key**: `GSI1SK` begins with `ORDER#` (can use `begins_with` + date range if needed)
- **Scan Index Forward**: `false` (to get newest orders first)

**Pagination**: Use `Limit` + `ExclusiveStartKey` (standard DynamoDB pagination).

**Status**: Requires GSI1. Clean and efficient.

---

### S7 – Rich Customer 360 View

**Pattern Description**: Get customer profile + recent orders + store/person info in one logical view.

**Proposed Implementation** (two common approaches):

**Option A (Recommended for now)**:
1. `GetItem` on `CUSTOMER#<id>` (gets core customer record + denormalized PersonID)
2. `Query` on GSI1 for recent orders (limit to 5–10)
3. `GetItem` on `PERSON#<id>` if more Person details are needed

**Option B** (more aggressive denormalization):
- Store the most recent 5 orders directly as a List or Map inside the Customer item.
- This reduces reads for "Customer 360" screens.

**My Recommendation**: Start with Option A. We can move to Option B later if read latency for customer profiles becomes a problem.

---

### S8 – Create New Sales Order (Write)

**Pattern Description**: Create a SalesOrderHeader + multiple SalesOrderLine items atomically.

**Proposed Implementation**:

- **Operation**: `TransactWriteItems`
- Write:
  - One `PutItem` for the SalesOrder header (`ORDER#<id>` + `METADATA`)
  - Multiple `PutItem`s for each line item (`ORDER#<id>` + `LINE#<n>`)
- Optionally update denormalized values on the Customer or SalesPerson items (if we choose to maintain aggregates).

**Considerations**:
- Transaction size limit (100 items / 4MB) is not a concern for typical orders.
- We may want to also write a duplicate item under GSI1PK for the customer history at the same time (or rely on the GSI projection).

**Status**: Well supported.

---

### S3 / S4 / S11 – SalesPerson Performance & Recent Activity

**Patterns**:
- S3: Sales by SalesPerson by Fiscal Year (reporting)
- S4: SalesPerson performance dashboard
- S11: Recent orders for a specific SalesPerson

**Proposed Implementation**:

- Use **GSI2**
- `Query` with:
  - `GSI2PK = SALESPERSON#<BusinessEntityID>`
  - `GSI2SK` begins with `ORDER#` + optional date range

For fiscal year reporting (S3), we have two realistic options:

**Option 1 (Recommended initially)**:
- Query the last 2–3 years of orders via GSI2 and do the fiscal year bucketing in the application.
- This is simple and flexible.

**Option 2**:
- Maintain separate aggregate items (e.g. `SALESPERSON#<id>` + `YEAR#2025`) that are updated on every order. More complex but faster for dashboards.

**My Recommendation**: Start with Option 1. Only move to pre-aggregated items if query volume or latency requirements justify the extra complexity.

---

### S5 – Orders by Sales Territory

**Current Status**: Not optimally supported yet with the current GSIs.

**Options**:

1. Add another GSI (`GSI3`) with `TERRITORY#<id>` as PK.
2. Accept that territory-level queries will require a scan or application-level aggregation (not ideal for high volume).
3. Use the existing GSI2 and filter by territory in the application (only practical for moderate data volumes).

**Recommendation**: We should plan for a **GSI3** (Territory + Date) if territory-level reporting (S5) becomes important in production.

---

## Summary of Required GSIs (Current Proposal)

| GSI | PK | SK | Primary Patterns | Priority |
|-----|----|----|------------------|----------|
| GSI1 | CUSTOMER#<CustomerID> | ORDER#<Date> | S2, S7 | High |
| GSI2 | SALESPERSON#<id> | ORDER#<Date> | S3, S4, S11 | High |
| GSI3 | TERRITORY#<id> | ORDER#<Date> | S5 | Medium (defer if needed) |

---

## Next Steps

1. Review the mapping above.
2. Decide on any major direction changes (especially around denormalization level and number of GSIs).
3. Once aligned, we can:
   - Finalize the full table + GSI definitions (attribute projections, etc.)
   - Produce a first-cut single-table schema document
   - Start considering the Employee and Production domains on top of this foundation

---

**Your turn.**

You can say things like:
- “Looks good, continue”
- “I want to reduce the number of GSIs”
- “Let’s go with heavier denormalization on orders”
- “Add GSI3 now”
- Any other high-level direction

What would you like to do next?