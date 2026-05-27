# Avw.DualWrite — Dual-Write Layer

This library provides the foundation for writing to both the legacy SQL system and the modern DynamoDB system during the transition period.

## Purpose (Phase 3 of Roadmap)

See the main project roadmap for full context.

The dual-write layer is critical for a safe brownfield cutover because it allows:

- Gradual rollout via feature flags
- Parallel run with the legacy system
- Ability to compare behavior before fully cutting over

## Key Design Principles

- **Idempotency first** — Every write must be safe to retry.
- **Thin abstraction** — The layer should not force a specific architecture on the consuming application.
- **Feature flag driven** — Dual-write can be enabled/disabled per operation or per tenant.
- **Compensation friendly** — Clear hooks for handling partial failures (SQL succeeds, DynamoDB fails, etc.).

## Current Status

- Core abstractions defined (`IDualWriteContext`, `IDualWriteRepository<T>`)
- Basic context implementation with correlation ID
- **Concrete example**: `SalesOrderDualWriteRepository`
  - Writes header + lines
  - Uses `TransactWriteItems` on DynamoDB (header + lines + GSI1 summary)
  - Basic idempotency via `ClientRequestToken` / CorrelationId

## Next Steps (in this module)

- Feature flag integration (simple boolean for now) — **Done**
- Basic error compensation / outbox strategies — **Done**
- Example of how to integrate this into an ASP.NET Core controller or service layer — **Done**

See `src/Avw.DualWrite.Samples/` for a minimal ASP.NET Core example.

See `src/Avw.DualWrite/Outbox/` for a sketch of a production-style compensation mechanism using the **Transactional Outbox + Background Processor** pattern.

## References

- `docs/12-single-table-design-v1.md` — Locked DynamoDB design
- `docs/14-dotnet-examples.md` — Low-level DynamoDB write patterns (especially S8)
- Main project roadmap (Phase 3: Dual-Write Layer)
