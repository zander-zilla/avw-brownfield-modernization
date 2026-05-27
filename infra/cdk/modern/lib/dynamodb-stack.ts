import * as cdk from 'aws-cdk-lib';
import * as dynamodb from 'aws-cdk-lib/aws-dynamodb';
import * as iam from 'aws-cdk-lib/aws-iam';
import * as lambda from 'aws-cdk-lib/aws-lambda';
import * as lambdaNodejs from 'aws-cdk-lib/aws-lambda-nodejs';
import * as lambdaEventSources from 'aws-cdk-lib/aws-lambda-event-sources';
import * as path from 'path';
import { Construct } from 'constructs';

export interface AdventureWorksDynamoDbStackProps extends cdk.StackProps {
  /**
   * Removal policy for the DynamoDB tables.
   * Use RETAIN in production environments.
   * @default cdk.RemovalPolicy.DESTROY
   */
  removalPolicy?: cdk.RemovalPolicy;
}

export class AdventureWorksDynamoDbStack extends cdk.Stack {
  public readonly coreTable: dynamodb.Table;
  public readonly partyTable: dynamodb.Table;

  constructor(scope: Construct, id: string, props?: AdventureWorksDynamoDbStackProps) {
    super(scope, id, props);

    const removalPolicy = props?.removalPolicy ?? cdk.RemovalPolicy.DESTROY;

    // Apply common tags
    cdk.Tags.of(this).add('Project', 'avw-brownfield-modernization');
    cdk.Tags.of(this).add('Component', 'modern-dynamodb');

    // ============================================
    // AdventureWorks-Core Table
    // ============================================
    const coreTable = new dynamodb.Table(this, 'AdventureWorksCore', {
      tableName: 'AdventureWorks-Core',
      partitionKey: { name: 'PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'SK', type: dynamodb.AttributeType.STRING },
      billingMode: dynamodb.BillingMode.PAY_PER_REQUEST,
      removalPolicy: removalPolicy,
      pointInTimeRecoverySpecification: {
        pointInTimeRecoveryEnabled: true,
      },
      encryption: dynamodb.TableEncryption.AWS_MANAGED,
      stream: dynamodb.StreamViewType.NEW_AND_OLD_IMAGES,   // Required for BOM GSI6 maintainer
    });

    cdk.Tags.of(coreTable).add('TableType', 'Core');

    // GSI1 - CustomerOrders (High priority)
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI1-CustomerOrders',
      partitionKey: { name: 'GSI1PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI1SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // GSI2 - SalesPersonActivity (High priority)
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI2-SalesPersonActivity',
      partitionKey: { name: 'GSI2PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI2SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // GSI3 - TerritoryOrders (Medium priority)
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI3-TerritoryOrders',
      partitionKey: { name: 'GSI3PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI3SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // GSI4 - ProductInventory (High priority)
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI4-ProductInventory',
      partitionKey: { name: 'GSI4PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI4SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // GSI5 - ProductWorkOrders (Medium priority)
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI5-ProductWorkOrders',
      partitionKey: { name: 'GSI5PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI5SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // GSI6 - ActiveBOM (High priority for current-state P1 explosions)
    // Only rows with EndDate IS NULL are written to this index by the loader.
    // See docs/10 and docs/16 for the pragmatic temporal BOM strategy.
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI6-ActiveBOM',
      partitionKey: { name: 'GSI6PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI6SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.KEYS_ONLY,   // Can be upgraded to INCLUDE later
    });

    // GSI7 - BomWhereUsed (High priority for P2 - Reverse Where-Used)
    // See docs/17-gsi7-reverse-where-used.md for full design rationale
    coreTable.addGlobalSecondaryIndex({
      indexName: 'GSI7-BomWhereUsed',
      partitionKey: { name: 'GSI7PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI7SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.INCLUDE,
      nonKeyAttributes: [
        'ProductAssemblyID',
        'ComponentID',
        'StartDate',
        'EndDate',
        'PerAssemblyQty',
        'BOMLevel',
        'UnitMeasureCode',
      ],
    });

    // ============================================
    // BOM GSI6 Maintainer Lambda (Streams-based)
    // ============================================
    // Keeps GSI6-ActiveBOM in sync when BOM relationships are activated or ended.
    // See docs/18-bom-write-patterns.md and roadmap item 1.3.

    const bomGsi6Maintainer = new lambdaNodejs.NodejsFunction(this, 'BomGsi6Maintainer', {
      functionName: 'avw-bom-gsi6-maintainer',
      runtime: lambda.Runtime.NODEJS_20_X,
      entry: path.join(__dirname, '../lambda/bom-gsi6-maintainer/index.ts'),
      handler: 'handler',
      environment: {
        TABLE_NAME: coreTable.tableName,
      },
      timeout: cdk.Duration.seconds(30),
      memorySize: 256,
      bundling: {
        minify: true,
        sourceMap: true,
        externalModules: [], // bundle everything (including aws-sdk v3)
      },
      description: 'Maintains GSI6-ActiveBOM using DynamoDB Streams for BillOfMaterials changes',
    });

    // Grant the Lambda permission to read the stream and update the table
    coreTable.grantStreamRead(bomGsi6Maintainer);
    coreTable.grantWriteData(bomGsi6Maintainer);

    // Wire the DynamoDB Stream to the Lambda
    bomGsi6Maintainer.addEventSource(
      new lambdaEventSources.DynamoEventSource(coreTable, {
        startingPosition: lambda.StartingPosition.LATEST,
        batchSize: 100,
        bisectBatchOnError: true,
        retryAttempts: 3,
      })
    );

    // Output the function name
    new cdk.CfnOutput(this, 'BomGsi6MaintainerFunctionName', {
      value: bomGsi6Maintainer.functionName,
      description: 'Lambda function that maintains GSI6 via DynamoDB Streams',
    });

    // ============================================
    // AdventureWorks-Party Table
    // ============================================
    const partyTable = new dynamodb.Table(this, 'AdventureWorksParty', {
      tableName: 'AdventureWorks-Party',
      partitionKey: { name: 'PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'SK', type: dynamodb.AttributeType.STRING },
      billingMode: dynamodb.BillingMode.PAY_PER_REQUEST,
      removalPolicy: removalPolicy,
      pointInTimeRecoverySpecification: {
        pointInTimeRecoveryEnabled: true,
      },
      encryption: dynamodb.TableEncryption.AWS_MANAGED,
    });

    cdk.Tags.of(partyTable).add('TableType', 'Party');

    // Store references for external use (e.g. other stacks or constructs)
    this.coreTable = coreTable;
    this.partyTable = partyTable;

    // GSI1 - EmployeeReports (High priority - downward hierarchy)
    partyTable.addGlobalSecondaryIndex({
      indexName: 'GSI1-EmployeeReports',
      partitionKey: { name: 'GSI1PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI1SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // GSI2 - DepartmentEmployees (Medium priority)
    partyTable.addGlobalSecondaryIndex({
      indexName: 'GSI2-DepartmentEmployees',
      partitionKey: { name: 'GSI2PK', type: dynamodb.AttributeType.STRING },
      sortKey: { name: 'GSI2SK', type: dynamodb.AttributeType.STRING },
      projectionType: dynamodb.ProjectionType.ALL,
    });

    // ============================================
    // Outputs
    // ============================================
    new cdk.CfnOutput(this, 'CoreTableName', {
      value: coreTable.tableName,
      description: 'Name of the AdventureWorks-Core table',
    });

    new cdk.CfnOutput(this, 'CoreTableArn', {
      value: coreTable.tableArn,
      description: 'ARN of the AdventureWorks-Core table',
    });

    new cdk.CfnOutput(this, 'PartyTableName', {
      value: partyTable.tableName,
      description: 'Name of the AdventureWorks-Party table',
    });

    new cdk.CfnOutput(this, 'PartyTableArn', {
      value: partyTable.tableArn,
      description: 'ARN of the AdventureWorks-Party table',
    });

    // GSI Outputs for convenience
    new cdk.CfnOutput(this, 'CoreGSI1Name', {
      value: 'GSI1-CustomerOrders',
      description: 'Customer order history GSI on Core table',
    });

    new cdk.CfnOutput(this, 'PartyGSI1Name', {
      value: 'GSI1-EmployeeReports',
      description: 'Employee hierarchy GSI on Party table',
    });

    new cdk.CfnOutput(this, 'CoreGSI7Name', {
      value: 'GSI7-BomWhereUsed',
      description: 'Reverse BOM where-used GSI on Core table (P2 pattern)',
    });

    new cdk.CfnOutput(this, 'CoreGSI6Name', {
      value: 'GSI6-ActiveBOM',
      description: 'Active (current) BOM GSI on Core table (P1 current-state pattern)',
    });

    // ============================================
    // IAM Roles for Future Phases
    // ============================================

    // Role for data loading (used by C# loader in Phase 2)
    const dataLoaderRole = new iam.Role(this, 'DataLoaderRole', {
      assumedBy: new iam.ServicePrincipal('ecs-tasks.amazonaws.com'), // Can also be used by EC2/Lambda
      description: 'Role used by data loading processes to write to AdventureWorks DynamoDB tables',
    });

    // Grant write access to both tables
    coreTable.grantWriteData(dataLoaderRole);
    partyTable.grantWriteData(dataLoaderRole);

    // Role for AWS DMS (for CDC replication in Phase 5)
    const dmsReplicationRole = new iam.Role(this, 'DmsReplicationRole', {
      assumedBy: new iam.ServicePrincipal('dms.amazonaws.com'),
      description: 'IAM role for AWS DMS to replicate data into AdventureWorks DynamoDB tables',
    });

    coreTable.grantWriteData(dmsReplicationRole);
    partyTable.grantWriteData(dmsReplicationRole);

    // ============================================
    // Additional Outputs
    // ============================================
    new cdk.CfnOutput(this, 'DataLoaderRoleArn', {
      value: dataLoaderRole.roleArn,
      description: 'IAM Role ARN for data loading processes (Phase 2)',
    });

    new cdk.CfnOutput(this, 'DmsReplicationRoleArn', {
      value: dmsReplicationRole.roleArn,
      description: 'IAM Role ARN for AWS DMS replication (Phase 5)',
    });
  }
}
