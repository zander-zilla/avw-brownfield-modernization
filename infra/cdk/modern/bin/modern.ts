#!/usr/bin/env node
import 'source-map-support/register';
import * as cdk from 'aws-cdk-lib';
import { AdventureWorksDynamoDbStack } from '../lib/dynamodb-stack';

const app = new cdk.App();

new AdventureWorksDynamoDbStack(app, 'AvwModernDynamoDb', {
  env: {
    account: process.env.CDK_DEFAULT_ACCOUNT,
    region: process.env.CDK_DEFAULT_REGION || 'us-east-1',
  },
  description: 'AdventureWorks modern DynamoDB infrastructure - Core and Party tables (v1 design)',
  // removalPolicy: cdk.RemovalPolicy.RETAIN,   // Recommended for non-dev environments
});
