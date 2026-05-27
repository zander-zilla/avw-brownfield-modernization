using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AvwDataLoader.Generators;

public enum MidLevelPreference
{
    /// <summary>Prefer nodes closer to the top of the tree (shallower mid-level nodes)</summary>
    Shallow,

    /// <summary>Balanced selection across mid-level depths</summary>
    Balanced,

    /// <summary>Prefer deeper mid-level nodes (closer to the leaves)</summary>
    Deep
}

/// <summary>
/// Generates synthetic BillOfMaterials data for performance and cost baseline testing.
/// This is useful when the real AdventureWorks sample (~2.6k rows) is too small.
/// </summary>
public static class SyntheticBomGenerator
{
    public class GenerationOptions
    {
        /// <summary>Number of top-level assemblies to create</summary>
        public int NumberOfTopLevelAssemblies { get; set; } = 200;

        /// <summary>Maximum depth of the BOM tree</summary>
        public int MaxDepth { get; set; } = 6;

        /// <summary>Average number of direct components per assembly (used as base for power-law distribution)</summary>
        public double AverageBranchingFactor { get; set; } = 3.5;

        /// <summary>Controls how skewed the branching is (higher = more realistic "few components for most, many for some")</summary>
        public double BranchingSkew { get; set; } = 1.8;

        /// <summary>Maximum number of historical versions per relationship</summary>
        public int MaxVersionsPerRelationship { get; set; } = 4;

        /// <summary>Probability that a relationship only ever had one version (very common in real data)</summary>
        public double ProbabilitySingleVersion { get; set; } = 0.65;

        /// <summary>Start of the date range for BOM versions</summary>
        public DateTime StartDate { get; set; } = new DateTime(2020, 1, 1);

        /// <summary>End of the date range for BOM versions</summary>
        public DateTime EndDate { get; set; } = new DateTime(2026, 6, 1);

        /// <summary>Starting ProductID for generated products (to avoid collision with real data)</summary>
        public int StartingProductId { get; set; } = 100000;

        /// <summary>Output file path for the generated CSV</summary>
        public string OutputPath { get; set; } = "synthetic-bom.csv";

        /// <summary>How often to reuse an existing component instead of creating a new one (increases realism)</summary>
        public double ComponentReuseRate { get; set; } = 0.35;

        /// <summary>How many top-level ProductIDs to recommend for baseline testing</summary>
        public int RecommendedTopLevelCount { get; set; } = 8;

        /// <summary>How many mid-level ProductIDs to recommend for baseline testing</summary>
        public int RecommendedMidLevelCount { get; set; } = 8;

        /// <summary>Controls whether we prefer shallower or deeper mid-level nodes when recommending test IDs</summary>
        public MidLevelPreference PreferredMidLevelDepth { get; set; } = MidLevelPreference.Balanced;

        /// <summary>Depths at which no BOM relationships should be created (useful for controlled experiments)</summary>
        public List<int> ExcludedDepths { get; set; } = new List<int>();
    }

    /// <summary>
    /// Result of a synthetic BOM generation run. Contains paths and recommended ProductIDs
    /// that are good to use when running performance baselines.
    /// 
    /// A machine-readable JSON file is also written alongside the human-readable .txt file.
    /// </summary>
    public class GenerationResult
    {
        public string CsvPath { get; set; }
        public int TotalRelationships { get; set; }
        public int TotalUniqueProducts { get; set; }

        /// <summary>Good top-level assemblies for testing full BOM explosions</summary>
        public List<int> RecommendedTopLevelProducts { get; set; } = new List<int>();

        /// <summary>Good mid-level assemblies (have sub-components) for testing partial trees</summary>
        public List<int> RecommendedMidLevelProducts { get; set; } = new List<int>();

        public string RecommendedTestsFilePath { get; set; }

        /// <summary>Path to the generated .cs file containing ready-to-paste C# arrays for benchmark code</summary>
        public string RecommendedTestsCSharpPath { get; set; }
    }

    public static GenerationResult Generate(GenerationOptions options)
    {
        Console.WriteLine("Generating synthetic BOM data (improved realism mode)...");
        Console.WriteLine($"  Top-level assemblies : {options.NumberOfTopLevelAssemblies}");
        Console.WriteLine($"  Max depth            : {options.MaxDepth}");
        Console.WriteLine($"  Avg branching        : {options.AverageBranchingFactor}");
        Console.WriteLine($"  Branching skew       : {options.BranchingSkew}");
        Console.WriteLine($"  Component reuse rate : {options.ComponentReuseRate}");
        Console.WriteLine($"  Single-version prob  : {options.ProbabilitySingleVersion}");
        Console.WriteLine($"  Max versions/rel     : {options.MaxVersionsPerRelationship}");
        Console.WriteLine($"  Recommended top-level: {options.RecommendedTopLevelCount}");
        Console.WriteLine($"  Recommended mid-level: {options.RecommendedMidLevelCount}");
        Console.WriteLine($"  Mid-level preference : {options.PreferredMidLevelDepth}");
        Console.WriteLine($"  Excluded depths      : {(options.ExcludedDepths != null && options.ExcludedDepths.Count > 0 ? string.Join(", ", options.ExcludedDepths) : "(none)")}");

        var random = new Random(42); // Fixed seed for reproducibility
        var rows = new List<BomRow>();
        var nextProductId = options.StartingProductId;

        // Pool of existing components for reuse (greatly increases realism)
        var existingComponents = new List<int>();

        var topLevelProducts = new List<int>();
        var midLevelProducts = new List<int>();

        // Generate top-level assemblies
        for (int i = 0; i < options.NumberOfTopLevelAssemblies; i++)
        {
            int assemblyId = nextProductId++;
            topLevelProducts.Add(assemblyId);

            // Collect some mid-level products during tree generation
            GenerateBomTree(assemblyId, 1, options, random, rows, ref nextProductId, existingComponents, midLevelProducts);
        }

        // Write CSV (pipe-delimited to match the loader)
        WriteCsv(options.OutputPath, rows);

        int totalUnique = nextProductId - options.StartingProductId;

        // Prepare recommended test IDs (take a good sample based on configured counts)
        // Collection logic already respects ExcludedDepths; Distinct + Take is sufficient.
        var result = new GenerationResult
        {
            CsvPath = options.OutputPath,
            TotalRelationships = rows.Count,
            TotalUniqueProducts = totalUnique,
            RecommendedTopLevelProducts = topLevelProducts.Take(options.RecommendedTopLevelCount).ToList(),
            RecommendedMidLevelProducts = midLevelProducts.Distinct().Take(options.RecommendedMidLevelCount).ToList()
        };

        // Write a small sidecar file with recommended test IDs
        string testsFile = Path.ChangeExtension(options.OutputPath, ".recommended-tests.txt");
        WriteRecommendedTestsFile(testsFile, result);
        result.RecommendedTestsFilePath = testsFile;

        Console.WriteLine($"\n✅ Generated {rows.Count:N0} BOM relationships.");
        Console.WriteLine($"   CSV Output           : {Path.GetFullPath(options.OutputPath)}");
        Console.WriteLine($"   Recommended Tests (JSON) : {Path.GetFullPath(result.RecommendedTestsFilePath)}");
        if (!string.IsNullOrEmpty(result.RecommendedTestsCSharpPath))
            Console.WriteLine($"   Ready-to-paste C#    : {Path.GetFullPath(result.RecommendedTestsCSharpPath)}");
        Console.WriteLine($"   Unique products      : {totalUnique}");

        Console.WriteLine("\nRecommended ProductIDs for baseline testing:");
        Console.WriteLine("  Top-level (full explosions): " + string.Join(", ", result.RecommendedTopLevelProducts));
        Console.WriteLine("  Mid-level  (sub-trees)     : " + string.Join(", ", result.RecommendedMidLevelProducts));

        return result;
    }

    private static void GenerateBomTree(
        int currentAssemblyId,
        int currentDepth,
        GenerationOptions options,
        Random random,
        List<BomRow> rows,
        ref int nextProductId,
        List<int> existingComponents,
        List<int>? midLevelProducts = null)
    {
        if (currentDepth > options.MaxDepth)
            return;

        // Depth exclusion for controlled experiments (e.g. "--exclude-depths 3,5")
        if (options.ExcludedDepths != null && options.ExcludedDepths.Contains(currentDepth))
            return;

        // === Realistic branching using power-law distribution ===
        int numComponents = SamplePowerLawBranching(options.AverageBranchingFactor, options.BranchingSkew, random);
        numComponents = Math.Max(1, numComponents);

        for (int i = 0; i < numComponents; i++)
        {
            int componentId;

            // Component reuse (very common in real manufacturing)
            if (existingComponents.Count > 10 && random.NextDouble() < options.ComponentReuseRate)
            {
                componentId = existingComponents[random.Next(existingComponents.Count)];
            }
            else
            {
                componentId = nextProductId++;
                existingComponents.Add(componentId);
            }

            // === Realistic version count (heavily skewed toward 1 version) ===
            int versions = SampleVersionCount(options, random);

            DateTime versionStart = RandomDateInRange(options.StartDate, options.EndDate, random);

            for (int v = 0; v < versions; v++)
            {
                DateTime versionEnd;

                if (v == versions - 1)
                {
                    // Most recent version is usually still active
                    versionEnd = (random.NextDouble() < 0.75) ? DateTime.MinValue : versionStart.AddDays(random.Next(90, 1200));
                }
                else
                {
                    // Historical versions have realistic duration
                    int durationDays = (int)(random.NextDouble() * random.NextDouble() * 1400) + 60; // skewed toward shorter
                    versionEnd = versionStart.AddDays(durationDays);
                }

                // More realistic quantity distribution (log-normal-ish)
                decimal qty = GenerateRealisticQuantity(random);

                var row = new BomRow
                {
                    BillOfMaterialsID = rows.Count + 1,
                    ProductAssemblyID = currentAssemblyId,
                    ComponentID = componentId,
                    StartDate = versionStart,
                    EndDate = versionEnd == DateTime.MinValue ? (DateTime?)null : versionEnd,
                    UnitMeasureCode = random.NextDouble() < 0.92 ? "EA" : (random.NextDouble() < 0.5 ? "FT" : "KG"),
                    BOMLevel = (short)currentDepth,
                    PerAssemblyQty = qty,
                    ModifiedDate = versionStart.AddDays(random.Next(0, 30))
                };

                rows.Add(row);

                if (versionEnd != DateTime.MinValue)
                {
                    versionStart = versionEnd.AddDays(random.Next(1, 60));
                }
            }

            // Collect interesting mid-level nodes based on preference
            if (midLevelProducts != null && currentDepth >= 2 && currentDepth < options.MaxDepth)
            {
                bool collect = false;

                switch (options.PreferredMidLevelDepth)
                {
                    case MidLevelPreference.Shallow:
                        collect = currentDepth <= 3;
                        break;
                    case MidLevelPreference.Balanced:
                        collect = currentDepth <= 5;
                        break;
                    case MidLevelPreference.Deep:
                        collect = currentDepth >= 4;
                        break;
                }

                if (collect && (options.ExcludedDepths == null || !options.ExcludedDepths.Contains(currentDepth)))
                {
                    midLevelProducts.Add(currentAssemblyId);
                }
            }

            // Recurse with decreasing probability at deeper levels (realistic)
            double recurseProbability = 1.0 - (currentDepth * 0.12);
            if (random.NextDouble() < recurseProbability)
            {
                GenerateBomTree(componentId, currentDepth + 1, options, random, rows, ref nextProductId, existingComponents, midLevelProducts);
            }
        }
    }

    // --- Helper distributions for realism ---

    private static int SamplePowerLawBranching(double average, double skew, Random random)
    {
        // Simple power-law approximation
        double u = random.NextDouble();
        double value = average * Math.Pow(u, -1.0 / skew);
        return Math.Max(1, (int)Math.Round(value));
    }

    private static int SampleVersionCount(GenerationOptions options, Random random)
    {
        if (random.NextDouble() < options.ProbabilitySingleVersion)
            return 1;

        // Remaining relationships follow a decaying distribution
        double r = random.NextDouble();
        if (r < 0.55) return 2;
        if (r < 0.80) return 3;
        if (r < 0.93) return 4;
        return Math.Min(options.MaxVersionsPerRelationship, 5 + random.Next(0, 3));
    }

    private static decimal GenerateRealisticQuantity(Random random)
    {
        // Mix of common real-world patterns
        double r = random.NextDouble();

        if (r < 0.55) return 1.0m;                           // Very common
        if (r < 0.72) return Math.Round((decimal)(random.NextDouble() * 3 + 1), 2);
        if (r < 0.85) return Math.Round((decimal)(random.NextDouble() * 0.9 + 0.1), 2); // fractions
        if (r < 0.94) return Math.Round((decimal)(random.NextDouble() * 8 + 2), 1);
        return Math.Round((decimal)(random.NextDouble() * 25 + 4), 0); // occasional high qty
    }

    private static DateTime RandomDateInRange(DateTime start, DateTime end, Random random)
    {
        int range = (end - start).Days;
        return start.AddDays(random.Next(0, Math.Max(1, range)));
    }

    private static void WriteCsv(string path, List<BomRow> rows)
    {
        var sb = new StringBuilder();

        // Header (matching AdventureWorks format)
        sb.AppendLine("BillOfMaterialsID|ProductAssemblyID|ComponentID|StartDate|EndDate|UnitMeasureCode|BOMLevel|PerAssemblyQty|ModifiedDate");

        foreach (var row in rows)
        {
            sb.Append(row.BillOfMaterialsID).Append('|');
            sb.Append(row.ProductAssemblyID).Append('|');
            sb.Append(row.ComponentID).Append('|');
            sb.Append(row.StartDate.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append('|');
            sb.Append(row.EndDate?.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "").Append('|');
            sb.Append(row.UnitMeasureCode).Append('|');
            sb.Append(row.BOMLevel).Append('|');
            sb.Append(row.PerAssemblyQty.ToString("0.00")).Append('|');
            sb.AppendLine(row.ModifiedDate.ToString("yyyy-MM-dd HH:mm:ss.fff"));
        }

        File.WriteAllText(path, sb.ToString());
    }

    private class BomRow
    {
        public int BillOfMaterialsID { get; set; }
        public int ProductAssemblyID { get; set; }
        public int ComponentID { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string UnitMeasureCode { get; set; } = "EA";
        public short BOMLevel { get; set; }
        public decimal PerAssemblyQty { get; set; }
        public DateTime ModifiedDate { get; set; }
    }

    private static void WriteRecommendedTestsFile(string path, GenerationResult result)
    {
        // --- Human-readable .txt version ---
        var sb = new StringBuilder();
        sb.AppendLine("# Recommended ProductIDs for BOM Performance Baseline");
        sb.AppendLine("# Generated by SyntheticBomGenerator");
        sb.AppendLine($"# Total relationships: {result.TotalRelationships}");
        sb.AppendLine($"# Total unique products: {result.TotalUniqueProducts}");
        sb.AppendLine();

        sb.AppendLine("## Top-level assemblies (good for full BOM explosions)");
        foreach (int id in result.RecommendedTopLevelProducts)
        {
            sb.AppendLine(id.ToString());
        }

        sb.AppendLine();
        sb.AppendLine("## Mid-level assemblies (good for testing sub-trees)");
        foreach (int id in result.RecommendedMidLevelProducts)
        {
            sb.AppendLine(id.ToString());
        }

        sb.AppendLine();
        sb.AppendLine("# Usage with the data loader:");
        sb.AppendLine("# dotnet run -- --run-bom-baseline --source <folder-containing-synthetic-bom.csv>");
        sb.AppendLine();
        sb.AppendLine("# Also generated:");
        sb.AppendLine("#   .recommended-tests.json  (for scripts/automation)");
        sb.AppendLine("#   .recommended-tests.cs    (ready-to-paste C# arrays - see BomBaselineTestIds)");

        File.WriteAllText(path, sb.ToString());

        // --- Machine-readable .json version ---
        string jsonPath = Path.ChangeExtension(path, ".json");

        var jsonObject = new
        {
            metadata = new
            {
                totalRelationships = result.TotalRelationships,
                totalUniqueProducts = result.TotalUniqueProducts,
                generatedAt = DateTime.UtcNow.ToString("o")
            },
            recommendedTopLevelProducts = result.RecommendedTopLevelProducts,
            recommendedMidLevelProducts = result.RecommendedMidLevelProducts,
            usage = new
            {
                exampleCommand = "dotnet run -- --run-bom-baseline --source <folder-containing-synthetic-bom.csv>",
                csharpSnippetFile = "synthetic-bom.recommended-tests.cs (contains BomBaselineTestIds.TopLevel / MidLevel)"
            }
        };

        var json = System.Text.Json.JsonSerializer.Serialize(jsonObject, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true
        });

        File.WriteAllText(jsonPath, json);

        result.RecommendedTestsFilePath = jsonPath; // prefer JSON path for automation

        // --- Ready-to-paste C# version (the main deliverable for the "last two improvements") ---
        string csPath = Path.ChangeExtension(path, ".cs");
        WriteCSharpTestIdsFile(csPath, result);
        result.RecommendedTestsCSharpPath = csPath;
    }

    private static void WriteCSharpTestIdsFile(string path, GenerationResult result)
    {
        var sb = new StringBuilder();

        sb.AppendLine("// ============================================================");
        sb.AppendLine("// Ready-to-paste C# arrays for BOM performance baseline");
        sb.AppendLine("// Generated by SyntheticBomGenerator");
        sb.AppendLine($"// Total relationships: {result.TotalRelationships:N0}");
        sb.AppendLine($"// Total unique products: {result.TotalUniqueProducts:N0}");
        sb.AppendLine("// Generated: " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC");
        sb.AppendLine("//");
        sb.AppendLine("// COPY EVERYTHING BELOW THIS LINE into your benchmark / test code");
        sb.AppendLine("// ============================================================");
        sb.AppendLine();
        sb.Append("var topLevelTestIds = new[] { ");
        sb.Append(string.Join(", ", result.RecommendedTopLevelProducts));
        sb.AppendLine(" };");
        sb.AppendLine();
        sb.Append("var midLevelTestIds = new[] { ");
        sb.Append(string.Join(", ", result.RecommendedMidLevelProducts));
        sb.AppendLine(" };");
        sb.AppendLine();
        sb.AppendLine("// Then pass them directly:");
        sb.AppendLine("// await benchmark.RunFullBaselineAsync(");
        sb.AppendLine("//     productIdsToTest: topLevelTestIds,");
        sb.AppendLine("//     componentIdsToTest: midLevelTestIds,");
        sb.AppendLine("//     estimatedTotalBomVersions: <from generator metadata or docs/19>,");
        sb.AppendLine("//     expectedAnnualNewVersions: <from generator metadata or docs/19>");
        sb.AppendLine("// );");
        sb.AppendLine();
        sb.AppendLine("// (The static class form below is also available if you prefer a reusable constant.)");
        sb.AppendLine();
        sb.AppendLine("/*");
        sb.AppendLine("public static class BomBaselineTestIds");
        sb.AppendLine("{");
        sb.AppendLine("    public static readonly int[] TopLevel = new[] { " + string.Join(", ", result.RecommendedTopLevelProducts) + " };");
        sb.AppendLine("    public static readonly int[] MidLevel = new[] { " + string.Join(", ", result.RecommendedMidLevelProducts) + " };");
        sb.AppendLine("}");
        sb.AppendLine("*/");

        File.WriteAllText(path, sb.ToString());
    }
}
