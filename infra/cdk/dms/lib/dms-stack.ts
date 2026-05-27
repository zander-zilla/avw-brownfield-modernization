import * as cdk from 'aws-cdk-lib';
import * as dms from 'aws-cdk-lib/aws-dms';
import * as iam from 'aws-cdk-lib/aws-iam';
import * as secretsmanager from 'aws-cdk-lib/aws-secretsmanager';
import { Construct } from 'constructs';

export interface DmsStackProps extends cdk.StackProps {
  /**
   * The identifier of the source SQL Server instance (from the legacy stack).
   * Used to help name resources.
   */
  sqlServerIdentifier?: string;

  /**
   * List of subnet IDs for the DMS replication subnet group.
   * These should be private subnets that have connectivity to the SQL Server.
   */
  replicationSubnetIds: string[];

  /**
   * Security group ID that allows DMS to connect to the source SQL Server.
   */
  sourceSecurityGroupId: string;

  /**
   * ARN of the SQL Server credentials secret in Secrets Manager.
   * The secret should contain at minimum: username and password.
   */
  sourceCredentialsSecretArn: string;

  /**
   * Name of the source database (default: AdventureWorks).
   */
  sourceDatabaseName?: string;

  /**
   * List of DynamoDB table ARNs that the DMS task will need write access to.
   */
  targetDynamoDbTableArns: string[];

  /**
   * Replication instance class. Default: dms.r5.xlarge
   */
  replicationInstanceClass?: string;

  /**
   * Allocated storage in GB for the replication instance.
   */
  allocatedStorage?: number;

  /**
   * Whether to deploy the replication instance in Multi-AZ mode.
   */
  multiAz?: boolean;
}

export class DmsStack extends cdk.Stack {
  public readonly replicationInstanceArn: string;
  public readonly replicationTaskArn?: string;

  constructor(scope: Construct, id: string, props: DmsStackProps) {
    super(scope, id, props);

    const sqlServerId = props.sqlServerIdentifier ?? 'legacy-sql';
    const dbName = props.sourceDatabaseName ?? 'AdventureWorks';
    const instanceClass = props.replicationInstanceClass ?? 'dms.r5.xlarge';
    const storage = props.allocatedStorage ?? 100;
    const multiAz = props.multiAz ?? false;

    // ============================================
    // IAM Role for DMS
    // ============================================
    const dmsRole = new iam.Role(this, 'DmsVpcRole', {
      assumedBy: new iam.ServicePrincipal('dms.amazonaws.com'),
      description: 'IAM role for DMS replication tasks',
      managedPolicies: [
        iam.ManagedPolicy.fromAwsManagedPolicyName('service-role/AmazonDMSVPCManagementRole'),
      ],
    });

    // Grant DynamoDB permissions
    dmsRole.addToPolicy(new iam.PolicyStatement({
      actions: [
        'dynamodb:PutItem',
        'dynamodb:BatchWriteItem',
        'dynamodb:DescribeTable',
        'dynamodb:Scan',
        'dynamodb:Query',
        'dynamodb:UpdateItem',
        'dynamodb:DeleteItem',
      ],
      resources: props.targetDynamoDbTableArns,
    }));

    // ============================================
    // Replication Subnet Group
    // ============================================
    const subnetGroup = new dms.CfnReplicationSubnetGroup(this, 'DmsSubnetGroup', {
      replicationSubnetGroupIdentifier: `avw-dms-${this.stackName.toLowerCase()}-subnet-group`,
      replicationSubnetGroupDescription: 'Private subnets for DMS replication instance',
      subnetIds: props.replicationSubnetIds,
    });

    // ============================================
    // Replication Instance
    // ============================================
    const replicationInstance = new dms.CfnReplicationInstance(this, 'DmsReplicationInstance', {
      replicationInstanceIdentifier: `avw-dms-${this.stackName.toLowerCase()}`,
      replicationInstanceClass: instanceClass,
      replicationSubnetGroupIdentifier: subnetGroup.ref,
      allocatedStorage: storage,
      multiAz: multiAz,
      publiclyAccessible: false,
      vpcSecurityGroupIds: [props.sourceSecurityGroupId],
    });
    replicationInstance.addDependency(subnetGroup);

    this.replicationInstanceArn = replicationInstance.ref;

    // ============================================
    // Source Endpoint (SQL Server)
    // ============================================
    const sourceEndpoint = new dms.CfnEndpoint(this, 'SqlServerSourceEndpoint', {
      endpointIdentifier: `avw-sqlserver-source-${this.stackName.toLowerCase()}`,
      endpointType: 'source',
      engineName: 'sqlserver',
      serverName: `${sqlServerId}.your.internal.dns`, // Replace with actual DNS or use a parameter
      port: 1433,
      databaseName: dbName,
      username: `{{resolve:secretsmanager:${props.sourceCredentialsSecretArn}:SecretString:username}}`,
      password: `{{resolve:secretsmanager:${props.sourceCredentialsSecretArn}:SecretString:password}}`,
    });

    // ============================================
    // Target Endpoint (DynamoDB)
    // ============================================
    const targetEndpoint = new dms.CfnEndpoint(this, 'DynamoDbTargetEndpoint', {
      endpointIdentifier: `avw-dynamodb-target-${this.stackName.toLowerCase()}`,
      endpointType: 'target',
      engineName: 'dynamodb',
      dynamoDbSettings: {
        serviceAccessRoleArn: dmsRole.roleArn,
      },
    });

    // ============================================
    // Replication Task
    // ============================================
    // Note: The actual table mappings and task settings should come from
    // docs/cutover/dms-samples/ or be injected as parameters in real deployments.
    const replicationTask = new dms.CfnReplicationTask(this, 'AvwDmsReplicationTask', {
      replicationTaskIdentifier: `avw-dms-task-${this.stackName.toLowerCase()}`,
      replicationInstanceArn: replicationInstance.ref,
      sourceEndpointArn: sourceEndpoint.ref,
      targetEndpointArn: targetEndpoint.ref,
      migrationType: 'full-load-and-cdc',
      tableMappings: JSON.stringify({ rules: [] }), // TODO: Replace with actual mappings
      replicationTaskSettings: JSON.stringify({}), // TODO: Replace with actual settings from dms-samples
    });

    replicationTask.addDependency(replicationInstance);
    replicationTask.addDependency(sourceEndpoint);
    replicationTask.addDependency(targetEndpoint);

    this.replicationTaskArn = replicationTask.ref;

    // ============================================
    // Outputs
    // ============================================
    new cdk.CfnOutput(this, 'DmsReplicationInstanceArn', {
      value: replicationInstance.ref,
      description: 'DMS Replication Instance ARN',
    });

    new cdk.CfnOutput(this, 'DmsReplicationTaskArn', {
      value: replicationTask.ref,
      description: 'DMS Replication Task ARN',
    });

    new cdk.CfnOutput(this, 'DmsSourceEndpointArn', {
      value: sourceEndpoint.ref,
      description: 'Source Endpoint ARN (SQL Server)',
    });

    new cdk.CfnOutput(this, 'DmsTargetEndpointArn', {
      value: targetEndpoint.ref,
      description: 'Target Endpoint ARN (DynamoDB)',
    });

    new cdk.CfnOutput(this, 'DmsRoleArn', {
      value: dmsRole.roleArn,
      description: 'IAM Role ARN used by DMS',
    });
  }
}
