# Production / Bill of Materials (BOM) Modeling

**Status**: First Draft  
**Date**: 2026-05-24

---

## Overview

We are now bringing in the **Production** domain, with a focus on the Bill of Materials hierarchy.

### Key Patterns to Support

From the catalog, the most important BOM-related patterns are:

- **P1**: Explode Bill of Materials (multi-level) for a product **as of a specific date** (recursive with effective dating)
- **P2**: Where-used analysis — find all products that use a given component (reverse/recursive BOM)
- Supporting patterns:
  - P3: Product catalog browsing
  - P5: Product cost and price history (temporal data)
  - P7: Product + full specifications

These map primarily to the stored procedures:
- `uspGetBillOfMaterials`
- `uspGetWhereUsedProductID`

---

## Unique Challenges Compared to Employee Hierarchy

The BOM hierarchy shares challenges with the Employee org chart but adds significant complexity:

1. **Temporal / Effective Dating**
   - Every BOM relationship has `StartDate` and `EndDate`.
   - Queries must filter components that are active on a given `@CheckDate`.
   - This is more complex than a "current" org chart.

2. **Quantitative Data**
   - `PerAssemblyQty`, costs, list prices at each level.
   - Often requires roll-ups (e.g., total cost of a product).

3. **Bidirectional Traversal**
   - Forward explosion (P1) and reverse where-used (P2) are both important.

4. **Deeper / More Variable Trees**
   - Manufacturing BOMs can be deeper and more variable than org charts.

Because of the temporal requirement, a pure Employee-style Hybrid may need adjustments.

---

## Design Options for BOM

### Option 1: Reuse / Adapt the Employee Hybrid Approach

We can apply the same Hybrid pattern used for Employee:

- **PK**: `PRODUCT#<ProductID>`
- **SK**: `COMPONENT#<ComponentID>` (or use a path-based SK)
- Store `Path` and `PathPrefix` for the BOM tree.
- Add `StartDate` / `EndDate` as attributes on the relationship item.

**For effective date queries** (the hard part):
- The `begins_with` on `PathPrefix` still works for structure.
- You must add a filter condition on `StartDate` / `EndDate` after the query (or use a more advanced key design).

**Pros**: Consistency with Employee hierarchy; simpler mental model.
**Cons**: Date filtering happens after the `Query` (can return more data than needed).

### Option 2: Time-Aware Materialized Path (Recommended for BOM)

Enhance the Materialized Path to be time-aware.

**Proposed Design**:

- **PK**: `PRODUCT#<ProductID>`
- **SK**: `BOM#<StartDate>#<ComponentID>` (or a composite path + date)

Better variant many teams use for temporal hierarchies:

- **GSI for Active Components**:
  - Maintain a separate GSI where only *currently active* relationships are projected (updated via Streams or application logic when dates change).

Or use a composite sort key that incorporates date:

- **SK**: `BOM#<EffectiveDateRange>#<ComponentID>`

But range conditions on dates in sort keys are tricky.

**Strong Recommendation for BOM**:

Use a **Hybrid + Temporal GSI** approach:

1. Store the full relationship with dates in the main table (using Materialized Path for structure).
2. Create a dedicated **"Active BOM" GSI** that only contains relationships where the component is currently active (or active as of "now").
3. For historical "as of" queries (P1), accept a post-filter or use a different strategy (see below).

For true historical "as of" queries, one proven pattern is:

- Store every version of the BOM relationship as separate items.
- Use a GSI with a date-based sort key for point-in-time reconstruction.

### Option 3: Separate "Current" vs "Historical" Data

Some teams maintain two structures:
- A "current" BOM view optimized for active explosion (using Hybrid).
- Historical versions kept in a different prefix or even a different table/index for audit/history.

This can be simpler if "as of" queries are infrequent compared to current-state queries.

---

## Recommended Approach for AdventureWorks BOM

**Primary Recommendation**: **Time-Aware Hybrid (Materialized Path + Dedicated Active GSI)**

**Details**:

- Use the same style as Employee for the structural hierarchy (Materialized Path in sort key + `PathPrefix`).
- Add `StartDate` and `EndDate` as first-class attributes.
- Create a **GSI-BOM-Active** that projects only relationships where the component is active *as of the current date* (or use application logic / Streams to maintain "active" status).
- For true historical `as of @CheckDate` queries:
  - Query the structural GSI with `begins_with`.
  - Apply a filter on the date range client-side or in a Lambda if the result set is large.
  - Alternatively, accept the extra read cost for historical queries (they are often less frequent than current-state explosions).

This balances the needs of P1 (with date) and P2 (where-used) while keeping the model consistent with the Employee hierarchy.

---

## Sample Items (Hybrid + Temporal)

### BOM Relationship Item

```json
{
  "PK": "PRODUCT#771",                    // The assembly
  "SK": "BOM#2020-01-01#772",            // Component + start date
  "EntityType": "BillOfMaterials",
  "ProductAssemblyID": 771,
  "ComponentID": 772,
  "StartDate": "2020-01-01",
  "EndDate": "2025-12-31",
  "PerAssemblyQty": 1.00,
  "BOMLevel": 1,
  "UnitMeasureCode": "EA",
  "Path": "771#772",
  "PathPrefix": "771#"
}
```

### For Deeper Trees

```json
{
  "PK": "PRODUCT#771",
  "SK": "BOM#2020-01-01#773",
  "Path": "771#772#773",
  "PathPrefix": "771#772#"
}
```

### Active BOM GSI Item (optional projection)

You can project a lightweight version of active relationships into a dedicated GSI for faster current-state explosions.

---

## Integration with Existing Single Table

The BOM items can coexist cleanly:

- Use `PRODUCT#` prefix for both the Product master and its BOM relationships.
- Different sort key prefixes keep them separate (`METADATA` vs `BOM#...`).

We can also denormalize useful Product attributes (name, cost) onto the BOM relationship items, similar to how we denormalize on SalesOrderLine.

---

## Comparison to Employee Hybrid

| Aspect                    | Employee Hierarchy          | BOM Hierarchy                          | Notes |
|---------------------------|-----------------------------|----------------------------------------|-------|
| Directionality            | Strong up + down            | Strong forward + reverse               | Similar |
| Temporal                  | Mostly "current"            | Heavy effective dating                 | Big difference |
| Depth                     | Usually shallow             | Can be deeper                          | - |
| Quantitative data         | Minimal                     | Quantities, costs, levels              | BOM is richer |
| Recommended GSI           | 1 strong downward GSI       | 1 active + 1 structural (or combined)  | More GSIs likely needed |

---

## Open Decisions & Recommendations

1. **Active vs Historical BOM**
   - Recommendation: Maintain one strong "Active BOM" GSI + accept post-filtering (or a secondary mechanism) for historical "as of" queries.

2. **How to handle date filtering at scale**
   - Option A: Post-filter after `begins_with` query.
   - Option B: Maintain versioned "snapshot" items for major BOM changes.
   - Option C: Use a dedicated search/analytics tool for historical BOM analysis.

3. **Cost roll-ups for P1**
   - Should we store pre-computed total costs at each level, or calculate on read?

4. **Reuse of techniques**
   - The same Path + PathPrefix pattern used for Employee can be reused for BOM with only minor adjustments for dates.

---

## Next Steps

We can continue in several directions:

- Flesh out the exact GSI definitions and sample queries for P1 and P2.
- Produce sample BOM items + query examples.
- Decide whether to maintain a dedicated "Active BOM" GSI.
- Update the main Entity Chart to include Production/BOM entities.
- Explore how Product cost/price history (P5) interacts with BOM costing.
- Compare this to how we modeled the Employee hierarchy.

---

**Your turn.**

What would you like to focus on next?

- Go deeper on the recommended design for P1/P2 with concrete queries and items?
- Show how BOM items would look alongside Sales and Employee items in the same table?
- Decide on the GSI strategy for temporal BOM queries?
- Something else?

Just let me know how you want to proceed. I'm happy to keep driving with explanations.