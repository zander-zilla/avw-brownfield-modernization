# avw-dms-cdk — DMS Infrastructure for AdventureWorks

This CDK stack provisions the AWS DMS replication infrastructure needed to keep DynamoDB in sync with the legacy SQL Server using Full Load + CDC.

## What It Creates

- DMS Replication Subnet Group
- DMS Replication Instance (`dms.r5.xlarge` by default)
- Source Endpoint (SQL Server on the legacy EC2)
- Target Endpoint (DynamoDB)
- Basic Replication Task (Full Load + CDC)
- Required IAM role for DMS

## Usage

```bash
cd infra/cdk/dms
npm install
npm run build

# Preview
npm run synth

# Deploy
npx cdk deploy
```

## Important Notes

- Update the source endpoint server name and credentials (strongly recommended to use Secrets Manager in production).
- The replication task is created with placeholder table mappings. Replace the `tableMappings` and `replicationTaskSettings` with the actual JSON from:
  - `docs/cutover/dms-samples/table-mappings-core.json`
  - `docs/cutover/dms-samples/table-mappings-party.json`
  - `docs/cutover/dms-samples/dms-task-settings.json`

- Subnet IDs and security groups should be passed as parameters or environment-specific values for real deployments.

## Relationship to Other Stacks

- Depends on the legacy SQL Server environment (`infra/cdk/legacy`)
- Writes to the DynamoDB tables created in (`infra/cdk/modern`)

## References

- `docs/cutover/04-dms-cdc-setup.md`
- `docs/cutover/dms-samples/` (task settings and table mapping examples)

## Usage Example (from a parent stack)

```ts
import { DmsStack } from '../dms/lib/dms-stack';

new DmsStack(this, 'AvwDms', {
  replicationSubnetIds: ['subnet-aaa', 'subnet-bbb'],
  sourceSecurityGroupId: 'sg-12345',
  sourceCredentialsSecretArn: 'arn:aws:secretsmanager:...',
  targetDynamoDbTableArns: [
    'arn:aws:dynamodb:...:table/AdventureWorks-Core',
    'arn:aws:dynamodb:...:table/AdventureWorks-Party',
  ],
  multiAz: true,
});
```
