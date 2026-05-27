using AvwDataLoader.Models;
using AvwDataLoader.Services;
using Amazon.DynamoDBv2.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AvwDataLoader.Loaders;

/// <summary>
/// Loads data into the AdventureWorks-Party table.
/// 
/// Follows the strategy in docs/15-data-loading-strategy.md.
/// Order: Person → Department → Employee (with hierarchy) → EmployeeDepartmentHistory → JobCandidate
/// </summary>
public class PartyLoader
{
    private readonly string _sourcePath;
    private readonly DynamoDbWriter _writer;
    private readonly DenormalizationService _denormService;

    public PartyLoader(string sourcePath, DynamoDbWriter writer, DenormalizationService denormService)
    {
        _sourcePath = sourcePath;
        _writer = writer;
        _denormService = denormService;
    }

    public async Task LoadAsync(bool dryRun = false)
    {
        Console.WriteLine("\n=== Starting AdventureWorks-Party Load ===");

        if (dryRun)
            Console.WriteLine("[DRY RUN] Preparing data only — nothing will be written to DynamoDB.");

        // 1. Load Person
        var persons = CsvReader.ReadRecords<Person>(System.IO.Path.Combine(_sourcePath, "Person.csv"));
        Console.WriteLine($"Loaded {persons.Count} Person records.");

        // 2. Load Department
        var departments = CsvReader.ReadRecords<Department>(System.IO.Path.Combine(_sourcePath, "Department.csv"));
        Console.WriteLine($"Loaded {departments.Count} Department records.");

        // 3. Load Employee + build hierarchy
        var employees = CsvReader.ReadRecords<Employee>(System.IO.Path.Combine(_sourcePath, "Employee.csv"));
        HierarchyBuilder.BuildEmployeePaths(employees);
        Console.WriteLine($"Loaded and processed {employees.Count} Employee records.");

        // 4. Load EmployeeDepartmentHistory
        var empDeptHistory = CsvReader.ReadRecords<EmployeeDepartmentHistory>(
            System.IO.Path.Combine(_sourcePath, "EmployeeDepartmentHistory.csv"));
        Console.WriteLine($"Loaded {empDeptHistory.Count} EmployeeDepartmentHistory records.");

        // 5. Load JobCandidate (optional for v1)
        var jobCandidates = CsvReader.ReadRecords<JobCandidate>(
            System.IO.Path.Combine(_sourcePath, "JobCandidate.csv"));
        Console.WriteLine($"Loaded {jobCandidates.Count} JobCandidate records.");

        // Convert and write
        var items = new List<Dictionary<string, AttributeValue>>();

        // Convert Persons
        foreach (var p in persons)
            items.Add(ToDynamoItem(p));

        // Convert Employees (with denormalization + hierarchy already built)
        foreach (var e in employees)
        {
            var item = ToDynamoItem(e);
            _denormService.EnrichEmployee(item);
            items.Add(item);
        }

        // Convert Departments
        foreach (var d in departments)
        {
            items.Add(ToDynamoItem(d));
        }

        // Convert EmployeeDepartmentHistory
        foreach (var h in empDeptHistory)
        {
            items.Add(ToDynamoItem(h));
        }

        // Convert JobCandidates
        foreach (var jc in jobCandidates)
        {
            items.Add(ToDynamoItem(jc));
        }

        Console.WriteLine($"Prepared {items.Count} items for Party table.");

        if (dryRun)
        {
            Console.WriteLine("[DRY RUN] Skipped writing to DynamoDB.");
        }
        else
        {
            // Write to DynamoDB
            await _writer.WriteBatchToPartyAsync(items);
        }

        Console.WriteLine("=== AdventureWorks-Party Load Complete ===\n");
    }

    // ============================================
    // Item Conversion Methods
    // ============================================

    private Dictionary<string, AttributeValue> ToDynamoItem(Person p)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"PERSON#{p.BusinessEntityID}" },
            ["SK"] = new AttributeValue { S = "METADATA" },
            ["EntityType"] = new AttributeValue { S = "Person" },
            ["BusinessEntityID"] = new AttributeValue { N = p.BusinessEntityID.ToString() },
            ["PersonType"] = new AttributeValue { S = p.PersonType },
            ["FirstName"] = new AttributeValue { S = p.FirstName },
            ["LastName"] = new AttributeValue { S = p.LastName },
            ["PrimaryEmail"] = p.AdditionalContactInfo != null 
                ? new AttributeValue { S = ExtractEmail(p.AdditionalContactInfo) } 
                : new AttributeValue { NULL = true },
            ["rowguid"] = new AttributeValue { S = p.rowguid.ToString() },
            ["ModifiedDate"] = new AttributeValue { S = p.ModifiedDate.ToString("o") }
        };

        return item;
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(Employee e)
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"EMPLOYEE#{e.BusinessEntityID}" },
            ["SK"] = new AttributeValue { S = "METADATA" },
            ["EntityType"] = new AttributeValue { S = "Employee" },
            ["BusinessEntityID"] = new AttributeValue { N = e.BusinessEntityID.ToString() },
            ["JobTitle"] = new AttributeValue { S = e.JobTitle },
            ["HireDate"] = new AttributeValue { S = e.HireDate.ToString("yyyy-MM-dd") },
            ["OrganizationNode"] = e.OrganizationNode != null 
                ? new AttributeValue { S = e.OrganizationNode } 
                : new AttributeValue { NULL = true },
            ["Path"] = e.Path != null 
                ? new AttributeValue { S = e.Path } 
                : new AttributeValue { NULL = true },
            ["PathPrefix"] = e.PathPrefix != null 
                ? new AttributeValue { S = e.PathPrefix } 
                : new AttributeValue { NULL = true },
            ["ManagerID"] = e.ManagerID.HasValue 
                ? new AttributeValue { N = e.ManagerID.Value.ToString() } 
                : new AttributeValue { NULL = true },
            ["rowguid"] = new AttributeValue { S = e.rowguid.ToString() },
            ["ModifiedDate"] = new AttributeValue { S = e.ModifiedDate.ToString("o") }
        };

        return item;
    }

    // Simple helper to extract email (real version would parse the XML Demographics column properly)
    private string ExtractEmail(string additionalContactInfo)
    {
        // Placeholder - in real implementation parse the XML
        return "unknown@example.com";
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(Department d)
    {
        return new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"DEPARTMENT#{d.DepartmentID}" },
            ["SK"] = new AttributeValue { S = "METADATA" },
            ["EntityType"] = new AttributeValue { S = "Department" },
            ["DepartmentID"] = new AttributeValue { N = d.DepartmentID.ToString() },
            ["Name"] = new AttributeValue { S = d.Name },
            ["GroupName"] = new AttributeValue { S = d.GroupName },
            ["ModifiedDate"] = new AttributeValue { S = d.ModifiedDate.ToString("o") }
        };
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(EmployeeDepartmentHistory h)
    {
        var sk = $"DEPARTMENT#{h.DepartmentID}#{h.StartDate:yyyy-MM-dd}";
        if (h.EndDate.HasValue)
            sk += $"#{h.EndDate:yyyy-MM-dd}";

        var item = new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = $"EMPLOYEE#{h.BusinessEntityID}" },
            ["SK"] = new AttributeValue { S = sk },
            ["EntityType"] = new AttributeValue { S = "EmployeeDepartmentHistory" },
            ["BusinessEntityID"] = new AttributeValue { N = h.BusinessEntityID.ToString() },
            ["DepartmentID"] = new AttributeValue { N = h.DepartmentID.ToString() },
            ["ShiftID"] = new AttributeValue { N = h.ShiftID.ToString() },
            ["StartDate"] = new AttributeValue { S = h.StartDate.ToString("yyyy-MM-dd") },
            ["EndDate"] = h.EndDate.HasValue 
                ? new AttributeValue { S = h.EndDate.Value.ToString("yyyy-MM-dd") } 
                : new AttributeValue { NULL = true },
            ["ModifiedDate"] = new AttributeValue { S = h.ModifiedDate.ToString("o") }
        };

        return item;
    }

    private Dictionary<string, AttributeValue> ToDynamoItem(JobCandidate jc)
    {
        var pk = jc.BusinessEntityID.HasValue 
            ? $"PERSON#{jc.BusinessEntityID}" 
            : $"JOBCANDIDATE#{jc.JobCandidateID}";

        return new Dictionary<string, AttributeValue>
        {
            ["PK"] = new AttributeValue { S = pk },
            ["SK"] = new AttributeValue { S = $"JOBCANDIDATE#{jc.JobCandidateID}" },
            ["EntityType"] = new AttributeValue { S = "JobCandidate" },
            ["JobCandidateID"] = new AttributeValue { N = jc.JobCandidateID.ToString() },
            ["BusinessEntityID"] = jc.BusinessEntityID.HasValue 
                ? new AttributeValue { N = jc.BusinessEntityID.Value.ToString() } 
                : new AttributeValue { NULL = true },
            ["Resume"] = jc.Resume != null 
                ? new AttributeValue { S = jc.Resume } 
                : new AttributeValue { NULL = true },
            ["ModifiedDate"] = new AttributeValue { S = jc.ModifiedDate.ToString("o") }
        };
    }
}