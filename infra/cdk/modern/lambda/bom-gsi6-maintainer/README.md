# BOM GSI6 Maintainer (DynamoDB Streams Lambda)

This Lambda keeps the `GSI6-ActiveBOM` index consistent when BillOfMaterials relationships change over time.

## Purpose

- When a BOM relationship is **ended** (`EndDate` is set), the Lambda removes the `GSI6PK`/`GSI6SK` attributes so the item disappears from the sparse active index.
- When a new **active** BOM relationship is created (or an existing one has `EndDate` cleared), it ensures the GSI6 keys are present.

This complements the initial data loader and the `--backfill-bom-indexes` tool.

## How It Works

- Triggered by DynamoDB Streams on `AdventureWorks-Core` (NEW_AND_OLD_IMAGES).
- Filters for `EntityType = "BillOfMaterials"`.
- Idempotent `UpdateItem` operations (uses ConditionExpressions).

## Deployment

The function is defined in the modern CDK stack (`lib/dynamodb-stack.ts`).

To deploy:

```bash
cd infra/cdk/modern
npm install
npx cdk deploy
```

The CDK will package the `lambda/bom-gsi6-maintainer/` directory as the function code.

## Local Development / Testing

1. Install dependencies:
   ```bash
   cd lambda/bom-gsi6-maintainer
   npm install
   ```

2. You can invoke it locally with a sample event (see AWS SAM or serverless-offline for full local testing).

## Limitations (Reference Implementation)

- Uses direct `@aws-sdk/client-dynamodb` calls (no higher-level abstractions).
- For high-scale production use, consider using the DynamoDB Streams + Lambda best practices (batching, dead-letter queues, etc.).
- The CDK asset packaging is basic. In a real project you would typically use `NodejsFunction` + esbuild for smaller bundles.

## Related Documentation

- `docs/18-bom-write-patterns.md`
- `docs/16-bom-improvement-roadmap.md` (item 1.3)
- `docs/10-production-bom-modeling.md` (revised temporal BOM strategy)