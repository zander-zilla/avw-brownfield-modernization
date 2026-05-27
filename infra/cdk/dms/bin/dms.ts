#!/usr/bin/env node
import 'source-map-support/register';
import * as cdk from 'aws-cdk-lib';
import { DmsStack } from '../lib/dms-stack';

const app = new cdk.App();

new DmsStack(app, 'AvwDms', {
  env: {
    account: process.env.CDK_DEFAULT_ACCOUNT,
    region: process.env.CDK_DEFAULT_REGION || 'us-east-1',
  },
  description: 'DMS replication infrastructure for AdventureWorks brownfield migration (SQL Server → DynamoDB)',
});
