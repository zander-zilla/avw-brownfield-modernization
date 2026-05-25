# avw-legacy-cdk — Legacy Environment for Brownfield Cutover

AWS CDK TypeScript stack that stands up the "old world" baseline:

- Azure-Samples/AdventureWorks.Web (the exact 2018 ASP.NET Core 2.1 MVC + EF Core 2.1 app)
- SQL Server Express on Windows Server 2022 EC2 (AdventureWorksLT / SalesLT schema)
- Fronted by an Application Load Balancer
- Fully automated (or as automated as a realistic Windows + SQL bootstrap can be)

This is the reproducible **Section 2** environment for the live cutover demonstration (Strangler Fig + dual-write + DMS CDC → the locked DynamoDB 2-table v1 design in `docs/12-single-table-design-v1.md`).

## Prerequisites

- Node.js 18+
- AWS CLI v2 + credentials with permissions to create VPC, EC2, ALB, IAM, SSM Parameter, etc. (PowerUser or the specific policy)
- (Optional but recommended) AWS CDK Toolkit: `npm install -g aws-cdk`

## Quick Start (after full bootstrap scripts are complete)

```bash
cd infra/cdk/legacy

npm install
npm run build

# Synth (no AWS calls)
npm run synth

# Deploy (creates real resources — will incur small cost while running)
npx cdk deploy --parameters AdminCidr=203.0.113.42/32   # tighten to your IP!
```

## Important Outputs

- **LegacyAppUrl** — the ALB address. Open it in a browser after bootstrap completes (~15-20 min first time).
- **SsmConnectCommand** — `aws ssm start-session --target i-0abc...` (preferred way to watch logs / troubleshoot without RDP).
- **ConnStringParam** — `/avw/legacy/sampledbContext` (the EF Core connection string, updated by the bootstrap script).

## What the Bootstrap Does (see docs/cutover/02-legacy-cdk-design.md for full details)

1. SQL Server Express 2022 silent install + TCP 1433
2. Load AdventureWorksLT (minimal curated T-SQL or official LT install script via GitHub raw)
3. .NET Core 2.1.30 Hosting Bundle (for the exact Azure sample)
4. IIS configuration + ASP.NET Core module
5. `git clone` the Azure-Samples repo + `dotnet publish`
6. Override `appsettings.json` connection string from SSM Parameter
7. Start the site so `/ProductCategories`, `/Products`, `/Customers` etc. work against real SQL data

## Current Status (Implementation in Progress)

The stack currently creates:
- VPC + 2 public subnets + IGW
- ALB + target group pointing at the Windows instance
- Windows 2022 EC2 (t3.medium) with skeleton user data
- Security groups (web from ALB only, SQL local only)
- SSM Parameter + IAM role with SSM managed policy
- All the useful CloudFormation Outputs

**Next (create-deployment-scripts + remaining implement work)**: replace the skeleton user data with the real multi-phase PowerShell (`scripts/bootstrap-legacy.ps1`), add the minimal SalesLT seed data, make everything idempotent, and verify end-to-end.

See the design doc for the complete 9-phase bootstrap plan and rationale for single-box co-location (simplicity for cutover demos).

## Tearing Down

```bash
npx cdk destroy
```

Everything (ALB, instance, VPC if it was created by this stack) is removed. Perfect for repeated cutover practice runs.

## Relation to the Rest of the Project

- Modern target: the 2-table DynamoDB design (docs/12 + 13-15)
- Live cutover runbook: will live in `docs/cutover/03-live-cutover-runbook.md`
- Dual-write / strangler layer: future work that will write to both this SQL and the new DynamoDB using the patterns from `docs/14-dotnet-examples.md`

## License / Attribution

The application being deployed is the Azure-Samples/AdventureWorks.Web (MIT). This CDK + bootstrap exists solely as a reproducible modernization reference.
