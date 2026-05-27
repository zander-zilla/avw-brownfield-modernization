using Amazon.DynamoDBv2.Model;

namespace AvwDataLoader.Services;

/// <summary>
/// Handles denormalization of fields during data loading.
/// 
/// Per docs/15-data-loading-strategy.md and the locked design in docs/12:
/// We embed frequently needed display names directly on items to avoid joins at query time.
/// 
/// This service assumes reference data has been pre-loaded into memory dictionaries.
/// </summary>
public class DenormalizationService
{
    // In-memory lookups (loaded once at startup for performance)
    private readonly Dictionary<int, string> _customerNames = new();
    private readonly Dictionary<int, string> _productNames = new();
    private readonly Dictionary<int, string> _productNumbers = new();
    private readonly Dictionary<int, string> _salesPersonNames = new();
    private readonly Dictionary<int, string> _territoryNames = new();
    private readonly Dictionary<int, string> _employeeNames = new();

    /// <summary>
    /// Load reference data into the service for fast lookups.
    /// Call this once before processing transactional data.
    /// </summary>
    public void LoadReferenceData(
        Dictionary<int, string> customerNames,
        Dictionary<int, string> productNames,
        Dictionary<int, string> productNumbers,
        Dictionary<int, string> salesPersonNames,
        Dictionary<int, string> territoryNames,
        Dictionary<int, string> employeeNames)
    {
        _customerNames.Clear();
        foreach (var kvp in customerNames) _customerNames[kvp.Key] = kvp.Value;

        _productNames.Clear();
        foreach (var kvp in productNames) _productNames[kvp.Key] = kvp.Value;

        _productNumbers.Clear();
        foreach (var kvp in productNumbers) _productNumbers[kvp.Key] = kvp.Value;

        _salesPersonNames.Clear();
        foreach (var kvp in salesPersonNames) _salesPersonNames[kvp.Key] = kvp.Value;

        _territoryNames.Clear();
        foreach (var kvp in territoryNames) _territoryNames[kvp.Key] = kvp.Value;

        _employeeNames.Clear();
        foreach (var kvp in employeeNames) _employeeNames[kvp.Key] = kvp.Value;
    }

    /// <summary>
    /// Enriches a SalesOrder header item with denormalized names.
    /// </summary>
    public void EnrichSalesOrder(Dictionary<string, AttributeValue> item)
    {
        if (item.TryGetValue("CustomerID", out var customerIdAttr) &&
            int.TryParse(customerIdAttr.N, out int customerId) &&
            _customerNames.TryGetValue(customerId, out var customerName))
        {
            item["CustomerName"] = new AttributeValue { S = customerName };
        }

        if (item.TryGetValue("SalesPersonID", out var salesPersonIdAttr) &&
            int.TryParse(salesPersonIdAttr.N, out int salesPersonId) &&
            _salesPersonNames.TryGetValue(salesPersonId, out var salesPersonName))
        {
            item["SalesPersonName"] = new AttributeValue { S = salesPersonName };
        }

        if (item.TryGetValue("TerritoryID", out var territoryIdAttr) &&
            int.TryParse(territoryIdAttr.N, out int territoryId) &&
            _territoryNames.TryGetValue(territoryId, out var territoryName))
        {
            item["TerritoryName"] = new AttributeValue { S = territoryName };
        }
    }

    /// <summary>
    /// Enriches a SalesOrderLine item with Product name and number.
    /// </summary>
    public void EnrichSalesOrderLine(Dictionary<string, AttributeValue> item)
    {
        if (item.TryGetValue("ProductID", out var productIdAttr) &&
            int.TryParse(productIdAttr.N, out int productId))
        {
            if (_productNames.TryGetValue(productId, out var productName))
                item["ProductName"] = new AttributeValue { S = productName };

            if (_productNumbers.TryGetValue(productId, out var productNumber))
                item["ProductNumber"] = new AttributeValue { S = productNumber };
        }
    }

    /// <summary>
    /// Enriches an Employee item with current manager name and department info.
    /// (Department enrichment would require loading EmployeeDepartmentHistory + Department tables)
    /// </summary>
    public void EnrichEmployee(Dictionary<string, AttributeValue> item)
    {
        if (item.TryGetValue("ManagerID", out var managerIdAttr) &&
            int.TryParse(managerIdAttr.N, out int managerId) &&
            _employeeNames.TryGetValue(managerId, out var managerName))
        {
            item["ManagerName"] = new AttributeValue { S = managerName };
        }

        // Note: Department name enrichment typically requires joining EmployeeDepartmentHistory + Department
        // This can be added in a later pass.
    }

    /// <summary>
    /// Enriches a BillOfMaterials item with the component Product name.
    /// </summary>
    public void EnrichBillOfMaterials(Dictionary<string, AttributeValue> item)
    {
        if (item.TryGetValue("ComponentID", out var componentIdAttr) &&
            int.TryParse(componentIdAttr.N, out int componentId) &&
            _productNames.TryGetValue(componentId, out var productName))
        {
            item["ComponentProductName"] = new AttributeValue { S = productName };
        }
    }
}
