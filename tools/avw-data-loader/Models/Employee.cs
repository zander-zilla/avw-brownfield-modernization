namespace AvwDataLoader.Models;

/// <summary>
/// Represents a row from Employee.csv
/// Used for hierarchy path building.
/// </summary>
public class Employee
{
    public int BusinessEntityID { get; set; }
    public string NationalIDNumber { get; set; } = string.Empty;
    public string LoginID { get; set; } = string.Empty;
    public short? OrganizationLevel { get; set; }
    public string JobTitle { get; set; } = string.Empty;
    public DateTime BirthDate { get; set; }
    public string MaritalStatus { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
    public DateTime HireDate { get; set; }
    public bool SalariedFlag { get; set; }
    public short VacationHours { get; set; }
    public short SickLeaveHours { get; set; }
    public bool CurrentFlag { get; set; }
    public Guid rowguid { get; set; }
    public DateTime ModifiedDate { get; set; }

    // Hierarchy data from CSV (OrganizationNode is stored as string like "/1/45/892/274/")
    public string? OrganizationNode { get; set; }

    // Will be populated during hierarchy building (per docs/15)
    public int? ManagerID { get; set; }
    public string? Path { get; set; }
    public string? PathPrefix { get; set; }
}
