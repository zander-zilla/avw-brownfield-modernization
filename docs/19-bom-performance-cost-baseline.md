# BOM Query Performance & Cost Baseline

**Status**: Template + Guidance (Results to be filled with real runs)  
**Date**: 2026-06  
**Related**:
- `docs/10-production-bom-modeling.md`
- `docs/16-bom-improvement-roadmap.md` (item 4.2)
- `docs/14-dotnet-examples.md` (query examples)
- `docs/17-gsi7-reverse-where-used.md`

---

## 1. Purpose

This document provides a repeatable way to measure the performance and cost characteristics of the BOM access patterns in the current design, specifically:

- Current-state multi-level BOM explosions (via **GSI6-ActiveBOM**)
- Historical “as of” BOM explosions (via base table partition + filter)
- Reverse where-used queries (via **GSI7-BomWhereUsed**)

The goal is to validate that the pragmatic temporal design chosen for AdventureWorks is viable at realistic data volumes, and to identify any tuning needed before production use.

---

## 2. Key Access Patterns to Benchmark

| ID | Pattern | Primary Access Path | Expected Characteristics |
|----|---------|---------------------|--------------------------|
| P1-Current | Current BOM explosion for a product | GSI6 (`PATH_PREFIX#...` + `begins_with`) | Very fast, low cost. Sparse index. |
| P1-Historical | "As of" date explosion | Base table `Query` on `PRODUCT#<id>` + client-side date filter | Higher RCU than GSI6. Still acceptable for moderate depth. |
| P2 | Reverse where-used (what uses this component?) | GSI7 | Good for both current and historical via sort key filtering. |
| P9 | Cost roll-up during explosion | Combination of above + Product cost attributes | Most expensive of the read patterns. |

---

## 3. Recommended Test Harness (C#)

Use the query methods already defined in `docs/14-dotnet-examples.md`.

### Example Benchmark Harness

```csharp
using System.Diagnostics;

public async Task RunBomPerformanceBaseline(AmazonDynamoDBClient client)
{
    var productsToTest = new[] { 771, 777, 514 }; // Representative assemblies

    foreach (var productId in productsToTest)
    {
        Console.WriteLine($"\n=== Testing Product {productId} ===");

        // 1. Current state via GSI6
        var sw = Stopwatch.StartNew();
        var current = await GetCurrentBomExplosionAsync(client, productId);
        sw.Stop();
        Console.WriteLine($"GSI6 Current: {current.Count} items in {sw.ElapsedMilliseconds}ms");

        // 2. Historical "as of" (example date)
        sw.Restart();
        var historical = await GetBomAsOfAsync(client, productId, new DateTime(2025, 1, 15));
        sw.Stop();
        Console.WriteLine($"Historical (2025-01-15): {historical.Count} items in {sw.ElapsedMilliseconds}ms");

        // 3. Measure consumed capacity (add ReturnConsumedCapacity to requests)
    }
}
```

**Important**: Always request `ReturnConsumedCapacity` on the `QueryRequest` to capture actual RCU usage.

---

## 4. Metrics to Capture

For each test, record:

- **Latency** (p50 / p95 / p99) in milliseconds
- **RCU consumed** (from `ConsumedCapacity`)
- **WCU impact** during data loading / backfill / Streams processing
- **Number of items returned**
- **Depth of the BOM tree** for that product
- **Cost estimate** (using current DynamoDB pricing for the region)

### Suggested Result Template

| Product ID | Scenario                  | Items Returned | Latency (ms) | RCU Used | Notes / Observations |
|------------|---------------------------|----------------|--------------|----------|----------------------|
| 771        | GSI6 - Current            |                |              |          |                      |
| 771        | Base table - As of 2025-01-15 |            |              |          |                      |
| 777        | GSI6 - Current            |                |              |          |                      |
| ...        | ...                       |                |              |          |                      |

---

## 5. Expected Characteristics (Based on Design)

**Positive expectations**:
- Current-state queries via GSI6 should be very efficient because it is a **sparse** index (only active rows).
- With `KEYS_ONLY` projection (current CDK default), read cost is minimized.
- Historical queries on a single `PRODUCT#<id>` partition should stay fast as long as the number of historical versions per assembly stays reasonable (AdventureWorks is not extreme here).

**Areas of potential concern**:
- Very deep or very bushy BOMs on a single product partition could lead to higher RCU on historical queries.
- Frequent EndDate updates will generate stream records and Lambda invocations (cost of the maintainer).
- GSI7 will grow with every historical version of every BOM relationship.

---

## 6. Tuning Levers

| Lever                        | Impact on BOM Workload                          | Recommendation |
|-----------------------------|--------------------------------------------------|--------------|
| GSI6 Projection             | RCU on current explosions                        | Start with `KEYS_ONLY`. Move to `INCLUDE` only if you frequently need more attributes. |
| GSI7 Projection             | RCU + storage on reverse queries                 | `INCLUDE` is reasonable because the attribute list is small. |
| Historical query batching   | Perceived latency on deep "as of" queries        | Consider parallelizing across sub-assemblies if needed. |
| Caching layer               | Repeated current BOM explosions                  | Strong candidate for ElastiCache / DAX if read-heavy. |
| Analytics offload           | Heavy historical cost roll-ups (P9)              | Move to Athena / Glue when doing broad date-range analysis. |
| Streams + Lambda            | Operational cost of maintaining GSI6             | Monitor invocation count and duration. |

---

## 7. When to Move BOM Queries to Analytics Tier

Consider offloading when you see any of the following in your baseline:

- Consistent > 100–200 RCU on common current explosions
- Historical “as of” queries regularly scanning > 50–100 KB per product
- Need for complex aggregations across many products + date ranges (P9 cost roll-ups at scale)
- Requirement for full-text or attribute-based search across BOMs

In those cases, the recommended path is:
- Periodic export of BOM items (or exploded snapshots) to S3
- Athena / Glue + QuickSight for heavy analysis
- Keep GSI6/GSI7 for operational “current state” and recent history only

---

## 8. Next Steps After Running the Baseline

1. Fill in the results table above with real numbers from your environment.
2. Update this document with actual findings and any tuning decisions made.
3. Feed results into capacity planning and cost forecasting.
4. Decide on caching strategy and analytics offload boundaries.

---

**This document is intentionally a living template.**  
Run it after loading a representative dataset (or production-like volumes) and record your actual measurements.

---

*Created as part of executing the BOM Improvement Roadmap (item 4.2).*