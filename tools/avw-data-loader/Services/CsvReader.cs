using CsvHelper;
using CsvHelper.Configuration;
using System.Globalization;

namespace AvwDataLoader.Services;

/// <summary>
/// Helper to read pipe-delimited AdventureWorks CSV files.
/// </summary>
public static class CsvReader
{
    public static List<T> ReadRecords<T>(string filePath) where T : class, new()
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"CSV file not found: {filePath}");

        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            Delimiter = "|",
            HasHeaderRecord = true,
            MissingFieldFound = null,
            BadDataFound = null,
            HeaderValidated = null
        };

        using var reader = new StreamReader(filePath);
        using var csv = new CsvHelper.CsvReader(reader, config);

        return csv.GetRecords<T>().ToList();
    }
}
