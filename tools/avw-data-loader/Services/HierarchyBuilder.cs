using AvwDataLoader.Models;

namespace AvwDataLoader.Services;

/// <summary>
/// Builds Path and PathPrefix for Employee hierarchy (and later BOM).
/// 
/// Follows the strategy in docs/15-data-loading-strategy.md (Section 5).
/// Uses the OrganizationNode string from the CSV (e.g. "/1/45/892/274/").
/// </summary>
public static class HierarchyBuilder
{
    /// <summary>
    /// Builds Path and PathPrefix for all employees in place.
    /// </summary>
    public static void BuildEmployeePaths(List<Employee> employees)
    {
        if (employees == null || employees.Count == 0)
            return;

        // Map BusinessEntityID → Employee for fast lookup
        var employeeMap = employees.ToDictionary(e => e.BusinessEntityID, e => e);

        foreach (var emp in employees)
        {
            if (string.IsNullOrWhiteSpace(emp.OrganizationNode))
            {
                // CEO or top-level nodes sometimes have empty OrganizationNode
                emp.Path = emp.BusinessEntityID.ToString();
                emp.PathPrefix = string.Empty;
                continue;
            }

            // Convert "/1/45/892/274/" → ["1", "45", "892", "274"]
            var segments = emp.OrganizationNode
                .Trim('/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries);

            if (segments.Length == 0)
                continue;

            emp.Path = string.Join("#", segments);
            emp.PathPrefix = string.Join("#", segments.Take(segments.Length - 1)) + "#";
        }

        Console.WriteLine($"[HierarchyBuilder] Built Path/PathPrefix for {employees.Count} employees.");
    }

    // ==================== BOM Hierarchy (Pragmatic Structural Paths) ====================

    /// <summary>
    /// Builds Path and PathPrefix for BillOfMaterials relationships.
    ///
    /// IMPORTANT (as of June 2026 revision - see docs/10 and docs/15):
    /// This implementation builds BEST-EFFORT STRUCTURAL paths only.
    /// It completely ignores StartDate/EndDate and produces a single tree
    /// using whatever relationships are present in the input data.
    ///
    /// Consequences:
    /// - Paths represent the "latest known" structure.
    /// - They are useful for debugging and some current-state queries.
    /// - They are NOT safe for historical "as of @CheckDate" explosions without
    ///   an additional date-range filter on StartDate/EndDate.
    /// - True time-aware versioning (separate paths per overlapping effective
    ///   date range) is deliberately out of scope for v1 loader.
    ///
    /// For current-state operational explosions, prefer GSI6 (populated only
    /// for rows where EndDate IS NULL) + a small application filter.
    /// For historical P1 queries, always query the base table partition and
    /// filter by date in the application.
    /// </summary>
    public static void BuildBomPaths(List<BillOfMaterials> boms)
    {
        if (boms == null || boms.Count == 0)
            return;

        // Build graph: Parent ProductAssemblyID → list of direct component BOM records
        var graph = boms
            .Where(b => b.ProductAssemblyID.HasValue)
            .GroupBy(b => b.ProductAssemblyID!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Find root assemblies (products that appear as assemblies but are never components of anything else)
        var allComponentIds = boms.Select(b => b.ComponentID).ToHashSet();
        var roots = boms
            .Where(b => b.ProductAssemblyID.HasValue && !allComponentIds.Contains(b.ProductAssemblyID.Value))
            .Select(b => b.ProductAssemblyID!.Value)
            .Distinct()
            .ToList();

        if (!roots.Any())
        {
            // Fallback for data that may not have clean roots
            roots = boms
                .Where(b => b.ProductAssemblyID.HasValue)
                .Select(b => b.ProductAssemblyID!.Value)
                .Distinct()
                .ToList();
        }

        foreach (var rootId in roots.Distinct())
        {
            TraverseBom(rootId, "", graph);
        }

        Console.WriteLine($"[HierarchyBuilder] Built best-effort structural BOM paths for {boms.Count} relationships (temporal correctness requires query-time date filtering).");
    }

    private static void TraverseBom(int currentProductId, string currentPath,
        Dictionary<int, List<BillOfMaterials>> graph)
    {
        if (!graph.ContainsKey(currentProductId))
            return;

        foreach (var bom in graph[currentProductId])
        {
            string newPath = string.IsNullOrEmpty(currentPath)
                ? bom.ComponentID.ToString()
                : $"{currentPath}#{bom.ComponentID}";

            string newPathPrefix = string.IsNullOrEmpty(currentPath)
                ? $"{bom.ComponentID}#"
                : $"{currentPath}#";

            bom.Path = newPath;
            bom.PathPrefix = newPathPrefix;

            // Recurse down the component tree (structural only)
            TraverseBom(bom.ComponentID, newPath, graph);
        }
    }
}
