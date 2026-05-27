# Relational Model to DynamoDB Mapping Guide

**Audience**: Data Architects, Solution Architects, Senior Developers, and Technical Leads  
**Purpose**: Provide a clear, decision-oriented mapping from the classic AdventureWorks relational model (SQL Server) to the target DynamoDB single-table (hybrid two-table) design.  
**Methodology**: Strictly follows *The DynamoDB Book* by Alex DeBrie — access patterns first, then entity chart, then table design.

**Status**: v1.0 — Synthesizes the locked design from `docs/12-single-table-design-v1.md` and the detailed BOM work in `docs/10`, `docs/16–19`.

**Diagrams included** (12 total):
- Overall modernization architecture
- GSI overloading pattern
- Access patterns → DynamoDB operations mapping
- Sales Order item collection
- Denormalization example (SalesOrderLine)
- Bill of Materials modeling comparison
- Temporal BOM engineering change workflow
- Employee hierarchy comparison
- Dual-Write + DMS cutover data flow
- Warning signs your DynamoDB model is under stress
- DynamoDB Security Architecture overview
- Dual-Write Error Handling & Retry Flow

**New major sections added in this update**:
- Analytics & Search Escape Hatch
- When the Model Breaks – Anti-Patterns and Limits (lessons from the BOM deep dive)
- Security Model Mapping
- Attribute Type & Data Conversion Guide
- Error Handling and Retry Patterns (Dual-Write, Outbox, idempotency, .NET SDK)

---

## 1. Why We Are Doing This (The "Why" Before the "How")

AdventureWorks is a classic, highly normalized third-normal-form (3NF) OLTP schema. It is excellent for:

- Data integrity and avoiding duplication
- Ad-hoc reporting and complex joins
- Traditional relational database administration

It is **poor** for:

- High-scale, low-latency read-heavy workloads (especially customer 360, order history, and multi-level BOM explosions)
- Horizontal scaling without expensive sharding/partitioning
- Modern serverless and microservices architectures

**Core DynamoDB Modeling Principles Applied** (from the book):

1. **Access patterns first** — Never start with entities. Start with the questions the application will ask.
2. **Item collections over joins** — Co-locate related data that is frequently read together.
3. **Denormalization is a feature** — Duplicate data at write time to eliminate reads.
4. **Sort keys are powerful** — Composite sort keys + `begins_with` / `between` enable rich query patterns.
5. **GSIs are not free** — Every GSI is a full copy of (projected) data. Use them deliberately.
6. **Single-table design is a spectrum** — Pure single-table is an ideal, not a religion.

---

## 2. High-Level Architecture Comparison

### Original Relational Model (AdventureWorks OLTP)

```mermaid
erDiagram
    SALESORDERHEADER ||--o{ SALESORDERDETAIL : contains
    SALESORDERHEADER }|--|| CUSTOMER : "belongs to"
    CUSTOMER }|--|| PERSON : "references"
    SALESORDERHEADER }|--|| SALESPERSON : "taken by"
    SALESPERSON }|--|| PERSON : "is a"
    SALESPERSON }|--|| SALESTERRITORY : "assigned to"
    BILL OF MATERIALS ||--o{ PRODUCT : "assembly"
    BILL OF MATERIALS ||--o{ PRODUCT : "component"
    EMPLOYEE ||--o{ EMPLOYEE : "reports to (ManagerID)"
    PRODUCT ||--o{ PRODUCTINVENTORY : "has stock at"
    WORKORDER ||--|| PRODUCT : "for"
```

**Characteristics**:
- ~70+ tables in full schema
- Heavy use of surrogate keys (`BusinessEntityID`, `SalesOrderID`, etc.)
- Self-referencing relationships for hierarchies (Employee, BOM)
- Temporal data via `StartDate`/`EndDate` columns (especially in `BillOfMaterials`)
- Junction tables for many-to-many

### Target DynamoDB Model (Pragmatic Two-Table Design)

![AdventureWorks Modernization Architecture Overview](images/1.jpg)

**Key Architectural Decision**: Two tables instead of one.

**Rationale** (documented in `docs/12`):
- `AdventureWorks-Core`: High-throughput transactional data (Sales, Production, Inventory).
- `AdventureWorks-Party`: Slower-changing, reference-oriented people/organization/HR data with deep hierarchies.
- Avoids forcing unrelated access patterns and write frequencies into the same physical table while still getting most single-table benefits.
- Practical for a real .NET brownfield modernization.

---

## 3. Core Modeling Techniques Used

| Technique                  | Relational Equivalent                  | DynamoDB Approach                                      | Why |
|---------------------------|----------------------------------------|--------------------------------------------------------|-----|
| **Item Collection**       | Foreign key + JOIN                     | Same PK, different SKs (e.g. `ORDER#123` + `LINE#*`)   | Eliminates N+1 queries. One `Query` returns header + all lines. |
| **Composite Sort Keys**   | Composite indexes or application logic | `ORDER#<Date>#<ID>`, `BOM#<StartDate>#<ComponentID>`   | Enables time-based range queries and natural sorting without secondary indexes. |
| **Overloaded GSIs**       | Multiple indexes per table             | Same GSI serves many patterns via different PK/SK prefixes | Dramatically reduces total index count (7 GSIs total instead of 20+). |
| **Materialized Path + Prefix** | Recursive CTEs or adjacency list     | `Path` (e.g. `1.3.7`) + `PathPrefix` GSI               | Efficient hierarchical queries (explosions and where-used) without recursion. |
| **Sparse Indexes**        | Filtered indexes (SQL Server)          | GSI6 only populated when `EndDate IS NULL`             | Keeps operational "current state" queries fast and cheap. |
| **Denormalization**       | Normalized lookup tables               | Embed `CustomerName`, `SalesPersonName`, `ProductName` on order lines | Eliminates joins at read time. Updated via Dual-Write layer. |

---

### Visual: How GSI Overloading Works

One of the most important techniques for keeping the total number of indexes low is **GSI overloading**.

![DynamoDB GSI Overloading Pattern - One Index, Many Access Patterns](images/5.jpg)

This approach allows the same physical GSI to efficiently serve customer history, sales rep activity, and territory reporting simply by using different partition key prefixes.

### Visual: Key Access Patterns → DynamoDB Operations

This diagram provides a quick reference mapping the most important business access patterns to their specific DynamoDB implementation.

![Key Access Patterns to DynamoDB Operations](images/6.jpg)

---

## 4. Domain-by-Domain Mapping

### 4.1 Sales Domain (Highest Business Value)

**Relational Tables Involved**:
- `SalesOrderHeader`, `SalesOrderDetail`, `Customer`, `Person`, `SalesPerson`, `SalesTerritory`, `Address`, `Product`

**DynamoDB Design** (in `AdventureWorks-Core`):

| Relational Concept          | DynamoDB Representation                          | Key Access Pattern Served | Notes |
|----------------------------|--------------------------------------------------|---------------------------|-------|
| SalesOrder + Lines         | Item collection under `ORDER#<SalesOrderID>`    | **S1** (Get full order)   | Header = `METADATA` SK. Lines = `LINE#n` SKs. |
| Customer Order History     | GSI1: `CUSTOMER#<id>` → `ORDER#<Date>#<OrderID>` | **S2**                    | Reverse chronological via sort key. |
| Sales Rep Performance      | GSI2 + denormalized aggregates on SalesPerson  | **S3, S4, S11**           | YTD/LastYear carried on the SalesPerson item + recent orders via GSI. |
| Territory Reporting        | GSI3 (lower priority)                           | **S5**                    | Can be satisfied via Athena for analytics initially. |

**Example Item Collection (Sales Order)**:

The diagram below shows the most common and highest-value pattern in the system — retrieving a complete order in a single query.

![Sales Order Item Collection in DynamoDB](images/4.jpg)

**Major Decision**: Denormalize `ProductName`, `ListPrice`, and customer/salesperson names onto line items at write time. This is the single biggest performance win for order detail screens.

**Visual: Denormalization in Practice**

![Denormalization Example: SalesOrderLine - Relational vs DynamoDB](images/7.jpg)

### 4.2 Production – Bill of Materials (The Hardest Domain)

This was the most extensively redesigned area (see `docs/10`, `docs/16–19`).

**Relational Model Pain Points**:
- Self-referencing `BillOfMaterials` table with `ProductAssemblyID` → `ComponentID`.
- `StartDate` / `EndDate` for effective dating (engineering changes).
- Recursive CTEs required for multi-level explosions (P1) and where-used (P2).
- No efficient way to ask "what is the current structure as of today?"

**DynamoDB Solution**:

| Requirement                  | DynamoDB Technique                                      | Specific Implementation |
|-----------------------------|---------------------------------------------------------|-------------------------|
| Multi-level explosion (current) | Materialized Path + sparse GSI6                        | `Path` + `PathPrefix` stored on every BOM item. GSI6 only for `EndDate IS NULL`. |
| Historical "as of" explosion | Base table query + application filter                  | All history lives under the same PK. Filter by date in code (acceptable for BOM depth). |
| Reverse where-used (P2)     | Dedicated full-history GSI7                            | `GSI7PK = COMPONENT#<id>`, `GSI7SK = ASSEMBLY#<id>#<StartDate>`. |
| Engineering change safety   | Versioned relationships + composite sort keys          | `BOM#<StartDate>#<ComponentID>` as SK. Never mutate history. |

**BOM Item Example (simplified)**:

```json
{
  "PK": "PRODUCT#775",
  "SK": "BOM#2024-03-15#1234",
  "EntityType": "BillOfMaterials",
  "ComponentID": 1234,
  "StartDate": "2024-03-15",
  "EndDate": null,
  "PerAssemblyQty": 2,
  "Path": "775.1234.5678",
  "PathPrefix": "775#1234",
  "GSI6PK": "PATH_PREFIX#775#1234",   // Only present if EndDate IS NULL
  "GSI6SK": "BOM#1234",
  "GSI7PK": "COMPONENT#1234",
  "GSI7SK": "ASSEMBLY#775#2024-03-15"
}
```

![Bill of Materials Modeling Comparison - Relational vs DynamoDB](images/2.jpg)

**Visual: How Engineering Changes Are Handled Over Time**

![Temporal BOM Engineering Change Workflow](images/8.jpg)

**GSI6 vs GSI7 Diagram**:

```mermaid
graph TD
    subgraph "Base Table (All History)"
        direction TB
        B1["PRODUCT#775 / BOM#2024-03-15#1234 (active)"]
        B2["PRODUCT#775 / BOM#2023-01-01#1234 (ended)"]
    end

    subgraph "GSI6-ActiveBOM (Sparse - Current Only)"
        G6["PATH_PREFIX#775#1234 → BOM#1234"]
    end

    subgraph "GSI7-BomWhereUsed (Full History)"
        G7A["COMPONENT#1234 → ASSEMBLY#775#2024-03-15"]
        G7B["COMPONENT#1234 → ASSEMBLY#775#2023-01-01"]
    end

    B1 --> G6
    B1 --> G7A
    B2 --> G7B
```

**Why this design?** (See `docs/17` and `docs/18` for deep rationale)
- GSI6 stays small and hot for operational explosions.
- GSI7 preserves full audit/history for compliance and "as of" reverse queries.
- DynamoDB Streams + Lambda (`bom-gsi6-maintainer`) keeps GSI6 eventually consistent without constant backfills.

### 4.3 Human Resources / Party Domain (Hierarchies)

**Relational**:
- `Employee` with self-referencing `ManagerID`.
- `EmployeeDepartmentHistory` junction table with effective dates.

**DynamoDB** (primarily in `AdventureWorks-Party`):

- Uses the same **Materialized Path + PathPrefix** pattern as BOM.
- GSI1-EmployeeReports supports downward hierarchy traversal efficiently.
- Employee history is versioned similarly to BOM relationships.

This domain was deliberately separated into its own table because hierarchy depth and change frequency differ significantly from high-velocity sales transactions.

**Visual Comparison**:

![Employee Hierarchy Modeling - Relational vs DynamoDB](images/3.jpg)

---

## 5. Analytics & Search Escape Hatch

One of the most important (and frequently under-planned) parts of any DynamoDB migration is deciding **what not to do in DynamoDB**.

The original AdventureWorks database ships with a data warehouse (DW) schema and many reporting views. These represent analytical access patterns that are fundamentally different from the transactional patterns we modeled earlier.

### 6.1 Transactional vs Analytical Access Patterns

| Characteristic              | Transactional (DynamoDB Sweet Spot)                  | Analytical (Escape Hatch Territory)                     |
|----------------------------|------------------------------------------------------|---------------------------------------------------------|
| Latency requirement        | < 100ms, often single-digit                          | Seconds to minutes acceptable                           |
| Query predictability       | Known at design time                                 | Ad-hoc, exploratory, changing frequently                |
| Data shape                 | Item collections, small result sets                  | Aggregations, joins across many entities, large scans   |
| Access frequency           | Very high (thousands per second)                     | Lower volume, often batch or scheduled                  |
| Examples in AdventureWorks | S1 (Get order), P1 (Current BOM explosion), H2 (Employee subtree) | Top N products by revenue last quarter, sales by category + region + promotion, full cost roll-ups across deep BOMs |

**Rule of thumb**: If you need to look across many partitions or perform heavy aggregation/joins that change often, DynamoDB is usually the wrong tool.

### 6.2 Recommended Escape Hatches for AdventureWorks

**Athena + Glue + S3 Exports**
- Best for: Periodic heavy reporting, cost roll-ups, compliance extracts, "what if" analysis on historical data.
- Pattern: Export snapshots from DynamoDB (via DMS or custom exporter) into partitioned Parquet in S3. Crawl with Glue. Query with Athena.
- Good candidates:
  - Full BOM cost roll-ups with historical versions (P5 + P9 patterns)
  - Sales by reason + territory + promotion over long time windows
  - Complex "find all assemblies that use these 5 components" queries

**OpenSearch (or Elasticsearch Service)**
- Best for: Free-text search, faceted navigation, and complex attribute-based filtering that would require many GSIs.
- Good candidates:
  - Product catalog search (name, description, attributes, category)
  - "Find all products in this subcategory with these specs + current price range"
  - Advanced person/employee search (the GSI3-PersonSearch in the current design is a placeholder)

**Pre-computed Aggregates / Materialized Views**
- Store daily/weekly rolled-up facts in a separate "Analytics" DynamoDB table or in S3.
- Useful for executive dashboards (S3-style pivots) that would otherwise require expensive scans or many GSIs.

**Redshift Spectrum or Glue Data Catalog + BI Tools**
- For teams that already have heavy investment in traditional BI tools (Power BI, Tableau, etc.).

### 6.3 Decision Framework

Use this simple decision tree when a new access pattern appears:

1. Is the pattern known, high-frequency, and latency-sensitive? → **DynamoDB (single-table or GSI)**
2. Does it require scanning many partitions or heavy cross-entity aggregation? → **Athena / S3**
3. Is it primarily free-text or highly variable attribute search? → **OpenSearch**
4. Does it need both low latency *and* complex joins? → Re-evaluate the access pattern or introduce a read-optimized projection (e.g., daily snapshot table)

The current v1 design deliberately caps the number of GSIs at 7 in Core + 2 in Party. Any request for "just one more GSI" should trigger this decision framework.

---

## 6. Write Patterns & Transition Strategy

You cannot simply "lift and shift" writes.

**Visual: Complete Cutover Data Flow**

![Dual-Write + DMS Cutover Data Flow](images/9.jpg)

### Dual-Write Layer (`src/Avw.DualWrite`)

- Every write goes to **both** legacy SQL Server **and** DynamoDB (via Outbox pattern for reliability).
- Denormalization (names, summaries, GSI keys) happens here.
- Feature-flagged so it can be rolled out gradually.

### Background Synchronization

- **DMS + CDC** (`infra/cdk/dms/` + `docs/cutover/04` and `05`): Full Load + Change Data Capture for historical data and entities not yet dual-written.
- **Data Loader** (`tools/avw-data-loader`): One-time + backfill tool, including `--backfill-bom-indexes`.

### Consistency Model

- Strong consistency inside an item collection (via `TransactWriteItems` where needed).
- Eventual consistency for GSI6 (maintained by Streams Lambda).
- Application-level reconciliation for critical paths during cutover.

---

## 7. Key Trade-offs & Decision Log

| Decision | Alternative Considered | Why We Chose This |
|----------|------------------------|-------------------|
| Two tables instead of one | Pure single table | Natural domain boundaries + different scaling characteristics between transactional and party data. |
| Sparse GSI6 for current BOM | Always populate GSI6 + filter client-side | Dramatically lower storage and RCU cost for the most common operational query (current explosion). |
| Materialized Path + GSI prefix | Adjacency list + recursive Lambda calls | Predictable performance and cost. No risk of runaway recursion. |
| Denormalize names onto order lines | Keep normalized + join at read time (impossible efficiently) | Order detail screens are the highest-frequency read in the system. |
| DynamoDB Streams + Lambda for GSI6 | Application always maintains GSI keys on every write | Reduces complexity in the Dual-Write layer. Handles historical backfills cleanly. |
| Historical "as of" BOM via base table + filter | Dedicated historical GSI per date | Would explode index count and cost. BOM depth is bounded (usually < 8 levels). |

---

## 8. When the Model Breaks – Anti-Patterns and Limits

Even with excellent upfront modeling using *The DynamoDB Book* methodology, real workloads eventually push the boundaries. The BOM deep-dive (see `docs/10`, `docs/16–19`) taught us several hard lessons.

### 8.1 Warning Signs That Your Design Is Under Stress

Watch for these symptoms in production or during load testing:

- **"Just one more GSI" requests** become frequent
- Teams start writing complex application-side joins or fan-out queries across many partitions
- Historical "as of" queries require full table scans or expensive filters
- Write amplification becomes painful (one business change touches 20+ items + multiple GSIs)
- You are maintaining many sparse or conditional indexes just to keep latency acceptable
- Cost is growing faster than traffic (especially storage on history-heavy GSIs like GSI7)

![Warning Signs Your DynamoDB Model Is Under Stress](images/10.jpg)

### 8.2 Specific Anti-Patterns We Encountered

**Anti-Pattern 1: Forcing deep historical temporal queries into GSIs**
- **Symptom**: Trying to answer "What was the exact BOM structure on 2024-06-15?" efficiently for arbitrary dates using only indexes.
- **Reality**: This led to the current pragmatic design (GSI6 for current state + base table + application filter for history).
- **Lesson**: Bounded depth + application-side filtering is often cheaper and simpler than index explosion.

**Anti-Pattern 2: Overloading a single GSI beyond recognition**
- **Symptom**: One GSI trying to serve 6+ completely different access patterns with increasingly complex composite keys.
- **Lesson**: At some point, a dedicated table or OpenSearch projection is cleaner than heroic key design.

**Anti-Pattern 3: Treating DynamoDB like a normalized relational database**
- **Symptom**: Creating many small "lookup" items and expecting efficient joins at read time.
- **Lesson**: Denormalization at write time (via the Dual-Write layer) is the intended pattern.

**Anti-Pattern 4: Using DynamoDB for everything because "we already paid for it"**
- **Symptom**: Building extremely complex queries or materializing huge result sets in Lambda just to avoid standing up Athena or OpenSearch.
- **Lesson**: The two-table + 7 GSI design is deliberately bounded. The escape hatches exist for a reason.

### 8.3 Practical Guidance – When to Evolve the Model

| Situation                                      | Recommended Evolution                              | Example from This Project |
|-----------------------------------------------|----------------------------------------------------|---------------------------|
| Need for frequent arbitrary historical "as of" queries across deep hierarchies | Pre-computed snapshots in S3 + Athena, or versioned exploded trees | BOM cost roll-ups (P5/P9) |
| Highly variable search/filter requirements    | OpenSearch projection                              | Advanced product catalog search |
| Explosive growth in number of GSIs            | Introduce a read-optimized projection table or move analytics workloads | GSI7 growth concerns |
| Very high write amplification on core entities | Split into more focused tables or use outbox + event-driven projections | Future Purchasing domain |
| Need for graph-style traversals               | Consider Amazon Neptune or OpenSearch with graph capabilities | Complex multi-level "where used" with attributes |

The v1 design is intentionally **not** trying to be the last system a team will ever need. It is optimized for the highest-value transactional patterns while providing clear off-ramps.

---

## 9. Security Model Mapping

Security is one of the areas where the mental model shift from SQL Server to DynamoDB is largest. The relational world uses roles, schemas, row-level security policies, and column-level permissions. DynamoDB uses a completely different (and often more powerful) model based on IAM, resource policies, and fine-grained access control.

### 9.1 Core Concepts Comparison

| Relational Concept                  | DynamoDB Equivalent                                      | Notes |
|------------------------------------|----------------------------------------------------------|-------|
| Database / Schema roles            | IAM Roles + Policies                                     | Much more granular and auditable |
| Row-Level Security (RLS)           | IAM Condition Keys + Fine-Grained Access Control (FGAC) + ABAC | Can be done at item or attribute level |
| Column-Level Security              | ProjectionExpression + IAM conditions on specific attributes | Or use separate tables with different permissions |
| View-based security                | Separate GSIs or secondary tables with restricted access | Common pattern for customer vs internal views |
| Encryption at rest                 | AWS KMS (customer-managed or AWS-managed keys)           | Per-table or per-item with client-side encryption |
| Encryption in transit              | TLS (always on for DynamoDB)                             | Standard |
| Auditing                           | AWS CloudTrail + DynamoDB Streams + Athena queries       | Very strong native capability |

### 9.2 Recommended Patterns for AdventureWorks

**Pattern 1: Least-Privilege IAM Roles per Workload**
- Create distinct roles for:
  - `DataLoaderRole` (already defined in the CDK stack)
  - `OrderServiceRole` (can only read/write orders + limited customer data)
  - `ReportingRole` (read-only on specific GSIs or exported data)
  - `StranglerFigRouterRole` (very narrow permissions during cutover)

**Pattern 2: Attribute-Based Access Control (ABAC)**
- Use tags on IAM roles and conditions on DynamoDB items (e.g., `TenantID`, `Region`, `Sensitivity`).
- Example: A sales rep can only see orders where `SalesPersonID` matches their identity (passed via `PrincipalTag`).

**Pattern 3: Customer Data Isolation**
- During the dual-write period, use different IAM conditions or even separate GSIs/tables for internal vs customer-facing views.
- Strongly consider client-side encryption for sensitive fields (credit cards, personal data) using AWS Encryption SDK.

**Pattern 4: Audit Everything**
- Enable CloudTrail data events for DynamoDB (can be expensive — start with management events + Streams).
- Use DynamoDB Streams + Lambda to feed a security/audit log into S3 or OpenSearch.

### 9.3 Common Pitfalls

- Assuming "if they can call the API they can read everything" (very common mistake when moving from SQL).
- Relying only on application-level authorization without IAM guardrails.
- Not planning for cross-account access or future partner integrations.

**Recommendation**: Treat IAM policy design as a first-class part of the data modeling exercise, not an afterthought.

**Visual: Security Architecture Overview**

![DynamoDB Security Architecture for AdventureWorks Modernization](images/11.jpg)

---

## 10. Attribute Type & Data Conversion Guide

One of the most practical references teams need when modernizing is a clear mapping of SQL Server data types to DynamoDB types, along with recommended handling for precision, dates, and special types.

### 10.1 Core Type Mapping

| SQL Server Type              | Recommended DynamoDB Type     | Notes & Gotchas |
|-----------------------------|-------------------------------|-----------------|
| `int`, `bigint`             | Number (N)                    | DynamoDB Numbers have arbitrary precision but are stored as strings in JSON |
| `decimal(19,4)` / `money`   | Number (N) or String (S)      | **Critical**: Use String for financial values to avoid floating-point precision loss. Store as "1234.5600" |
| `datetime2`, `datetime`     | String (ISO 8601) or Number (epoch ms) | Prefer ISO strings for readability (e.g. "2024-06-15T14:30:00Z"). Use epoch for high-performance time-range queries |
| `uniqueidentifier`          | String (S)                    | Store as canonical GUID string |
| `nvarchar`, `varchar`       | String (S)                    | Watch for size limits (400KB per item total) |
| `varbinary(max)`            | Binary (B) or S3 reference    | Large blobs should go to S3 with reference in DynamoDB |
| `bit`                       | Boolean (BOOL) or Number (0/1)| Boolean is clearer for most cases |
| `xml`                       | String (S) or Map (M)         | Convert to JSON/Map when possible for queryability |
| `geography` / `geometry`    | String (WKT) or Map           | Or store in OpenSearch for spatial queries |
| `hierarchyid`               | String (materialized path)    | This is exactly why we use `Path` + `PathPrefix` in Employee and BOM |

### 10.2 Special Handling Recommendations

**Financial / Money Values**
- Always store as String with fixed decimal places.
- Perform calculations in application code or using Decimal types in .NET.
- Never rely on DynamoDB Number type for money.

**Dates and Time**
- Store all timestamps in UTC.
- Use ISO 8601 strings for most cases.
- For time-series data (e.g. order history), use epoch milliseconds in the sort key when you need efficient range scans.

**Null vs Absent**
- In DynamoDB, an absent attribute is different from a `null` value.
- Be consistent: either always include the attribute (even if null) or omit it entirely.

### 10.3 .NET Conversion Helpers

The `src/Avw.DualWrite` and data loader already contain some conversion logic. Teams should centralize type conversion in a shared `DynamoDbTypeMapper` or similar utility.

---

## 11. Error Handling and Retry Patterns

Moving from SQL Server + Entity Framework Core to DynamoDB requires a fundamental shift in how you think about errors and retries. In the relational world, you often rely on database transactions to provide atomicity and consistency. In DynamoDB, you must design for eventual consistency, optimistic concurrency, and transient failures at the network and service level.

### 11.1 Key Differences from SQL Server / EF Core

| Aspect                        | SQL Server + EF Core                              | DynamoDB + AWS SDK for .NET                          |
|-------------------------------|---------------------------------------------------|-----------------------------------------------------|
| Transactions                  | Long-running, ACID, `SaveChanges()` wraps everything | Short-lived (up to 100 items in `TransactWriteItems`), optimistic |
| Concurrency control           | Pessimistic or optimistic via rowversion         | Optimistic via `ConditionExpression` + version attributes |
| Transient failures            | Connection timeouts, deadlocks                   | Throttling, service errors, network blips (very common) |
| Idempotency                   | Often handled by the database (unique constraints) | Must be handled explicitly by the application      |
| Partial failure handling      | Usually all-or-nothing within a transaction      | Common — some items succeed, others fail            |

### 11.2 Common DynamoDB Errors and Recommended Responses

| Error / Exception                          | When It Happens                              | Recommended Handling Strategy |
|-------------------------------------------|----------------------------------------------|-------------------------------|
| `ConditionalCheckFailedException`         | Optimistic concurrency failure               | Do not retry blindly. Read current state and decide (merge, reject, or notify user) |
| `TransactionCanceledException`            | One or more conditions failed in a transaction | Inspect `CancellationReasons`. Usually treat as business logic failure |
| `ProvisionedThroughputExceededException` / Throttling | On-demand mode still has limits under extreme load | Exponential backoff + jitter. Never retry immediately |
| `InternalServerError` / `ServiceUnavailable` | Rare AWS internal issues                    | Retry with backoff (AWS SDK does this by default in most modes) |
| `ValidationException`                     | Bad request (wrong types, key conditions, etc.) | Do **not** retry. Fix the code or input validation |
| `ItemCollectionSizeLimitExceededException` | Item collection too large (for very large orders) | Architectural problem — reconsider item collection design |

**Visual: Dual-Write Error Handling Flow**

![Dual-Write Error Handling & Retry Flow](images/12.jpg)

### 11.3 Recommended Retry Strategy

Use the following layered approach:

1. **SDK-level retries** (first line of defense)
   - Configure the AWS SDK with `RetryMode.Standard` or `Adaptive`.
   - The SDK already applies exponential backoff for many transient errors.

2. **Application-level retries with Polly** (recommended for this project)
   - Use Polly policies for:
     - `ConditionalCheckFailedException` → usually **no retry** (or very limited)
     - Throttling and transient service errors → exponential backoff with jitter + max attempts (e.g. 5–8)
   - Always make operations **idempotent** before retrying.

3. **Outbox Pattern for Dual-Write** (already implemented in `src/Avw.DualWrite`)
   - The `OutboxProcessor` ensures that even if DynamoDB write fails after SQL succeeds, the message is not lost.
   - This is the single most important pattern for reliable dual-write during cutover.

4. **Dead Letter Queues / Error Tables**
   - Failed dual-write attempts that exhaust retries should go to a DLQ or error table for manual or automated reconciliation.

### 11.4 Patterns Used in This Project

- **`Avw.DualWrite`** uses an Outbox store (`IOutboxStore`) precisely to survive transient DynamoDB failures.
- The `OutboxProcessor` should be resilient and use proper retry policies.
- During shadow execution in the Strangler Fig layer, comparison failures between legacy and modern results should be logged (not retried) for later analysis.
- The data loader and backfill tools (`--backfill-bom-indexes`) use conditional writes and must handle `ConditionalCheckFailedException` gracefully (often by skipping or logging).

### 11.5 Best Practices

- **Make every write idempotent** using a client-generated `RequestId` or natural business key + `ConditionExpression`.
- Never retry on business logic failures (e.g. insufficient inventory, version conflict the user must see).
- Surface version conflicts to the user or calling service when appropriate (do not swallow them).
- Monitor retry rates and DLQ volume — these are leading indicators of problems.
- For high-throughput scenarios, consider using DynamoDB Streams + a separate processor for eventual reconciliation instead of synchronous dual writes.

Error handling and retries are not an afterthought in a brownfield DynamoDB migration — they are central to correctness during the dual-write and cutover phases.

---

## 12. How to Use This Document

1. Start with the **Access Pattern Catalog** (`docs/01-access-pattern-catalog.md`) — this is the source of truth.
2. Review the **Entity Chart** (`docs/02-entity-chart.md`) for the current modeling state.
3. Read the **locked single-table design** (`docs/12-single-table-design-v1.md`).
4. For any specific domain, drill into the dedicated modeling docs (especially BOM in `docs/10` + `docs/16–19`).
5. Use the **sample data** (`docs/13-sample-data.md`) and **.NET examples** (`docs/14-dotnet-examples.md`) when implementing.

---

## 13. Next Steps & Open Questions

- Full entity chart expansion for Purchasing and other remaining domains.
- Deeper Analytics tier strategy (specific Athena queries, OpenSearch projections, and pre-computed aggregates for AdventureWorks patterns).
- Cost modeling at realistic scale using the synthetic BOM generator (`tools/avw-data-loader --prepare-bom-baseline`).
- Formal data contract between Dual-Write layer and downstream consumers.
- More concrete guidance and examples in the "When the Model Breaks" section as we gain production experience.
- Expand the Security section with example IAM policy templates and ABAC condition examples.
- Add concrete code examples for error handling and retry policies in the Dual-Write layer.

---

**Maintained by**: The modernization team  
**Last major update**: After completion of GSI7, Streams maintainer, and synthetic data generator (May–June 2026)

For the absolute latest design decisions, always cross-reference `docs/12-single-table-design-v1.md` and the BOM improvement roadmap (`docs/16-bom-improvement-roadmap.md`).

---

*This document exists because "it works in DynamoDB" is not enough. Architects and developers need to understand *why* every deviation from the relational model was made.*