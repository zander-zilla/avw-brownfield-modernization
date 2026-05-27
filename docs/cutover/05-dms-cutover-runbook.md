# DMS Cutover-Day Runbook (Phase 5)

**Purpose**: Provide a detailed, step-by-step checklist for the DMS-related activities on cutover day.

This runbook assumes:
- DMS Full Load + CDC has been running successfully for a period (days/weeks).
- The Dual-Write Layer (Phase 3) and Strangler Fig routing (Phase 4) are in place and being used for new transactions.
- The data loader (Phase 2) has been used for initial complex transformations and repairs.

**Audience**: Migration lead, DBA team, application team, and DMS operators.

---

## 1. Pre-Cutover Readiness Checklist (T-7 days to T-1 day)

Complete these items **before** cutover day:

- [ ] DMS replication lag is consistently under **5–10 seconds** for at least 48 hours.
- [ ] Latest DMS validation task completed successfully with **zero discrepancies** on critical tables.
- [ ] Custom validation scripts (`ValidationService` from the data loader) have been run in the last 24 hours with acceptable results.
- [ ] Dual-write is enabled and stable for the entities being cut over.
- [ ] Strangler Fig routing is configured (feature flags or percentage) for the cutover cohort.
- [ ] All high-priority GSI keys and denormalized fields are being maintained by dual-write (not relying on DMS for these).
- [ ] Backup of current DMS task settings and table mappings has been taken.
- [ ] Rollback plan documented and tested (see section 6).
- [ ] Communication channels established (Slack/Teams bridge, on-call rotations, executive sponsor).
- [ ] Access confirmed for:
  - DMS Console
  - CloudWatch Logs & Alarms
  - DynamoDB console
  - SQL Server (legacy EC2)
  - Application feature flag controls

---

## 2. Cutover Day Timeline (Example 6-hour window)

| Time (T)       | Activity                                      | Owner          | Status |
|----------------|-----------------------------------------------|----------------|--------|
| T-60 min       | Final pre-checks & go/no-go call              | Migration Lead |        |
| T-30 min       | Freeze non-critical changes to source DB      | DBA            |        |
| T-0 (Start)    | Begin DMS cutover sequence                    | DMS Team       |        |
| T+30 min       | Pause CDC tasks (or switch to read-only)      | DMS Team       |        |
| T+60 min       | Application cutover (Strangler + Dual-Write)  | App Team       |        |
| T+120 min      | Post-cutover validation (DMS + App)           | All            |        |
| T+180 min      | Decision point: Proceed / Partial / Rollback  | Migration Lead |        |
| T+240 min      | Cleanup & monitoring handoff                  | All            |        |
| T+360 min      | Debrief & next steps                          | Migration Lead |        |

Adjust the timeline based on your risk tolerance and data volume.

---

## 3. Detailed Cutover Procedure

### 3.1 Pre-Start (T-60 to T-0)

1. Execute final validation run using the data loader’s `ValidationService`.
2. Confirm Strangler routing flags are set for the target cohort (e.g., 100% Shadow or New for specific customers/segments).
3. Verify dual-write is healthy (low error rate in logs).
4. Announce “Cutover Window Open” in the coordination channel.

### 3.2 DMS-Specific Cutover Steps (T-0 to T+60)

1. **Pause CDC** on the replication task(s) that feed the tables being cut over.
   - Do **not** delete the task yet.
2. Run a final data validation task in DMS for the affected tables.
3. Confirm no new changes are being replicated after the pause.
4. Document the exact timestamp when CDC was paused (critical for rollback).
5. If using multiple DMS tasks, coordinate the pause across all relevant tasks.

**Important**: Once CDC is paused, any new transactions must be handled exclusively through the dual-write path (or the new system if fully cut over).

### 3.3 Application Cutover (T+30 to T+120)

This is primarily driven by the Strangler Fig layer (Phase 4), but DMS status must be coordinated:

- Gradually move traffic using the router (feature flags or percentage).
- Monitor dual-write success rate and DynamoDB replication lag (even if paused, any residual lag should be zero).
- For entities fully moved to the new path, confirm that DMS is no longer the source of truth.

### 3.4 Post-Cutover Validation (T+120 to T+240)

Run the following in parallel:

1. **DMS-side validation**
   - Final DMS data validation task on cutover tables.
   - Manual spot checks on high-value patterns (S1, S2, H1/H2, P1).

2. **Application-side validation**
   - Run the enhanced `ValidationService` with denormalized field checks.
   - Execute key business scenarios through the new path.

3. **Cross-system reconciliation**
   - Compare row counts (adjusted for the cutover timestamp).
   - Sample comparison of recently changed records (last 24h before cutover).

---

## 4. Rollback Procedures

### When to Rollback
- Significant data discrepancies found after cutover.
- Dual-write error rate exceeds agreed threshold.
- Critical business functionality broken in the new path.

### Rollback Steps (DMS-focused)

1. **Immediately** resume the paused DMS CDC task(s) using the last known good position (documented in 3.2).
2. Allow DMS to catch up (monitor lag closely).
3. Revert Strangler routing to send all traffic back to legacy (or previous shadow percentage).
4. Disable dual-write for the affected entities (or specific feature flags).
5. Run full reconciliation between SQL and DynamoDB using the data loader validation tools.
6. Decide whether to:
   - Re-run repair jobs from the data loader, or
   - Re-execute a targeted full load via DMS for specific tables.

**Rollback SLA Target**: Be able to resume replication within 15–30 minutes of decision.

---

## 5. Monitoring During Cutover Window

Watch these metrics closely (set alarms at elevated thresholds):

- DMS replication latency (target < 30s during cutover)
- DMS task errors and warnings
- DynamoDB throttles on target tables
- Dual-write success rate (from application logs / CloudWatch)
- Application error rate for the cutover entities
- CloudWatch Logs for the Outbox Processor (if using the Phase 3 compensation pattern)

Recommended CloudWatch Alarms:
- DMS latency > 60 seconds
- Any DMS task error
- Dual-write failure rate > 1% over 5 minutes

---

## 6. Post-Cutover Cleanup (T+1 day to T+7 days)

- [ ] Confirm DMS tasks for cutover tables are no longer needed (or switched to monitoring-only mode).
- [ ] Archive or delete old DMS tasks and endpoints (after successful validation period).
- [ ] Update runbooks and documentation with actual cutover timings and lessons learned.
- [ ] Disable any temporary feature flags used only for cutover.
- [ ] Perform a final full reconciliation report.

---

## 7. Communication Checklist

**Pre-Cutover (T-1 day)**
- Send “Cutover Window Starting” notice to all stakeholders.

**During Cutover**
- 15-minute status updates in the coordination channel.
- Immediate escalation for any validation failure.

**Post-Cutover**
- “Cutover Complete” or “Rollback Initiated” announcement within 30 minutes of decision.
- Detailed post-cutover summary within 24 hours.

---

## 8. References & Related Documents

- `docs/cutover/04-dms-cdc-setup.md` — DMS architecture and configuration guidance
- `docs/cutover/dms-samples/` — Task settings and table mapping templates
- `infra/cdk/dms/` — CDK code for DMS infrastructure
- `src/Avw.DualWrite/` — Dual-write implementation (must be stable before DMS cutover)
- `src/Avw.StranglerFig/` — Routing logic used during application cutover
- `docs/15-data-loading-strategy.md` — Validation tools used in conjunction with DMS
- `docs/12-single-table-design-v1.md` — Target DynamoDB model

---

**Status**: This is a starting template for a DMS-focused cutover runbook. It should be customized with your specific timelines, risk thresholds, stakeholder list, and exact table groupings.

Would you like me to expand any section (e.g., add a more detailed minute-by-minute timeline, specific CloudWatch alarm definitions, or a rollback decision matrix)?