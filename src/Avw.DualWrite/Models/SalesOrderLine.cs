namespace Avw.DualWrite.Models;

public class SalesOrderLine
{
    public int SalesOrderDetailID { get; set; }
    public int ProductID { get; set; }
    public string? ProductName { get; set; }
    public short OrderQty { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
}
