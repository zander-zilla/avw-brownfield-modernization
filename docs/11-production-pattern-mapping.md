# Production Domain – Supporting Patterns Mapping

**Status**: First Draft  
**Date**: 2026-05-24

---

## Purpose

We have begun modeling the Production domain, focusing first on the Bill of Materials hierarchy (P1 and P2) using a time-aware Hybrid approach.

This document maps the **supporting Production patterns** onto the emerging single-table design (Sales + Employee + Production/BOM).

---

## Current Production Design Context (Work in Progress)

From the BOM modeling document, the leading approach for the hierarchy is:

- Use **Materialized Path** + `PathPrefix` for structural traversal.
- Add a dedicated **Active BOM GSI** (or equivalent) to handle effective-date filtering efficiently.
- Product master data lives under `PRODUCT#<id>`.

We are extending the same single table used for Sales and Employee.

---

## Supporting Pattern Mapping

### P3 – Product Catalog Browsing + Filtering

**Pattern**: Browse and search products with category, attributes (color, size), price range, model, etc. Often includes descriptions.

**Proposed Implementation**:

This is a classic multi-dimensional search pattern.

**Recommended Approach**:
- Store rich `PRODUCT#<id>` items with denormalized category and subcategory names.
- For simple filters (category, color, price range), a well-designed GSI can work (e.g., `GSI-Product-Category` with overloaded sort key).
- For flexible text search + many attribute combinations → **OpenSearch** (or similar) is strongly recommended, consistent with our approach for H4 and H8.

**Current Recommendation**: Use a GSI for the most common structured filters + OpenSearch for full catalog search and faceting.

**Status**: Partially supported by main table. External search likely needed for good UX.

---

### P4 – Current Inventory by Product and/or Location

**Pattern**: Get stock levels for a product across locations, or all inventory at a specific location. Often includes safety stock/reorder point checks.

**Proposed Implementation**:

**Strong candidate for a dedicated GSI**.

Options:

1. **GSI-ProductInventory** (Recommended):
   - `GSI4PK`: `PRODUCT#<ProductID>`
   - `GSI4SK`: `LOCATION#<LocationID>`
   - This allows fast "get all inventory for this product" queries.

2. Secondary GSI (if location-centric queries are common):
   - `GSI5PK`: `LOCATION#<LocationID>`
   - `GSI5SK`: `PRODUCT#<ProductID>`

Store `Quantity`, `Shelf`, `Bin`, `SafetyStockLevel`, `ReorderPoint` directly on the inventory relationship item (or denormalize safety stock from Product).

**Status**: Very well suited to a GSI. One of the cleaner patterns in Production.

---

### P5 – Product Cost and Price History

**Pattern**: View historical standard cost and list price changes over time for a product.

**Proposed Implementation**:

This is a **temporal** pattern (similar to BOM effective dating).

**Recommended Design**:

- Store cost and price history as separate items under the product:
  - `PK`: `PRODUCT#<ProductID>`
  - `SK`: `COST#<StartDate>` or `PRICE#<StartDate>`
- Use a GSI with a date-based sort key for efficient range queries by time.

Example items:
```json
{
  "PK": "PRODUCT#771",
  "SK": "COST#2023-01-01",
  "EntityType": "ProductCostHistory",
  "StandardCost": 1250.75,
  "StartDate": "2023-01-01",
  "EndDate": "2024-06-30"
}
```

For "current" cost/price, you can either:
- Query the latest record, or
- Maintain a denormalized `CurrentStandardCost` and `CurrentListPrice` directly on the `PRODUCT#` item (recommended for fast catalog views).

**Status**: Well supported. Temporal modeling on the same product item works cleanly.

---

### P6 – Work Orders for a Product

**Pattern**: List manufacturing work orders for a specific product, often with date range and status filters. May include routing details.

**Proposed Implementation**:

- Create work order items under the product:
  - `PK`: `PRODUCT#<ProductID>`
  - `SK`: `WORKORDER#<WorkOrderID>` or `WORKORDER#<DueDate>#<WorkOrderID>`

This allows efficient "all work orders for this product" queries.

For date-range queries, make the sort key date-based.

If routing details (P10) are frequently needed together, consider embedding the first few routing steps or using a related `WORKORDER#<id>` + `ROUTING#<seq>` pattern.

**Status**: Clean fit using the same product as the partition key anchor.

---

### P7 – Product + Full Specifications

**Pattern**: Get a rich product view including model, category, descriptions (multi-language), specs, and photo references.

**Proposed Implementation**:

This is primarily a **read** pattern.

**Recommended Approach**:
- Store the core product master under `PRODUCT#<id>`.
- Denormalize or embed:
  - Category and subcategory names
  - Current list price and cost
  - Primary description
- Store richer/variable data (model instructions, multi-language descriptions, photos) either as:
  - Sub-items (`PRODUCT#<id>` + `DESCRIPTION#<Culture>`)
  - Or as a Map/List inside the main product item (if the data isn’t too large)

For very rich or frequently changing product content, many teams keep a separate "Product Content" service or document store. For AdventureWorks, embedding + sub-items should be sufficient.

**Status**: Good fit. Heavy denormalization from related tables (as we did with Sales) works well here.

---

### P8 – Low Stock / Reorder Alerts

**Pattern**: Find products where current inventory is below safety stock or reorder point.

**Proposed Implementation**:

This is an aggregation/filter pattern.

Options (in order of preference):

1. **Dedicated GSI + Filter** (if volume allows):
   - Use the `GSI4PK = PRODUCT#<id>` inventory GSI and filter client-side or with a filter expression on `Quantity < SafetyStockLevel`.

2. **Materialized "Low Stock" items**:
   - Maintain a separate set of items under a `LOWSTOCK#` prefix that are created/removed when inventory crosses thresholds (via Streams + Lambda). This gives very fast "get all low stock items" queries.

3. **Analytics path**:
   - Export inventory data periodically to S3 + Athena/QuickSight for reporting (recommended for true analytics use cases).

**Current Recommendation**: Start with Option 1 (GSI + filter) for moderate volumes. Move to materialized low-stock items or analytics if this becomes a high-volume operational dashboard.

---

## Summary of Likely Additional GSIs for Production

| GSI                              | Primary Purpose                     | Priority | Notes |
|----------------------------------|-------------------------------------|----------|-------|
| `GSI-ProductInventory`           | Inventory by product (P4)           | High     | Strongly recommended |
| `GSI-LocationInventory`          | Inventory by location (P4)          | Medium   | If location-centric views are common |
| `GSI-Product-Category`           | Structured product filtering (P3)   | Medium   | Can be overloaded |
| `GSI-WorkOrders-By-Product`      | Work orders for a product (P6)      | Medium   | Date-based SK recommended |
| Active BOM GSI (from previous doc) | Current/historical BOM (P1/P2)   | High     | Already discussed in BOM modeling |

Note: Several patterns (P3, P8, and parts of P5) will likely benefit from an external analytics/search layer in addition to GSIs.

---

## Open Decisions

1. **How aggressively to use external services** (OpenSearch for P3, analytics tools for P8 and historical BOM costing) vs trying to solve everything with GSIs.
2. **Denormalization depth on Product items** — how much category, cost, and description data to embed vs keep as sub-items.
3. **Whether to maintain pre-computed low-stock alerts** as separate items (via Streams) or rely on query-time filtering.
4. **How to handle cost roll-ups** for P1 (store at write time vs calculate on read).

---

## Integration Notes

- All of these patterns can live in the **same single table** as Sales and Employee using consistent prefixes (`PRODUCT#`, `WORKORDER#`, `INVENTORY#`, etc.).
- Product is a natural "anchor" entity, similar to how `Person` and `Customer` serve as anchors in Sales/HR.
- Temporal patterns (P5 and BOM effective dating) share similar modeling techniques.

---

## Next Steps

We can continue in several useful directions:

- Flesh out the exact GSI definitions and key structures for the highest-priority supporting patterns (P4, P6, P3).
- Produce sample items showing Product + BOM + Inventory + WorkOrder together.
- Decide on the analytics/search strategy for Production (OpenSearch + S3/Athena/etc.).
- Update the main Entity Chart to include these Production entities.
- Begin exploring write patterns for inventory movements and BOM maintenance.
- Compare this design to how we modeled the Sales and Employee domains side-by-side.

---

**Your turn.**

What would you like to focus on next?

- Go deeper on specific patterns (e.g., "Focus on inventory + low stock first")
- Show sample items for the main Production entities
- Decide the analytics/search strategy for this domain
- Update the Entity Chart with these new entities
- Start on write patterns for Production
- Or something else

Just let me know how you’d like to continue. I’ll keep driving with clear explanations.