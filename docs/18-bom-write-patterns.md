# BOM Change Write Patterns

**Status**: Design Draft  
**Date**: 2026-06  
**Related**:
- `docs/10-production-bom-modeling.md`
- `docs/16-bom-improvement-roadmap.md` (item 3.1)
- `docs/17-gsi7-reverse-where-used.md`

---

## 1. Why BOM Writes Are Tricky

Unlike simple entities, Bill of Materials changes are **temporal** and **structural**:

- You rarely "update" a BOM row in place.
- You usually **version** relationships by setting an `EndDate` on the old record and creating a new record with a new `StartDate`.
- These changes can have ripple effects on costing, work orders, inventory planning, and where-used analysis.
- GSI6 (active only) and GSI7 (all history) must stay consistent.

This document describes the recommended patterns for handling real BOM changes in the current v1 design.

---

## 2. Common BOM Change Operations

### 2.1 Add a New Component to an Assembly (or Increase Quantity)

**Scenario**: Engineering adds a new screw (Component 883) to product 771 starting 2026-07-01.

**Recommended Pattern**:

```csharp
// 1. (Optional but recommended) End any previous overlapping version of the same component
await EndPreviousBomRelationshipAsync(771, 883, newStartDate);

// 2. Insert the new relationship
var newBom = new Dictionary<string, AttributeValue>
{
    ["PK"] = new AttributeValue { S = "PRODUCT#771" },
    ["SK"] = new AttributeValue { S = $"BOM#2026-07-01#883" },
    ["EntityType"] = new AttributeValue { S = "BillOfMaterials" },
    ["ProductAssemblyID"] = new AttributeValue { N = "771" },
    ["ComponentID"] = new AttributeValue { N = "883" },
    ["StartDate"] = new AttributeValue { S = "2026-07-01" },
    ["EndDate"] = new AttributeValue { NULL = true },
    ["PerAssemblyQty"] = new AttributeValue { N = "4" },
    ["BOMLevel"] = new AttributeValue { N = "2" },
    ["UnitMeasureCode"] = new AttributeValue { S = "EA" },
    // Path / PathPrefix would be computed or backfilled
};

// Always write GSI7 keys
newBom["GSI7PK"] = new AttributeValue { S = "COMPONENT#883" };
newBom["GSI7SK"] = new AttributeValue { S = "ASSEMBLY#771#2026-07-01" };

// GSI6 will be populated by the loader or a Streams maintainer because EndDate is NULL

await client.PutItemAsync(new PutItemRequest
{
    TableName = CoreTable,
    Item = newBom
});
```

### 2.2 Terminate / Supersede an Existing Relationship

**Scenario**: Stop using component 772 on product 771 effective 2026-07-01 (replaced by something else).

**Recommended Pattern** (two writes, ideally in a transaction if you also create the replacement):

```csharp
// Find the current active record for this relationship
// (in practice you would query or know the StartDate of the current version)

var updateRequest = new UpdateItemRequest
{
    TableName = CoreTable,
    Key = new Dictionary<string, AttributeValue>
    {
        ["PK"] = new AttributeValue { S = "PRODUCT#771" },
        ["SK"] = new AttributeValue { S = "BOM#2024-01-01#772" }   // Current active version
    },
    UpdateExpression = "SET EndDate = :end",
    ExpressionAttributeValues = new Dictionary<string, AttributeValue>
    {
        [":end"] = new AttributeValue { S = "2026-06-30" }
    }
};

await client.UpdateItemAsync(updateRequest);

// After this update, a backfill or Streams process should remove the GSI6 keys
// for this item.
```

**Important**: After setting `EndDate`, the item should no longer appear in GSI6. Either:
- Run the backfill tool, or
- Have a Streams + Lambda listener that reacts to `EndDate` changes and removes the GSI6 attributes.

### 2.3 Replace a Whole Subtree (Engineering Change)

This is the most complex case.

**Recommended high-level approach**:

1. Identify the root of the subtree being replaced.
2. End-date all affected BOM relationships under that subtree (in batches).
3. Insert the entire new subtree with the new effective date.
4. (Optional but powerful) Write a "Change Event" item for audit/cost recalculation.

Example structure for a change event:

```json
{
  "PK": "PRODUCT#771",
  "SK": "BOMCHANGE#2026-07-01#EC-4821",
  "EntityType": "BomEngineeringChange",
  "ChangeId": "EC-4821",
  "EffectiveDate": "2026-07-01",
  "Description": "Replace old bracket assembly with new lightweight version",
  "AffectedComponents": [772, 773, 774]
}
```

This gives you a clean audit trail and a hook for downstream cost recalculation jobs.

---

## 3. Transactional Considerations

- Ending one relationship + starting its replacement should ideally be done atomically when possible.
- Use `TransactWriteItems` when the number of items is small (< 100).
- For large subtree replacements, do it in controlled batches with a "change in progress" marker.

Example skeleton for a small replacement:

```csharp
var transactItems = new List<TransactWriteItem>();

// End old version
transactItems.Add(new TransactWriteItem
{
    Update = new Update
    {
        TableName = CoreTable,
        Key = ...,
        UpdateExpression = "SET EndDate = :end",
        ...
    }
});

// Create new version(s)
transactItems.Add(new TransactWriteItem
{
    Put = new Put { TableName = CoreTable, Item = newBomItem }
});

await client.TransactWriteItemsAsync(new TransactWriteItemsRequest
{
    TransactItems = transactItems
});
```

---

## 4. Impact on Indexes (GSI6 / GSI7)

| Operation                        | GSI6 Impact                          | GSI7 Impact                     | Recommended Handling                     |
|----------------------------------|--------------------------------------|----------------------------------|------------------------------------------|
| Create new active relationship   | Should appear in GSI6                | Always appears                   | Write GSI7 keys at insert time           |
| Set EndDate on existing record   | Must be removed from GSI6            | Remains (historical)             | Backfill or Streams listener             |
| Historical data load             | Only active rows get GSI6            | All rows get GSI7                | Loader already handles this correctly    |
| Bulk engineering change          | Many GSI6 entries added/removed      | Many GSI7 entries added          | Batch + backfill or event-driven         |

---

## 5. Recommended Tooling / Automation

- **Backfill tool** (already implemented via `--backfill-bom-indexes`) — use after large manual changes.
- **Streams + Lambda** (recommended long-term) — react to `EndDate` attribute changes and automatically clean GSI6.
- **Change Event items** — write a `BOMCHANGE#...` record for every significant engineering change. This is invaluable for cost accounting and debugging.

---

## 6. Open Questions

1. Should we support "effective immediately" vs "effective on future date" as two different code paths?
2. Do we need optimistic locking (version or last-modified check) when ending BOM relationships?
3. How do we notify downstream systems (MRP, costing, planning) when a BOM change occurs?

---

**Next suggested work**:
- Implement a simple Streams + Lambda listener for automatic GSI6 maintenance (roadmap item 1.3).
- Add cost recalculation hooks triggered by `BOMCHANGE` items.

This document completes roadmap item 3.1.