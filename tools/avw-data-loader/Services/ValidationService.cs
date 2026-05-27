using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AvwDataLoader.Services;

/// <summary>
/// Provides enhanced validation and reconciliation logic after loading data into DynamoDB.
/// 
/// Follows Phase 3 of the strategy in docs/15-data-loading-strategy.md:
/// - Compare row counts
/// - Spot-check high-value access patterns (S1, S2, H1/H2, P1, etc.)
/// - Better structured reporting
/// </summary>
public class ValidationService
{
    private readonly AmazonDynamoDBClient _client;
    private readonly string _coreTableName;
    private readonly string _partyTableName;

    private int _passed = 0;
    private int _failed = 0;
    private int _warnings = 0;

    public ValidationService(string region, string coreTableName, string partyTableName)
    {
        _client = new AmazonDynamoDBClient(Amazon.RegionEndpoint.GetBySystemName(region));
        _coreTableName = coreTableName;
        _partyTableName = partyTableName;
    }

    /// <summary>
    /// Runs a comprehensive set of validation checks with summary reporting.
    /// </summary>
    public async Task RunBasicValidationAsync()
    {
        Console.WriteLine("\n=== Running Enhanced Validation ===");

        _passed = 0;
        _failed = 0;
        _warnings = 0;

        await ValidateRowCountsAsync();
        await SpotCheckSalesOrderAsync(43659);           // Famous sample order (S1/S2)
        await SpotCheckEmployeeHierarchyAsync(274);      // Sample employee (H1/H2)
        await SpotCheckActiveBomAsync();
        await ValidateBomIndexesAsync();                 // New: GSI6 + GSI7 validation for BOM
        await SpotCheckProductInventoryAsync(771);       // Sample product (P4 via GSI4)
        await VerifyDenormalizedFieldsAsync();           // Advanced denormalization checks

        PrintSummary();
    }

    private void RecordPass(string message)
    {
        Console.WriteLine($"  ✅ {message}");
        _passed++;
    }

    private void RecordFail(string message)
    {
        Console.WriteLine($"  ❌ {message}");
        _failed++;
    }

    private void RecordWarning(string message)
    {
        Console.WriteLine($"  ⚠️  {message}");
        _warnings++;
    }

    /// <summary>
    /// Compares approximate row counts.
    /// </summary>
    public async Task ValidateRowCountsAsync()
    {
        Console.WriteLine("\n[Validation] Checking approximate row counts...");

        try
        {
            var coreCount = await GetApproximateItemCount(_coreTableName);
            var partyCount = await GetApproximateItemCount(_partyTableName);

            Console.WriteLine($"  AdventureWorks-Core  : ~{coreCount:N0} items");
            Console.WriteLine($"  AdventureWorks-Party : ~{partyCount:N0} items");

            // Very rough expectations based on AdventureWorks data size
            if (coreCount < 10000)
                RecordWarning("Core table item count looks low for a full AdventureWorks load.");
            else
                RecordPass("Core table has a reasonable number of items.");

            if (partyCount < 2000)
                RecordWarning("Party table item count looks low.");
            else
                RecordPass("Party table has a reasonable number of items.");
        }
        catch (Exception ex)
        {
            RecordFail($"Error getting row counts: {ex.Message}");
        }
    }

    private async Task<long> GetApproximateItemCount(string tableName)
    {
        var response = await _client.DescribeTableAsync(new DescribeTableRequest
        {
            TableName = tableName
        });

        return response.Table.ItemCount;
    }

    /// <summary>
    /// Spot-checks a known sales order (S1 + S2 pattern).
    /// </summary>
    public async Task SpotCheckSalesOrderAsync(int salesOrderId)
    {
        Console.WriteLine($"\n[Validation] Spot-checking SalesOrder #{salesOrderId} (S1/S2)...");

        try
        {
            // Main table lookup (S1 - fetch order + lines as item collection)
            var mainResponse = await _client.GetItemAsync(new GetItemRequest
            {
                TableName = _coreTableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    ["PK"] = new AttributeValue { S = $"ORDER#{salesOrderId}" },
                    ["SK"] = new AttributeValue { S = "METADATA" }
                }
            });

            if (mainResponse.Item == null || mainResponse.Item.Count == 0)
            {
                RecordFail($"Order #{salesOrderId} not found in main table.");
                return;
            }

            RecordPass($"Order #{salesOrderId} found in main table (S1).");

            // Verify it has lines
            var linesResponse = await _client.QueryAsync(new QueryRequest
            {
                TableName = _coreTableName,
                KeyConditionExpression = "PK = :pk AND begins_with(SK, :sk)",
                ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                {
                    [":pk"] = new AttributeValue { S = $"ORDER#{salesOrderId}" },
                    [":sk"] = new AttributeValue { S = "LINE#" }
                }
            });

            if (linesResponse.Items.Count > 0)
                RecordPass($"Order has {linesResponse.Items.Count} line items (S1 item collection).");
            else
                RecordWarning("Order has no line items.");

            // GSI1 lookup (S2 - Customer order history)
            var customerId = mainResponse.Item.GetValueOrDefault("CustomerID")?.N;
            if (!string.IsNullOrEmpty(customerId))
            {
                var gsiResponse = await _client.QueryAsync(new QueryRequest
                {
                    TableName = _coreTableName,
                    IndexName = "GSI1-CustomerOrders",
                    KeyConditionExpression = "GSI1PK = :pk AND begins_with(GSI1SK, :sk)",
                    ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                    {
                        [":pk"] = new AttributeValue { S = $"CUSTOMER#{customerId}" },
                        [":sk"] = new AttributeValue { S = "ORDER#" }
                    },
                    Limit = 10
                });

                var found = gsiResponse.Items.Any(i => i.GetValueOrDefault("SalesOrderID")?.N == salesOrderId.ToString());
                if (found)
                    RecordPass("Order reachable via GSI1-CustomerOrders (S2).");
                else
                    RecordFail("Order not found via GSI1-CustomerOrders (S2).");
            }
        }
        catch (Exception ex)
        {
            RecordFail($"Error during SalesOrder spot-check: {ex.Message}");
        }
    }

    /// <summary>
    /// Spot-checks an employee hierarchy (H1/H2 pattern).
    /// </summary>
    public async Task SpotCheckEmployeeHierarchyAsync(int employeeId)
    {
        Console.WriteLine($"\n[Validation] Spot-checking Employee #{employeeId} (H1/H2)...");

        try
        {
            var response = await _client.GetItemAsync(new GetItemRequest
            {
                TableName = _partyTableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    ["PK"] = new AttributeValue { S = $"EMPLOYEE#{employeeId}" },
                    ["SK"] = new AttributeValue { S = "METADATA" }
                }
            });

            if (response.Item == null || response.Item.Count == 0)
            {
                RecordFail($"Employee #{employeeId} not found.");
                return;
            }

            var path = response.Item.GetValueOrDefault("Path")?.S;
            var pathPrefix = response.Item.GetValueOrDefault("PathPrefix")?.S;

            RecordPass($"Employee found. Path={path}, PathPrefix={pathPrefix}");

            // GSI1 downward hierarchy check (H2)
            if (!string.IsNullOrEmpty(pathPrefix))
            {
                var gsiResponse = await _client.QueryAsync(new QueryRequest
                {
                    TableName = _partyTableName,
                    IndexName = "GSI1-EmployeeReports",
                    KeyConditionExpression = "GSI1PK = :pk",
                    ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                    {
                        [":pk"] = new AttributeValue { S = $"PATH_PREFIX#{pathPrefix}" }
                    },
                    Limit = 5
                });

                if (gsiResponse.Items.Count > 0)
                    RecordPass($"GSI1-EmployeeReports returned {gsiResponse.Items.Count} reports (H2 pattern).");
                else
                    RecordWarning("No direct reports found via GSI1 (may be a leaf node).");
            }
        }
        catch (Exception ex)
        {
            RecordFail($"Error during Employee spot-check: {ex.Message}");
        }
    }

    /// <summary>
    /// Spot-checks GSI6-ActiveBOM.
    /// </summary>
    public async Task SpotCheckActiveBomAsync()
    {
        Console.WriteLine("\n[Validation] Spot-checking GSI6-ActiveBOM (P1/P2)...");

        try
        {
            var response = await _client.QueryAsync(new QueryRequest
            {
                TableName = _coreTableName,
                IndexName = "GSI6-ActiveBOM",
                KeyConditionExpression = "GSI6PK = :pk",
                ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                {
                    [":pk"] = new AttributeValue { S = "PATH_PREFIX#771#" }
                },
                Limit = 5
            });

            if (response.Items.Count > 0)
                RecordPass($"GSI6-ActiveBOM returned {response.Items.Count} active relationships.");
            else
                RecordWarning("No active BOM relationships found via GSI6 (data may not be loaded or GSI6 not yet populated).");
        }
        catch (Exception ex)
        {
            RecordWarning($"GSI6 query failed (table/index may not exist or no matching data): {ex.Message}");
        }
    }

    /// <summary>
    /// Validates that GSI6 and GSI7 keys are correctly populated on BillOfMaterials items.
    /// Also performs a basic reverse where-used check via GSI7.
    /// </summary>
    public async Task ValidateBomIndexesAsync()
    {
        Console.WriteLine("\n[Validation] Validating BOM index keys (GSI6 + GSI7)...");

        try
        {
            // 1. Sample a known BOM item directly from the base table and check its GSI attributes
            var sampleResponse = await _client.GetItemAsync(new GetItemRequest
            {
                TableName = _coreTableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    ["PK"] = new AttributeValue { S = "PRODUCT#771" },
                    ["SK"] = new AttributeValue { S = "BOM#2024-01-01#772" }  // Example current BOM
                }
            });

            if (sampleResponse.Item != null && sampleResponse.Item.Count > 0)
            {
                bool hasGsi6 = sampleResponse.Item.ContainsKey("GSI6PK") && sampleResponse.Item.ContainsKey("GSI6SK");
                bool hasGsi7 = sampleResponse.Item.ContainsKey("GSI7PK") && sampleResponse.Item.ContainsKey("GSI7SK");

                if (hasGsi7)
                    RecordPass("Sample BOM item has GSI7 keys populated (reverse where-used).");
                else
                    RecordFail("Sample BOM item is missing GSI7 keys.");

                // GSI6 may legitimately be absent if the item is historical
                var endDate = sampleResponse.Item.GetValueOrDefault("EndDate")?.S;
                if (string.IsNullOrEmpty(endDate) && !hasGsi6)
                    RecordFail("Active BOM item is missing expected GSI6 keys.");
                else if (!string.IsNullOrEmpty(endDate) && hasGsi6)
                    RecordWarning("Historical BOM item unexpectedly has GSI6 keys.");
                else
                    RecordPass("GSI6 presence/absence is consistent with EndDate on sample item.");
            }
            else
            {
                RecordWarning("Could not find the sample BOM item (PRODUCT#771 + specific SK) for index validation.");
            }

            // 2. Basic reverse where-used test via GSI7 (P2 pattern)
            var reverseResponse = await _client.QueryAsync(new QueryRequest
            {
                TableName = _coreTableName,
                IndexName = "GSI7-BomWhereUsed",
                KeyConditionExpression = "GSI7PK = :pk",
                ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                {
                    [":pk"] = new AttributeValue { S = "COMPONENT#772" }
                },
                Limit = 5
            });

            if (reverseResponse.Items.Count > 0)
                RecordPass($"GSI7-BomWhereUsed returned {reverseResponse.Items.Count} assemblies using component 772 (P2).");
            else
                RecordWarning("No results from GSI7-BomWhereUsed for component 772 (may indicate missing GSI7 data).");
        }
        catch (Exception ex)
        {
            RecordWarning($"BOM index validation encountered an issue (indexes may not exist yet): {ex.Message}");
        }
    }

    /// <summary>
    /// Spot-checks Product Inventory via GSI4.
    /// </summary>
    public async Task SpotCheckProductInventoryAsync(int productId)
    {
        Console.WriteLine($"\n[Validation] Spot-checking Product #{productId} inventory (P4 via GSI4)...");

        try
        {
            var response = await _client.QueryAsync(new QueryRequest
            {
                TableName = _coreTableName,
                IndexName = "GSI4-ProductInventory",
                KeyConditionExpression = "GSI4PK = :pk",
                ExpressionAttributeValues = new Dictionary<string, AttributeValue>
                {
                    [":pk"] = new AttributeValue { S = $"PRODUCT#{productId}" }
                },
                Limit = 5
            });

            if (response.Items.Count > 0)
                RecordPass($"Product #{productId} has {response.Items.Count} inventory locations via GSI4.");
            else
                RecordWarning($"No inventory found for Product #{productId} via GSI4.");
        }
        catch (Exception ex)
        {
            RecordWarning($"GSI4 query failed: {ex.Message}");
        }
    }

    /// <summary>
    /// More advanced validation: verifies that key denormalized fields are populated with real-looking values
    /// (not placeholders like "Customer#12345").
    /// </summary>
    public async Task VerifyDenormalizedFieldsAsync()
    {
        Console.WriteLine("\n[Validation] Verifying denormalized fields (advanced)...");

        // Check a known order
        try
        {
            var orderResponse = await _client.GetItemAsync(new GetItemRequest
            {
                TableName = _coreTableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    ["PK"] = new AttributeValue { S = "ORDER#43659" },
                    ["SK"] = new AttributeValue { S = "METADATA" }
                }
            });

            if (orderResponse.Item != null && orderResponse.Item.Count > 0)
            {
                var customerName = orderResponse.Item.GetValueOrDefault("CustomerName")?.S;
                var salesPersonName = orderResponse.Item.GetValueOrDefault("SalesPersonName")?.S;
                var territoryName = orderResponse.Item.GetValueOrDefault("TerritoryName")?.S;

                if (!string.IsNullOrEmpty(customerName) && !customerName.StartsWith("Customer#"))
                    RecordPass("SalesOrder has real CustomerName (not placeholder).");
                else
                    RecordFail("SalesOrder CustomerName is missing or is a placeholder.");

                if (!string.IsNullOrEmpty(salesPersonName) && !salesPersonName.StartsWith("SalesPerson#"))
                    RecordPass("SalesOrder has real SalesPersonName.");
                else
                    RecordWarning("SalesOrder SalesPersonName may be a placeholder.");

                if (!string.IsNullOrEmpty(territoryName))
                    RecordPass("SalesOrder has TerritoryName populated.");
            }
        }
        catch (Exception ex)
        {
            RecordWarning($"Could not verify denormalized order fields: {ex.Message}");
        }

        // Check a known employee
        try
        {
            var empResponse = await _client.GetItemAsync(new GetItemRequest
            {
                TableName = _partyTableName,
                Key = new Dictionary<string, AttributeValue>
                {
                    ["PK"] = new AttributeValue { S = "EMPLOYEE#274" },
                    ["SK"] = new AttributeValue { S = "METADATA" }
                }
            });

            if (empResponse.Item != null)
            {
                var managerName = empResponse.Item.GetValueOrDefault("ManagerName")?.S;
                if (!string.IsNullOrEmpty(managerName) && !managerName.StartsWith("Employee#"))
                    RecordPass("Employee has real ManagerName populated.");
                else
                    RecordWarning("Employee ManagerName may be missing or placeholder.");
            }
        }
        catch (Exception ex)
        {
            RecordWarning($"Could not verify denormalized employee fields: {ex.Message}");
        }
    }

    private void PrintSummary()
    {
        Console.WriteLine("\n=== Validation Summary ===");
        Console.WriteLine($"  Passed   : {_passed}");
        Console.WriteLine($"  Failed   : {_failed}");
        Console.WriteLine($"  Warnings : {_warnings}");

        if (_failed == 0 && _warnings == 0)
            Console.WriteLine("\n🎉 All checks passed cleanly!");
        else if (_failed == 0)
            Console.WriteLine("\n✅ All critical checks passed (some warnings).");
        else
            Console.WriteLine($"\n⚠️  {_failed} check(s) failed. Review output above.");
    }
}
