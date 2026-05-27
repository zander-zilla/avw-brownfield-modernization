using Avw.DualWrite.Abstractions;
using Avw.DualWrite.Implementations;
using Microsoft.Extensions.DependencyInjection;

namespace Avw.DualWrite.Samples.Registration;

/// <summary>
/// Example of how to register the dual-write components in an ASP.NET Core application.
/// This is typically done in Program.cs or Startup.cs.
/// </summary>
public static class ServiceRegistration
{
    public static IServiceCollection AddDualWriteExample(this IServiceCollection services)
    {
        // 1. Feature flags (replace with your real implementation - LaunchDarkly, Azure App Config, etc.)
        services.AddSingleton<IFeatureFlagService, InMemoryFeatureFlagService>(sp =>
        {
            var flags = new InMemoryFeatureFlagService();
            // Enable dual-write for SalesOrders in this sample
            flags.SetFlag("DualWrite.SalesOrders", true);
            return flags;
        });

        // 2. Compensation service (replace with real implementation that writes to outbox/SQS/etc.)
        services.AddSingleton<IDualWriteCompensationService, LoggingCompensationService>();

        // 3. Legacy repository (your existing EF Core repository)
        // In a real app you would register your actual implementation here:
        // services.AddScoped<ILegacyOrderRepository, YourEfCoreOrderRepository>();
        services.AddScoped<ILegacyOrderRepository, FakeLegacyOrderRepository>();

        // 4. DynamoDB client
        services.AddSingleton<Amazon.DynamoDBv2.AmazonDynamoDBClient>();

        // 5. The dual-write repository itself
        services.AddScoped<SalesOrderDualWriteRepository>(sp =>
        {
            var legacyRepo = sp.GetRequiredService<ILegacyOrderRepository>();
            var dynamoClient = sp.GetRequiredService<Amazon.DynamoDBv2.AmazonDynamoDBClient>();
            var coreTableName = "AdventureWorks-Core"; // Ideally from configuration

            return new SalesOrderDualWriteRepository(legacyRepo, dynamoClient, coreTableName);
        });

        return services;
    }
}

/// <summary>
/// Fake implementation of the legacy repository for the sample.
/// Replace with your real EF Core (or other) repository.
/// </summary>
public class FakeLegacyOrderRepository : ILegacyOrderRepository
{
    public Task SaveOrderAsync(SalesOrder order)
    {
        Console.WriteLine($"[Legacy] Saved order #{order.SalesOrderID} to SQL Server.");
        return Task.CompletedTask;
    }
}
