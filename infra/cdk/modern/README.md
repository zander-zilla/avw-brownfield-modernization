# avw-modern-cdk — DynamoDB Infrastructure for AdventureWorks

This CDK stack creates the modern DynamoDB side of the AdventureWorks brownfield modernization reference:

- `AdventureWorks-Core` table (main transactional table with 5 GSIs)
- `AdventureWorks-Party` table (people/HR table with 2 GSIs)

Based on the locked v1 design in `docs/12-single-table-design-v1.md`.

## Quick Start

```bash
cd infra/cdk/modern

# 1. Install dependencies
npm install

# 2. Build the project
npm run build

# 3. Preview what will be deployed (no AWS calls)
npm run synth

# 4. Deploy the DynamoDB tables (Core + Party + GSIs)
npx cdk deploy
```

After deployment, you will get CloudFormation outputs with the table names and ARNs.

## Current GSIs (v1)

**Core Table (5 GSIs):**
- GSI1-CustomerOrders
- GSI2-SalesPersonActivity
- GSI3-TerritoryOrders
- GSI4-ProductInventory
- GSI5-ProductWorkOrders

**Party Table (2 GSIs):**
- GSI1-EmployeeReports (hierarchy)
- GSI2-DepartmentEmployees

## Next Steps (Phase 2+)

- Data loading strategy (`docs/15-data-loading-strategy.md`)
- .NET data access examples (`docs/14-dotnet-examples.md`)
- DMS replication setup
- Dual-write layer in the application

## Notes

- Uses On-Demand (PAY_PER_REQUEST) billing for simplicity in a reference project.
- Point-in-Time Recovery is enabled.
- Removal policy is configurable via props (defaults to `DESTROY` for easy experimentation).
- Stack is tagged with `Project=avw-brownfield-modernization`.

## IAM Roles Created

The stack also provisions two IAM roles to support later phases:

- **DataLoaderRole** — For the C# data loader (Phase 2)
- **DmsReplicationRole** — For AWS DMS CDC replication (Phase 5)

## Expected Outputs After Deploy

The stack will output:
- Table names and ARNs for both `AdventureWorks-Core` and `AdventureWorks-Party`
- Main GSI names
- `DataLoaderRoleArn`
- `DmsReplicationRoleArn`

View all outputs:
```bash
aws cloudformation describe-stacks --stack-name AvwModernDynamoDb --query "Stacks[0].Outputs"
```

## Usage in Other Stacks

The `coreTable` and `partyTable` are exposed as public properties on the stack, so other CDK stacks can import and reference them.

## Viewing the Full Template

```bash
npm run synth
# Then open cdk.out/AvwModernDynamoDb.template.json
```
