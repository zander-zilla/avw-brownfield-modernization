# avw — Brownfield Modernization & Live Cutover Reference

**AdventureWorks on AWS: From Legacy SQL Server + .NET on EC2 to Modern .NET + DynamoDB Single-Table Design with Zero-Downtime Cutover.**

This repository is a complete, reproducible reference implementation for companies modernizing real .NET + Microsoft SQL Server workloads to AWS serverless / DynamoDB while performing a realistic **live cutover** (Strangler Fig pattern + dual-write + AWS DMS CDC).

It is built around the well-known **AdventureWorks** database and uses the exact [Azure-Samples/AdventureWorks.Web](https://github.com/Azure-Samples/AdventureWorks.Web) application as the "legacy" baseline.

## What This Repository Contains

### 1. The "Old World" (Section 2 – Fully Reproducible via CDK)
- **infra/cdk/legacy/** — AWS CDK TypeScript stack that stands up the legacy environment:
  - Windows Server 2022 EC2 with **SQL Server 2022 Standard** (official AWS License-Included AMI)
  - The exact Azure-Samples/AdventureWorks.Web (ASP.NET Core 2.1 + EF Core 2.1) application
  - AdventureWorksLT (SalesLT schema) loaded with representative data
  - Application Load Balancer in front
  - SSM Parameter Store for configuration
  - Idempotent PowerShell bootstrap

- `sql/adventure-works/` + `sql/adventure-workslt/` — Official + curated install scripts + CSVs.

See:
- [docs/cutover/01-legacy-cdk-deploy-guide.md](docs/cutover/01-legacy-cdk-deploy-guide.md)
- [docs/cutover/02-legacy-cdk-design.md](docs/cutover/02-legacy-cdk-design.md)

### 2. The "New World" Target (Locked v1 Design)
Comprehensive single-table (hybrid 2-table) DynamoDB design derived from the full AdventureWorks OLTP schema using the methodology from **The DynamoDB Book** (Alex DeBrie).

- **docs/12-single-table-design-v1.md** — The consolidated design + **Locked Decisions v1** (ALL projection, strong consistency via TransactWriteItems for summaries, post-filter for temporal queries, max 7 GSIs total).
- Full access pattern catalog, entity chart, sample items, write patterns, hierarchy modeling (Path + PathPrefix for employee + temporal BOM).
- .NET low-level SDK examples against the exact key design.
- Data loading strategy (phased, denormalization, Path building, GSI population).

Supporting documents: `docs/01-*.md` through `docs/15-*.md`.

### 3. Live Cutover Mechanics (The Heart of the Project)
- Strangler Fig pattern with feature flags / router
- Dual-write layer during parallel run (idempotent writes to both SQL and DynamoDB)
- AWS DMS Full Load + CDC from SQL Server → DynamoDB (exact key shapes)
- Validation, shadow reads, rollback strategy
- Detailed runbook (in progress)

This is explicitly designed as a **brownfield** reference — not a greenfield demo.

## Current Status (May 2026)

- ✅ Legacy environment design + CDK (SQL Server Standard + full bootstrap)
- ✅ Complete DynamoDB single-table v1 design + supporting artifacts (locked decisions)
- ✅ Data loader (Party + Core tables with all GSIs + time-aware BOM + validation)
- ✅ Cutover architecture and high-level runbook direction
- ✅ **Dual-Write Layer** (Phase 3 — complete reference implementation)
- 🚧 **Strangler Fig / Routing Layer** (Phase 4 — core abstractions + strategies + shadow execution + ASP.NET Core sample)
- 🚧 **Data Synchronization (DMS + CDC)** (Phase 5 — documentation + samples + CDK infrastructure + cutover runbook)
- 🚧 Detailed cutover runbook
- 🚧 Modern .NET 8 reference implementation against the DynamoDB design

## Getting Started

**New to the project?** Start here:

→ **[docs/00-getting-started.md](docs/00-getting-started.md)** — Complete setup guide for a new machine with AWS access.

This guide walks you through prerequisites, CDK bootstrapping, deploying the legacy environment, the modern DynamoDB side, loading data, and common workflows.

### Quick Legacy Deploy (for experienced users)

```bash
cd infra/cdk/legacy
npm install
npm run build
npx cdk deploy --parameters AdminCidr=$(curl -s https://checkip.amazonaws.com)/32
```

See the cutover docs for expected bootstrap time and how to connect via SSM Session Manager.

## Project Structure

```
├── docs/
│   ├── 00-getting-started.md      # ← Start here on a new machine
│   ├── 01-20-*.md                 # Full DynamoDB design process, mapping guide, etc.
│   └── cutover/                   # Legacy deploy + live cutover documentation
├── infra/cdk/
│   ├── legacy/                    # Windows + SQL Server 2022 environment
│   ├── modern/                    # DynamoDB Core + Party tables + GSIs
│   └── dms/                       # DMS CDC infrastructure
├── tools/avw-data-loader/         # Powerful data loading + synthetic data + benchmarks
├── src/                           # DualWrite + StranglerFig .NET libraries
├── sql/
│   ├── adventure-works/           # Full OLTP + DW install scripts + CSVs
│   └── adventure-workslt/         # Minimal SalesLT seed
└── scripts/                       # Shared automation (growing)
```

## Why This Exists

Most modernization talks and samples are either:
- Pure greenfield DynamoDB designs, or
- "Lift and shift" without a realistic cutover story.

This project deliberately combines:
- A real, existing .NET application (the Azure sample)
- Reproducible legacy infrastructure (CDK)
- A production-grade DynamoDB data model (single-table / hybrid, access-pattern driven)
- The hard parts of live migration (dual-write, CDC, strangler, validation, rollback)

It is intended as a reference for architects and engineering teams who have existing .NET + SQL Server systems and need a believable path to DynamoDB on AWS.

## Attribution & Licenses

- The legacy application is based on [Azure-Samples/AdventureWorks.Web](https://github.com/Azure-Samples/AdventureWorks.Web) (MIT).
- DynamoDB modeling methodology and many patterns come from **The DynamoDB Book** by Alex DeBrie (used under purchased license for reference).
- AdventureWorks data and install scripts are from Microsoft (Microsoft SQL Server Samples).
- All original design, CDK code, cutover runbooks, and .NET DynamoDB examples in this repository are provided under the MIT License (see LICENSE).

**Note on `dynamodb/Code examples/`**: These folders originally contained their own `.git` directories. They were removed to prevent confusing submodule warnings when cloning this repo. The examples remain fully intact for reference.

## Contributing / Roadmap

This is an active reference project. High-priority next items:
- Complete the automated legacy bootstrap so `cdk deploy` produces a working monolith end-to-end.
- Publish the detailed live cutover runbook with exact DMS task settings, dual-write code patterns, and validation scripts.
- Modern reference implementation (.NET 8 minimal API or minimal MVC against the locked DynamoDB design).

Pull requests and issues that improve reproducibility or the cutover story are very welcome.

## Author / Contact

Built as a collaborative reference implementation. Feedback, corrections, and real-world war stories from people who have done similar migrations are especially valuable.

---

**Goal**: Make brownfield modernization to DynamoDB feel achievable and low-risk by giving teams a complete, runnable, documented path using familiar data and a real application.
