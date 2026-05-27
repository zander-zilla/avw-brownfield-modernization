using System.CommandLine;
using AvwDataLoader.Services;

namespace AvwDataLoader;

class Program
{
    static async Task<int> Main(string[] args)
    {
        var sourceOption = new Option<string>(
            name: "--source",
            description: "Path to the AdventureWorks OLTP CSV folder",
            getDefaultValue: () => "../sql/adventure-works/oltp-install-script/");

        var regionOption = new Option<string>(
            name: "--region",
            description: "AWS region",
            getDefaultValue: () => "us-east-1");

        var coreTableOption = new Option<string>(
            name: "--core-table",
            description: "Name of the AdventureWorks-Core table",
            getDefaultValue: () => "AdventureWorks-Core");

        var partyTableOption = new Option<string>(
            name: "--party-table",
            description: "Name of the AdventureWorks-Party table",
            getDefaultValue: () => "AdventureWorks-Party");

        var validateOption = new Option<bool>(
            name: "--validate",
            description: "Run validation/reconciliation after loading",
            getDefaultValue: () => false);

        var loadPartyOption = new Option<bool>(
            name: "--load-party",
            description: "Load data into the Party table",
            getDefaultValue: () => true);

        var loadCoreOption = new Option<bool>(
            name: "--load-core",
            description: "Load data into the Core table",
            getDefaultValue: () => true);

        var dryRunOption = new Option<bool>(
            name: "--dry-run",
            description: "Prepare data but do not write to DynamoDB",
            getDefaultValue: () => false);

        var backfillBomIndexesOption = new Option<bool>(
            name: "--backfill-bom-indexes",
            description: "Backfill/repair GSI6 and GSI7 keys on existing BillOfMaterials items (does not reload data)",
            getDefaultValue: () => false);

        var loadBomOnlyOption = new Option<bool>(
            name: "--load-bom-only",
            description: "Load ONLY BillOfMaterials data (ideal for performance & cost baseline testing of BOM patterns)",
            getDefaultValue: () => false);

        var runBomBaselineOption = new Option<bool>(
            name: "--run-bom-baseline",
            description: "Run the BOM performance & cost baseline queries (see docs/19)",
            getDefaultValue: () => false);

        var generateSyntheticBomOption = new Option<bool>(
            name: "--generate-synthetic-bom",
            description: "Generate a large synthetic BillOfMaterials.csv for performance testing",
            getDefaultValue: () => false);

        // Synthetic BOM generator parameters
        var bomAssembliesOption = new Option<int>("--bom-assemblies", () => 500, "Number of top-level assemblies for synthetic BOM");
        var bomDepthOption = new Option<int>("--bom-depth", () => 7, "Max depth of synthetic BOM trees");
        var bomBranchingOption = new Option<double>("--bom-branching", () => 3.8, "Average branching factor for synthetic BOM");
        var bomVersionsOption = new Option<int>("--bom-versions", () => 5, "Max historical versions per BOM relationship");

        var recommendedTopLevelOption = new Option<int>("--recommended-top-level", () => 8, "Number of recommended top-level ProductIDs for baseline testing");
        var recommendedMidLevelOption = new Option<int>("--recommended-mid-level", () => 8, "Number of recommended mid-level ProductIDs for baseline testing");

        var midLevelPreferenceOption = new Option<AvwDataLoader.Generators.MidLevelPreference>("--mid-level-preference", () => AvwDataLoader.Generators.MidLevelPreference.Balanced, "Preference for mid-level recommended nodes: Shallow, Balanced, or Deep");

        var excludeDepthsOption = new Option<string>("--exclude-depths", () => "", "Comma-separated list of depths to exclude entirely from synthetic BOM generation (e.g. \"2,4,5\"). Useful for controlled tree-shape experiments.");

        var prepareBomBaselineOption = new Option<bool>(
            name: "--prepare-bom-baseline",
            description: "One-command: Generate synthetic BOM data + load it + backfill indexes + validate + run baseline",
            getDefaultValue: () => false);

        var rootCommand = new RootCommand("AdventureWorks → DynamoDB v1 Data Loader (follows docs/15-data-loading-strategy.md)");
        rootCommand.AddOption(sourceOption);
        rootCommand.AddOption(regionOption);
        rootCommand.AddOption(coreTableOption);
        rootCommand.AddOption(partyTableOption);
        rootCommand.AddOption(validateOption);
        rootCommand.AddOption(loadPartyOption);
        rootCommand.AddOption(loadCoreOption);
        rootCommand.AddOption(dryRunOption);
        rootCommand.AddOption(backfillBomIndexesOption);
        rootCommand.AddOption(loadBomOnlyOption);
        rootCommand.AddOption(runBomBaselineOption);
        rootCommand.AddOption(generateSyntheticBomOption);

        // Synthetic BOM parameters
        rootCommand.AddOption(bomAssembliesOption);
        rootCommand.AddOption(bomDepthOption);
        rootCommand.AddOption(bomBranchingOption);
        rootCommand.AddOption(bomVersionsOption);
        rootCommand.AddOption(recommendedTopLevelOption);
        rootCommand.AddOption(recommendedMidLevelOption);
        rootCommand.AddOption(midLevelPreferenceOption);
        rootCommand.AddOption(excludeDepthsOption);
        rootCommand.AddOption(prepareBomBaselineOption);

        rootCommand.SetHandler(async (sourcePath, region, coreTable, partyTable, runValidate, loadParty, loadCore, dryRun, backfillBom, loadBomOnly, runBomBaseline, generateSyntheticBom,
            bomAssemblies, bomDepth, bomBranching, bomVersions, recommendedTopLevel, recommendedMidLevel, midLevelPreference, excludeDepths, prepareBomBaseline) =>
        {
            Console.WriteLine("=== AdventureWorks → DynamoDB v1 Data Loader ===");
            Console.WriteLine($"Source     : {sourcePath}");
            Console.WriteLine($"Region     : {region}");
            Console.WriteLine($"Core Table : {coreTable}");
            Console.WriteLine($"Party Table: {partyTable}");
            Console.WriteLine($"Load Party : {loadParty}");
            Console.WriteLine($"Load Core  : {loadCore}");
            Console.WriteLine($"Load BOM Only: {loadBomOnly}");
            Console.WriteLine($"Run BOM Baseline: {runBomBaseline}");
            Console.WriteLine($"Generate Synthetic BOM: {generateSyntheticBom}");
            Console.WriteLine($"Prepare BOM Baseline: {prepareBomBaseline}");
            if (generateSyntheticBom || prepareBomBaseline)
            {
                Console.WriteLine($"  Recommended Top-Level: {recommendedTopLevel}");
                Console.WriteLine($"  Recommended Mid-Level: {recommendedMidLevel}");
                Console.WriteLine($"  Mid-Level Preference : {midLevelPreference}");
                Console.WriteLine($"  Exclude Depths       : {excludeDepths}");
            }
            Console.WriteLine($"Dry Run    : {dryRun}");
            Console.WriteLine($"Validate   : {runValidate}");
            Console.WriteLine($"Backfill BOM Indexes: {backfillBom}\n");

            try
            {
                var denormService = new DenormalizationService();
                var writer = new DynamoDbWriter(region, coreTable, partyTable);

                if (prepareBomBaseline)
                {
                    Console.WriteLine("🚀 --prepare-bom-baseline: Setting up full realistic BOM test environment...\n");

                    // 1. Generate synthetic BOM data
                    var genOptions = new AvwDataLoader.Generators.SyntheticBomGenerator.GenerationOptions
                    {
                        NumberOfTopLevelAssemblies = bomAssemblies,
                        MaxDepth = bomDepth,
                        AverageBranchingFactor = bomBranching,
                        MaxVersionsPerRelationship = bomVersions,
                        RecommendedTopLevelCount = recommendedTopLevel,
                        RecommendedMidLevelCount = recommendedMidLevel,
                        PreferredMidLevelDepth = midLevelPreference,
                        ExcludedDepths = ParseExcludedDepths(excludeDepths),
                        OutputPath = Path.Combine(sourcePath, "synthetic-bom.csv")
                    };

                    var genResult = AvwDataLoader.Generators.SyntheticBomGenerator.Generate(genOptions);

                    // Rough estimate of total versions created (used for GSI7 storage cost projection)
                    long estimatedVersions = (long)(bomAssemblies * 3.5 * bomDepth * (bomVersions * 0.6));
                    long expectedAnnualGrowth = (long)(estimatedVersions * 0.18);

                    // Use recommended IDs from the generator if available
                    var topLevelTestIds = genResult.RecommendedTopLevelProducts.Take(5).ToArray();
                    var midLevelTestIds = genResult.RecommendedMidLevelProducts.Take(5).ToArray();

                    if (topLevelTestIds.Length == 0)
                    {
                        topLevelTestIds = new[] { 100000, 100010, 100050 };
                        midLevelTestIds = new[] { 100001, 100020, 100100 };
                    }

                    if (!dryRun)
                    {
                        // 2. Load only the generated BOM data
                        var coreLoader = new CoreLoader(sourcePath, writer, denormService);
                        await coreLoader.LoadBomOnlyAsync(false);

                        // 3. Backfill GSI6/GSI7
                        await coreLoader.BackfillBomIndexesAsync(false);

                        // 4. Run validation
                        var validator = new ValidationService(region, coreTable, partyTable);
                        await validator.RunBasicValidationAsync();

                        // 5. Run the performance baseline with GSI7 storage projections
                        var benchmark = new AvwDataLoader.Benchmarks.BomPerformanceBenchmark(writer.Client, coreTable);
                        await benchmark.RunFullBaselineAsync(
                            productIdsToTest: topLevelTestIds,
                            componentIdsToTest: midLevelTestIds,
                            estimatedTotalBomVersions: estimatedVersions,
                            expectedAnnualNewVersions: expectedAnnualGrowth
                        );
                    }
                    else
                    {
                        Console.WriteLine("[DRY RUN] Skipping load, backfill, validation, and benchmark.");
                        Console.WriteLine($"[DRY RUN] Would have used ~{estimatedVersions:N0} estimated BOM versions for GSI7 cost modeling.");
                    }

                    if (!string.IsNullOrEmpty(genResult.RecommendedTestsCSharpPath))
                    {
                        Console.WriteLine($"\nReady-to-paste C# for your benchmarks: {Path.GetFullPath(genResult.RecommendedTestsCSharpPath)}");
                    }

                    Console.WriteLine("\n✅ --prepare-bom-baseline complete.");
                    return; // Exit early after full preparation
                }

                if (loadParty)
                {
                    var partyLoader = new PartyLoader(sourcePath, writer, denormService);
                    await partyLoader.LoadAsync(dryRun);
                }

                if (loadBomOnly)
                {
                    var coreLoader = new CoreLoader(sourcePath, writer, denormService);
                    await coreLoader.LoadBomOnlyAsync(dryRun);
                }
                else if (loadCore)
                {
                    var coreLoader = new CoreLoader(sourcePath, writer, denormService);
                    await coreLoader.LoadAsync(dryRun);
                }

                if (!loadParty && !loadCore && !loadBomOnly)
                {
                    Console.WriteLine("⚠️  No load targets specified. Use --load-party, --load-core, or --load-bom-only.");
                }
                else if (!dryRun)
                {
                    Console.WriteLine("\n✅ Data loading completed successfully.");
                }
                else
                {
                    Console.WriteLine("\n✅ Dry run completed (no data written).");
                }

                if (runValidate && !dryRun)
                {
                    var validator = new ValidationService(region, coreTable, partyTable);
                    await validator.RunBasicValidationAsync();
                }

                if (backfillBom)
                {
                    var coreLoader = new CoreLoader(sourcePath, writer, denormService);
                    await coreLoader.BackfillBomIndexesAsync(dryRun);
                }

                if (runBomBaseline && !dryRun)
                {
                    var benchmark = new AvwDataLoader.Benchmarks.BomPerformanceBenchmark(writer.Client, coreTable);
                    // Representative products + components from AdventureWorks
                    await benchmark.RunFullBaselineAsync(
                        productIdsToTest: new[] { 771, 777, 514 },
                        componentIdsToTest: new[] { 772, 774, 512 }
                        // Pass estimatedTotalBomVersions and expectedAnnualNewVersions for GSI7 cost projections
                    );
                }

                if (generateSyntheticBom)
                {
                    var options = new AvwDataLoader.Generators.SyntheticBomGenerator.GenerationOptions
                    {
                        NumberOfTopLevelAssemblies = bomAssemblies,
                        MaxDepth = bomDepth,
                        AverageBranchingFactor = bomBranching,
                        MaxVersionsPerRelationship = bomVersions,
                        RecommendedTopLevelCount = recommendedTopLevel,
                        RecommendedMidLevelCount = recommendedMidLevel,
                        PreferredMidLevelDepth = midLevelPreference,
                        ExcludedDepths = ParseExcludedDepths(excludeDepths),
                        OutputPath = Path.Combine(sourcePath, "synthetic-bom.csv")
                    };

                    var genResult = AvwDataLoader.Generators.SyntheticBomGenerator.Generate(options);
                    Console.WriteLine("\nSynthetic BOM data generated. You can now point --source at a folder containing this file for larger-scale testing.");

                    // Print recommended test IDs for convenience
                    if (genResult.RecommendedTopLevelProducts.Any())
                    {
                        Console.WriteLine("\nRecommended ProductIDs for --run-bom-baseline:");
                        Console.WriteLine("  Top-level: " + string.Join(", ", genResult.RecommendedTopLevelProducts));
                        Console.WriteLine("  Mid-level: " + string.Join(", ", genResult.RecommendedMidLevelProducts));
                    }

                    if (!string.IsNullOrEmpty(genResult.RecommendedTestsFilePath))
                    {
                        Console.WriteLine($"\nRecommended tests file (JSON): {genResult.RecommendedTestsFilePath}");
                    }
                    if (!string.IsNullOrEmpty(genResult.RecommendedTestsCSharpPath))
                    {
                        Console.WriteLine($"Ready-to-paste C# snippet : {genResult.RecommendedTestsCSharpPath}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"\n❌ Error: {ex.Message}");
                if (ex.InnerException != null)
                    Console.WriteLine($"   Inner: {ex.InnerException.Message}");
            }
        }, sourceOption, regionOption, coreTableOption, partyTableOption, validateOption, loadPartyOption, loadCoreOption, dryRunOption, backfillBomIndexesOption, loadBomOnlyOption, runBomBaselineOption, generateSyntheticBomOption,
            bomAssembliesOption, bomDepthOption, bomBranchingOption, bomVersionsOption, recommendedTopLevelOption, recommendedMidLevelOption, midLevelPreferenceOption, excludeDepthsOption, prepareBomBaselineOption);

        return await rootCommand.InvokeAsync(args);
    }

    private static List<int> ParseExcludedDepths(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return new List<int>();

        return input
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out int d) ? d : -1)
            .Where(d => d >= 1)
            .Distinct()
            .OrderBy(d => d)
            .ToList();
    }
}
