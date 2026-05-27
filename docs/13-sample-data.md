# AdventureWorks DynamoDB – Sample Data (v1)

**Purpose**: Realistic example items for the locked v1 design (two-table model).  
**Date**: 2026-05-24  
**Scope**: Sales + Employee + Production/BOM

This document provides concrete, full example items (including all key attributes and GSI keys) so the design can be visualized and validated.

---

## 1. AdventureWorks-Core Table Examples

### 1.1 Sales Order (Header + Lines) – S1 Pattern

This demonstrates the item collection for an order.

```json
// SalesOrder Header
{
  "PK": "ORDER#43659",
  "SK": "METADATA",
  "EntityType": "SalesOrder",
  "SalesOrderID": 43659,
  "RevisionNumber": 8,
  "OrderDate": "2025-04-12T10:30:00Z",
  "DueDate": "2025-04-24T00:00:00Z",
  "ShipDate": "2025-04-19T00:00:00Z",
  "Status": 5,
  "OnlineOrderFlag": true,
  "SalesOrderNumber": "SO43659",
  "CustomerID": 29825,
  "CustomerName": "Catherine Abel",
  "SalesPersonID": 274,
  "SalesPersonName": "Linda Mitchell",
  "TerritoryID": 6,
  "TerritoryName": "Canada",
  "BillToAddressID": 1456,
  "ShipToAddressID": 1456,
  "ShipMethodID": 5,
  "SubTotal": 2195.00,
  "TaxAmt": 175.60,
  "Freight": 80.15,
  "TotalDue": 2450.75,
  "Comment": null,
  "CreatedAt": "2025-04-12T10:30:00Z",
  "UpdatedAt": "2025-04-19T00:00:00Z"
}

// SalesOrder Line 1
{
  "PK": "ORDER#43659",
  "SK": "LINE#1",
  "EntityType": "SalesOrderLine",
  "SalesOrderDetailID": 1,
  "CarrierTrackingNumber": "4911-403C-98",
  "OrderQty": 1,
  "ProductID": 771,
  "ProductName": "Mountain-100 Silver, 38",
  "ProductNumber": "BK-M82S-38",
  "SpecialOfferID": 1,
  "UnitPrice": 3399.99,
  "UnitPriceDiscount": 0.00,
  "LineTotal": 3399.99
}

// SalesOrder Line 2
{
  "PK": "ORDER#43659",
  "SK": "LINE#2",
  "EntityType": "SalesOrderLine",
  "SalesOrderDetailID": 2,
  "CarrierTrackingNumber": "4911-403C-98",
  "OrderQty": 1,
  "ProductID": 772,
  "ProductName": "Mountain-100 Silver, 42",
  "ProductNumber": "BK-M82S-42",
  "SpecialOfferID": 1,
  "UnitPrice": 3399.99,
  "UnitPriceDiscount": 0.00,
  "LineTotal": 3399.99
}
```

**How this order appears in GSI1 (Customer Order History)**

```json
{
  "GSI1PK": "CUSTOMER#29825",
  "GSI1SK": "ORDER#2025-04-12#43659",
  "PK": "ORDER#43659",
  "SK": "METADATA",
  "EntityType": "SalesOrder",
  "SalesOrderID": 43659,
  "OrderDate": "2025-04-12T10:30:00Z",
  "Status": 5,
  "TotalDue": 2450.75,
  "CustomerName": "Catherine Abel",
  "SalesPersonName": "Linda Mitchell",
  "TerritoryName": "Canada"
}
```

---

### 1.2 Product + Inventory (P4)

```json
{
  "PK": "PRODUCT#771",
  "SK": "METADATA",
  "EntityType": "Product",
  "ProductID": 771,
  "Name": "Mountain-100 Silver, 38",
  "ProductNumber": "BK-M82S-38",
  "ListPrice": 3399.99,
  "StandardCost": 1912.15,
  "Color": "Silver",
  "Size": "38",
  "Weight": 20.35,
  "ProductSubcategoryID": 1,
  "ProductModelID": 19
}
```

```json
{
  "PK": "PRODUCT#771",
  "SK": "INVENTORY#6",
  "EntityType": "ProductInventory",
  "ProductID": 771,
  "LocationID": 6,
  "Shelf": "A",
  "Bin": 12,
  "Quantity": 42,
  "SafetyStockLevel": 10,
  "ReorderPoint": 15,
  "ModifiedDate": "2025-04-10T08:00:00Z"
}
```

---

> **Important**: See the revised BOM design in docs/10-production-bom-modeling.md (June 2026). GSI6 is now a stable sparse index for *only* relationships where `EndDate IS NULL`. Historical point-in-time explosions always require a base table query + date filter.

### 1.3 BOM Relationship – Current Active Version (will appear in GSI6)

```json
{
  "PK": "PRODUCT#771",
  "SK": "BOM#2024-01-01#772",
  "EntityType": "BillOfMaterials",
  "ProductAssemblyID": 771,
  "ComponentID": 772,
  "StartDate": "2024-01-01",
  "EndDate": null,                    // <-- This row qualifies for GSI6
  "PerAssemblyQty": 1.00,
  "BOMLevel": 1,
  "UnitMeasureCode": "EA",
  "Path": "771#772",
  "PathPrefix": "771#",
  "ModifiedDate": "2024-01-01T00:00:00Z",

  // GSI6-ActiveBOM (only present because EndDate IS NULL)
  "GSI6PK": "PATH_PREFIX#771#",
  "GSI6SK": "BOM#772"
}
```

### 1.4 BOM Relationship – Historical Version (NOT in GSI6)

```json
{
  "PK": "PRODUCT#771",
  "SK": "BOM#2020-01-01#772",
  "EntityType": "BillOfMaterials",
  "ProductAssemblyID": 771,
  "ComponentID": 772,
  "StartDate": "2020-01-01",
  "EndDate": "2023-12-31",            // <-- Ended → does NOT appear in GSI6
  "PerAssemblyQty": 1.00,
  "BOMLevel": 1,
  "UnitMeasureCode": "EA",
  "Path": "771#772",
  "PathPrefix": "771#",
  "ModifiedDate": "2023-12-31T00:00:00Z"

  // No GSI6PK/GSI6SK because EndDate has a value
}
```

**Query Notes (per revised BOM design in docs/10):**
- Current explosion for product 771 → Use GSI6 with `begins_with(PATH_PREFIX#771#)`
- Historical explosion "as of 2022-06-01" → Query base table PK=`PRODUCT#771`, filter items where StartDate ≤ 2022-06-01 AND (EndDate IS NULL OR EndDate > 2022-06-01)

---

## 2. AdventureWorks-Party Table Examples

### 2.1 Person (Shared across Sales & Employee)

```json
{
  "PK": "PERSON#29825",
  "SK": "METADATA",
  "EntityType": "Person",
  "BusinessEntityID": 29825,
  "PersonType": "IN",
  "FirstName": "Catherine",
  "LastName": "Abel",
  "EmailPromotion": 1,
  "PrimaryEmail": "catherine.abel@email.com",
  "PrimaryPhone": "555-123-9876"
}
```

### 2.2 Employee with Hierarchy Attributes (Hybrid Design)

```json
{
  "PK": "EMPLOYEE#274",
  "SK": "METADATA",
  "EntityType": "Employee",
  "BusinessEntityID": 274,
  "PersonID": 274,
  "JobTitle": "Sales Representative",
  "HireDate": "2018-03-15",
  "OrganizationNode": "/1/45/892/274/",
  "Path": "1#45#892#274",
  "PathPrefix": "1#45#892#",
  "ManagerID": 892,
  "DepartmentID": 3,
  "CurrentDepartment": "Sales",
  "CurrentManagerName": "David Campbell",
  "VacationHours": 45,
  "SickLeaveHours": 25
}
```

**How this employee appears in GSI1-EmployeeReports** (for H2 / H9 queries):

```json
{
  "GSI1PK": "PATH_PREFIX#1#45#892#",
  "GSI1SK": "EMPLOYEE#274",
  "PK": "EMPLOYEE#274",
  "SK": "METADATA",
  "EntityType": "Employee",
  "BusinessEntityID": 274,
  "JobTitle": "Sales Representative",
  "Path": "1#45#892#274",
  "ManagerID": 892,
  "CurrentDepartment": "Sales"
}
```

### 2.3 Manager (for upward traversal example)

```json
{
  "PK": "EMPLOYEE#892",
  "SK": "METADATA",
  "EntityType": "Employee",
  "BusinessEntityID": 892,
  "PersonID": 892,
  "JobTitle": "Sales Manager",
  "HireDate": "2014-06-01",
  "Path": "1#45#892",
  "PathPrefix": "1#45#",
  "ManagerID": 45,
  "CurrentDepartment": "Sales"
}
```

---

## 3. Cross-Domain Connections

These examples show how the two tables connect:

- SalesOrder (Core) → references `CustomerID` and `SalesPersonID`
- Employee (Party) → references `PersonID`
- Customer (Core) → references `PersonID` (for individual customers)

This allows efficient single-table queries within each table while using simple ID references across tables when needed.

---

## 4. Notes

- All date values use ISO 8601 format for easy sorting.
- Denormalized names are captured at write time.
- GSI key attributes are only present on items that participate in that GSI.
- These examples are realistic but not exhaustive — they focus on the highest-value patterns.

---

**Next**

Would you like me to:

- Add more sample items (e.g., a full Customer 360 view, deeper BOM tree, work order + routing)?
- Move on to .NET data access examples for the top patterns?
- Work on the data loading strategy from the AdventureWorks CSVs?

Just let me know.