namespace AvwDataLoader.Models;

public class ProductInventory
{
    public int ProductID { get; set; }
    public short LocationID { get; set; }
    public string Shelf { get; set; } = string.Empty;
    public byte Bin { get; set; }
    public short Quantity { get; set; }
    public short SafetyStockLevel { get; set; }
    public short ReorderPoint { get; set; }
    public DateTime ModifiedDate { get; set; }
}
