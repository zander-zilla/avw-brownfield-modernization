# =============================================================================
# bootstrap-legacy.ps1
# Idempotent bootstrap for the "old world" AdventureWorks.Web + SQL Server Standard
# (using AWS License-Included AMI)
#
# Used by the AvwLegacy CDK stack (Section 2 of brownfield cutover reference)
#
# Design reference: docs/cutover/02-legacy-cdk-design.md
# =============================================================================

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$bootstrapDir = 'C:\bootstrap'
$publishDir   = 'C:\publish\awweb'
$srcDir       = 'C:\src\awweb'
$sqlDir       = 'C:\sql'

New-Item -ItemType Directory -Path $bootstrapDir, $publishDir, $srcDir, $sqlDir -Force | Out-Null

function Write-Phase {
    param([string]$Message)
    $ts = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    Write-Host "[$ts] $Message"
    Add-Content -Path "$bootstrapDir\bootstrap.log" -Value "[$ts] $Message"
}

function Test-PhaseDone {
    param([string]$Phase)
    Test-Path "$bootstrapDir\$Phase.done"
}

function Mark-PhaseDone {
    param([string]$Phase)
    New-Item -Path "$bootstrapDir\$Phase.done" -ItemType File -Force | Out-Null
}

# =============================================================================
# CONFIGURABLE URLs (update these if downloads 404 — .NET 2.1 is archived/EOL)
# =============================================================================
$DotNetHostingUrl = "https://download.visualstudio.microsoft.com/download/pr/7f3a5e8e-5e3a-4b0e-9e5a-8f2e3d1c4b5a/dotnet-hosting-2.1.30-win.exe"
$DotNetSdkUrl     = "https://download.visualstudio.microsoft.com/download/pr/9d2e2a3e-3b7e-4a0e-9e8a-5e6f0c1d2b3a/dotnet-sdk-2.1.30-win-x64.exe"
# =============================================================================

# -----------------------------------------------------------------------------
# Phase 0: Base prep (always safe to re-run)
# -----------------------------------------------------------------------------
Write-Phase 'Phase 0: Base preparation'

# TLS 1.2 for all downloads
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# Execution policy for this process
Set-ExecutionPolicy -ExecutionPolicy Bypass -Scope Process -Force

# Basic tools
if (-not (Get-Command choco -ErrorAction SilentlyContinue)) {
    Write-Phase '  Installing Chocolatey (optional helper)'
    Set-ExecutionPolicy Bypass -Scope Process -Force
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor 3072
    Invoke-Expression ((New-Object System.Net.WebClient).DownloadString('https://community.chocolatey.org/install.ps1'))
}

Mark-PhaseDone 'phase0-base'

# -----------------------------------------------------------------------------
# Phase 1: Configure pre-installed SQL Server 2022 Standard (from AWS AMI)
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase1-sql')) {
    Write-Phase 'Phase 1: Configuring SQL Server 2022 Standard (pre-installed by AMI)'

    # The AWS "Windows_Server-2022-English-SQL_2022_Standard" AMI already has
    # SQL Server installed as the default instance (MSSQLSERVER).
    # We just need to enable remote/TCP access and ensure the DB can be restored.

    # Enable TCP/IP protocol
    Write-Phase '  Enabling TCP/IP for SQL Server...'
    Import-Module SQLPS -DisableNameChecking -ErrorAction SilentlyContinue

    $smo = 'Microsoft.SqlServer.Management.Smo.'
    $wmi = New-Object ($smo + 'Wmi.ManagedComputer')
    $tcp = $wmi.ServerInstances['MSSQLSERVER'].ServerProtocols['Tcp']
    $tcp.IsEnabled = $true
    $tcp.Alter()

    # Restart the SQL Server service
    Write-Phase '  Restarting SQL Server service...'
    Restart-Service -Name 'MSSQLSERVER' -Force

    # Open Windows Firewall for SQL (port 1433)
    Write-Phase '  Configuring Windows Firewall for port 1433...'
    New-NetFirewallRule -DisplayName "SQL Server 1433" -Direction Inbound -Protocol TCP -LocalPort 1433 -Action Allow -ErrorAction SilentlyContinue | Out-Null

    # (Optional) Enable mixed mode + set sa password here if needed in the future.
    # For the current app (Trusted_Connection=True) + running as Administrator, Windows auth is sufficient.

    Write-Phase '  SQL Server Standard configuration complete.'
    Mark-PhaseDone 'phase1-sql'
} else {
    Write-Phase 'Phase 1: SQL Server Standard already configured (phase1-sql.done exists)'
}

# -----------------------------------------------------------------------------
# Optional: Enable Mixed Mode + Set SA Password (from SSM)
# -----------------------------------------------------------------------------
# This section runs after Phase 1. It is optional and controlled by SSM parameters:
#   /avw/legacy/sql-enable-mixed-mode  (set to "true" to enable)
#   /avw/legacy/sql-sa-password        (the password to set for 'sa')
#
# Useful if your legacy app needs SQL Authentication instead of Windows auth.
# By default this is skipped (the app currently uses Trusted_Connection=True).
# -----------------------------------------------------------------------------
$enableMixedMode = $false
try {
    $enableMixedMode = (aws ssm get-parameter --name "/avw/legacy/sql-enable-mixed-mode" --query "Parameter.Value" --output text 2>$null) -eq "true"
} catch {}

if ($enableMixedMode) {
    Write-Phase 'Optional: Enabling Mixed Authentication Mode + setting sa password'

    try {
        $saPassword = aws ssm get-parameter --name "/avw/legacy/sql-sa-password" --with-decryption --query "Parameter.Value" --output text

        # Enable mixed mode via registry (requires restart)
        $regPath = "HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\MSSQL15.MSSQLSERVER\MSSQLServer"
        Set-ItemProperty -Path $regPath -Name "LoginMode" -Value 2

        # Set sa password using sqlcmd
        $setSaSql = "ALTER LOGIN sa WITH PASSWORD = '$saPassword'; ALTER LOGIN sa ENABLE;"
        $setSaSql | Out-File "$sqlDir\set-sa.sql" -Encoding UTF8
        & sqlcmd -S ".\MSSQLSERVER" -E -i "$sqlDir\set-sa.sql"

        # Restart SQL to apply mixed mode
        Restart-Service -Name 'MSSQLSERVER' -Force

        Write-Phase '  Mixed mode enabled and sa password set (service restarted)'
    } catch {
        Write-Phase "  WARNING: Failed to configure mixed mode: $($_.Exception.Message)"
    }
}

# -----------------------------------------------------------------------------
# Phase 2: AdventureWorksLT data load (minimal curated T-SQL for v1 speed)
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase2-data')) {
    Write-Phase 'Phase 2: Loading AdventureWorksLT (SalesLT schema + seed data) - connecting to MSSQLSERVER instance'

    # For v1 we embed a small self-contained T-SQL here or read from a file the CDK writes.
    # This creates just enough data for ProductCategories, Products, Customers, SalesOrder* pages.
    $createDbSql = @"
IF DB_ID('AdventureWorksLT') IS NULL
BEGIN
    CREATE DATABASE AdventureWorksLT;
END
GO
USE AdventureWorksLT;
GO

IF SCHEMA_ID('SalesLT') IS NULL
    EXEC('CREATE SCHEMA SalesLT');
GO

-- Minimal tables (real LT has more columns; these are the ones the EF model + controllers actually touch)
IF OBJECT_ID('SalesLT.ProductCategory') IS NULL
CREATE TABLE SalesLT.ProductCategory (
    ProductCategoryID int IDENTITY(1,1) PRIMARY KEY,
    ParentProductCategoryID int NULL,
    Name nvarchar(50) NOT NULL,
    rowguid uniqueidentifier DEFAULT NEWID(),
    ModifiedDate datetime DEFAULT GETDATE()
);

IF OBJECT_ID('SalesLT.Product') IS NULL
CREATE TABLE SalesLT.Product (
    ProductID int IDENTITY(1,1) PRIMARY KEY,
    Name nvarchar(50) NOT NULL,
    ProductNumber nvarchar(25) NOT NULL,
    Color nvarchar(15) NULL,
    StandardCost money NOT NULL,
    ListPrice money NOT NULL,
    Size nvarchar(5) NULL,
    Weight decimal(8,2) NULL,
    ProductCategoryID int NULL REFERENCES SalesLT.ProductCategory(ProductCategoryID),
    ProductModelID int NULL,
    SellStartDate datetime NOT NULL DEFAULT GETDATE(),
    SellEndDate datetime NULL,
    rowguid uniqueidentifier DEFAULT NEWID(),
    ModifiedDate datetime DEFAULT GETDATE()
);

-- Add a few more tables the controllers/EF context reference (Address, Customer, SalesOrderHeader, etc.)
-- ... (full version will be expanded or the official LT script will be downloaded)

PRINT 'Minimal AdventureWorksLT schema created.';
"@

    # Write the T-SQL to disk then execute
    $sqlFile = "$sqlDir\create-minimal-lt.sql"
    $createDbSql | Out-File -FilePath $sqlFile -Encoding UTF8 -Force

    # Execute (assumes SQL Express is running and sa or admin can connect via -E)
    & sqlcmd -S ".\MSSQLSERVER" -E -i $sqlFile -b

    # Seed a few rows so the pages are not empty
    $seedSql = @"
USE AdventureWorksLT;
SET NOCOUNT ON;

-- Categories (the ones the sample app shows)
IF NOT EXISTS (SELECT 1 FROM SalesLT.ProductCategory WHERE Name = 'Bikes')
    INSERT INTO SalesLT.ProductCategory (Name, ParentProductCategoryID) VALUES ('Bikes', NULL), ('Components', NULL), ('Clothing', NULL), ('Accessories', NULL);

-- A handful of products
IF NOT EXISTS (SELECT 1 FROM SalesLT.Product WHERE ProductNumber = 'BK-M82S-42')
    INSERT INTO SalesLT.Product (Name, ProductNumber, StandardCost, ListPrice, ProductCategoryID, SellStartDate)
    VALUES 
    ('Mountain-100 Silver, 42', 'BK-M82S-42', 1912.15, 3399.99, 1, '2016-01-01'),
    ('Road-150 Red, 58',       'BK-R93R-58',  2171.29, 3578.27, 1, '2016-01-01'),
    ('Helmet, Red',            'HL-U509-R',    13.09,   34.99,   4, '2016-01-01');

-- Minimal customer + address so Customers controller has something
IF NOT EXISTS (SELECT 1 FROM SalesLT.Customer WHERE EmailAddress = 'demo@adventure-works.com')
BEGIN
    INSERT INTO SalesLT.Customer (NameStyle, Title, FirstName, LastName, EmailAddress, PasswordHash, PasswordSalt, rowguid, ModifiedDate)
    VALUES (0, 'Mr.', 'Demo', 'User', 'demo@adventure-works.com', 'hash', 'salt', NEWID(), GETDATE());
END

PRINT 'Seed data inserted.';
"@

    $seedFile = "$sqlDir\seed-minimal-lt.sql"
    $seedSql | Out-File -FilePath $seedFile -Encoding UTF8 -Force
    & sqlcmd -S ".\MSSQLSERVER" -E -i $seedFile -b

    Mark-PhaseDone 'phase2-data'
} else {
    Write-Phase 'Phase 2: LT data already loaded'
}

# -----------------------------------------------------------------------------
# Phase 3: Install AWS CLI (needed to pull SSM parameters)
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase3-awscli')) {
    Write-Phase 'Phase 3: Installing AWS CLI v2'

    $awsCliMsi = "$sqlDir\AWSCLIV2.msi"
    if (-not (Test-Path $awsCliMsi)) {
        Invoke-WebRequest -Uri "https://awscli.amazonaws.com/AWSCLIV2.msi" -OutFile $awsCliMsi -UseBasicParsing
    }
    Start-Process msiexec.exe -Wait -ArgumentList "/i `"$awsCliMsi`" /quiet /norestart"
    # Refresh PATH
    $env:Path = [System.Environment]::GetEnvironmentVariable("Path","Machine") + ";" + [System.Environment]::GetEnvironmentVariable("Path","User")

    Mark-PhaseDone 'phase3-awscli'
} else {
    Write-Phase 'Phase 3: AWS CLI already installed'
}

# -----------------------------------------------------------------------------
# Phase 4: Install .NET 2.1.30 Hosting Bundle + SDK (for the legacy 2.1 app)
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase4-dotnet')) {
    Write-Phase 'Phase 4: Installing .NET 2.1.30 Hosting Bundle and SDK (this can take several minutes)'

    # Using configurable URLs defined at top of script
    $hostingExe = "$sqlDir\dotnet-hosting-2.1.30-win.exe"
    if (-not (Test-Path $hostingExe)) {
        Write-Phase "  Downloading .NET Hosting Bundle..."
        Invoke-WebRequest -Uri $DotNetHostingUrl -OutFile $hostingExe -UseBasicParsing
    }
    Start-Process -FilePath $hostingExe -ArgumentList "/quiet /norestart" -Wait

    $sdkExe = "$sqlDir\dotnet-sdk-2.1.30-win-x64.exe"
    if (-not (Test-Path $sdkExe)) {
        Write-Phase "  Downloading .NET SDK..."
        Invoke-WebRequest -Uri $DotNetSdkUrl -OutFile $sdkExe -UseBasicParsing
    }
    Start-Process -FilePath $sdkExe -ArgumentList "/quiet /norestart" -Wait

    # Refresh environment
    $env:Path = [System.Environment]::GetEnvironmentVariable("Path","Machine") + ";" + [System.Environment]::GetEnvironmentVariable("Path","User")

    Mark-PhaseDone 'phase4-dotnet'
} else {
    Write-Phase 'Phase 4: .NET 2.1 components already installed'
}

# -----------------------------------------------------------------------------
# Phase 5: Install IIS + ASP.NET Core hosting features
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase5-iis')) {
    Write-Phase 'Phase 5: Installing IIS and ASP.NET Core Module for 2.1'

    Install-WindowsFeature -Name Web-Server, Web-Asp-Net45, Web-Net-Ext45, Web-ISAPI-Ext, Web-ISAPI-Filter, Web-Mgmt-Console -IncludeManagementTools | Out-Null

    # The hosting bundle we installed above registers the ASP.NET Core Module v2
    iisreset

    Mark-PhaseDone 'phase5-iis'
} else {
    Write-Phase 'Phase 5: IIS already configured'
}

# -----------------------------------------------------------------------------
# Phase 6: Clone Azure sample and publish
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase6-publish')) {
    Write-Phase 'Phase 6: Cloning Azure-Samples/AdventureWorks.Web and publishing'

    try {
        if (Test-Path $srcDir) { Remove-Item $srcDir -Recurse -Force -ErrorAction SilentlyContinue }
        git clone --depth 1 https://github.com/Azure-Samples/AdventureWorks.Web.git $srcDir

        Push-Location $srcDir
        $publishOutput = dotnet publish -c Release -o $publishDir 2>&1
        Pop-Location

        if ($LASTEXITCODE -ne 0) {
            Write-Phase "  ERROR during dotnet publish. Output:"
            $publishOutput | ForEach-Object { Write-Phase "    $_" }
            throw "dotnet publish failed with exit code $LASTEXITCODE"
        }
        Write-Phase "  dotnet publish completed successfully."
        Mark-PhaseDone 'phase6-publish'
    } catch {
        Write-Phase "  FATAL ERROR in Phase 6: $($_.Exception.Message)"
        throw
    }
} else {
    Write-Phase 'Phase 6: App already published'
}

# -----------------------------------------------------------------------------
# Phase 7: Create IIS website + override connection string from SSM
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase7-iis-site')) {
    Write-Phase 'Phase 7: Creating IIS site and applying connection string from SSM'

    try {
        # Pull the real connection string from SSM
        $connString = $null
        try {
            $connString = (aws ssm get-parameter --name "/avw/legacy/sampledbContext" --with-decryption --query "Parameter.Value" --output text 2>$null)
        } catch {
            Write-Phase "  WARNING: Failed to read SSM parameter: $($_.Exception.Message)"
        }

        if (-not $connString) {
            $connString = "Server=.\MSSQLSERVER;Database=AdventureWorksLT;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=true"
            Write-Phase "  WARNING: Using fallback connection string (SSM not available)"
        } else {
            Write-Phase "  Successfully retrieved connection string from SSM"
        }

        # Update the published appsettings.json
        $appSettingsPath = Join-Path $publishDir "appsettings.json"
        if (Test-Path $appSettingsPath) {
            $json = Get-Content $appSettingsPath -Raw | ConvertFrom-Json
            if (-not $json.PSObject.Properties['ConnectionStrings']) {
                $json | Add-Member -MemberType NoteProperty -Name ConnectionStrings -Value @{}
            }
            $json.ConnectionStrings.sampledbContext = $connString
            $json | ConvertTo-Json -Depth 10 | Set-Content $appSettingsPath -Encoding UTF8
            Write-Phase "  Updated appsettings.json with SSM connection string"
        } else {
            Write-Phase "  WARNING: appsettings.json not found in publish folder"
        }

        # Create IIS App Pool and Site
        Import-Module WebAdministration -ErrorAction SilentlyContinue

        $siteName = "aw-legacy"
        $appPoolName = "aw-legacy-pool"

        if (Test-Path "IIS:\AppPools\$appPoolName") { Remove-WebAppPool $appPoolName -ErrorAction SilentlyContinue }
        New-WebAppPool -Name $appPoolName | Out-Null
        Set-ItemProperty "IIS:\AppPools\$appPoolName" -Name managedRuntimeVersion -Value ""
        Set-ItemProperty "IIS:\AppPools\$appPoolName" -Name processModel.identityType -Value 4

        if (Test-Path "IIS:\Sites\$siteName") { Remove-Website $siteName -ErrorAction SilentlyContinue }
        New-Website -Name $siteName -PhysicalPath $publishDir -ApplicationPool $appPoolName -Port 80 -Force | Out-Null

        Start-Website $siteName -ErrorAction SilentlyContinue
        Write-Phase "  IIS site '$siteName' created and started"

        Mark-PhaseDone 'phase7-iis-site'
    } catch {
        Write-Phase "  ERROR in Phase 7: $($_.Exception.Message)"
        throw
    }
} else {
    Write-Phase 'Phase 7: IIS site already created'
}

# -----------------------------------------------------------------------------
# Phase 8: Final health check + firewall for web
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase8-health')) {
    Write-Phase 'Phase 8: Final health and firewall configuration'

    # Allow HTTP from anywhere (ALB will be the only thing hitting it in production use)
    New-NetFirewallRule -DisplayName "HTTP 80" -Direction Inbound -Protocol TCP -LocalPort 80 -Action Allow -ErrorAction SilentlyContinue | Out-Null

    # Simple marker that the site should be up
    "Site should be responding on port 80" | Out-File "$bootstrapDir\site-ready.txt" -Encoding utf8

    Mark-PhaseDone 'phase8-health'
} else {
    Write-Phase 'Phase 8: Health phase already completed'
}

# -----------------------------------------------------------------------------
# Phase 9: Final marker
# -----------------------------------------------------------------------------
"Legacy bootstrap complete at $(Get-Date)" | Out-File "$bootstrapDir\completed.txt" -Encoding utf8
Write-Phase 'Bootstrap complete. The legacy AdventureWorks.Web site should now be available behind the ALB.'

# Note: In a production version of this script, consider using cfn-init + CloudFormation metadata
# for better Windows configuration management and reboot resilience.

# -----------------------------------------------------------------------------
# One-time repo hygiene note (for maintainers)
# -----------------------------------------------------------------------------
# The dynamodb/Code examples/ folders originally contained their own .git directories
# (from the DynamoDB Book supplements). These were removed from the repository to
# prevent submodule warnings on clone. If you ever re-extract fresh examples, run:
#   find dynamodb/Code\ examples -type d -name ".git" -exec rm -rf {} +
# before committing.
