import * as cdk from 'aws-cdk-lib';
import * as ec2 from 'aws-cdk-lib/aws-ec2';
import * as iam from 'aws-cdk-lib/aws-iam';
import * as elbv2 from 'aws-cdk-lib/aws-elasticloadbalancingv2';
import * as targets from 'aws-cdk-lib/aws-elasticloadbalancingv2-targets';
import * as ssm from 'aws-cdk-lib/aws-ssm';
import { Construct } from 'constructs';

export interface LegacyEnvironmentStackProps extends cdk.StackProps {
  /** CIDR allowed for RDP/SSM troubleshooting (default: open for demos — tighten in real use) */
  adminCidr?: string;
  instanceType?: string;

  // Mixed mode parameters are now exposed as CloudFormation parameters (EnableMixedMode / SqlSaPassword)
  // You can also still pass them via props if synthesizing programmatically.
}

export class LegacyEnvironmentStack extends cdk.Stack {
  constructor(scope: Construct, id: string, props?: LegacyEnvironmentStackProps) {
    super(scope, id, props);

    const adminCidr = props?.adminCidr ?? '0.0.0.0/0';
    const instanceType = props?.instanceType ?? 'm6i.xlarge';  // Recommended minimum for SQL Server Standard Edition (license-included AMI)

    // ============================================
    // VPC + Networking (public only for v1 simplicity)
    // ============================================
    const vpc = new ec2.Vpc(this, 'LegacyVpc', {
      maxAzs: 2,
      natGateways: 0, // public-only for demo; easy to add private + NAT later
      subnetConfiguration: [
        {
          cidrMask: 24,
          name: 'Public',
          subnetType: ec2.SubnetType.PUBLIC,
        },
      ],
      enableDnsHostnames: true,
      enableDnsSupport: true,
    });

    // Security Groups
    const albSg = new ec2.SecurityGroup(this, 'AlbSg', {
      vpc,
      description: 'ALB ingress (80/443 from internet)',
      allowAllOutbound: true,
    });
    albSg.addIngressRule(ec2.Peer.anyIpv4(), ec2.Port.tcp(80), 'HTTP from internet');
    albSg.addIngressRule(ec2.Peer.anyIpv4(), ec2.Port.tcp(443), 'HTTPS from internet (future)');

    const instanceSg = new ec2.SecurityGroup(this, 'InstanceSg', {
      vpc,
      description: 'Legacy host (web from ALB + SSM/RDP from admin)',
      allowAllOutbound: true,
    });
    instanceSg.addIngressRule(albSg, ec2.Port.tcp(80), 'HTTP from ALB');
    instanceSg.addIngressRule(albSg, ec2.Port.tcp(443), 'HTTPS from ALB');
    instanceSg.addIngressRule(ec2.Peer.ipv4(adminCidr), ec2.Port.tcp(3389), 'RDP from admin (tighten or remove)');
    // SQL only from self (co-located). For future 2-tier, add rule from app SG only.
    instanceSg.addIngressRule(instanceSg, ec2.Port.tcp(1433), 'SQL from self only');

    // ============================================
    // IAM Role for EC2 (SSM + CloudWatch basics)
    // ============================================
    const instanceRole = new iam.Role(this, 'LegacyInstanceRole', {
      assumedBy: new iam.ServicePrincipal('ec2.amazonaws.com'),
      managedPolicies: [
        iam.ManagedPolicy.fromAwsManagedPolicyName('AmazonSSMManagedInstanceCore'),
        iam.ManagedPolicy.fromAwsManagedPolicyName('CloudWatchAgentServerPolicy'),
      ],
      description: 'Role for legacy Windows host — SSM Session Manager + basic observability',
    });

    // ============================================
    // SSM Parameter for connection string (overridden at bootstrap)
    // ============================================
    const connStringParam = new ssm.StringParameter(this, 'SampleDbContextConnString', {
      parameterName: '/avw/legacy/sampledbContext',
      stringValue:
        'Server=.\\MSSQLSERVER;Database=AdventureWorksLT;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=true',
      description: 'Connection string used by the AdventureWorks.Web (Azure sample) EF Core context',
      tier: ssm.ParameterTier.STANDARD,
    });

    // ============================================
    // Optional: SQL Mixed Mode + sa Password parameters (exposed as CloudFormation parameters)
    // ============================================
    const enableMixedModeParam = new cdk.CfnParameter(this, 'EnableMixedMode', {
      type: 'String',
      default: 'false',
      allowedValues: ['true', 'false'],
      description: 'Set to true to enable SQL Server mixed authentication mode during bootstrap',
    });

    const sqlSaPasswordParam = new cdk.CfnParameter(this, 'SqlSaPassword', {
      type: 'String',
      default: 'ChangeMe_ThisIsInsecure123!',
      noEcho: true,
      description: 'Password for the SQL "sa" login (only used when EnableMixedMode=true)',
    });

    new ssm.StringParameter(this, 'SqlEnableMixedMode', {
      parameterName: '/avw/legacy/sql-enable-mixed-mode',
      stringValue: enableMixedModeParam.valueAsString,
      description: 'Set to "true" to instruct the bootstrap script to enable SQL mixed authentication mode',
      tier: ssm.ParameterTier.STANDARD,
    });

    // Note: Storing password in SSM Parameter is convenient for this reference project.
    // For real workloads, use AWS Secrets Manager instead.
    const saPasswordParam = new ssm.StringParameter(this, 'SqlSaPassword', {
      parameterName: '/avw/legacy/sql-sa-password',
      stringValue: sqlSaPasswordParam.valueAsString,
      description: 'Password for the SQL "sa" login (used only if sql-enable-mixed-mode is true)',
      tier: ssm.ParameterTier.ADVANCED,
    });
    // Mark as sensitive
    (saPasswordParam.node.defaultChild as cdk.CfnResource)?.addPropertyOverride('NoEcho', true);

    // ============================================
    // Windows EC2 Instance (co-located SQL + IIS + the 2.1 app)
    // ============================================
    // Use AWS License-Included AMI for SQL Server 2022 Standard Edition (recommended over manual Express install)
    const windowsImage = ec2.MachineImage.latestWindows(
      ec2.WindowsVersion.WINDOWS_SERVER_2022_ENGLISH_FULL_SQL_2022_STANDARD
    );

    const userData = ec2.UserData.forWindows();

    // Minimal bootstrap that proves the pipeline + leaves room for the full script
    // In the real implementation this will be a much larger PowerShell (read from scripts/bootstrap-legacy.ps1)
    userData.addCommands(
      'Set-ExecutionPolicy Bypass -Scope Process -Force',
      'New-Item -ItemType Directory -Path C:\\bootstrap -Force | Out-Null',
      'New-Item -ItemType Directory -Path C:\\publish -Force | Out-Null',
      '"Legacy bootstrap started at $(Get-Date) - AvwLegacy stack" | Out-File C:\\bootstrap\\started.txt -Encoding utf8',
      // Placeholder: the full script will CONFIGURE the pre-installed SQL Server Standard (from AMI),
      // enable TCP, set auth, restore AdventureWorksLT, install .NET 2.1.30 Hosting Bundle,
      // configure IIS, clone + publish the Azure sample, override conn string from SSM, etc.
      'Write-Host "Phase 1 complete (skeleton). Full bootstrap-legacy.ps1 will continue here in implementation."',
      '"Skeleton user data finished. See docs/cutover/02-legacy-cdk-design.md for the full 9-phase plan." | Out-File C:\\bootstrap\\phase1-skeleton.txt -Encoding utf8',
    );

    const instance = new ec2.Instance(this, 'LegacyHost', {
      vpc,
      vpcSubnets: { subnetType: ec2.SubnetType.PUBLIC },
      instanceType: new ec2.InstanceType(instanceType),
      machineImage: windowsImage,
      securityGroup: instanceSg,
      role: instanceRole,
      userData,
      blockDevices: [
        {
          deviceName: '/dev/sda1',
          volume: ec2.BlockDeviceVolume.ebs(100, {
            volumeType: ec2.EbsDeviceVolumeType.GP3,
            encrypted: true,
          }),
        },
      ],
      requireImdsv2: true,
      detailedMonitoring: false, // keep cheap for demos
    });

    // Tag for easy identification in console / SSM
    cdk.Tags.of(instance).add('Project', 'avw-brownfield-cutover');
    cdk.Tags.of(instance).add('Role', 'legacy-host');
    cdk.Tags.of(instance).add('App', 'AdventureWorks.Web-AzureSample');

    // ============================================
    // Application Load Balancer + Target Group
    // ============================================
    const alb = new elbv2.ApplicationLoadBalancer(this, 'LegacyAlb', {
      vpc,
      internetFacing: true,
      securityGroup: albSg,
      vpcSubnets: { subnetType: ec2.SubnetType.PUBLIC },
      deletionProtection: false, // demo
    });

    const targetGroup = new elbv2.ApplicationTargetGroup(this, 'LegacyAppTg', {
      vpc,
      port: 80,
      protocol: elbv2.ApplicationProtocol.HTTP,
      targetType: elbv2.TargetType.INSTANCE,
      healthCheck: {
        path: '/',
        interval: cdk.Duration.seconds(30),
        timeout: cdk.Duration.seconds(5),
        healthyThresholdCount: 2,
        unhealthyThresholdCount: 3,
      },
    });

    targetGroup.addTarget(new targets.InstanceTarget(instance, 80));

    const listener = alb.addListener('HttpListener', {
      port: 80,
      open: true,
      defaultTargetGroups: [targetGroup],
    });

    // ============================================
    // Outputs (critical for the cutover story)
    // ============================================
    new cdk.CfnOutput(this, 'LegacyAppUrl', {
      value: `http://${alb.loadBalancerDnsName}`,
      description: 'Public URL for the legacy AdventureWorks.Web (Azure sample) — open this to see the old monolith',
    });

    new cdk.CfnOutput(this, 'AlbDnsName', {
      value: alb.loadBalancerDnsName,
      description: 'ALB DNS (use for future strangler routing / feature flags)',
    });

    new cdk.CfnOutput(this, 'InstanceId', {
      value: instance.instanceId,
      description: 'EC2 Instance ID — connect with: aws ssm start-session --target <this-id>',
    });

    new cdk.CfnOutput(this, 'SsmConnectCommand', {
      value: `aws ssm start-session --target ${instance.instanceId}`,
      description: 'One-click SSM Session Manager command (no RDP key needed)',
    });

    new cdk.CfnOutput(this, 'ConnStringParam', {
      value: connStringParam.parameterName,
      description: 'SSM Parameter holding the connection string (overridden during bootstrap)',
    });

    new cdk.CfnOutput(this, 'VpcId', {
      value: vpc.vpcId,
      description: 'VPC ID (for future private subnet / 2-tier evolution)',
    });

    // ============================================
    // Notes / Future evolution comments (visible in CDK code)
    // ============================================
    // TODO (implement-cdk-stacks + create-deployment-scripts):
    // - Replace the skeleton userData with a real call that embeds / references scripts/bootstrap-legacy.ps1
    //   (use fs.readFileSync + userData.addCommands or CloudFormationInit for robustness on Windows).
    // - Add CloudFormationInit metadata for package installs, file writes (the .ps1 itself), service restarts.
    // - Create a real reusable construct (e.g. WindowsLegacyHostConstruct) that encapsulates the 9-phase bootstrap.
    // - Add the full PowerShell (SQL Express silent install, LT data load via minimal T-SQL or official LT script raw downloads,
    //   2.1.30 hosting bundle, IIS site creation, git clone of Azure-Samples, dotnet publish, appsettings override from SSM param).
    // - Parameterize DB name, instance type, pre-published app artifact (S3 asset path) for advanced scenarios.
    // - Add EventBridge + Lambda "auto-stop after X hours" for cheap demos.
    // - Evolve to 2-tier (app EC2 in public, SQL in private subnet + SG rules) once the single-box version proves the cutover flow.
  }
}
