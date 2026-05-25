# Sales Domain – DynamoDB Table Design (First Cut)

**Status**: Working Draft  
**Date**: 2026-05-24  
**Based on**: Entity Chart + Access Pattern Mapping

---

## Table Overview

**Table Name Suggestion**: `AdventureWorks-Sales`

This is a single-table design that will eventually hold Sales + other domains. For now we are focusing only on the Sales domain needs.

### Primary Key

- **Partition Key (PK)**: `String`
- **Sort Key (SK)**: `String`

### Core Entity Prefixes Used

| Prefix             | Entity              | Example PK                  |
|--------------------|---------------------|-----------------------------|
| `PERSON#`          | Person              | `PERSON#12345`              |
| `CUSTOMER#`        | Customer            | `CUSTOMER#67890`            |
| `ORDER#`           | Sales Order         | `ORDER#98765`               |
| `PRODUCT#`         | Product             | `PRODUCT#45678`             |
| `SALESPERSON#`     | SalesPerson         | `SALESPERSON#11223`         |
| `TERRITORY#`       | Sales Territory     | `TERRITORY#33445`           |
| `ADDRESS#`         | Address             | `ADDRESS#77889`             |

---

## Base Table – Key Attributes

### Common Attributes (present on most items)

| Attribute Name     | Type   | Description                                      | Notes |
|--------------------|--------|--------------------------------------------------|-------|
| PK                 | String | Partition key                                    | Always present |
| SK                 | String | Sort key                                         | Always present |
| EntityType         | String | e.g. "SalesOrder", "SalesOrderLine", "Customer"  | Very useful for filtering and analytics |
| CreatedAt          | String | ISO timestamp                                    | Good practice |
| UpdatedAt          | String | ISO timestamp                                    | Good practice |

### SalesOrder (Header) Attributes

```json
{
  "PK": "ORDER#98765",
  "SK": "METADATA",
  "EntityType": "SalesOrder",
  "SalesOrderID": 98765,
  "OrderDate": "2025-04-12T10:30:00Z",
  "Status": 5,
  "OnlineOrderFlag": true,
  "CustomerID": 12345,
  "CustomerName": "John Smith",           // Denormalized
  "SalesPersonID": 274,
  "SalesPersonName": "Linda Mitchell",    // Denormalized
  "TerritoryID": 6,
  "TerritoryName": "Canada",              // Denormalized
  "TotalDue": 2450.75,
  "SubTotal": 2195.00,
  "TaxAmt": 175.60,
  "Freight": 80.15,
  "ShipToAddressID": 1456,
  "BillToAddressID": 1456
}
```

### SalesOrderLine Attributes

```json
{
  "PK": "ORDER#98765",
  "SK": "LINE#1",
  "EntityType": "SalesOrderLine",
  "SalesOrderDetailID": 1,
  "ProductID": 771,
  "ProductName": "Mountain-100 Silver, 38",   // Denormalized
  "ProductNumber": "BK-M82S-38",
  "OrderQty": 1,
  "UnitPrice": 3399.99,
  "UnitPriceDiscount": 0.00,
  "LineTotal": 3399.99,
  "SpecialOfferID": 1
}
```

### Customer Item

```json
{
  "PK": "CUSTOMER#12345",
  "SK": "METADATA",
  "EntityType": "Customer",
  "CustomerID": 12345,
  "AccountNumber": "AW00012345",
  "PersonID": 17893,                    // Links to Person
  "StoreID": null,
  "TerritoryID": 6,
  "TerritoryName": "Canada"             // Denormalized
}
```

### Person Item (Rich version)

```json
{
  "PK": "PERSON#17893",
  "SK": "METADATA",
  "EntityType": "Person",
  "BusinessEntityID": 17893,
  "PersonType": "IN",
  "FirstName": "John",
  "LastName": "Smith",
  "EmailPromotion": 1,
  "PrimaryEmail": "john.smith@email.com",   // Denormalized / extracted
  "PrimaryPhone": "555-123-4567"
}
```

---

## Global Secondary Indexes

### GSI1 – Customer Order History

**Purpose**: Efficiently retrieve all orders for a customer (S2, S7).

- **Index Name**: `GSI1-CustomerOrders`
- **Partition Key (GSI1PK)**: `String` → `CUSTOMER#<CustomerID>`
- **Sort Key (GSI1SK)**: `String` → `ORDER#<OrderDate>#<SalesOrderID>`
- **Projection**: `ALL` (recommended for now) or specific attributes if we want to optimize cost later.

**Example GSI1 item** (this is the same SalesOrder item, just appearing under a different key in the index):

```json
{
  "GSI1PK": "CUSTOMER#12345",
  "GSI1SK": "ORDER#2025-04-12#98765",
  "PK": "ORDER#98765",
  "SK": "METADATA",
  ...
}
```

### GSI2 – SalesPerson Order Activity

**Purpose**: SalesPerson performance dashboards and recent activity (S3, S4, S11).

- **Index Name**: `GSI2-SalesPersonOrders`
- **Partition Key (GSI2PK)**: `String` → `SALESPERSON#<BusinessEntityID>`
- **Sort Key (GSI2SK)**: `String` → `ORDER#<OrderDate>#<SalesOrderID>`
- **Projection**: `ALL` (or selective later)

**Optional GSI3 (Territory)** – Only add if S5 (territory reporting) becomes important.

---

## Write Considerations

### Creating a New Order (S8)

Recommended approach:

1. Use `TransactWriteItems` to write:
   - SalesOrder header
   - All SalesOrderLine items
   - Optionally: A duplicate "order summary" item under GSI1 (for customer history)

2. Denormalized fields (CustomerName, ProductName, SalesPersonName, TerritoryName) should be populated at write time from the latest values.

**Trade-off**: 
- More data written per order (denormalization cost).
- Much faster and cheaper reads for the most common queries.

### Updating an Order

- Status changes, shipping info, etc. → Update the header item.
- If we denormalize order data elsewhere, we may need to update multiple items (eventual consistency is usually acceptable here).

---

## Current Recommendations Summary

| Area                        | Recommendation                          | Rationale |
|----------------------------|-----------------------------------------|---------|
| Order + Lines              | Item Collection (`ORDER#` PK)           | Best for S1 |
| Customer History           | GSI1 (Customer as PK)                   | Clean, efficient |
| SalesPerson queries        | GSI2                                    | Good for S3/S4/S11 |
| Denormalization level      | Medium (names + key fields on orders)   | Strong read performance win |
| GSI Projections            | Start with ALL                          | Simpler. Optimize later if cost becomes an issue |
| Territory queries (S5)     | Defer GSI3 for now                      | Lower priority |

---

## Open Decisions (Still Need Direction)

1. **GSI Projection Type**
   - ALL (simpler, more expensive)
   - KEYS_ONLY or INCLUDE specific attributes (cheaper, more complex)

2. **How aggressively to maintain denormalized data on writes**
   - Always update on every order?
   - Accept eventual consistency with periodic refresh?

3. **Whether to pre-create the GSI1 "order summary" item** at write time vs relying purely on the GSI projecting the main item.

4. **Do we want a third GSI for Territory** relatively early, or wait until we see real query volume?

---

**Next Step**

Please give any high-level direction on the above (or just say “keep going”).

I can next:
- Produce sample data load examples (JSON items)
- Start mapping the write patterns in more detail
- Begin considering how Employee / Person hierarchy will layer on top of this design
- Anything else you want to see

What would you like to do?