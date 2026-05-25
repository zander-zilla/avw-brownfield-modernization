# Legacy Environment CDK Deployment (Section 2)

**Status**: Design complete. Implementation in progress.
**Owner**: Grok + user
**Related**:
- Approved live cutover approach (user feedback on 5-section research)
- Section 4 high-level architecture (legacy monolith vs new DynamoDB side)
- Locked DynamoDB single-table design v1: docs/12-single-table-design-v1.md (and supporting 01-15)
- Azure-Samples source: https://github.com/Azure-Samples/AdventureWorks.Web (master branch, ASP.NET Core 2.1 + EF Core 2.1 + SalesLT schema)

## 1. Purpose & Scope

Provide a fully reproducible, disposable "old world" environment for the brownfield live cutover demonstration:

- The exact Azure-Samples/AdventureWorks.Web application (4 controllers: ProductCategories, Products, Customers, Home; EF Core against SalesLT tables/views).
- Running against a real SQL Server (Express) with AdventureWorksLT data.
- Hosted on AWS EC2 Windows + IIS, fronted by ALB.
- All defined in AWS CDK TypeScript so anyone can `cdk deploy` the legacy baseline in <30 minutes (mostly waiting for Windows bootstrap).

This is **Section 2** of the end-to-end modernization reference. It pairs with:
- The modern side (future .NET 8 + the locked 2-table DynamoDB Core/Party design).
- The live cutover mechanics (Strangler Fig + dual-write + DMS CDC + feature flags).

## 2. Architecture Decisions (Locked for v1)

| Decision | Choice | Rationale |
|----------|--------|-----------|
| **Compute model** | Single t3.medium (or t3.large) Windows Server 2022 EC2 | Co-locates SQL Express + IIS. Simplest, cheapest for demos/cutover practice, mirrors the "SQL VM" pattern in the original Azure Private Link tutorial for this sample. Easy to evolve to 2-tier later. |
| **SQL Edition** | SQL Server Express 2022 (latest) | Free, sufficient for LT workload (<10 tables, low row counts). TCP 1433 enabled. Instance name: SQLEXPRESS. |
| **DB Loading** | Curated minimal T-SQL (`sql/adventure-workslt/saleslt-minimal.sql`) + representative seed data | Fast, deterministic, no large .bak/zip downloads or external deps. Sufficient for the 4 controllers + their Includes to return data. (Official LT install script available as alternative in v2.) |
| **App Runtime** | .NET Core 2.1.30 Hosting Bundle + IIS (classic WebHost model) | 100% faithful to the 2018 Azure sample (no source changes). Old hosting bundle still downloadable from Microsoft archives. |
| **Source at runtime** | `git clone https://github.com/Azure-Samples/AdventureWorks.Web.git` then `dotnet publish` on the instance | No source bloat in this repo. Instance does the Windows-targeted publish after installing the 2.1 SDK (or we can parameterize a pre-published S3 asset later). |
| **Networking** | 1 VPC, 2 public subnets, IGW, public ALB + single EC2 target | ALB provides stable public DNS + future blue/green or path routing for strangler. DB is only reachable from localhost on the box (no public exposure). |
| **Security** | Least-privilege SGs + IAM instance profile (SSM managed policy only) | Prefer SSM Session Manager over RDP. SQL port closed to everything except localhost. |
| **Configuration** | SSM Parameter Store (`/avw/legacy/sampledbContext`) + PowerShell override of published appsettings.json | Easy to inject different conn strings later (e.g. for dual-write testing or RDS migration prep). |
| **Idempotency & Resilience** | Flag files (`C:\bootstrap\*.done`), `Test-Path` guards, re-runnable user data | Re-launching the instance or re-running bootstrap is safe. |
| **IaC Language & Layout** | AWS CDK v2 TypeScript under `infra/cdk/legacy/` | Consistent with modern .NET + AWS preference. One main `LegacyEnvironmentStack` (or nested for VPC / Compute / ALB). |

## 3. High-Level Architecture (matches approved Section 4)

```
Internet
   │
   ▼
[ ALB (public, HTTP:80) ]
   │
   ▼
[ Windows EC2 (t3.medium) - "legacy-host" ]
   ├── IIS (AdventureWorks.Web 2.1 - ProductCategories / Products / Customers / Home)
   └── SQL Server Express (AdventureWorksLT - SalesLT.* tables + vGetAllCategories view)
         └── EF Core 2.1 (sampledbContext)
```

**Data path (legacy)**: Controller → DbContext LINQ (Includes for navigation properties) → SQL Server local.

**Cutover path (future)**: ALB or lightweight router (YARP / Lambda@Edge / ALB rules + feature flags) gradually shifts specific routes or tenants to the new .NET 8 side talking to DynamoDB (Core + Party tables per locked v1, with the exact GSI1/GSI2 patterns for customer history, employee hierarchy, temporal BOM, etc.).

DMS will run in background: SQL Server (CDC enabled on key tables) → Kinesis / S3 → DynamoDB (exact key shapes from docs/05, 08, 10, 13).

## 4. Bootstrap Sequence (PowerShell, executed via EC2 UserData)

The heart is `infra/cdk/legacy/scripts/bootstrap-legacy.ps1` (read into UserData at synth time).

Phases (all guarded by `.done` files):

1. **Base prep** — Create dirs (`C:\bootstrap`, `C:\publish`, `C:\sql`, `C:\src`), enable TLS 1.2, install Chocolatey or direct downloads, set execution policy.

2. **SQL Server Express** — Download official SQLEXPRADV_2022_ENU.exe (or 2019), silent install with config file or CLI flags (SQLENGINE + TOOLS, TCP 1433, mixed mode or Windows auth, sysadmin = Administrators). Reboot if required (cfn-init handles).

3. **AdventureWorksLT data** — Run the curated `saleslt-minimal.sql` (or download official LT files + instawdb.sql from GitHub raw and execute). Verify with `sqlcmd -Q "SELECT COUNT(*) FROM SalesLT.ProductCategory"`.

4. **.NET 2.1 Hosting** — Download + silent install `dotnet-hosting-2.1.30-win.exe` (Microsoft archive URL). This registers the ASP.NET Core Module v2 for IIS.

5. **IIS + ASP.NET Core support** — `Install-WindowsFeature Web-Server, Web-Asp-Net45, ...` + any extra for 2.1 module. `iisreset`.

6. **App source & publish** — `git clone --depth 1 https://github.com/Azure-Samples/AdventureWorks.Web.git C:\src\awweb`. Install 2.1 SDK if publish requires it (or use pre-built). `dotnet publish -c Release -o C:\publish\awweb`.

7. **IIS Site** — Create app pool (No Managed Code), website "aw-legacy" bound to *:80, physical path = publish folder, start it. Set anonymous auth.

8. **Connection string override** — Read SSM param (or hardcode for v1), use PowerShell to update the published `appsettings.json`:
   ```json
   "ConnectionStrings": {
     "sampledbContext": "Server=.\\SQLEXPRESS;Database=AdventureWorksLT;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=true"
   }
   ```
   (Matches the key from the sample's Startup.cs and the EF context.)

9. **Health & finalization** — Simple health check (touch a file or ensure / returns 200), write `C:\bootstrap\completed.txt`, log to CloudWatch (optional agent), update SSM param with status.

Total first-boot time: ~12-20 minutes (SQL install is the longest).

## 5. CDK Project Layout (to be implemented)

```
infra/cdk/legacy/
├── bin/
│   └── legacy.ts                 # CDK app entry (new LegacyEnvironmentStack(app, 'AvwLegacy'))
├── lib/
│   ├── legacy-environment-stack.ts
│   └── constructs/
│       ├── windows-legacy-host.ts   # EC2 + UserData + SSM + SG
│       └── alb-front.ts             # ALB + TargetGroup + Listener
├── scripts/
│   ├── bootstrap-legacy.ps1
│   └── saleslt-minimal.sql          # (or symlink/reference to ../../sql/...)
├── package.json
├── cdk.json
├── tsconfig.json
└── README.md
```

Key constructs will use:
- `ec2.Instance` (or `LaunchTemplate` + `AutoScalingGroup` for future multi-AZ)
- `elbv2.ApplicationLoadBalancer`
- `cfn_init` / `UserData` for the PowerShell (or `CloudFormationInit` for more robust Windows config)
- `ssm.StringParameter`
- IAM role with `AmazonSSMManagedInstanceCore`

## 6. Usage (after implementation)

```bash
cd infra/cdk/legacy
npm install
npm run build
npx cdk synth
npx cdk deploy --parameters AdminCidr=203.0.113.0/24
```

Outputs (printed + in AWS Console):
- `LegacyAppUrl` → https://<alb-dns> or http (open in browser → see Product Categories etc.)
- `InstanceId` + SSM connect command
- `BootstrapLog` location

To tear down: `cdk destroy` (the instance and ALB disappear; data is ephemeral — perfect for cutover practice runs).

## 7. Relation to Live Cutover & Future Work

- This stack = the "before" picture.
- Next artifacts (per overall plan):
  - Detailed runbook (03-live-cutover-runbook.md) referencing this + DMS task settings for the exact tables + the 2-table DynamoDB target.
  - Dual-write .NET layer (thin middleware or updated controllers that write to both SQL and DynamoDB using the low-level SDK patterns from docs/14-dotnet-examples.md).
  - Feature flag / strangler router (YARP in sidecar or ALB + Lambda).
  - Validation scripts (compare row counts / checksums between SQL and DDB item collections).

## 8. Risks & Mitigations (v1)

- Long bootstrap → Document expected times + progress markers in SSM / logs.
- Old .NET 2.1 bits rot → Pin exact download URLs; fallback to "use a modernized net8.0 fork of the sample" (easy TFM swap + small Startup.cs tweaks).
- Data freshness → The minimal seed script will be versioned in this repo; easy to extend with more rows.
- Cost in demos → Add a "demo mode" that stops the instance after 4 hours via EventBridge + Lambda (future).

## 9. Open Items for Implementation Phase

- [ ] Curate or generate `sql/adventure-workslt/saleslt-minimal.sql` (CREATE + 50-100 INSERTs covering categories, products, customers, addresses, a few orders so grids are populated).
- [ ] Write the full idempotent `bootstrap-legacy.ps1`.
- [ ] Implement the CDK stacks + constructs (start with VPC + EC2 skeleton that synths cleanly).
- [ ] Add root-level convenience scripts or Makefile targets (`make legacy-up`, `make legacy-down`).
- [ ] Document exact SSM connect / how to watch bootstrap progress.
- [ ] Test mentally for re-entrancy and Windows path escaping in user data.

This design is intentionally pragmatic for a high-fidelity, low-friction legacy baseline that makes the subsequent live cutover (Strangler + DMS + dual-write) feel real and repeatable.

---
*Generated as part of the brownfield modernization reference using Azure-Samples/AdventureWorks.Web + locked DynamoDB v1 design.*
