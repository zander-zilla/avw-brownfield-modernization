-- saleslt-minimal.sql
-- Curated minimal AdventureWorksLT (SalesLT) schema + seed data
-- Sufficient for the Azure-Samples/AdventureWorks.Web controllers to render non-empty pages.
-- Used by the legacy CDK bootstrap (Section 2).
--
-- For the full official load use the AdventureWorksLT-oltp-install-script from
-- https://github.com/Microsoft/sql-server-samples/tree/master/samples/databases/adventure-works/AdventureWorksLT-oltp-install-script

IF DB_ID('AdventureWorksLT') IS NULL
    CREATE DATABASE AdventureWorksLT;
GO

USE AdventureWorksLT;
GO

IF SCHEMA_ID('SalesLT') IS NULL
    EXEC('CREATE SCHEMA SalesLT');
GO

-- Core tables the EF model + 4 controllers actually query (simplified column set for demo speed)
IF OBJECT_ID('SalesLT.ProductCategory', 'U') IS NULL
CREATE TABLE SalesLT.ProductCategory (
    ProductCategoryID       INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    ParentProductCategoryID INT NULL,
    Name                    NVARCHAR(50) NOT NULL,
    rowguid                 UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate            DATETIME DEFAULT GETDATE() NOT NULL
);

IF OBJECT_ID('SalesLT.ProductModel', 'U') IS NULL
CREATE TABLE SalesLT.ProductModel (
    ProductModelID  INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Name            NVARCHAR(50) NOT NULL,
    rowguid         UNIQUEIDENTIFIER DEFAULT NEWID(),
    ModifiedDate    DATETIME DEFAULT GETDATE()
);

IF OBJECT_ID('SalesLT.Product', 'U') IS NULL
CREATE TABLE SalesLT.Product (
    ProductID           INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Name                NVARCHAR(50) NOT NULL,
    ProductNumber       NVARCHAR(25) NOT NULL,
    Color               NVARCHAR(15) NULL,
    StandardCost        MONEY NOT NULL,
    ListPrice           MONEY NOT NULL,
    Size                NVARCHAR(5) NULL,
    Weight              DECIMAL(8,2) NULL,
    ProductCategoryID   INT NULL REFERENCES SalesLT.ProductCategory(ProductCategoryID),
    ProductModelID      INT NULL REFERENCES SalesLT.ProductModel(ProductModelID),
    SellStartDate       DATETIME NOT NULL,
    SellEndDate         DATETIME NULL,
    DiscontinuedDate    DATETIME NULL,
    ThumbNailPhoto      VARBINARY(MAX) NULL,
    ThumbnailPhotoFileName NVARCHAR(50) NULL,
    rowguid             UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate        DATETIME DEFAULT GETDATE() NOT NULL
);

IF OBJECT_ID('SalesLT.Address', 'U') IS NULL
CREATE TABLE SalesLT.Address (
    AddressID       INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    AddressLine1    NVARCHAR(60) NOT NULL,
    AddressLine2    NVARCHAR(60) NULL,
    City            NVARCHAR(30) NOT NULL,
    StateProvince   NVARCHAR(50) NOT NULL,
    CountryRegion   NVARCHAR(50) NOT NULL,
    PostalCode      NVARCHAR(15) NOT NULL,
    rowguid         UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate    DATETIME DEFAULT GETDATE() NOT NULL
);

IF OBJECT_ID('SalesLT.Customer', 'U') IS NULL
CREATE TABLE SalesLT.Customer (
    CustomerID      INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    NameStyle       BIT NOT NULL,
    Title           NVARCHAR(8) NULL,
    FirstName       NVARCHAR(50) NOT NULL,
    MiddleName      NVARCHAR(50) NULL,
    LastName        NVARCHAR(50) NOT NULL,
    Suffix          NVARCHAR(10) NULL,
    CompanyName     NVARCHAR(128) NULL,
    SalesPerson     NVARCHAR(256) NULL,
    EmailAddress    NVARCHAR(50) NULL,
    Phone           NVARCHAR(25) NULL,
    PasswordHash    VARCHAR(128) NOT NULL,
    PasswordSalt    VARCHAR(10) NOT NULL,
    rowguid         UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate    DATETIME DEFAULT GETDATE() NOT NULL
);

IF OBJECT_ID('SalesLT.CustomerAddress', 'U') IS NULL
CREATE TABLE SalesLT.CustomerAddress (
    CustomerID   INT NOT NULL REFERENCES SalesLT.Customer(CustomerID),
    AddressID    INT NOT NULL REFERENCES SalesLT.Address(AddressID),
    AddressType  NVARCHAR(50) NOT NULL,
    rowguid      UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate DATETIME DEFAULT GETDATE() NOT NULL,
    PRIMARY KEY (CustomerID, AddressID)
);

IF OBJECT_ID('SalesLT.SalesOrderHeader', 'U') IS NULL
CREATE TABLE SalesLT.SalesOrderHeader (
    SalesOrderID           INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    RevisionNumber         TINYINT NOT NULL DEFAULT 0,
    OrderDate              DATETIME NOT NULL DEFAULT GETDATE(),
    DueDate                DATETIME NOT NULL,
    ShipDate               DATETIME NULL,
    Status                 TINYINT NOT NULL DEFAULT 1,
    OnlineOrderFlag        BIT NOT NULL DEFAULT 1,
    SalesOrderNumber       AS (ISNULL(N'SO' + CONVERT(NVARCHAR(23), SalesOrderID), N'*** ERROR ***')),
    PurchaseOrderNumber    NVARCHAR(25) NULL,
    AccountNumber          NVARCHAR(15) NULL,
    CustomerID             INT NOT NULL REFERENCES SalesLT.Customer(CustomerID),
    ShipToAddressID        INT NULL REFERENCES SalesLT.Address(AddressID),
    BillToAddressID        INT NULL REFERENCES SalesLT.Address(AddressID),
    ShipMethod             NVARCHAR(50) NOT NULL,
    CreditCardApprovalCode VARCHAR(15) NULL,
    SubTotal               MONEY NOT NULL DEFAULT 0.00,
    TaxAmt                 MONEY NOT NULL DEFAULT 0.00,
    Freight                MONEY NOT NULL DEFAULT 0.00,
    TotalDue               AS (ISNULL((SubTotal + TaxAmt + Freight), 0)),
    Comment                NVARCHAR(128) NULL,
    rowguid                UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate           DATETIME DEFAULT GETDATE() NOT NULL
);

IF OBJECT_ID('SalesLT.SalesOrderDetail', 'U') IS NULL
CREATE TABLE SalesLT.SalesOrderDetail (
    SalesOrderID       INT NOT NULL REFERENCES SalesLT.SalesOrderHeader(SalesOrderID),
    SalesOrderDetailID INT IDENTITY(1,1) NOT NULL,
    OrderQty           SMALLINT NOT NULL,
    ProductID          INT NOT NULL REFERENCES SalesLT.Product(ProductID),
    UnitPrice          MONEY NOT NULL,
    UnitPriceDiscount  MONEY NOT NULL DEFAULT 0.00,
    LineTotal          AS (ISNULL((UnitPrice * (1.0 - UnitPriceDiscount)) * OrderQty, 0.0)),
    rowguid            UNIQUEIDENTIFIER DEFAULT NEWID() NOT NULL,
    ModifiedDate       DATETIME DEFAULT GETDATE() NOT NULL,
    PRIMARY KEY (SalesOrderID, SalesOrderDetailID)
);

-- View used by the sample (vGetAllCategories)
IF OBJECT_ID('SalesLT.vGetAllCategories', 'V') IS NOT NULL
    DROP VIEW SalesLT.vGetAllCategories;
GO
CREATE VIEW SalesLT.vGetAllCategories
WITH SCHEMABINDING
AS
    WITH CategoryCTE(ProductCategoryID, ParentProductCategoryID, Name, Level, Path)
    AS (
        SELECT ProductCategoryID, ParentProductCategoryID, Name,
               0 AS Level, CAST(Name AS NVARCHAR(450)) AS Path
        FROM SalesLT.ProductCategory
        WHERE ParentProductCategoryID IS NULL
        UNION ALL
        SELECT c.ProductCategoryID, c.ParentProductCategoryID, c.Name,
               Level + 1, CAST(Path + ' > ' + c.Name AS NVARCHAR(450))
        FROM SalesLT.ProductCategory c
        JOIN CategoryCTE ON c.ParentProductCategoryID = CategoryCTE.ProductCategoryID
    )
    SELECT ProductCategoryID, Name, Level, Path
    FROM CategoryCTE;
GO

PRINT 'Minimal SalesLT schema created.';
GO
