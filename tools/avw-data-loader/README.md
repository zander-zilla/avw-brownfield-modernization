# AvwDataLoader — AdventureWorks to DynamoDB v1 Loader

This tool loads data from the AdventureWorks SQL Server CSVs into the two-table DynamoDB design defined in `docs/12-single-table-design-v1.md`.

It follows the detailed strategy outlined in **`docs/15-data-loading-strategy.md`**.

## Goals

- Transform relational data into the locked single-table (hybrid) model
- Correctly populate PK/SK and all GSI keys
- Perform required denormalization
- Build `Path` / `PathPrefix` for Employee and BOM hierarchies
- Be idempotent and restartable where possible

## Recommended Loading Order (per docs/15)

1. **AdventureWorks-Party**
   - Person
   - Department
   - Employee (with hierarchy path building)
   - EmployeeDepartmentHistory

2. **AdventureWorks-Core** (reference data first)
   - Product, Customer, SalesPerson, SalesTerritory
   - SalesOrderHeader + SalesOrderDetail (with denormalization)
   - BillOfMaterials (with temporal + path logic)
   - ProductInventory, WorkOrder, etc.

## Project Structure

```
tools/avw-data-loader/
├── AvwDataLoader.csproj
├── Program.cs
├── Models/                 # POCO classes mapped from CSVs
├── Services/
│   ├── DynamoDbWriter.cs   # Batch + Transact writes
│   ├── HierarchyBuilder.cs # Path / PathPrefix logic
│   └── CsvLoader.cs
├── Loaders/
│   ├── PartyLoader.cs
│   └── CoreLoader.cs
└── README.md
```

## Current Status (Phase 2 — In Progress)

**Completed so far:**
- Project scaffolding (.NET 8 console app)
- Core model classes (including SalesOrderHeader, SalesOrderDetail, BillOfMaterials, SalesPerson, SalesTerritory)
- Basic CSV reader (handles pipe-delimited AdventureWorks files)
- **Real Employee hierarchy path builder**
- **DynamoDB Writer Service** (batch + transactions)
- **Denormalization Service**
- **PartyLoader** — Fully implemented
- **CoreLoader** — In progress:
  - Structure + loading order
  - Reference data loading + **real denormalization**
  - SalesOrderHeader + Detail conversion (with GSI1/GSI2 key population)
  - **BillOfMaterials** with:
    - Proper Path / PathPrefix hierarchy building
    - Time-aware active status detection
    - GSI6-ActiveBOM population (only for currently active relationships)
  - ProductInventory (GSI4) + WorkOrder (GSI5) loading + key population
- **Command-line interface** using System.CommandLine (fully functional)
- High-level flow + demo in `Program.cs`

**Next immediate work:**
- Full integration test with real data volume
- Broader pattern coverage + checksum-style validation
- Performance / throughput testing of the loader

See the main project roadmap for context on how this fits into the overall brownfield cutover.

## BOM Performance Baseline Workflow (Recommended for 4.2)

### The One-Command Way (Strongly Recommended)

```bash
dotnet run -- --prepare-bom-baseline \
              --source ./bom-test-data/ \
              --bom-assemblies 3000 \
              --bom-depth 8 \
              --bom-versions 6 \
              --exclude-depths "4"   # optional: create controlled tree shapes for experiments
```

This single command does everything:
1. Generates large synthetic BOM data
2. Loads only the BOM data
3. Backfills GSI6 + GSI7
4. Runs validation
5. Executes the full performance & cost baseline

### Manual / Step-by-Step Version

```bash
# Load realistic BOM volume + prepare indexes
dotnet run -- --load-bom-only --validate --backfill-bom-indexes

# Run the automated baseline
dotnet run -- --run-bom-baseline
```

This combination exercises:
- Loading focused BOM data at realistic volume
- GSI6 current explosions
- Historical "as of" queries (multiple dates)
- GSI7 reverse where-used (P2), both current and historical

The benchmark produces:
- A clean summary table with latency + RCU
- **Full cost estimation** including:
  - Read costs (per run + monthly projections at different volumes)
  - **GSI7 storage costs** (current size + 5-year growth projections based on churn)
  - Combined monthly/annual cost estimates

When using `--prepare-bom-baseline`, the tool automatically estimates total BOM versions from your generation parameters to produce realistic GSI7 storage cost forecasts.

## Generating Larger Synthetic BOM Data

If you want significantly more data for performance testing:

```bash
dotnet run -- --generate-synthetic-bom \
              --source ./my-test-data/ \
              --bom-assemblies 2000 \
              --bom-depth 8 \
              --bom-branching 4.2 \
              --bom-versions 6 \
              # --exclude-depths "3,5"  (uncomment to test specific tree shapes)
```

This will create:
- `synthetic-bom.csv` — the actual data
- `synthetic-bom.recommended-tests.txt` — human-readable list of good test ProductIDs
- `synthetic-bom.recommended-tests.json` — **machine-readable JSON** version (ideal for scripts, CI, or automation)

You can then load and test it with:

```bash
dotnet run -- --load-bom-only --source ./my-test-data/ --validate --backfill-bom-indexes
dotnet run -- --run-bom-baseline
```

The JSON file has this structure:

```json
{
  "metadata": {
    "totalRelationships": 12345,
    "totalUniqueProducts": 6789,
    "generatedAt": "..."
  },
  "recommendedTopLevelProducts": [100000, 100001, ...],
  "recommendedMidLevelProducts": [100015, ...],
  "usage": {
    "exampleCommand": "dotnet run -- --run-bom-baseline ..."
  }
}
```

### Synthetic BOM Generator Options (Improved Realism)

| Option                     | Description                                           | Default |
|----------------------------|-------------------------------------------------------|---------|
| `--bom-assemblies`         | Number of top-level assemblies                        | 500     |
| `--bom-depth`              | Maximum tree depth                                    | 7       |
| `--bom-branching`          | Average number of direct components                   | 3.8     |
| `--bom-versions`           | Max historical versions per relationship              | 5       |
| `--recommended-top-level`  | Number of recommended top-level ProductIDs            | 8       |
| `--recommended-mid-level`  | Number of recommended mid-level ProductIDs            | 8       |
| `--mid-level-preference`   | Preference for mid-level nodes: Shallow, Balanced, Deep | Balanced |
| `--exclude-depths`         | Comma-separated depths to skip (e.g. "2,4")           | (none)  |

- `Shallow`: Prefers nodes closer to the top (easier to test smaller sub-trees)
- `Balanced`: Mix across mid-level depths
- `Deep`: Prefers nodes deeper in the tree (good for testing large sub-assemblies)

- `--exclude-depths "2,4"`: Completely omits BOM relationships at the listed depths. This is powerful for controlled experiments (e.g. "what is the cost/performance difference between trees that have relationships at depth 3 vs. trees that jump from depth 2 directly to depth 4?").

The generator now produces three recommended-tests artifacts:
- `.recommended-tests.txt` — human readable
- `.recommended-tests.json` — for automation / scripts
- `.recommended-tests.cs` — **ready-to-paste C#** with the two `var` declarations (`topLevelTestIds` / `midLevelTestIds`) right at the top. Just copy the lines after the header comment and paste into `RunFullBaselineAsync(...)` (or any test). A commented-out static class form is included at the bottom for reuse.

The generator now uses significantly more realistic distributions:
- Power-law branching (most assemblies have few components, some have many)
- High probability of single-version relationships
- Component reuse across assemblies
- More natural quantity and engineering change date patterns

These improvements are important for getting meaningful performance and cost numbers when running the baseline in `docs/19-bom-performance-cost-baseline.md`.

## Running the Loader

The data loader now has a rich command-line interface.

```bash
dotnet run -- --source ../sql/adventure-works/oltp-install-script/ \
              --region us-east-1 \
              --core-table AdventureWorks-Core \
              --party-table AdventureWorks-Party
```

### Common Options

| Option            | Description                                      | Default                          |
|-------------------|--------------------------------------------------|----------------------------------|
| `--source`        | Path to the AdventureWorks CSV folder            | `../sql/adventure-works/oltp-install-script/` |
| `--region`        | AWS region                                       | `us-east-1`                      |
| `--core-table`    | Name of the Core DynamoDB table                  | `AdventureWorks-Core`            |
| `--party-table`   | Name of the Party DynamoDB table                 | `AdventureWorks-Party`           |
| `--load-party`    | Load data into the Party table                   | `true`                           |
| `--load-core`     | Load data into the Core table                    | `true`                           |
| `--dry-run`       | Prepare data but do **not** write to DynamoDB    | `false`                          |
| `--validate`      | Run validation after loading                     | `false`                          |

### Useful Examples

- Dry run with validation (recommended before first real load):
  ```bash
  dotnet run -- --dry-run --validate
  ```

- Load only the Core table:
  ```bash
  dotnet run -- --load-party false
  ```

- Load both + validate:
  ```bash
  dotnet run -- --validate
  ```

The `ValidationService` now also performs **advanced denormalization checks** — it verifies that fields like `CustomerName`, `SalesPersonName`, etc. contain real names rather than placeholders.

## References

- `docs/15-data-loading-strategy.md` — Primary strategy document
- `docs/12-single-table-design-v1.md` — Locked table and GSI design
- `docs/13-sample-data.md` — Example target items
- `docs/14-dotnet-examples.md` — Low-level DynamoDB patterns used by this loader

## Loading Realistic BOM Data (for Performance & Cost Baselines)

For testing the BOM patterns (especially GSI6 current explosions and historical "as of" queries), you can load **only** the BillOfMaterials data without the full sales dataset:

```bash
dotnet run -- --source ../sql/adventure-works/oltp-install-script/ \
              --region us-east-1 \
              --core-table AdventureWorks-Core \
              --load-bom-only \
              --validate \
              --backfill-bom-indexes
```

### Recommended Flow for BOM Performance Testing

1. Deploy the latest CDK stack (ensures GSI6 + GSI7 + Streams + Lambda maintainer exist).
2. Run the BOM-only load (as shown above).
3. The `--backfill-bom-indexes` ensures GSI6/GSI7 are correctly populated even if you loaded partial data.
4. Use `--validate` to run the enhanced BOM index checks (including GSI7 reverse where-used spot checks).
5. Run your performance baseline queries from `docs/19-bom-performance-cost-baseline.md` and `docs/14-dotnet-examples.md`.

### Notes on Data Volume

- The standard AdventureWorks `BillOfMaterials.csv` contains ~2,679 relationships.
- This is sufficient for functional validation and initial performance baselines.
- For more "realistic" volume testing, you can:
  - Duplicate rows in the CSV (with adjusted dates/IDs).
  - Generate synthetic deeper trees.
  - Use the `--dry-run` flag first to inspect how many items would be written.

After loading, the `BackfillBomIndexesAsync` method and the Streams Lambda (`bom-gsi6-maintainer`) will keep the active BOM index (GSI6) in good shape as you simulate changes.
