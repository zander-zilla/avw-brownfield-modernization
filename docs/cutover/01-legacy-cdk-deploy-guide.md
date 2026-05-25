# Legacy Environment — CDK Deploy Guide (Section 2)

**Companion to**: [02-legacy-cdk-design.md](./02-legacy-cdk-design.md)

## Current Status (as of implementation start)

The CDK stack creates a complete, working networking + compute skeleton:
- VPC + ALB + Windows 2022 EC2 (default m6i.xlarge) with SQL Server 2022 Standard (License-Included AMI)
- Security groups (web only from ALB, SQL local-only)
- SSM Parameter for the EF Core connection string
- Useful outputs (LegacyAppUrl, SSM connect command, etc.)

**The full automated bootstrap (configure pre-installed SQL Standard + LT data + .NET 2.1 hosting + IIS site + app publish + conn string override) is the next immediate work item** (create-deployment-scripts phase).

Until that lands, after `cdk deploy` you will have a Windows box you can SSM into and run the phases manually (or watch the skeleton log).

## One-time Setup

```bash
cd infra/cdk/legacy

# Node 18+ required
node --version

npm install

# Optional: global CDK if you prefer
# npm install -g aws-cdk
```

## Deploy the Legacy Environment

```bash
# 1. Review / tighten parameters (highly recommended)
#    Default AdminCidr is 0.0.0.0/0 (open RDP). Change it.

npx cdk deploy \
  --parameters AdminCidr=$(curl -s https://checkip.amazonaws.com)/32 \
  --parameters InstanceType=m6i.xlarge

# Optional: Enable SQL mixed authentication (sa login)
# npx cdk deploy \
#   --parameters AdminCidr=... \
#   --parameters EnableMixedMode=true \
#   --parameters SqlSaPassword='YourStrongP@ssw0rdHere!'

# Example with explicit values:
npx cdk deploy \
  --parameters AdminCidr=203.0.113.0/24 \
  --parameters InstanceType=m6i.xlarge \
  --require-approval never
```

## After Deploy — What to Do

1. Look at the **Outputs** in the CloudFormation console or the terminal.
2. Copy the `SsmConnectCommand`:
   ```bash
   aws ssm start-session --target i-0123456789abcdef0
   ```
3. Inside the session (PowerShell):
   ```powershell
   Get-Content C:\bootstrap\*.txt
   Get-Content C:\bootstrap\bootstrap.log
   ```
4. When the full bootstrap script is complete, open the `LegacyAppUrl` in your browser.
   - You should see the classic Adventure Works Web UI (Home, Product Categories, Products, Customers).

## Manual Completion (while bootstrap script is being finished)

If the automated phases 3-8 are not yet in the user data:

- From SSM session, follow the numbered steps in the design doc (or the TODOs in `scripts/bootstrap-legacy.ps1`).
- Key manual steps you can run today:
  1. Install SQL Express (download current Express + silent flags).
  2. Run the minimal seed: `sqlcmd -S .\SQLEXPRESS -E -i C:\sql\create-minimal-lt.sql` (the CDK can write the file for you in v1).
  3. Install the .NET 2.1.30 Hosting Bundle (exact Microsoft archive URL).
  4. `Install-WindowsFeature Web-Server -IncludeManagementTools`
  5. Clone the sample, publish it, create the IIS site pointing at the publish folder.
  6. Overwrite the published `appsettings.json` with the value from SSM Parameter `/avw/legacy/sampledbContext`.

## Destroy When Done (cheap demos)

```bash
npx cdk destroy --force
```

The entire environment (ALB, EC2, VPC components created by the stack) disappears. Perfect for practicing the cutover flow multiple times.

## Next Milestones (tracked in todo)

- [ ] Full idempotent `bootstrap-legacy.ps1` (all 9 phases, flag-file guarded)
- [ ] Real embedding of the .ps1 (or CloudFormationInit) in the CDK stack
- [ ] End-to-end test: deploy → wait 15 min → LegacyAppUrl shows real data from SQL
- [ ] docs/cutover/03-live-cutover-runbook.md (DMS + dual-write + Strangler using this env as the "before")

## Troubleshooting

- **Instance not in SSM** — wait 2-3 min after launch (or check IAM role has `AmazonSSMManagedInstanceCore`).
- **ALB target unhealthy** — the skeleton only has a placeholder user data. The real bootstrap will create a working IIS site on port 80.
- **RDP blocked** — use SSM instead (designed for that). If you must RDP, make sure your AdminCidr parameter included your public IP at deploy time.

See the design doc for security, cost, and evolution notes (2-tier, auto-stop, etc.).
