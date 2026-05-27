namespace AvwDataLoader.Models;

public class BillOfMaterials
{
    public int BillOfMaterialsID { get; set; }
    public int? ProductAssemblyID { get; set; }
    public int ComponentID { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string UnitMeasureCode { get; set; } = string.Empty;
    public short BOMLevel { get; set; }
    public decimal PerAssemblyQty { get; set; }
    public DateTime ModifiedDate { get; set; }

    // Computed during loading (see HierarchyBuilder.BuildBomPaths)
    public string? Path { get; set; }
    public string? PathPrefix { get; set; }
}
