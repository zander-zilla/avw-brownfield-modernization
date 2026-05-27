#!/usr/bin/env node
import 'source-map-support/register';
import * as cdk from 'aws-cdk-lib';
import { LegacyEnvironmentStack } from '../lib/legacy-environment-stack';

const app = new cdk.App();

new LegacyEnvironmentStack(app, 'AvwLegacy', {
  env: {
    account: process.env.CDK_DEFAULT_ACCOUNT,
    region: process.env.CDK_DEFAULT_REGION || 'us-east-1',
  },
  description: 'Legacy environment for AdventureWorks.Web (Azure-Samples) + SQL Server 2022 Standard (License-Included AMI) — brownfield cutover reference (Section 2)',
  // Optional mixed mode (pass via --parameters instead of props for normal CDK deploys):
  // --parameters EnableMixedMode=true
  // --parameters SqlSaPassword=YourStrongP@ssw0rdHere!
});
