# Data Synchronization with AWS DMS + CDC (Phase 5)

**Purpose**: Keep the modern DynamoDB system in sync with the legacy SQL Server during the parallel-run and cutover period.

This document covers how to use **AWS Database Migration Service (DMS)** with Full Load + Change Data Capture (CDC) as the background synchronization mechanism, working alongside the Dual-Write Layer (Phase 3) and Strangler Fig routing (Phase 4).

---

## 1. Role of DMS in the Cutover Strategy

In a realistic brownfield modernization, you typically have two parallel data paths during the transition:

| Path                    | Purpose                              | Technology          | Writes From                  | Timing          |
|-------------------------|--------------------------------------|---------------------|------------------------------|-----------------|
| **Dual-Write (Live)**   | Real-time writes during transition   | Application code    | New .NET services            | Synchronous     |
| **DMS + CDC (Background)** | Historical + ongoing replication   | AWS DMS             | SQL Server transaction log   | Asynchronous    |

**Recommended model**:
- Use **Dual-Write** for new transactions once an entity has been migrated.
- Use **DMS CDC** to backfill historical data and keep the systems consistent for entities that are still being cut over.

DMS acts as the "safety net" and historical loader, while dual-write handles the live path.

---

## 2. Recommended Architecture

```
┌─────────────────────────────┐
│   Legacy Application        │
│   (Azure-Samples/AdventureWorks.Web)
└──────────────┬──────────────┘
               │ Writes
               ▼
┌─────────────────────────────┐
│   SQL Server 2022 Standard  │◄──────┐
│   (on EC2 - stood up in Phase 2)   │       │
└──────────────┬──────────────┘       │
               │                       │
               │ CDC (Transaction Log) │
               ▼                       │
┌─────────────────────────────┐       │
│   AWS DMS Replication       │       │
│   Instance + CDC Task       │       │
└──────────────┬──────────────┘       │
               │                       │
               ▼                       │
┌─────────────────────────────┐       │
│   AdventureWorks-Core       │       │
│   AdventureWorks-Party      │◄──────┘ (DMS keeps in sync)
│   (DynamoDB - Phase 1)      │
└─────────────────────────────┘
```

**Key points**:
- Source endpoint: SQL Server on the EC2 instance created in the legacy CDK stack.
- Target endpoint: DynamoDB (using the tables created in `infra/cdk/modern`).
- DMS runs continuously in CDC mode after the initial full load.

---

## 3. Mapping Strategy (SQL → DynamoDB v1)

Mapping a rich relational schema to the two-table DynamoDB design is the hardest part of DMS usage in this project.

### Core Principles

- DMS does **not** understand our denormalization or GSI keys.
- We must either:
  - Do heavy transformation in DMS (limited),
  - Use **DMS transformations + custom Lambda** (more powerful), or
  - Accept that DMS will populate base data, and rely on the application’s dual-write path + repair jobs for denormalized fields and GSI keys.

**Recommended approach for v1**:

| Source (SQL)                  | Target (DynamoDB)                  | Notes |
|-------------------------------|------------------------------------|-------|
| SalesOrderHeader + Detail     | `ORDER#...` items in Core table    | DMS can load base columns. Application dual-write should handle denormalized names + GSI1/GSI2 keys. |
| Product + Inventory           | `PRODUCT#...` + `INVENTORY#...`    | Good candidate for direct DMS load + GSI4 population via transformation. |
| Employee + Person             | `EMPLOYEE#...` + `PERSON#...` in Party | Load base data via DMS. Hierarchy `Path`/`PathPrefix` must be built by the data loader or repair job. |
| BillOfMaterials               | `BOM#...` items                    | Temporal nature makes this hard for pure CDC. Prefer loader + repair. |

**Strong recommendation**: Use DMS primarily for **initial full load + CDC of high-volume transactional tables**, and rely on the C# data loader (Phase 2) + background repair jobs for complex structures (hierarchies, heavy denormalization).

---

## 4. DMS Configuration Recommendations

### Replication Instance
- Use a sufficiently sized instance (e.g. `dms.r5.xlarge` or larger for production-like volumes).
- Enable **Multi-AZ** for high availability during cutover.
- Place it in the same VPC as the legacy SQL Server EC2.

### Source Endpoint (SQL Server)
- Use the endpoint of the SQL Server instance created by the legacy CDK stack.
- Enable **CDC** on the source database and tables.
- Use a dedicated replication user with minimal required permissions.

### Target Endpoint (DynamoDB)
- Use the DynamoDB tables created in `infra/cdk/modern`.
- Choose **On-Demand** capacity mode during migration (switch to Provisioned later if desired).

### Task Settings (Recommended Starting Point)

```json
{
  "TargetMetadata": {
    "TargetSchema": "",
    "SupportLobs": true,
    "FullLobMode": false,
    "LobChunkSize": 64,
    "LimitedSizeLobMode": true,
    "LobMaxSize": 32,
    "InlineLobMaxSize": 0,
    "LoadMaxFileSize": 0,
    "ParallelLoadThreads": 0,
    "ParallelLoadBufferSize": 0,
    "BatchApplyEnabled": false,
    "TaskRecoveryTableEnabled": false
  },
  "FullLoadSettings": {
    "TargetTablePrepMode": "DROP_AND_CREATE",
    "CreatePkAfterFullLoad": false,
    "StopTaskCachedChangesApplied": false,
    "StopTaskCachedChangesNotApplied": false,
    "MaxFullLoadSubTasks": 8,
    "TransactionConsistencyTimeout": 600,
    "CommitRate": 10000
  },
  "Logging": {
    "EnableLogging": true,
    "LogComponents": [
      { "Id": "SOURCE_UNLOAD", "Severity": "LOGGER_SEVERITY_DEFAULT" },
      { "Id": "TARGET_LOAD", "Severity": "LOGGER_SEVERITY_DEFAULT" },
      { "Id": "SOURCE_CAPTURE", "Severity": "LOGGER_SEVERITY_DEFAULT" },
      { "Id": "TARGET_APPLY", "Severity": "LOGGER_SEVERITY_DEFAULT" }
    ]
  },
  "ControlTablesSettings": {
    "ControlSchema": "",
    "HistoryTimeslotInMinutes": 5,
    "HistoryTableEnabled": true,
    "SuspendedTablesTableEnabled": true,
    "StatusTableEnabled": true
  }
}
```

### Table Mapping Strategy

Start with explicit table mappings rather than wildcards. Example skeleton:

```json
{
  "rules": [
    {
      "rule-type": "selection",
      "rule-id": "1",
      "rule-name": "include-core-tables",
      "object-locator": {
        "schema-name": "dbo",
        "table-name": "SalesOrderHeader"
      },
      "rule-action": "include"
    },
    {
      "rule-type": "transformation",
      "rule-id": "2",
      "rule-name": "rename-salesorderheader",
      "rule-target": "table",
      "object-locator": {
        "schema-name": "dbo",
        "table-name": "SalesOrderHeader"
      },
      "rule-action": "rename",
      "value": "SalesOrderHeader_Staging"
    }
    // ... additional rules for transformation / column filtering
  ]
}
```

**Strong recommendation**: Do **not** try to map directly to the final DynamoDB item shapes for complex entities in the first pass. Use staging tables + a post-processing step (Lambda or the C# loader) to transform into the final Core/Party item format.

---

## 5. Major Challenges & Mitigations

| Challenge                        | Mitigation |
|----------------------------------|----------|
| Denormalized fields (CustomerName, ProductName, etc.) | Do not rely on DMS. Populate via dual-write going forward + background repair jobs. |
| Hierarchy Path / PathPrefix      | DMS cannot build these. Use the data loader strategy or a repair process. |
| Temporal BOM data                | DMS will replicate all versions. Application logic + GSI6 must filter active ones. |
| Deletes                          | Ensure source tables have CDC enabled for deletes. Test delete propagation carefully. |
| Large objects / XML columns      | Use Limited LOB mode or filter columns if not needed in DynamoDB. |
| Schema changes during migration  | Have a change management process. DMS has limited schema evolution support. |

---

## 6. Validation Strategy

1. Use **DMS data validation** tasks during full load.
2. After CDC is running, run the custom validation logic from the data loader (`ValidationService`) periodically.
3. Compare row counts and spot-check high-value patterns between SQL and DynamoDB.
4. Monitor for replication lag (target < 5–10 seconds during normal operation).

---

## 7. Cutover & Coexistence Considerations

- DMS and dual-write will run in parallel for a period.
- Decide a clear **cutover point** per domain (e.g., “All new orders go through dual-write + DMS is only for historical catch-up”).
- Once an entity is fully on the new path and lag is stable, you can consider turning off CDC for that table.
- Keep DMS running in read-only mode for a period after cutover as a rollback safety net.

---

## 8. Monitoring & Alerting

Monitor at minimum:
- DMS replication latency
- CDC throughput
- Task errors and warnings
- DynamoDB throttles on target tables
- CloudWatch Alarms on the replication instance

---

## 9. References

- `docs/12-single-table-design-v1.md` — Locked DynamoDB model
- `docs/15-data-loading-strategy.md` — Data loading approach (complements DMS)
- `src/Avw.DualWrite/` — Dual-write implementation (works alongside DMS)
- `src/Avw.StranglerFig/` — Routing layer (determines when to use new vs legacy paths)
- `docs/cutover/dms-samples/` — Practical DMS task settings and table mapping templates
- `infra/cdk/dms/` — CDK constructs to provision DMS replication instance, endpoints, IAM roles, and replication task (highly configurable)

---

**Status**: Documentation + sample configurations complete. CDK infrastructure available in `infra/cdk/dms/`.

A detailed cutover-day DMS runbook is available at:
`docs/cutover/05-dms-cutover-runbook.md`

This runbook covers pre-cutover readiness, step-by-step procedures, rollback, validation, and coordination with Dual-Write and Strangler Fig layers.