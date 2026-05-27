# GSI7 – Reverse Where-Used for Bill of Materials (P2)

**Status**: Design Draft  
**Date**: 2026-06  
**Related**: 
- `docs/10-production-bom-modeling.md` (revised BOM strategy)
- `docs/12-single-table-design-v1.md` (GSI table)
- `docs/16-bom-improvement-roadmap.md` (item 1.1)

---

## 1. Problem Statement

### The P2 Access Pattern

**"Where-used" / Component Usage Analysis**

> Find all products (assemblies) that use a specific component, optionally as of a given date, including quantity per assembly and effective dating.

This is the reverse of the classic BOM explosion (P1). It is critical for:
- Engineering change impact analysis
- Recalls and quality issues
- Cost roll-ups when a component price changes
- Supply chain risk analysis ("What products are affected if this supplier has a problem?")

In the original AdventureWorks database, this maps primarily to `uspGetWhereUsedProductID`.

### Current State (Post June 2026 Revision)

We currently have good support for **forward** explosions:
- GSI6 (`ActiveBOM`) for current-state "what is this product made of?"
- Base table + date filter for historical "as of" forward explosions.

**Reverse traversal (P2) has no dedicated access path.**

Today, answering "where is component 772 used?" would require either:
- A full table scan, or
- Scanning many product partitions (impractical at scale).

---

## 2. Proposed Solution: GSI7 – Reverse Where-Used

### Design Goals

- Efficient lookup by `ComponentID`
- Support both current and historical views
- Low additional write cost
- Consistent key naming with the rest of the model
- Play nicely with the existing two-table design (this lives in **AdventureWorks-Core**)

### Recommended Key Structure

**GSI Name**: `GSI7-BomWhereUsed`

| Attribute | Value Pattern                          | Purpose |
|-----------|----------------------------------------|---------|
| **GSI7PK** | `COMPONENT#<ComponentID>`             | Group all assemblies that use this component |
| **GSI7SK** | `ASSEMBLY#<ProductAssemblyID>#<StartDate>` | Sort by assembly + effective start date (enables date-range queries) |

**Projection**: `INCLUDE`
- `ProductAssemblyID`
- `ComponentID`
- `StartDate`
- `EndDate`
- `PerAssemblyQty`
- `BOMLevel`
- `UnitMeasureCode`
- (Optional) denormalized `ComponentName` and `AssemblyName` for common reporting

### Why This Shape?

- Using `StartDate` in the sort key allows efficient "where was this component used during this period?" queries.
- The `ASSEMBLY#` prefix makes the sort key human-readable and avoids collisions.
- Sparse index: Only rows that have a `ComponentID` (i.e., actual BOM relationship items) will be projected.

---

## 3. Sample Items

### Example 1: Current Active Relationship

```json
{
  "PK": "PRODUCT#771",
  "SK": "BOM#2024-01-01#772",
  "EntityType": "BillOfMaterials",
  "ProductAssemblyID": 771,
  "ComponentID": 772,
  "StartDate": "2024-01-01",
  "EndDate": null,
  "PerAssemblyQty": 2.0,
  "BOMLevel": 1,
  "UnitMeasureCode": "EA",

  // GSI7 attributes (populated for reverse lookup)
  "GSI7PK": "COMPONENT#772",
  "GSI7SK": "ASSEMBLY#771#2024-01-01"
}
```

### Example 2: Historical Relationship (Ended)

```json
{
  "PK": "PRODUCT#771",
  "SK": "BOM#2020-01-01#772",
  "EntityType": "BillOfMaterials",
  "ProductAssemblyID": 771,
  "ComponentID": 772,
  "StartDate": "2020-01-01",
  "EndDate": "2023-12-31",
  "PerAssemblyQty": 1.0,

  "GSI7PK": "COMPONENT#772",
  "GSI7SK": "ASSEMBLY#771#2020-01-01"
}
```

**Note**: Both versions appear in GSI7. This is intentional and powerful — it lets you answer historical where-used questions without extra indexes.

---

## 4. Query Patterns

### 4.1 Simple Current Where-Used

```csharp
public async Task<List<BomUsage>> GetCurrentWhereUsedAsync(int componentId)
{
    var request = new QueryRequest
    {
        TableName = CoreTable,
        IndexName = "GSI7-BomWhereUsed",
        KeyConditionExpression = "GSI7PK = :pk AND begins_with(GSI7SK, :assemblyPrefix)",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"COMPONENT#{componentId}" } },
            { ":assemblyPrefix", new AttributeValue { S = "ASSEMBLY#" } }
        },
        ScanIndexForward = true
    };

    var response = await client.QueryAsync(request);

    // Filter to only currently active rows (EndDate IS NULL or EndDate > today)
    var today = DateTime.UtcNow.ToString("yyyy-MM-dd");

    return response.Items
        .Where(item =>
        {
            var end = item.TryGetValue("EndDate", out var e) ? e.S : null;
            return end == null || string.Compare(end, today) > 0;
        })
        .Select(MapToBomUsage)
        .ToList();
}
```

### 4.2 Historical Where-Used "As Of" a Date

```csharp
public async Task<List<BomUsage>> GetWhereUsedAsOfAsync(int componentId, DateTime checkDate)
{
    var request = new QueryRequest
    {
        TableName = CoreTable,
        IndexName = "GSI7-BomWhereUsed",
        KeyConditionExpression = "GSI7PK = :pk",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"COMPONENT#{componentId}" } }
        }
    };

    var response = await client.QueryAsync(request);
    var checkStr = checkDate.ToString("yyyy-MM-dd");

    return response.Items
        .Where(item =>
        {
            var start = item["StartDate"].S;
            var end = item.TryGetValue("EndDate", out var e) ? e.S : null;

            return string.Compare(start, checkStr) <= 0 &&
                   (end == null || string.Compare(end, checkStr) > 0);
        })
        .Select(MapToBomUsage)
        .ToList();
}
```

### 4.3 "Which products are currently using this component at any level?"

For multi-level where-used, you would typically:
1. Get direct parents using GSI7.
2. Recursively walk upward using the `ProductAssemblyID` values (or maintain a reverse Path if deeper analysis is frequently needed).

For most real-world use cases, direct + one-level-up is sufficient.

---

## 5. Write / Population Strategy

### During Initial Load (Data Loader)

In `CoreLoader.cs` / `ToDynamoItem(BillOfMaterials)`:

```csharp
// Always populate reverse GSI keys for every BOM relationship
item["GSI7PK"] = new AttributeValue { S = $"COMPONENT#{b.ComponentID}" };
item["GSI7SK"] = new AttributeValue { S = $"ASSEMBLY#{b.ProductAssemblyID}#{b.StartDate:yyyy-MM-dd}" };
```

### Ongoing Maintenance

**Option A (Recommended for v1.1)**: Populate GSI7 keys at write time in application code (same as GSI1–GSI6 today).

**Option B (Future)**: Use DynamoDB Streams + Lambda to backfill GSI7 keys if you ever do large historical data corrections.

Because every BOM relationship item already contains both `ProductAssemblyID` and `ComponentID`, populating the reverse GSI keys is trivial and cheap.

---

## 6. Trade-offs & Considerations

| Aspect                  | Impact                                                                 | Mitigation |
|-------------------------|------------------------------------------------------------------------|----------|
| **Storage Cost**        | One extra GSI projection per BOM row                                   | Use `INCLUDE` projection (small) |
| **Write Cost**          | One additional GSI write per BOM item                                  | Acceptable — BOM changes are relatively infrequent |
| **Consistency**         | Eventual consistency on GSI7 (standard for all GSIs)                   | Use `ConsistentRead = false` for analytics; strong reads on base table when needed |
| **Two-Table Design**    | This GSI lives in Core. Cross-table where-used involving Person/Employee data will still require multiple reads | Acceptable per our current architecture |
| **Historical Volume**   | GSI7 will contain *all* historical versions, not just active ones      | This is a feature for P2. Use date filters in queries |
| **Deep Trees**          | Multi-level reverse explosion still requires application recursion     | True for almost all NoSQL designs. Consider pre-computed snapshots for very deep cases |

---

## 7. Integration with Existing Design

- Lives in **AdventureWorks-Core** table (same as GSI6).
- Complements GSI6 (forward current) perfectly.
- Does not conflict with the "historical via base table + filter" approach.
- Can be added without changing any existing items (purely additive GSI).

**Updated GSI Recommendation** (for docs/12):

Add to the Core table GSI list:

| GSI                            | GSI PK                     | GSI SK                                      | Primary Patterns | Projection | Priority | Notes |
|--------------------------------|----------------------------|---------------------------------------------|------------------|------------|----------|-------|
| **GSI7-BomWhereUsed**          | `COMPONENT#<ComponentID>`  | `ASSEMBLY#<ProductAssemblyID>#<StartDate>`  | P2               | INCLUDE    | High     | Reverse where-used. Supports both current and historical queries via date filtering. |

---

## 8. Open Questions

1. Should we denormalize `AssemblyName` and `ComponentName` into the GSI7 projection for common reports?
2. Do we need a second sort key variation (e.g., by `BOMLevel` or quantity) for specific analytics?
3. How deep do real where-used traversals typically go in this business? (This affects whether we need pre-computed upward paths later.)
4. Should GSI7 also support filtering by `UnitMeasureCode` or other attributes via `FilterExpression`?

---

## 9. Recommended Implementation Order

1. Add GSI7 definition to the CDK stack (`infra/cdk/modern/lib/dynamodb-stack.ts`).
2. Update the data loader to populate `GSI7PK` / `GSI7SK` on all BOM items.
3. Add the new GSI to the Entity Chart (`docs/02`).
4. Add query examples to `docs/14-dotnet-examples.md`.
5. Update the main design doc (`docs/12`) with the new GSI row.
6. (Optional) Build a small backfill script for existing data.

---

**This document completes roadmap item 1.1.**

Next suggested steps after this:
- Implement the CDK + loader changes
- Add the corresponding .NET examples
- Evaluate whether a lightweight upward path (reverse of `Path`) is needed for deep multi-level where-used

---

*Created as part of executing the BOM Improvement Roadmap.*