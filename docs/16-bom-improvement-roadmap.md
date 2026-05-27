# BOM Improvement Roadmap (Post v1)

**Status**: Draft  
**Date**: 2026-06  
**Context**: Follow-up to the revised BOM design in docs/10, 12, 13, and 15 (June 2026 changes)

---

## Executive Summary

After the June 2026 revision, the BOM design is now more pragmatic and honest:

- GSI6 is a **stable sparse index** for *currently active* relationships only (`EndDate IS NULL`).
- Historical “as of” queries rely on base table + application-side filtering.
- Structural `Path`/`PathPrefix` are best-effort only.

This is acceptable for v1, but several meaningful improvements remain before the design is production-grade for a real manufacturing / supply-chain workload.

This document captures the remaining work in priority order.

---

## 1. Core Indexing & Modeling Improvements

### 1.1 Add GSI7 – Reverse Where-Used (P2) ✅ **Designed**

**Status**: Design complete (see `docs/17-gsi7-reverse-where-used.md`)

**Goal**: Efficiently support “find all assemblies that use component X” (with optional date filtering).

**Design Summary**:
- GSI7PK: `COMPONENT#<ComponentID>`
- GSI7SK: `ASSEMBLY#<ProductAssemblyID>#<StartDate>`
- Projection: `INCLUDE`
- Supports both current and full historical where-used queries.

**Next Steps**:
- Add to CDK stack
- Update data loader to populate the keys
- Add query examples to `docs/14`

**Effort**: Medium (implementation)  
**Dependencies**: None for design phase  
**Notes**: Highest-value missing piece for real BOM usage.

---

### 1.2 Decide on Versioned Path Strategy (Optional Deepening)

**Current State**: Paths are not versioned by effective date.

**Options**:
- A. Accept current approach (base table + filter) for historical queries
- B. Build separate path trees per major version / non-overlapping effective periods during load
- C. Store exploded snapshots at major change events

**Recommendation**: Defer until real usage data shows pain. Most teams regret over-engineering temporal paths early.

**Effort**: High (if chosen)  
**Dependencies**: Business decision on how often historical BOM explosions are needed

---

### 1.3 Improve GSI6 Maintenance (Beyond One-Time Load) ✅ **Implemented**

**Status**: Basic implementation complete.

**Solution delivered**:
- DynamoDB Streams enabled on `AdventureWorks-Core` (NEW_AND_OLD_IMAGES).
- New Lambda function `bom-gsi6-maintainer` in `infra/cdk/modern/lambda/bom-gsi6-maintainer/`.
- Reacts to BOM changes and maintains GSI6-ActiveBOM (adds keys for active items, removes them when `EndDate` is set).
- Wired via `DynamoEventSource` in the modern CDK stack.

See:
- `infra/cdk/modern/lambda/bom-gsi6-maintainer/` (handler + README)
- `lib/dynamodb-stack.ts` (function definition and event source mapping)
- `docs/18-bom-write-patterns.md`

**Next improvements** (production hardening):
- Add Dead Letter Queue
- Better error handling / partial batch failure handling
- Consider using the Lambda Powertools for TypeScript (logging, tracing)
- Add CloudWatch alarms on error rate

**Effort for basic version**: Done  
**Remaining effort for production**: Medium

---

## 2. Query & Implementation Examples

### 2.1 Add Concrete .NET Query Examples (docs/14)

**Deliverable**: Add a new section in `docs/14-dotnet-examples.md` with at least:

- Current-state BOM explosion using GSI6
- Historical “as of” explosion using base table + filter
- Simple reverse where-used query (can be done on base table until GSI7 exists)
- Example of combining BOM explosion with Product denormalized fields

**Effort**: Low–Medium  
**Dependencies**: None (can be written against the design even before full implementation)

---

### 2.2 Add Cost Roll-up (P9) Strategy

**Options**:
- Calculate on read during explosion (simpler)
- Store pre-computed `TotalStandardCost` and `TotalListPrice` at each level during load
- Hybrid (store at load for common assemblies, calculate for deep/rare ones)

**Deliverable**: Documented recommendation + example item shape + loader enrichment logic sketch.

**Effort**: Medium  
**Dependencies**: Decision on how important real-time costing accuracy is

---

## 3. Write Patterns & Operational Concerns

### 3.1 BOM Change Write Patterns

Document how to handle real-world BOM changes:

- Adding a new component version (new row with new StartDate)
- Ending an existing relationship (setting EndDate)
- Bulk replacement of a subtree
- Transactional requirements when changing BOM + updating related WorkOrders / Inventory

**Effort**: Medium  
**Dependencies**: Input from manufacturing domain experts

---

### 3.2 GSI6 Rebuild / Backfill Tool

Create a small utility (or document a one-off script) that can safely rebuild GSI6 from the base table when needed (e.g., after major data corrections or if the Streams maintainer ever gets behind).

**Effort**: Low  
**Dependencies**: None

---

## 4. Validation, Testing & Observability

### 4.1 BOM Validation in Data Loader

Add validation logic in the loader (or a separate validation pass) that checks:

- Every `ComponentID` exists as a `Product`
- No circular references in the structural graph
- Reasonable date coverage (no huge gaps, overlapping versions make sense)
- `BOMLevel` is consistent with the computed `Path`

**Effort**: Medium  
**Dependencies**: Access to full AdventureWorks dataset

---

### 4.2 Query Performance & Cost Baseline ✅ **Guidance Document Created**

**Status**: Comprehensive template + analysis guide delivered in `docs/19-bom-performance-cost-baseline.md`.

The document includes:
- Clear test scenarios (GSI6 current, base-table historical, GSI7 reverse)
- Recommended C# benchmark harness pattern
- Metrics template (latency, RCU, cost)
- Expected characteristics based on the current design
- Tuning levers and when to offload to analytics

**Next**: Run the baseline against a loaded dataset and record actual results in the template.

**Effort for document**: Done  
**Effort to execute baseline + record results**: Medium (requires loaded data)

---

### 4.3 Shadow / Dual-Write Validation for BOM

When the dual-write and strangler fig layers are built, ensure BOM-related patterns (especially order costing that may depend on current BOM) are included in shadow comparison.

**Effort**: Medium (later phase)  
**Dependencies**: Dual-write infrastructure

---

## 5. Documentation & Cross-Domain Polish

### 5.1 Update Entity Chart (docs/02)

Add proper rows for:
- `BillOfMaterials` (as a relationship entity)
- Any denormalized fields stored on BOM items (e.g., ComponentProductName)
- GSI6 and future GSI7 entries

**Effort**: Low

---

### 5.2 Cross-Domain BOM Usage

Document how BOM interacts with other domains already modeled:

- Sales (SpecialOfferProduct, Product on orders)
- Production (WorkOrder, ProductInventory)
- Purchasing (future)

**Effort**: Medium  
**Dependencies**: Input from broader team

---

### 5.3 Analytics Tier Strategy for BOM

Document when teams should stop trying to solve everything in DynamoDB and move to:
- Athena + Glue crawlers on exported snapshots
- Pre-computed daily/weekly exploded BOM views in S3
- OpenSearch for complex “find assemblies with these attributes + cost range”

**Effort**: Low–Medium

---

## 6. Longer-Term / Nice-to-Have

| ID | Item | Notes | Priority |
|----|------|-------|----------|
| 6.1 | Versioned exploded snapshots | Store full exploded trees at major revision points | Low |
| 6.2 | Materialized “Current BOM” items | Alternative to GSI6 using singleton + adjacency list | Low |
| 6.3 | Full temporal path versioning | Only if P1 historical queries become very frequent | Very Low |
| 6.4 | Integration with Product Cost History (P5) | How do we combine current BOM + historical costs? | Medium (when P5 is modeled) |

---

## Suggested Phasing

**Phase A (High Value, Lower Effort)**
- 1.1 GSI7 (Reverse Where-Used)
- 2.1 .NET Query Examples
- 3.2 GSI6 Rebuild Tool
- 4.1 Loader Validation
- 5.1 Entity Chart Update

**Phase B (Operational Maturity)**
- 1.3 Streams + Lambda GSI6 Maintainer
- 3.1 BOM Change Write Patterns
- 4.2 Performance & Cost Baseline

**Phase C (Advanced / Analytics)**
- 1.2 Versioned Path Decision
- 2.2 Cost Roll-up Strategy
- 5.3 Analytics Tier Strategy
- 6.x items as needed

---

## How to Use This Document

- Treat this as a living backlog.
- Move completed items to a “Done” section or mark with ✅ + date.
- When starting new work, create a dedicated design doc (e.g., `docs/17-gsi7-where-used.md`) and link it here.

---

**Next Step Recommendation**

Start with **2.1 (.NET Query Examples)** and **5.1 (Entity Chart Update)** — both are low-risk, high-visibility, and will make the current design much more usable for the rest of the team.

---

*This document was created as a direct follow-up to the June 2026 BOM deep dive and code changes.*