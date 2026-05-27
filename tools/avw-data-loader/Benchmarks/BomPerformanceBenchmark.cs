using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace AvwDataLoader.Benchmarks;

/// <summary>
/// Runs performance and cost baselines for the key BOM access patterns (P1 forward + P2 reverse).
/// 
/// Patterns covered:
/// - Current BOM explosion via GSI6-ActiveBOM
/// - Historical "as of" explosions via base table + filter
/// - Reverse where-used (P2) via GSI7-BomWhereUsed (current + historical)
/// 
/// See docs/19-bom-performance-cost-baseline.md for the full methodology and result template.
/// </summary>
public class BomPerformanceBenchmark
{
    private readonly AmazonDynamoDBClient _client;
    private readonly string _coreTableName;

    // Configurable pricing (defaults = On-Demand US East-1 as of 2026)
    private readonly double _rcuCostPerMillion;
    private readonly double _storageCostPerGbPerMonth;

    // GSI7 storage model
    private readonly int _averageGsi7ItemSizeBytes;

    public BomPerformanceBenchmark(
        AmazonDynamoDBClient client, 
        string coreTableName, 
        double rcuCostPerMillion = 0.25,
        double storageCostPerGbPerMonth = 0.25,
        int averageGsi7ItemSizeBytes = 180)
    {
        _client = client;
        _coreTableName = coreTableName;
        _rcuCostPerMillion = rcuCostPerMillion;
        _storageCostPerGbPerMonth = storageCostPerGbPerMonth;
        _averageGsi7ItemSizeBytes = averageGsi7ItemSizeBytes;
    }

    /// <summary>
    /// Runs a comprehensive BOM performance baseline including:
    /// - Forward explosions (current via GSI6 + historical via base table)
    /// - Reverse where-used via GSI7 (P2)
    /// </summary>
    /// <param name="estimatedTotalBomVersions">Total number of BOM relationship versions in the table (critical for GSI7 storage estimation)</param>
    /// <param name="expectedAnnualNewVersions">How many new BOM versions are expected to be created per year (for growth projections)</param>
    public async Task RunFullBaselineAsync(
        int[] productIdsToTest, 
        int[] componentIdsToTest = null,
        long estimatedTotalBomVersions = 0,
        long expectedAnnualNewVersions = 0)
    {
        Console.WriteLine("\n========================================");
        Console.WriteLine("   BOM Performance & Cost Baseline");
        Console.WriteLine("========================================\n");

        var results = new List<BenchmarkResult>();

        // Default components if none provided (using known components from AdventureWorks)
        componentIdsToTest ??= new[] { 772, 774, 512 };

        foreach (var productId in productIdsToTest)
        {
            Console.WriteLine($"\n--- Testing Product {productId} (Forward Explosions) ---");

            // P1 Current via GSI6
            var currentResult = await BenchmarkCurrentExplosionAsync(productId);
            results.Add(currentResult);
            PrintResult(currentResult);

            // P1 Historical - multiple dates for better data
            var historicalDates = new[]
            {
                new DateTime(2024, 6, 1),
                new DateTime(2025, 1, 15),
                new DateTime(2025, 12, 1)
            };

            foreach (var date in historicalDates)
            {
                var historicalResult = await BenchmarkHistoricalAsOfAsync(productId, date);
                results.Add(historicalResult);
                PrintResult(historicalResult);
            }
        }

        // P2 - Reverse Where-Used via GSI7 (newly expanded)
        Console.WriteLine("\n--- Testing Reverse Where-Used (P2 via GSI7) ---");
        foreach (var componentId in componentIdsToTest)
        {
            var reverseCurrent = await BenchmarkReverseWhereUsedAsync(componentId, asOf: null);
            results.Add(reverseCurrent);
            PrintResult(reverseCurrent);

            // Also test with a historical date
            var reverseHistorical = await BenchmarkReverseWhereUsedAsync(componentId, new DateTime(2025, 1, 15));
            results.Add(reverseHistorical);
            PrintResult(reverseHistorical);
        }

        PrintSummary(results, estimatedTotalBomVersions, expectedAnnualNewVersions);

        Console.WriteLine("\n========================================");
        Console.WriteLine("Baseline run complete. Record results in docs/19-bom-performance-cost-baseline.md");
        Console.WriteLine("========================================");
    }

    private async Task<BenchmarkResult> BenchmarkCurrentExplosionAsync(int productAssemblyId)
    {
        var sw = Stopwatch.StartNew();

        var request = new QueryRequest
        {
            TableName = _coreTableName,
            IndexName = "GSI6-ActiveBOM",
            KeyConditionExpression = "GSI6PK = :pk AND begins_with(GSI6SK, :prefix)",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                { ":pk", new AttributeValue { S = $"PATH_PREFIX#{productAssemblyId}#" } },
                { ":prefix", new AttributeValue { S = "BOM#" } }
            },
            ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL
        };

        var response = await _client.QueryAsync(request);
        sw.Stop();

        return new BenchmarkResult
        {
            ProductId = productAssemblyId,
            Scenario = "Current (GSI6)",
            ItemsReturned = response.Items.Count,
            LatencyMs = sw.ElapsedMilliseconds,
            RcuConsumed = response.ConsumedCapacity?.CapacityUnits ?? 0,
            Notes = "Sparse active index query"
        };
    }

    private async Task<BenchmarkResult> BenchmarkHistoricalAsOfAsync(int productAssemblyId, DateTime checkDate)
    {
        var sw = Stopwatch.StartNew();

        var request = new QueryRequest
        {
            TableName = _coreTableName,
            KeyConditionExpression = "PK = :pk AND begins_with(SK, :skPrefix)",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                { ":pk", new AttributeValue { S = $"PRODUCT#{productAssemblyId}" } },
                { ":skPrefix", new AttributeValue { S = "BOM#" } }
            },
            ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL
        };

        var response = await _client.QueryAsync(request);
        sw.Stop();

        var checkDateStr = checkDate.ToString("yyyy-MM-dd");

        var filtered = response.Items
            .Where(item =>
            {
                var start = item["StartDate"].S;
                var endAttr = item.TryGetValue("EndDate", out var e) ? e.S : null;
                return string.Compare(start, checkDateStr) <= 0 &&
                       (endAttr == null || string.Compare(endAttr, checkDateStr) > 0);
            })
            .ToList();

        return new BenchmarkResult
        {
            ProductId = productAssemblyId,
            Scenario = $"Historical as of {checkDateStr}",
            ItemsReturned = filtered.Count,
            LatencyMs = sw.ElapsedMilliseconds,
            RcuConsumed = response.ConsumedCapacity?.CapacityUnits ?? 0,
            Notes = "Base table query + client-side date filter"
        };
    }

    private async Task<BenchmarkResult> BenchmarkReverseWhereUsedAsync(int componentId, DateTime? asOf)
    {
        var sw = Stopwatch.StartNew();

        var request = new QueryRequest
        {
            TableName = _coreTableName,
            IndexName = "GSI7-BomWhereUsed",
            KeyConditionExpression = "GSI7PK = :pk",
            ExpressionAttributeValues = new Dictionary<string, AttributeValue>
            {
                { ":pk", new AttributeValue { S = $"COMPONENT#{componentId}" } }
            },
            ReturnConsumedCapacity = ReturnConsumedCapacity.TOTAL
        };

        var response = await _client.QueryAsync(request);
        sw.Stop();

        var items = response.Items;

        if (asOf.HasValue)
        {
            var checkStr = asOf.Value.ToString("yyyy-MM-dd");
            items = items
                .Where(item =>
                {
                    var start = item["StartDate"].S;
                    var endAttr = item.TryGetValue("EndDate", out var e) ? e.S : null;
                    return string.Compare(start, checkStr) <= 0 &&
                           (endAttr == null || string.Compare(endAttr, checkStr) > 0);
                })
                .ToList();
        }

        string scenario = asOf.HasValue 
            ? $"Reverse Where-Used (GSI7) as of {asOf.Value:yyyy-MM-dd}" 
            : "Reverse Where-Used (GSI7) - Current";

        return new BenchmarkResult
        {
            ProductId = componentId, // Re-using field for ComponentId in this context
            Scenario = scenario,
            ItemsReturned = items.Count,
            LatencyMs = sw.ElapsedMilliseconds,
            RcuConsumed = response.ConsumedCapacity?.CapacityUnits ?? 0,
            Notes = "GSI7 reverse lookup + optional date filter"
        };
    }

    private void PrintResult(BenchmarkResult result)
    {
        Console.WriteLine($"  {result.Scenario}: {result.ItemsReturned} items | {result.LatencyMs}ms | {result.RcuConsumed:F1} RCU");
    }

    private void PrintSummary(List<BenchmarkResult> results, long estimatedTotalBomVersions = 0, long expectedAnnualNewVersions = 0)
    {
        Console.WriteLine("\n--- Summary Table ---");
        Console.WriteLine($"{"Scenario",-45} {"Items",-8} {"Latency (ms)",-14} {"RCU",-8}");
        Console.WriteLine(new string('-', 80));

        foreach (var r in results)
        {
            Console.WriteLine($"{r.Scenario,-45} {r.ItemsReturned,-8} {r.LatencyMs,-14} {r.RcuConsumed:F1,-8}");
        }

        var totalRcu = results.Sum(r => r.RcuConsumed);
        Console.WriteLine(new string('-', 80));
        Console.WriteLine($"Total RCU across all tests: {totalRcu:F1}");

        PrintCostEstimation(results, totalRcu, estimatedTotalBomVersions, expectedAnnualNewVersions);
    }

    /// <summary>
    /// Prints cost estimations based on the measured RCU consumption + GSI7 storage.
    /// </summary>
    private void PrintCostEstimation(
        List<BenchmarkResult> results, 
        double totalRcu, 
        long estimatedTotalBomVersions = 0,
        long expectedAnnualNewVersions = 0)
    {
        double costPerRun = (totalRcu / 1_000_000.0) * _rcuCostPerMillion;

        Console.WriteLine("\n========================================");
        Console.WriteLine("   BOM Cost Estimation (On-Demand US East-1)");
        Console.WriteLine("========================================");

        Console.WriteLine($"\nRead Costs");
        Console.WriteLine($"  Cost of this benchmark run: ${costPerRun:F6}");

        int totalQueryExecutions = results.Count;
        double avgRcuPerQuery = totalRcu / Math.Max(1, totalQueryExecutions);
        Console.WriteLine($"  Average RCU per query execution: {avgRcuPerQuery:F2}");

        Console.WriteLine("\nProjected Monthly Read Costs:");
        var projections = new (int queriesPerDay, string label)[]
        {
            (1_000,    "Light     (1k queries/day)"),
            (10_000,   "Medium    (10k queries/day)"),
            (100_000,  "Heavy     (100k queries/day)"),
        };

        foreach (var (queriesPerDay, label) in projections)
        {
            double monthlyQueries = queriesPerDay * 30.0;
            double monthlyRcu = monthlyQueries * avgRcuPerQuery;
            double monthlyCost = (monthlyRcu / 1_000_000.0) * _rcuCostPerMillion;
            Console.WriteLine($"  {label,-35} ~${monthlyCost:F2}/month");
        }

        // === GSI7 Storage Cost Estimation ===
        if (estimatedTotalBomVersions > 0)
        {
            Console.WriteLine("\nGSI7 Storage Costs");

            long bytesPerGb = 1024 * 1024 * 1024;
            double gsi7SizeGb = (estimatedTotalBomVersions * _averageGsi7ItemSizeBytes) / (double)bytesPerGb;
            double currentMonthlyStorageCost = gsi7SizeGb * _storageCostPerGbPerMonth;

            Console.WriteLine($"  Estimated current GSI7 items     : {estimatedTotalBomVersions:N0}");
            Console.WriteLine($"  Avg item size (bytes)            : {_averageGsi7ItemSizeBytes}");
            Console.WriteLine($"  Estimated GSI7 storage           : {gsi7SizeGb:F3} GB");
            Console.WriteLine($"  Current monthly storage cost     : ${currentMonthlyStorageCost:F2}");

            if (expectedAnnualNewVersions > 0)
            {
                Console.WriteLine("\n  Projected GSI7 Growth (assuming constant churn):");

                for (int year = 1; year <= 5; year++)
                {
                    long projectedItems = estimatedTotalBomVersions + (expectedAnnualNewVersions * year);
                    double projectedGb = (projectedItems * _averageGsi7ItemSizeBytes) / (double)bytesPerGb;
                    double projectedMonthlyCost = projectedGb * _storageCostPerGbPerMonth;
                    double projectedAnnualCost = projectedMonthlyCost * 12;

                    Console.WriteLine($"    Year {year}: {projectedItems:N0} items → {projectedGb:F2} GB → ${projectedMonthlyCost:F2}/mo (${projectedAnnualCost:F0}/yr)");
                }
            }
            else
            {
                Console.WriteLine("  (Pass expectedAnnualNewVersions to see 5-year growth projections)");
            }
        }
        else
        {
            Console.WriteLine("\nGSI7 Storage Costs");
            Console.WriteLine("  (Pass estimatedTotalBomVersions to enable GSI7 storage estimation)");
        }

        Console.WriteLine("\nNotes:");
        Console.WriteLine("  - Read costs use measured RCU from this run.");
        Console.WriteLine("  - GSI7 storage assumes one item per BOM relationship version.");
        Console.WriteLine("  - Storage pricing: $0.25/GB/month (US East-1 On-Demand).");
        Console.WriteLine("  - Does not include GSI6, base table storage, or Lambda costs.");
    }


    private class BenchmarkResult
    {
        public int ProductId { get; set; }
        public string Scenario { get; set; } = "";
        public int ItemsReturned { get; set; }
        public long LatencyMs { get; set; }
        public double RcuConsumed { get; set; }
        public string Notes { get; set; } = "";
    }
}
