# avw-legacy-cdk — Legacy Environment for Brownfield Cutover

AWS CDK TypeScript stack that stands up the "old world" baseline:

- Azure-Samples/AdventureWorks.Web (the exact 2018 ASP.NET Core 2.1 MVC + EF Core 2.1 app)
- SQL Server 2022 Standard on Windows Server 2022 EC2 (official AWS License-Included AMI, AdventureWorksLT / SalesLT schema)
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

## Optional: SQL Mixed Authentication Mode

By default the bootstrap uses Windows authentication (`Trusted_Connection=True`).

If your legacy application requires SQL Authentication (username/password), you can enable mixed mode:

```bash
npx cdk deploy \
  --parameters AdminCidr=203.0.113.42/32 \
  --parameters EnableMixedMode=true \
  --parameters SqlSaPassword='YourVeryStrongP@ssw0rdHere123!'
```

The parameters `EnableMixedMode` and `SqlSaPassword` are now real CloudFormation parameters.

This will create two SSM parameters:
- `/avw/legacy/sql-enable-mixed-mode` = `true`
- `/avw/legacy/sql-sa-password`

The bootstrap script will detect these on first boot and configure mixed mode + the `sa` password.

**Security note**: For anything beyond demos, store the password in AWS Secrets Manager instead of SSM Parameter Store.

## What the Bootstrap Does (see docs/cutover/02-legacy-cdk-design.md for full details)

The bootstrap script (`scripts/bootstrap-legacy.ps1`) now performs a full end-to-end setup for the SQL Server Standard AMI:

1. Configure pre-installed SQL Server 2022 Standard (enable TCP, firewall, etc.)
2. Load minimal AdventureWorksLT data
3. Install AWS CLI v2
4. Install .NET 2.1.30 Hosting Bundle + SDK
5. Install and configure IIS + ASP.NET Core Module
6. Clone the Azure sample and `dotnet publish`
7. Pull connection string from SSM and configure the IIS site
8. (Optional) Enable SQL mixed authentication + set `sa` password

See the design doc for the complete 9-phase plan.

## Current Status

The CDK stack now provides a mostly complete legacy environment:

- VPC + 2 public subnets + IGW
- ALB + target group pointing at the Windows instance
- Windows 2022 EC2 (default `m6i.xlarge`) running SQL Server 2022 **Standard** (via official AWS License-Included AMI)
- Full automated bootstrap script (`scripts/bootstrap-legacy.ps1`) with 9 phases, including:
  - SQL Server configuration
  - .NET 2.1 Hosting Bundle + SDK
  - IIS site creation
  - Connection string injection from SSM
  - Optional SQL mixed authentication mode
- Security groups (web from ALB only, SQL local only)
- SSM Parameters for configuration (including mixed mode support)
- All the useful CloudFormation Outputs

The bootstrap script is now quite complete. See `docs/cutover/02-legacy-cdk-design.md` for the full phase breakdown.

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
