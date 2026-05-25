# Sales Domain – Write Patterns & Data Consistency

**Status**: First Cut  
**Date**: 2026-05-24

---

## Purpose

So far we have focused heavily on **read** access patterns. This document shifts focus to **writes** — specifically how we will create and update data while maintaining the denormalized fields and Global Secondary Indexes in our design.

This is one of the most important (and often underestimated) parts of single-table DynamoDB design.

---

## Core Write Challenges in Our Current Design

Our design relies on denormalization and GSIs, which creates write complexity:

1. **Denormalized fields** on SalesOrder items:
   - `CustomerName`
   - `SalesPersonName`
   - `TerritoryName`
   - `ProductName` / `ProductNumber` (on each line item)

2. **GSI population**:
   - GSI1 (Customer Order History)
   - GSI2 (SalesPerson Activity)

3. **Consistency expectations**:
   - Some data (e.g. order status) needs to be strongly consistent.
   - Denormalized names and historical GSI entries can often be eventually consistent.

---

## 1. Creating a New Sales Order (S8)

This is the most important write pattern.

### Recommended Approach: Transaction + Direct Writes

```python
# Pseudocode (adaptable to .NET SDK)

transact_items = [
    # 1. Write the SalesOrder header
    {
        "Put": {
            "TableName": "AdventureWorks-Sales",
            "Item": {
                "PK": "ORDER#98765",
                "SK": "METADATA",
                "EntityType": "SalesOrder",
                "CustomerName": "John Smith",           # fetched before transaction
                "SalesPersonName": "Linda Mitchell",    # fetched before transaction
                "TerritoryName": "Canada",
                ...
            }
        }
    },
    # 2. Write all line items (with product info denormalized)
    {
        "Put": { ... line 1 with ProductName ... },
        "Put": { ... line 2 with ProductName ... },
    },
    # 3. (Optional but recommended) Write a lightweight "order summary" item for GSI1
    {
        "Put": {
            "TableName": "AdventureWorks-Sales",
            "Item": {
                "GSI1PK": "CUSTOMER#12345",
                "GSI1SK": "ORDER#2025-04-12#98765",
                "PK": "ORDER#98765",
                "SK": "METADATA",
                "TotalDue": 2450.75,
                "OrderDate": "...",
                "Status": 1,
                ...
            }
        }
    }
]

dynamodb.transact_write_items(TransactItems=transact_items)
```

### Why this approach?

- **Atomicity**: The entire order (header + lines) succeeds or fails together.
- **GSI1 population**: By writing a duplicate lightweight item under the customer’s key, we guarantee the order appears in the customer’s history immediately (strong consistency for GSI1 reads).
- **Denormalization**: We fetch the current names (Customer, SalesPerson, Product, Territory) **before** the transaction and write them in.

**Trade-offs**:
- More data written per order (acceptable for this domain).
- Requires reading current name values before the write (usually from cache or a fast lookup).

---

## 2. Alternative Write Strategies

### Option B: Use DynamoDB Streams + Lambda (Eventual Consistency)

- Write only the main order items (header + lines).
- A Lambda function triggered by Streams reads the new order and:
  - Writes the GSI1 summary item for the customer.
  - Updates any denormalized data elsewhere if needed.

**Pros**:
- Simpler transaction (smaller).
- Easier to evolve over time.

**Cons**:
- Eventual consistency on GSI1 (customer order history may be briefly out of date).
- More operational complexity (Lambda, error handling, retries).

**When to consider**: If write throughput becomes very high or we want maximum decoupling.

---

### Option C: Application-Level Dual Writes (Not Recommended)

Writing to both the main table and GSI keys directly from the application without transactions.

**Avoid** this pattern unless you have very strong retry and idempotency logic. It is error-prone.

---

## 3. Updating an Existing Order

Common updates:
- Change order status
- Update shipping information
- Add tracking numbers to line items

### Recommended Pattern

```python
# Simple update to header
dynamodb.update_item(
    TableName="AdventureWorks-Sales",
    Key={"PK": "ORDER#98765", "SK": "METADATA"},
    UpdateExpression="SET #status = :newStatus, ShipDate = :shipDate, UpdatedAt = :now",
    ExpressionAttributeNames={"#status": "Status"},
    ExpressionAttributeValues={":newStatus": 3, ":shipDate": "...", ":now": "..."}
)
```

**Considerations**:
- If we are heavily denormalizing order data into other places (e.g. customer recent orders list), we may need to update those as well.
- For most status/shipping updates, updating just the main header item is sufficient.

---

## 4. Maintaining Denormalized Data Over Time

Names (Customer, Product, SalesPerson, Territory) can change.

### Recommended Strategy (Pragmatic)

1. **At write time**: Capture the current values (as shown in the create order example).
2. **Accept eventual drift**: If a customer changes their name or a product is renamed, existing orders keep the historical name at the time of the order. This is usually desirable for financial and audit reasons.
3. **Only update denormalized fields** when it is truly necessary (rare for names).

This is generally the cleanest and most common approach in real DynamoDB systems.

---

## 5. Current Recommendation Summary

| Write Scenario                  | Recommended Approach                     | Consistency for GSI1 | Operational Complexity |
|--------------------------------|------------------------------------------|----------------------|------------------------|
| Create new order               | Transaction + pre-fetched names          | Strong               | Medium                 |
| Update order status/shipping   | Single `UpdateItem` on header            | N/A                  | Low                    |
| Maintaining GSI1 history       | Write summary item in same transaction   | Strong               | Medium                 |
| Long-term name changes         | Leave historical orders as-is            | N/A                  | Low                    |

**Alternative (if we want simpler writes)**: Switch to Streams + Lambda for GSI population and accept eventual consistency on customer order history.

---

## Open Decisions

1. **Strong vs Eventual consistency on GSI1**
   - Current recommendation: Strong (write the summary item in the transaction)
   - Alternative: Eventual (use Streams)

2. **How much denormalization maintenance are we willing to do on writes?**
   - Current recommendation: Capture at write time, rarely update later.

3. **Do we want to maintain any aggregate values** (e.g. Customer Total Orders YTD) as separate items?

---

## Next Steps

Possible directions from here:

- Produce a detailed **write implementation guide** (with .NET SDK examples)
- Design how the **Employee** and **Person** hierarchy will layer on top of this table
- Start looking at analytics/export patterns from this single table
- Anything else you want to explore

---

**Your turn.**

You can say things like:
- “Keep going”
- “Focus on write implementation with .NET examples”
- “Let’s start layering the Employee domain on top”
- “I’m concerned about write complexity — let’s simplify”
- Any other direction

What would you like to do next?