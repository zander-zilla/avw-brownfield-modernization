namespace Avw.DualWrite.Models;

/// <summary>
/// Lightweight SalesOrder model for dual-write demonstration.
/// In a real application this would likely be your domain entity.
/// </summary>
public class SalesOrder
{
    public int SalesOrderID { get; set; }
    public int CustomerID { get; set; }
    public string? CustomerName { get; set; }
    public int? SalesPersonID { get; set; }
    public string? SalesPersonName { get; set; }
    public DateTime OrderDate { get; set; }
    public decimal TotalDue { get; set; }
    public List<SalesOrderLine> Lines { get; set; } = new();
}
