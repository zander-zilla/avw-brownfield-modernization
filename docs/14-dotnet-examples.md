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

## 4. Production / BOM Examples

> **Important**: The current BOM design (as of June 2026) uses a pragmatic approach:
> - GSI6 only contains **currently active** relationships (`EndDate IS NULL`).
> - Historical "as of" explosions use the base table + application-side date filtering.
> See `docs/10-production-bom-modeling.md` and `docs/16-bom-improvement-roadmap.md` for details.

### P1 – Current BOM Explosion (using GSI6)

```csharp
public async Task<List<BomComponent>> GetCurrentBomExplosionAsync(int productAssemblyId)
{
    // Step 1: Get the assembly's PathPrefix (from the Product or a cached reference)
    // For simplicity we assume we already know or can look up the PathPrefix for this product.

    var request = new QueryRequest
    {
        TableName = CoreTable,
        IndexName = "GSI6-ActiveBOM",
        KeyConditionExpression = "GSI6PK = :pk AND begins_with(GSI6SK, :prefix)",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"PATH_PREFIX#{productAssemblyId}#" } },
            { ":prefix", new AttributeValue { S = "BOM#" } }
        },
        ScanIndexForward = true
    };

    var response = await client.QueryAsync(request);

    return response.Items
        .Select(MapToBomComponent)
        .OrderBy(c => c.BomLevel)
        .ThenBy(c => c.ComponentId)
        .ToList();
}
```

### P1 – Historical "As Of" BOM Explosion

```csharp
public async Task<List<BomComponent>> GetBomAsOfAsync(int productAssemblyId, DateTime checkDate)
{
    // Query the full history for this assembly from the base table
    var request = new QueryRequest
    {
        TableName = CoreTable,
        KeyConditionExpression = "PK = :pk AND begins_with(SK, :skPrefix)",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"PRODUCT#{productAssemblyId}" } },
            { ":skPrefix", new AttributeValue { S = "BOM#" } }
        }
    };

    var response = await client.QueryAsync(request);

    var checkDateStr = checkDate.ToString("yyyy-MM-dd");

    return response.Items
        .Where(item =>
        {
            var start = item["StartDate"].S;
            var endAttr = item.TryGetValue("EndDate", out var e) ? e.S : null;

            // Active on checkDate if: StartDate <= checkDate AND (no EndDate OR EndDate > checkDate)
            return string.Compare(start, checkDateStr) <= 0 &&
                   (endAttr == null || string.Compare(endAttr, checkDateStr) > 0);
        })
        .Select(MapToBomComponent)
        .OrderBy(c => c.BomLevel)
        .ThenBy(c => c.ComponentId)
        .ToList();
}
```

### P2 – Reverse Where-Used using GSI7 (Recommended)

Now that GSI7-BomWhereUsed is implemented, this is the proper and efficient way to answer “which assemblies use this component?”

```csharp
public async Task<List<BomUsage>> GetWhereUsedAsync(int componentId, DateTime? asOf = null)
{
    var request = new QueryRequest
    {
        TableName = CoreTable,
        IndexName = "GSI7-BomWhereUsed",
        KeyConditionExpression = "GSI7PK = :pk",
        ExpressionAttributeValues = new Dictionary<string, AttributeValue>
        {
            { ":pk", new AttributeValue { S = $"COMPONENT#{componentId}" } }
        }
    };

    var response = await client.QueryAsync(request);

    var results = response.Items
        .Select(MapToBomUsage)
        .ToList();

    if (asOf.HasValue)
    {
        var checkStr = asOf.Value.ToString("yyyy-MM-dd");
        results = results
            .Where(u =>
                string.Compare(u.StartDate, checkStr) <= 0 &&
                (u.EndDate == null || string.Compare(u.EndDate, checkStr) > 0))
            .ToList();
    }

    return results;
}
```

### Helper Mapper Methods (BOM)

```csharp
private static BomComponent MapToBomComponent(Dictionary<string, AttributeValue> item)
{
    return new BomComponent
    {
        ComponentId = int.Parse(item["ComponentID"].N),
        ProductAssemblyId = item.TryGetValue("ProductAssemblyID", out var pa) && !pa.NULL 
            ? int.Parse(pa.N) : (int?)null,
        StartDate = item["StartDate"].S,
        EndDate = item.TryGetValue("EndDate", out var ed) && !ed.NULL ? ed.S : null,
        PerAssemblyQty = decimal.Parse(item["PerAssemblyQty"].N),
        BomLevel = short.Parse(item["BOMLevel"].N),
        UnitMeasureCode = item["UnitMeasureCode"].S,
        Path = item.TryGetValue("Path", out var p) ? p.S : null
    };
}

private static BomUsage MapToBomUsage(Dictionary<string, AttributeValue> item)
{
    return new BomUsage
    {
        AssemblyId = int.Parse(item["ProductAssemblyID"].N),
        ComponentId = int.Parse(item["ComponentID"].N),
        StartDate = item["StartDate"].S,
        EndDate = item.TryGetValue("EndDate", out var ed) && !ed.NULL ? ed.S : null,
        PerAssemblyQty = decimal.Parse(item["PerAssemblyQty"].N),
        BomLevel = short.Parse(item["BOMLevel"].N)
    };
}
```

### Example Model Classes

```csharp
public class BomComponent
{
    public int ComponentId { get; set; }
    public int? ProductAssemblyId { get; set; }
    public string StartDate { get; set; } = "";
    public string? EndDate { get; set; }
    public decimal PerAssemblyQty { get; set; }
    public short BomLevel { get; set; }
    public string UnitMeasureCode { get; set; } = "";
    public string? Path { get; set; }
}

public class BomUsage
{
    public int AssemblyId { get; set; }
    public int ComponentId { get; set; }
    public string StartDate { get; set; } = "";
    public string? EndDate { get; set; }
    public decimal PerAssemblyQty { get; set; }
    public short BomLevel { get; set; }
}
```

---

## 5. Notes & Best Practices

- Use the low-level client for single-table designs (more control over keys and expressions).
- Consider creating thin repository or "Document" classes per major access pattern rather than one giant repository.
- For transactions, always keep the number of items well under the 100-item limit.
- Cache frequently accessed reference data (Products, Territories, etc.) in memory or a distributed cache.
- **BOM-specific**: Always be explicit about whether you are querying "current" state (GSI6) or a historical point-in-time (base table + date filter).

---

**Status**: Actively expanding based on the BOM Improvement Roadmap (`docs/16-bom-improvement-roadmap.md`).

Completed in recent work:
- GSI6 + GSI7 infrastructure (CDK + loader population + backfill)
- Enhanced validation for BOM indexes
- Initial + improved BOM query examples (current, historical, and GSI7 reverse where-used)

Next high-value items on the roadmap:
- Document BOM change write patterns (3.1)
- Performance & cost baseline for BOM queries (4.2)
- More examples (Work Orders, Inventory, cost roll-ups)

Let me know which one to tackle next.