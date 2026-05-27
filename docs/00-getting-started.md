# Getting Started with the avw Project

This guide will help you get the full AdventureWorks brownfield modernization project running on a new machine that has access to your AWS accounts.

**Project Goal**: Provide a complete, realistic reference for modernizing an existing .NET + SQL Server application to DynamoDB using a live cutover approach (Strangler Fig + Dual-Write + DMS CDC).

---

## 1. Prerequisites

You need the following installed on your machine:

| Tool                  | Minimum Version | Purpose                              | Installation Notes |
|-----------------------|-----------------|--------------------------------------|--------------------|
| **Git**               | Any recent      | Clone the repository                 | - |
| **Node.js + npm**     | 18.x or higher  | All CDK projects                     | Use nvm or official installer |
| **.NET 8 SDK**        | 8.0+            | Data loader tool + src/ libraries    | https://dotnet.microsoft.com/download |
| **AWS CLI**           | v2              | Authentication and scripting         | https://aws.amazon.com/cli/ |
| **AWS CDK CLI**       | Latest          | Deploying infrastructure             | `npm install -g aws-cdk` (optional but recommended) |

**Recommended**:
- A code editor with good Markdown support (VS Code works great)
- Basic familiarity with CDK TypeScript and .NET

---

## 2. Clone the Repository

```bash
git clone https://github.com/zander-zilla/avw-brownfield-modernization.git
cd avw-brownfield-modernization
```

All source code, documentation, data, and infrastructure definitions are included.

---

## 3. Configure AWS Credentials

Make sure your AWS credentials are configured and have sufficient permissions.

```bash
aws sts get-caller-identity
```

**Recommended permission level**: AdministratorAccess on a non-production account (or at minimum the permissions needed to create EC2, VPC, DynamoDB, DMS, IAM, CloudFormation, SSM, etc.).

> **Warning**: This project creates real AWS resources that can incur costs (especially the Windows EC2 instance and DMS replication instance).

---

## 4. Bootstrap AWS CDK (Critical Step)

Before you can deploy the modern infrastructure or DMS stack, you must bootstrap CDK in your target account and region.

```bash
# Example for us-east-1 (change region as needed)
npx cdk bootstrap aws://YOUR_ACCOUNT_ID/us-east-1
```

You only need to do this once per account/region combination.

---

## 5. Recommended Deployment Paths

There are two common ways to use this project:

### Path A: Modern DynamoDB Only (Fastest for Design & Tooling Work)

If you mainly want to work with the DynamoDB model, data loader, and benchmarks:

```bash
# 1. Deploy the modern DynamoDB tables + GSIs + Streams Lambda
cd infra/cdk/modern
npm install
npm run build
npx cdk deploy

# 2. (Optional) Deploy DMS infrastructure
cd ../dms
npm install
npm run build
npx cdk deploy
```

You can now use the data loader tool against your new tables.

### Path B: Full Legacy + Modern Environment (For Cutover Testing)

This gives you the complete brownfield story:

1. **Deploy the Legacy Environment** (Windows + SQL Server + old app)

   ```bash
   cd infra/cdk/legacy
   npm install
   npm run build

   # IMPORTANT: Restrict AdminCidr to your IP!
   npx cdk deploy \
     --parameters AdminCidr=$(curl -s https://checkip.amazonaws.com)/32 \
     --parameters InstanceType=m6i.xlarge
   ```

   After deployment:
   - Use the `SsmConnectCommand` output to connect via SSM.
   - Check `C:\bootstrap\bootstrap.log` for progress.
   - Once complete, open the `LegacyAppUrl` in your browser.

2. **Deploy the Modern DynamoDB Side**

   ```bash
   cd ../modern
   npm install
   npm run build
   npx cdk deploy
   ```

3. **(Optional) Deploy DMS for CDC**

   ```bash
   cd ../dms
   npm install
   npm run build
   npx cdk deploy
   ```

   > **Note**: You will need to update the DMS source endpoint with the actual SQL Server credentials after deployment (or use Secrets Manager).

---

## 6. Working with Data

### Using the Data Loader Tool

The most powerful way to work with data is through the data loader:

```bash
cd tools/avw-data-loader

# One-command realistic BOM baseline (highly recommended)
dotnet run -- --prepare-bom-baseline \
  --source ./bom-test-data \
  --bom-assemblies 500 \
  --bom-depth 6
```

Other useful commands:

```bash
# Load only BOM data (great for performance testing)
dotnet run -- --load-bom-only --validate --backfill-bom-indexes

# Run performance & cost baseline
dotnet run -- --run-bom-baseline
```

See [tools/avw-data-loader/README.md](../tools/avw-data-loader/README.md) for the full list of options.

---

## 7. Key Documentation

Start here after setup:

| Document | Purpose |
|----------|---------|
| `docs/20-relational-to-dynamodb-mapping-guide.md` | **Best starting point** for understanding the design decisions |
| `docs/12-single-table-design-v1.md` | The locked v1 table + GSI design |
| `docs/cutover/` | Cutover strategy, legacy deploy guide, DMS runbooks |
| `docs/15-data-loading-strategy.md` | How data loading and denormalization should work |
| `docs/16-bom-improvement-roadmap.md` | Detailed history of the BOM modeling work |

---

## 8. Cost Considerations

This project can generate real AWS costs. Be aware of:

- Windows EC2 instance (m6i.xlarge with SQL Server license)
- DMS replication instance (`dms.r5.xlarge` by default)
- DynamoDB on-demand + storage (especially GSI7 if loading lots of historical BOM versions)
- Data transfer

**Strongly recommended**:
- Use the smallest reasonable instance sizes for experiments.
- Destroy environments when not actively using them (`cdk destroy`).
- Monitor costs in the AWS Billing console.

---

## 9. Destroying Resources

When you're done experimenting:

```bash
# Modern side
cd infra/cdk/modern && npx cdk destroy --force

# DMS
cd ../dms && npx cdk destroy --force

# Legacy (this will delete the Windows EC2 and all data on it)
cd ../legacy && npx cdk destroy --force
```

---

## 10. Common Issues & Troubleshooting

- **CDK deploy fails with "Bootstrap required"** → Run `cdk bootstrap` in the correct account/region.
- **Legacy instance not reachable via SSM** → Wait 2–3 minutes after launch. Check that the instance has the `AmazonSSMManagedInstanceCore` managed policy.
- **DMS task fails** → Usually due to incorrect source endpoint credentials or network security groups.
- **Data loader permission errors** → Make sure your AWS credentials have write access to the DynamoDB tables (or assume the `DataLoaderRole` created by the modern stack).

---

## 11. Next Steps After Setup

Once you have environments running, good next activities include:

1. Explore the [Relational to DynamoDB Mapping Guide](20-relational-to-dynamodb-mapping-guide.md).
2. Load realistic data using `--prepare-bom-baseline`.
3. Run the performance baseline and review the cost estimates.
4. Read the cutover documentation in `docs/cutover/`.
5. Experiment with the Dual-Write and Strangler Fig libraries in `src/`.

---

**This project is designed as a reference**, not a one-click SaaS product. The goal is to give you a realistic, well-documented path that you can study, adapt, and learn from.

If something is unclear or broken in this guide, please open an issue or pull request. Feedback from people actually trying to use this on their own machines is extremely valuable.

---

*Last updated: After the major documentation improvements in 2026.*