using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Avw.DualWrite.Abstractions;
using Avw.DualWrite.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Avw.DualWrite.Implementations;

/// <summary>
/// Concrete dual-write implementation for SalesOrder (header + lines).
/// 
/// Demonstrates:
/// - Writing to legacy SQL via abstraction
/// - Writing to DynamoDB using TransactWriteItems (strong consistency)
/// - Writing a GSI1 summary item (as shown in docs/14 S8 example)
/// - Basic idempotency via CorrelationId
/// 
/// References:
/// - docs/14-dotnet-examples.md (S8 Create Order with TransactWriteItems)
/// - docs/12-single-table-design-v1.md (Locked write patterns)
/// </summary>
public class SalesOrderDualWriteRepository : IDualWriteRepository<SalesOrder>
{
    private readonly ILegacyOrderRepository _legacyRepository;
    private readonly AmazonDynamoDBClient _dynamoClient;
    private readonly string _coreTableName;

    public SalesOrderDualWriteRepository(
        ILegacyOrderRepository legacyRepository,
        AmazonDynamoDBClient dynamoClient,
        string coreTableName)
    {
        _legacyRepository = legacyRepository;
        _dynamoClient = dynamoClient;
        _coreTableName = coreTableName;
    }

    public async Task WriteAsync(SalesOrder order, IDualWriteContext context)
    {
        if (!context.IsDualWriteEnabled)
        {
            await _legacyRepository.SaveOrderAsync(order);
            return;
        }

        // === 1. Build DynamoDB items ===
        var headerItem = BuildOrderHeaderItem(order, context.CorrelationId);
        var lineItems = BuildOrderLineItems(order);
        var customerSummaryItem = BuildCustomerSummaryItem(order, context.CorrelationId);

        var transactItems = new List<TransactWriteItem>
        {
            BuildPutTransactItem(headerItem),
            BuildPutTransactItem(customerSummaryItem)
        };

        foreach (var line in lineItems)
            transactItems.Add(BuildPutTransactItem(line));

        // === 2. Execute strong-consistent DynamoDB write first ===
        var transactRequest = new TransactWriteItemsRequest
        {
            TransactItems = transactItems,
            ClientRequestToken = context.CorrelationId // Idempotency token
        };

        await _dynamoClient.TransactWriteItemsAsync(transactRequest);

        // === 3. Write to legacy (after DynamoDB succeeds) ===
        // In a more robust implementation you would add compensation logic here
        // (e.g. outbox pattern, saga, or retry queue if legacy write fails).
        await _legacyRepository.SaveOrderAsync(order);
    }

    public async Task WriteManyAsync(IEnumerable<SalesOrder> orders, IDualWriteContext context)
    {
        foreach (var order in orders)
        {
            await WriteAsync(order, context);
        }
    }

    // ============================================
    // Item Builders (following docs/14 patterns)
    // ============================================

    private Dictionary<string, AttributeValue> BuildOrderHeaderItem(SalesOrder order, string correlationId)
    {
        return new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"ORDER#{order.SalesOrderID}" },
            ["SK"] = new AttributeValue { S = "METADATA" },
            ["EntityType"] = new AttributeValue { S = "SalesOrder" },
            ["SalesOrderID"] = new AttributeValue { N = order.SalesOrderID.ToString() },
            ["CustomerID"] = new AttributeValue { N = order.CustomerID.ToString() },
            ["CustomerName"] = new AttributeValue { S = order.CustomerName ?? "" },
            ["OrderDate"] = new AttributeValue { S = order.OrderDate.ToString("o") },
            ["TotalDue"] = new AttributeValue { N = order.TotalDue.ToString() },
            ["CorrelationId"] = new AttributeValue { S = correlationId }
        };
    }

    private List<Dictionary<string, AttributeValue>> BuildOrderLineItems(SalesOrder order)
    {
        var lines = new List<Dictionary<string, AttributeValue>>();

        foreach (var line in order.Lines)
        {
            lines.Add(new Dictionary<string, AttributeValue>
            {
                ["PK"] = new AttributeValue { S = $"ORDER#{order.SalesOrderID}" },
                ["SK"] = new AttributeValue { S = $"LINE#{line.SalesOrderDetailID}" },
                ["EntityType"] = new AttributeValue { S = "SalesOrderLine" },
                ["SalesOrderDetailID"] = new AttributeValue { N = line.SalesOrderDetailID.ToString() },
                ["ProductID"] = new AttributeValue { N = line.ProductID.ToString() },
                ["ProductName"] = new AttributeValue { S = line.ProductName ?? "" },
                ["OrderQty"] = new AttributeValue { N = line.OrderQty.ToString() },
                ["LineTotal"] = new AttributeValue { N = line.LineTotal.ToString() }
            });
        }

        return lines;
    }

    /// <summary>
    /// GSI1 summary item for efficient customer order history queries (S2 pattern).
    /// Written in the same transaction for strong consistency.
    /// </summary>
    private Dictionary<string, AttributeValue> BuildCustomerSummaryItem(SalesOrder order, string correlationId)
    {
        return new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"ORDER#{order.SalesOrderID}" },
            ["SK"] = new AttributeValue { S = "METADATA" },
            ["GSI1PK"] = new AttributeValue { S = $"CUSTOMER#{order.CustomerID}" },
            ["GSI1SK"] = new AttributeValue { S = $"ORDER#{order.OrderDate:yyyy-MM-dd}#{order.SalesOrderID}" },
            ["EntityType"] = new AttributeValue { S = "SalesOrder" },
            ["SalesOrderID"] = new AttributeValue { N = order.SalesOrderID.ToString() },
            ["CustomerName"] = new AttributeValue { S = order.CustomerName ?? "" },
            ["TotalDue"] = new AttributeValue { N = order.TotalDue.ToString() },
            ["CorrelationId"] = new AttributeValue { S = correlationId }
        };
    }

    private TransactWriteItem BuildPutTransactItem(Dictionary<string, AttributeValue> item)
    {
        return new TransactWriteItem
        {
            Put = new Put
            {
                TableName = _coreTableName,
                Item = item
            }
        };
    }
}
