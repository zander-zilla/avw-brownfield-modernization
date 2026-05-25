# .NET Data Access Examples (v1 Design)

**Purpose**: Practical C# examples using the AWS SDK for .NET (v3) against the two-table v1 design.  
**Date**: 2026-05-24

These examples assume you are using:
- `Amazon.DynamoDBv2` NuGet package
- The low-level client (`AmazonDynamoDBClient`) for maximum control (recommended for single-table designs)
- .NET 8+

---

## 1. Configuration / Client Setup

```csharp
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

var client = new AmazonDynamoDBClient(RegionEndpoint.USEast1);

// Table names
const string CoreTable = "AdventureWorks-Core";
const string PartyTable = "AdventureWorks-Party";
```

---

## 2. Sales Patterns

### S1 – Get Full Order Details (Header + Lines)

```csharp
public async Task<SalesOrder> GetOrderAsync(int salesOrderId)
{
    var request = new QueryRequest
    {
        TableName = CoreTable,
        KeyConditionExpression = "PK = :pk",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"ORDER#{salesOrderId}" } }
        },
        ScanIndexForward = true
    };

    var response = await client.QueryAsync(request);

    var order = new SalesOrder();
    var lines = new List<SalesOrderLine>();

    foreach (var item in response.Items)
    {
        var sk = item["SK"].S;

        if (sk == "METADATA")
        {
            order = MapToSalesOrder(item);
        }
        else if (sk.StartsWith("LINE#"))
        {
            lines.Add(MapToSalesOrderLine(item));
        }
    }

    order.Lines = lines;
    return order;
}
```

---

### S2 – Customer Order History (with pagination)

```csharp
public async Task<(List<SalesOrderSummary> Orders, string? LastEvaluatedKey)> 
    GetCustomerOrdersAsync(int customerId, int limit = 20, string? exclusiveStartKey = null)
{
    var request = new QueryRequest
    {
        TableName = CoreTable,
        IndexName = "GSI1-CustomerOrders",
        KeyConditionExpression = "GSI1PK = :pk",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"CUSTOMER#{customerId}" } }
        },
        Limit = limit,
        ScanIndexForward = false  // newest first
    };

    if (!string.IsNullOrEmpty(exclusiveStartKey))
    {
        request.ExclusiveStartKey = new Dictionary<string, AttributeValue>
        {
            { "GSI1PK", new AttributeValue { S = $"CUSTOMER#{customerId}" } },
            { "GSI1SK", new AttributeValue { S = exclusiveStartKey } }
        };
    }

    var response = await client.QueryAsync(request);

    var orders = response.Items
        .Select(MapToSalesOrderSummary)
        .ToList();

    string? nextKey = response.LastEvaluatedKey?.ContainsKey("GSI1SK") == true 
        ? response.LastEvaluatedKey["GSI1SK"].S 
        : null;

    return (orders, nextKey);
}
```

---

### S8 – Create New Sales Order (using Transaction)

```csharp
public async Task CreateOrderAsync(SalesOrder order)
{
    var transactItems = new List<TransactWriteItem>();

    // Header
    transactItems.Add(new TransactWriteItem
    {
        Put = new Put
        {
            TableName = CoreTable,
            Item = new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"ORDER#{order.SalesOrderID}" },
                ["SK"] = new AttributeValue { S = "METADATA" },
                ["EntityType"] = new AttributeValue { S = "SalesOrder" },
                ["CustomerName"] = new AttributeValue { S = order.CustomerName },
                ["SalesPersonName"] = new AttributeValue { S = order.SalesPersonName },
                // ... other fields
            }
        }
    });

    // Lines + GSI1 summary item
    foreach (var line in order.Lines)
    {
        transactItems.Add(new TransactWriteItem
        {
            Put = new Put
            {
                TableName = CoreTable,
                Item = new Dictionary<string, AttributeValue>
                {
                    ["PK"] = new AttributeValue { S = $"ORDER#{order.SalesOrderID}" },
                    ["SK"] = new AttributeValue { S = $"LINE#{line.SalesOrderDetailID}" },
                    ["EntityType"] = new AttributeValue { S = "SalesOrderLine" },
                    ["ProductName"] = new AttributeValue { S = line.ProductName },
                    // ...
                }
            }
        });
    }

    // Lightweight item for GSI1 (Customer Order History) - strong consistency
    transactItems.Add(new TransactWriteItem
    {
        Put = new Put
        {
            TableName = CoreTable,
            Item = new Dictionary<string, AttributeValue>
            {
                ["GSI1PK"] = new AttributeValue { S = $"CUSTOMER#{order.CustomerID}" },
                ["GSI1SK"] = new AttributeValue { S = $"ORDER#{order.OrderDate:yyyy-MM-dd}#{order.SalesOrderID}" },
                ["PK"] = new AttributeValue { S = $"ORDER#{order.SalesOrderID}" },
                ["SK"] = new AttributeValue { S = "METADATA" },
                ["TotalDue"] = new AttributeValue { N = order.TotalDue.ToString() },
                ["Status"] = new AttributeValue { N = order.Status.ToString() },
                // ... minimal fields needed for history view
            }
        }
    });

    await client.TransactWriteItemsAsync(new TransactWriteItemsRequest
    {
        TransactItems = transactItems
    });
}
```

---

## 3. Employee Hierarchy Examples

### H2 – Get All Reports for a Manager (Downward)

```csharp
public async Task<List<Employee>> GetAllReportsAsync(int managerEmployeeId)
{
    // First get the employee's PathPrefix
    var employee = await GetEmployeeAsync(managerEmployeeId);
    if (employee == null) return new List<Employee>();

    var request = new QueryRequest
    {
        TableName = PartyTable,
        IndexName = "GSI1-EmployeeReports",
        KeyConditionExpression = "GSI1PK = :pk AND begins_with(GSI1SK, :prefix)",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"PATH_PREFIX#{employee.PathPrefix}" } },
            { ":prefix", new AttributeValue { S = "EMPLOYEE#" } }
        }
    };

    var response = await client.QueryAsync(request);
    return response.Items.Select(MapToEmployee).ToList();
}
```

### H1 – Get Management Chain (Upward)

```csharp
public async Task<List<Employee>> GetManagementChainAsync(int employeeId)
{
    var employee = await GetEmployeeAsync(employeeId);
    if (employee?.Path == null) return new List<Employee>();

    var ids = employee.Path.Split('#')
        .Where(x => !string.IsNullOrEmpty(x))
        .Select(int.Parse)
        .ToList();

    var keys = ids
        .Where(id => id != employeeId) // exclude self
        .Select(id => new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"EMPLOYEE#{id}" },
            ["SK"] = new AttributeValue { S = "METADATA" }
        })
        .ToList();

    if (!keys.Any()) return new List<Employee>();

    var response = await client.BatchGetItemAsync(new BatchGetItemRequest
    {
        RequestItems = new Dictionary<string, KeysAndAttributes>
        {
            [PartyTable] = new KeysAndAttributes { Keys = keys }
        }
    });

    return response.Responses[PartyTable]
        .Select(MapToEmployee)
        .OrderBy(e => e.Path?.Split('#').Length) // root first
        .ToList();
}
```

---

## 4. Notes & Best Practices

- Use the low-level client for single-table designs (more control over keys and expressions).
- Consider creating thin repository or "Document" classes per major access pattern rather than one giant repository.
- For transactions, always keep the number of items well under the 100-item limit.
- Cache frequently accessed reference data (Products, Territories, etc.) in memory or a distributed cache.

---

**Next**

Would you like me to continue with:

- More .NET examples (e.g., full repository pattern, pagination helper, update patterns)?
- The **Data Loading Strategy** document (how to transform the existing AdventureWorks CSVs)?
- Something else?

Just let me know.