# =============================================================================
# bootstrap-legacy.ps1
# Idempotent bootstrap for the "old world" AdventureWorks.Web + SQL Express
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
# Phase 1: SQL Server Express 2022 (or 2019)
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase1-sql')) {
    Write-Phase 'Phase 1: Installing SQL Server Express (this takes 5-8 minutes)'

    $sqlInstallerUrl = 'https://download.microsoft.com/download/5/0/1/5017D2F4-4D7A-4E1A-9F1E-6E8B7C3D2A1B/SQLEXPRADV_x64_ENU.exe'  # placeholder - replace with current stable 2022/2019 Express download URL
    $sqlInstaller = "$sqlDir\SQLEXPRADV_x64_ENU.exe"

    if (-not (Test-Path $sqlInstaller)) {
        Write-Phase "  Downloading SQL Express installer from $sqlInstallerUrl"
        Invoke-WebRequest -Uri $sqlInstallerUrl -OutFile $sqlInstaller -UseBasicParsing
    }

    # Silent install (classic flags for Express)
    # NOTE: In real implementation use a configuration file or the exact current Microsoft URL + checksum
    $installArgs = @(
        '/Q', '/ACTION=Install', '/FEATURES=SQLENGINE,TOOLS',
        '/INSTANCENAME=SQLEXPRESS',
        '/SQLSVCACCOUNT="NT AUTHORITY\SYSTEM"',
        '/SQLSYSADMINACCOUNTS="BUILTIN\Administrators"',
        '/TCPENABLED=1',
        '/NPENABLED=0',
        '/IACCEPTSQLSERVERLICENSETERMS'
    )

    $p = Start-Process -FilePath $sqlInstaller -ArgumentList $installArgs -Wait -PassThru
    if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) {
        throw "SQL install failed with exit code $($p.ExitCode)"
    }

    Write-Phase '  SQL Express install complete (or required reboot). Reboot handling via cfn-init in v2.'
    Mark-PhaseDone 'phase1-sql'
} else {
    Write-Phase 'Phase 1: SQL Express already installed (phase1-sql.done exists)'
}

# -----------------------------------------------------------------------------
# Phase 2: AdventureWorksLT data load (minimal curated T-SQL for v1 speed)
# -----------------------------------------------------------------------------
if (-not (Test-PhaseDone 'phase2-data')) {
    Write-Phase 'Phase 2: Loading AdventureWorksLT (SalesLT schema + seed data)'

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
    & sqlcmd -S ".\SQLEXPRESS" -E -i $sqlFile -b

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
    & sqlcmd -S ".\SQLEXPRESS" -E -i $seedFile -b

    Mark-PhaseDone 'phase2-data'
} else {
    Write-Phase 'Phase 2: LT data already loaded'
}

# -----------------------------------------------------------------------------
# Phase 3-8: .NET Hosting, IIS, App deploy, Conn string override, Health
# (Full implementation in next iteration — see design doc)
# -----------------------------------------------------------------------------
Write-Phase 'Phases 3-8 (hosting bundle, IIS site, git clone + publish of Azure-Samples, SSM conn string override, health) are TODO in this skeleton.'
Write-Phase 'See infra/cdk/legacy/scripts/bootstrap-legacy.ps1 and the design doc for the exact commands.'
Write-Phase 'Current state: SQL + minimal LT schema present. App will be added in the create-deployment-scripts pass.'

# -----------------------------------------------------------------------------
# Phase 9: Final marker (read by health checks / SSM)
# -----------------------------------------------------------------------------
"Legacy bootstrap skeleton complete at $(Get-Date)" | Out-File "$bootstrapDir\completed-skeleton.txt" -Encoding utf8
Write-Phase 'Bootstrap skeleton finished. Replace this file with the full production version and re-deploy.'

# Reboot handling note for cfn-init / LaunchTemplate user data in v2:
# Some SQL installs request reboot (exit 3010). The real version will use CloudFormationInit or a small SSM document + wait condition.
