using AvwDataLoader.Models;
using AvwDataLoader.Services;
using Amazon.DynamoDBv2.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AvwDataLoader.Loaders;

/// <summary>
/// Loads data into the AdventureWorks-Core table.
/// 
/// Follows the strategy in docs/15-data-loading-strategy.md.
/// Order: Reference data → Sales Orders (with heavy denormalization) → BOM → Inventory/WorkOrders
/// </summary>
public class CoreLoader
{
    private readonly string _sourcePath;
    private readonly DynamoDbWriter _writer;
    private readonly DenormalizationService _denormService;

    public CoreLoader(string sourcePath, DynamoDbWriter writer, DenormalizationService denormService)
    {
        _sourcePath = sourcePath;
        _writer = writer;
        _denormService = denormService;
    }

    public async Task LoadAsync(bool dryRun = false)
    {
        Console.WriteLine("\n=== Starting AdventureWorks-Core Load ===");

        if (dryRun)
            Console.WriteLine("[DRY RUN] Preparing data only — nothing will be written to DynamoDB.");

        // 1. Load reference data (critical for denormalization and GSI keys)
        var products = CsvReader.ReadRecords<Product>(System.IO.Path.Combine(_sourcePath, "Product.csv"));
        var customers = CsvReader.ReadRecords<Customer>(System.IO.Path.Combine(_sourcePath, "Customer.csv"));
        var salesPersons = CsvReader.ReadRecords<SalesPerson>(System.IO.Path.Combine(_sourcePath, "SalesPerson.csv"));
        var territories = CsvReader.ReadRecords<SalesTerritory>(System.IO.Path.Combine(_sourcePath, "SalesTerritory.csv"));
        var persons = CsvReader.ReadRecords<Person>(System.IO.Path.Combine(_sourcePath, "Person.csv"));

        Console.WriteLine($"Loaded reference data: {products.Count} products, {customers.Count} customers, {salesPersons.Count} sales persons, {territories.Count} territories, {persons.Count} persons.");

        // Build real denormalization dictionaries (joining where needed)
        var personNameLookup = persons.ToDictionary(p => p.BusinessEntityID, p => $"{p.FirstName} {p.LastName}".Trim());

        var customerNames = new Dictionary<int, string>();
        foreach (var c in customers)
        {
            if (c.PersonID.HasValue && personNameLookup.TryGetValue(c.PersonID.Value, out var name))
                customerNames[c.CustomerID] = name;
            else
                customerNames[c.CustomerID] = $"Customer#{c.CustomerID}";
        }

        var productNames = products.ToDictionary(p => p.ProductID, p => p.Name);
        var productNumbers = products.ToDictionary(p => p.ProductID, p => p.ProductNumber);

        var salesPersonNames = new Dictionary<int, string>();
        foreach (var sp in salesPersons)
        {
            if (personNameLookup.TryGetValue(sp.BusinessEntityID, out var name))
                salesPersonNames[sp.BusinessEntityID] = name;
            else
                salesPersonNames[sp.BusinessEntityID] = $"SalesPerson#{sp.BusinessEntityID}";
        }

        var territoryNames = territories.ToDictionary(t => t.TerritoryID, t => t.Name);

        var employeeNames = new Dictionary<int, string>(); // Can be populated from Party side if needed

        _denormService.LoadReferenceData(customerNames, productNames, productNumbers, salesPersonNames, territoryNames, employeeNames);

        // 2. Load SalesOrderHeader + Detail (the heart of Core)
        var orderHeaders = CsvReader.ReadRecords<SalesOrderHeader>(System.IO.Path.Combine(_sourcePath, "SalesOrderHeader.csv"));
        var orderDetails = CsvReader.ReadRecords<SalesOrderDetail>(System.IO.Path.Combine(_sourcePath, "SalesOrderDetail.csv"));

        Console.WriteLine($"Loaded {orderHeaders.Count} order headers and {orderDetails.Count} order details.");

        var coreItems = new List<Dictionary<string, AttributeValue>>();

        // Convert SalesOrderHeaders (with denormalization + GSI keys)
        foreach (var header in orderHeaders)
        {
            var item = ToDynamoItem(header);
            _denormService.EnrichSalesOrder(item);
            AddGsiKeysForSalesOrder(item, header);
            coreItems.Add(item);
        }

        // Convert SalesOrderDetails (with denormalization)
        foreach (var detail in orderDetails)
        {
            var item = ToDynamoItem(detail);
            _denormService.EnrichSalesOrderLine(item);
            coreItems.Add(item);
        }

        // 3. Load BillOfMaterials (with structural path building + GSI6/GSI7 population)
        var boms = CsvReader.ReadRecords<BillOfMaterials>(System.IO.Path.Combine(_sourcePath, "BillOfMaterials.csv"));
        Console.WriteLine($"Loaded {boms.Count} BillOfMaterials records.");

        // Build best-effort structural paths (see HierarchyBuilder for important temporal limitations)
        HierarchyBuilder.BuildBomPaths(boms);

        int bomProcessed = 0;
        foreach (var bom in boms)
        {
            var item = ToDynamoItem(bom);
            _denormService.EnrichBillOfMaterials(item);
            coreItems.Add(item);

            bomProcessed++;
            if (bomProcessed % 500 == 0 || bomProcessed == boms.Count)
            {
                Console.WriteLine($"  Processed {bomProcessed}/{boms.Count} BOM records...");
            }
        }

        // 4. Load ProductInventory (GSI4)
        var inventories = CsvReader.ReadRecords<ProductInventory>(System.IO.Path.Combine(_sourcePath, "ProductInventory.csv"));
        Console.WriteLine($"Loaded {inventories.Count} ProductInventory records.");

        foreach (var inv in inventories)
        {
            coreItems.Add(ToDynamoItem(inv));
        }

        // 5. Load WorkOrder (GSI5)
        var workOrders = CsvReader.ReadRecords<WorkOrder>(System.IO.Path.Combine(_sourcePath, "WorkOrder.csv"));
        Console.WriteLine($"Loaded {workOrders.Count} WorkOrder records.");

        foreach (var wo in workOrders)
        {
            coreItems.Add(ToDynamoItem(wo));
        }

        Console.WriteLine($"Prepared {coreItems.Count} items for Core table.");

        if (dryRun)
        {
            Console.WriteLine("[DRY RUN] Skipped writing to DynamoDB.");
        }
        else
        {
            await _writer.WriteBatchToCoreAsync(coreItems);
        }

        Console.WriteLine("=== AdventureWorks-Core Load Complete ===\n");
    }

    /// <summary>
    /// Loads ONLY BillOfMaterials data (useful for focused performance testing and index validation).
    /// This is lighter weight than a full Core load.
    /// </summary>
    public async Task LoadBomOnlyAsync(bool dryRun = false)
    {
        Console.WriteLine("\n=== Starting BOM-Only Load (for performance baseline) ===");

        var boms = CsvReader.ReadRecords<BillOfMaterials>(System.IO.Path.Combine(_sourcePath, "BillOfMaterials.csv"));
        Console.WriteLine($"Loaded {boms.Count} BillOfMaterials records from CSV.");

        // Build structural paths (best-effort, see HierarchyBuilder limitations)
        HierarchyBuilder.BuildBomPaths(boms);

        var bomItems = new List<Dictionary<string, AttributeValue>>();

        int processed = 0;
        foreach (var bom in boms)
        {
            var item = ToDynamoItem(bom);
            _denormService.EnrichBillOfMaterials(item);
            bomItems.Add(item);

            processed++;
            if (processed % 500 == 0 || processed == boms.Count)
            {
                Console.WriteLine($"  Processed {processed}/{boms.Count} BOM records...");
            }
        }

        Console.WriteLine($"Prepared {bomItems.Count} BOM items.");

        if (dryRun)
        {
            Console.WriteLine("[DRY RUN] Skipped writing BOM data.");
        }
        else
        {
            await _writer.WriteBatchToCoreAsync(bomItems);
            Console.WriteLine("✅ BOM data written successfully.");

            // Automatically offer/suggest backfill for indexes after BOM load
            Console.WriteLine("\nTip: Run with --backfill-bom-indexes if GSI6/GSI7 keys need repair after this load.");
        }

        Console.WriteLine("=== BOM-Only Load Complete ===\n");
    }

    /// <summary>
    /// Backfills / repairs GSI6 and GSI7 keys on existing BillOfMaterials items.
    /// Useful after adding new indexes or after data corrections.
    ///
    /// This performs targeted UpdateItem calls and only touches BOM items.
    /// </summary>
    public async Task BackfillBomIndexesAsync(bool dryRun = false)
    {
        Console.WriteLine("\n=== Starting BOM Index Backfill (GSI6 + GSI7) ===");

        string tableName = _writer.CoreTableName;

        var scanRequest = new ScanRequest
        {
            TableName = tableName,
            FilterExpression = "#et = :bom",
            ExpressionAttributeNames = new Dictionary<string, string> { ["#et"] = "EntityType" },
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                [":bom"] = new AttributeValue { S = "BillOfMaterials" }
            }
        };

        int updated = 0;
        int skipped = 0;

        do
        {
            var scanResponse = await _writer.Client.ScanAsync(scanRequest);

            foreach (var item in scanResponse.Items)
            {
                try
                {
                    var pk = item["PK"].S;
                    var sk = item["SK"].S;

                    var componentId = item["ComponentID"].N;
                    var startDate = item["StartDate"].S;
                    var endDateAttr = item.TryGetValue("EndDate", out var ed) ? ed.S : null;
                    var pathPrefixAttr = item.TryGetValue("PathPrefix", out var pp) ? pp.S : null;

                    var updates = new Dictionary<string, AttributeValueUpdate>();

                    // GSI7 - always populate for reverse where-used (P2)
                    updates["GSI7PK"] = new AttributeValueUpdate
                    {
                        Action = AttributeAction.PUT,
                        Value = new AttributeValue { S = $"COMPONENT#{componentId}" }
                    };
                    updates["GSI7SK"] = new AttributeValueUpdate
                    {
                        Action = AttributeAction.PUT,
                        Value = new AttributeValue { S = $"ASSEMBLY#{pk.Replace("PRODUCT#", "")}#{startDate}" }
                    };

                    // GSI6 - only for active items (EndDate IS NULL)
                    bool isActive = string.IsNullOrEmpty(endDateAttr);
                    if (isActive && !string.IsNullOrWhiteSpace(pathPrefixAttr))
                    {
                        updates["GSI6PK"] = new AttributeValueUpdate
                        {
                            Action = AttributeAction.PUT,
                            Value = new AttributeValue { S = $"PATH_PREFIX#{pathPrefixAttr}" }
                        };
                        updates["GSI6SK"] = new AttributeValueUpdate
                        {
                            Action = AttributeAction.PUT,
                            Value = new AttributeValue { S = $"BOM#{componentId}" }
                        };
                    }
                    else if (!isActive)
                    {
                        // Clean up stale GSI6 keys on historical items
                        updates["GSI6PK"] = new AttributeValueUpdate { Action = AttributeAction.DELETE };
                        updates["GSI6SK"] = new AttributeValueUpdate { Action = AttributeAction.DELETE };
                    }

                    if (dryRun)
                    {
                        Console.WriteLine($"[DRY RUN] Would update GSI keys on {pk} | {sk}");
                        skipped++;
                        continue;
                    }

                    await _writer.Client.UpdateItemAsync(new UpdateItemRequest
                    {
                        TableName = tableName,
                        Key = new Dictionary<string, AttributeValue>
                        {
                            ["PK"] = new AttributeValue { S = pk },
                            ["SK"] = new AttributeValue { S = sk }
                        },
                        AttributeUpdates = updates
                    });

                    updated++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"  ⚠️  Failed to backfill one BOM item: {ex.Message}");
                }
            }

            scanRequest.ExclusiveStartKey = scanResponse.LastEvaluatedKey;

        } while (scanRequest.ExclusiveStartKey != null && scanRequest.ExclusiveStartKey.Count > 0);

        Console.WriteLine($"\n=== BOM Index Backfill Complete ===");
        Console.WriteLine($"  Items updated : {updated}");
        if (dryRun) Console.WriteLine($"  Dry-run candidates : {skipped}");
    }

    // ============================================
    // Item Conversion Methods (Core Table)
    // ============================================

    private Dictionary<string, AttributeValue> ToDynamoItem(SalesOrderHeader h)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"ORDER#{h.SalesOrderID}" },
            ["SK"] = new AttributeValue { S = "METADATA" },
            ["EntityType"] = new AttributeValue { S = "SalesOrder" },
            ["SalesOrderID"] = new AttributeValue { N = h.SalesOrderID.ToString() },
            ["OrderDate"] = new AttributeValue { S = h.OrderDate.ToString("yyyy-MM-dd") },
            ["Status"] = new AttributeValue { N = h.Status.ToString() },
            ["CustomerID"] = new AttributeValue { N = h.CustomerID.ToString() },
            ["SalesPersonID"] = h.SalesPersonID.HasValue 
                ? new AttributeValue { N = h.SalesPersonID.Value.ToString() } 
                : new AttributeValue { NULL = true },
            ["TerritoryID"] = h.TerritoryID.HasValue 
                ? new AttributeValue { N = h.TerritoryID.Value.ToString() } 
                : new AttributeValue { NULL = true },
            ["SubTotal"] = new AttributeValue { N = h.SubTotal.ToString() },
            ["TaxAmt"] = new AttributeValue { N = h.TaxAmt.ToString() },
            ["Freight"] = new AttributeValue { N = h.Freight.ToString() },
            ["TotalDue"] = new AttributeValue { N = h.TotalDue.ToString() },
            ["rowguid"] = new AttributeValue { S = h.rowguid.ToString() },
            ["ModifiedDate"] = new AttributeValue { S = h.ModifiedDate.ToString("o") }
        };

        return item;
    }

    /// <summary>
    /// Adds GSI keys to a SalesOrder header item (GSI1 for customer history, GSI2 for salesperson activity).
    /// This is critical for the access patterns in the v1 design.
    /// </summary>
    private void AddGsiKeysForSalesOrder(Dictionary<string, AttributeValue> item, SalesOrderHeader h)
    {
        // GSI1 - CustomerOrders
        item["GSI1PK"] = new AttributeValue { S = $"CUSTOMER#{h.CustomerID}" };
        item["GSI1SK"] = new AttributeValue { S = $"ORDER#{h.OrderDate:yyyy-MM-dd}#{h.SalesOrderID}" };

        // GSI2 - SalesPersonActivity (if salesperson exists)
        if (h.SalesPersonID.HasValue)
        {
            item["GSI2PK"] = new AttributeValue { S = $"SALESPERSON#{h.SalesPersonID}" };
            item["GSI2SK"] = new AttributeValue { S = $"ORDER#{h.OrderDate:yyyy-MM-dd}#{h.SalesOrderID}" };
        }
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(SalesOrderDetail d)
    {
        return new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"ORDER#{d.SalesOrderID}" },
            ["SK"] = new AttributeValue { S = $"LINE#{d.SalesOrderDetailID}" },
            ["EntityType"] = new AttributeValue { S = "SalesOrderLine" },
            ["SalesOrderDetailID"] = new AttributeValue { N = d.SalesOrderDetailID.ToString() },
            ["ProductID"] = new AttributeValue { N = d.ProductID.ToString() },
            ["OrderQty"] = new AttributeValue { N = d.OrderQty.ToString() },
            ["UnitPrice"] = new AttributeValue { N = d.UnitPrice.ToString() },
            ["LineTotal"] = new AttributeValue { N = d.LineTotal.ToString() },
            ["rowguid"] = new AttributeValue { S = d.rowguid.ToString() }
        };
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(BillOfMaterials b)
    {
        // SK design: BOM#<StartDate>#<ComponentID>
        // This gives us uniqueness per effective start + component while keeping
        // all versions of a relationship under the same product partition.
        var sk = $"BOM#{b.StartDate:yyyy-MM-dd}#{b.ComponentID}";

        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = b.ProductAssemblyID.HasValue 
                ? $"PRODUCT#{b.ProductAssemblyID}" 
                : $"PRODUCT#{b.ComponentID}" },
            ["SK"] = new AttributeValue { S = sk },
            ["EntityType"] = new AttributeValue { S = "BillOfMaterials" },
            ["ProductAssemblyID"] = b.ProductAssemblyID.HasValue 
                ? new AttributeValue { N = b.ProductAssemblyID.Value.ToString() } 
                : new AttributeValue { NULL = true },
            ["ComponentID"] = new AttributeValue { N = b.ComponentID.ToString() },
            ["StartDate"] = new AttributeValue { S = b.StartDate.ToString("yyyy-MM-dd") },
            ["EndDate"] = b.EndDate.HasValue 
                ? new AttributeValue { S = b.EndDate.Value.ToString("yyyy-MM-dd") } 
                : new AttributeValue { NULL = true },
            ["PerAssemblyQty"] = new AttributeValue { N = b.PerAssemblyQty.ToString() },
            ["BOMLevel"] = new AttributeValue { N = b.BOMLevel.ToString() },
            ["UnitMeasureCode"] = new AttributeValue { S = b.UnitMeasureCode },
            ["Path"] = b.Path != null 
                ? new AttributeValue { S = b.Path } 
                : new AttributeValue { NULL = true },
            ["PathPrefix"] = b.PathPrefix != null 
                ? new AttributeValue { S = b.PathPrefix } 
                : new AttributeValue { NULL = true },
            ["ModifiedDate"] = new AttributeValue { S = b.ModifiedDate.ToString("o") }
        };

        // GSI6-ActiveBOM (sparse index for current-state explosions)
        //
        // Per the revised design (docs/10, docs/12, docs/15 - June 2026):
        // - ONLY populate GSI keys for rows where EndDate IS NULL.
        // - This creates a stable, reload-safe sparse index of "currently active" BOM relationships.
        // - Do NOT use DateTime.UtcNow here. Using wall-clock time at load time
        //   makes the GSI non-deterministic and breaks reproducibility.
        // - Historical "as of" queries (P1 with a specific CheckDate) must
        //   always be served from the base table + application-side date filter.
        if (!b.EndDate.HasValue)
        {
            if (!string.IsNullOrWhiteSpace(b.PathPrefix))
            {
                item["GSI6PK"] = new AttributeValue { S = $"PATH_PREFIX#{b.PathPrefix}" };
                item["GSI6SK"] = new AttributeValue { S = $"BOM#{b.ComponentID}" };
            }
        }

        // GSI7-BomWhereUsed (reverse where-used index for P2 pattern)
        // See docs/17-gsi7-reverse-where-used.md
        //
        // This GSI is populated for *every* BOM relationship (both current and historical).
        // It enables efficient "where is this component used?" queries in both directions.
        item["GSI7PK"] = new AttributeValue { S = $"COMPONENT#{b.ComponentID}" };
        item["GSI7SK"] = new AttributeValue 
        { 
            S = $"ASSEMBLY#{(b.ProductAssemblyID ?? 0)}#{b.StartDate:yyyy-MM-dd}" 
        };

        return item;
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(ProductInventory inv)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"PRODUCT#{inv.ProductID}" },
            ["SK"] = new AttributeValue { S = $"INVENTORY#{inv.LocationID}" },
            ["EntityType"] = new AttributeValue { S = "ProductInventory" },
            ["ProductID"] = new AttributeValue { N = inv.ProductID.ToString() },
            ["LocationID"] = new AttributeValue { N = inv.LocationID.ToString() },
            ["Shelf"] = new AttributeValue { S = inv.Shelf },
            ["Bin"] = new AttributeValue { N = inv.Bin.ToString() },
            ["Quantity"] = new AttributeValue { N = inv.Quantity.ToString() },
            ["ModifiedDate"] = new AttributeValue { S = inv.ModifiedDate.ToString("o") }
        };

        // GSI4 - ProductInventory
        item["GSI4PK"] = new AttributeValue { S = $"PRODUCT#{inv.ProductID}" };
        item["GSI4SK"] = new AttributeValue { S = $"INVENTORY#{inv.LocationID}" };

        return item;
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(WorkOrder wo)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"PRODUCT#{wo.ProductID}" },
            ["SK"] = new AttributeValue { S = $"WORKORDER#{wo.DueDate:yyyy-MM-dd}#{wo.WorkOrderID}" },
            ["EntityType"] = new AttributeValue { S = "WorkOrder" },
            ["WorkOrderID"] = new AttributeValue { N = wo.WorkOrderID.ToString() },
            ["ProductID"] = new AttributeValue { N = wo.ProductID.ToString() },
            ["OrderQty"] = new AttributeValue { N = wo.OrderQty?.ToString() ?? "0" },
            ["StockedQty"] = new AttributeValue { N = wo.StockedQty.ToString() },
            ["DueDate"] = new AttributeValue { S = wo.DueDate.ToString("yyyy-MM-dd") },
            ["StartDate"] = new AttributeValue { S = wo.StartDate.ToString("yyyy-MM-dd") },
            ["EndDate"] = wo.EndDate.HasValue 
                ? new AttributeValue { S = wo.EndDate.Value.ToString("yyyy-MM-dd") } 
                : new AttributeValue { NULL = true },
            ["ModifiedDate"] = new AttributeValue { S = wo.ModifiedDate.ToString("o") }
        };

        // GSI5 - ProductWorkOrders
        item["GSI5PK"] = new AttributeValue { S = $"PRODUCT#{wo.ProductID}" };
        item["GSI5SK"] = new AttributeValue { S = $"WORKORDER#{wo.DueDate:yyyy-MM-dd}#{wo.WorkOrderID}" };

        return item;
    }
}
