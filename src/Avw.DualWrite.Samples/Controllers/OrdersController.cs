using Avw.DualWrite.Abstractions;
using Avw.DualWrite.Implementations;
using Avw.DualWrite.Models;
using Microsoft.AspNetCore.Mvc;

namespace Avw.DualWrite.Samples.Controllers;

/// <summary>
/// Example ASP.NET Core controller showing how to use the dual-write repository
/// for creating Sales Orders during the cutover period.
/// </summary>
[ApiController]
[Route("api/orders")]
public class OrdersController : ControllerBase
{
    private readonly SalesOrderDualWriteRepository _dualWriteRepository;
    private readonly IFeatureFlagService _featureFlags;

    public OrdersController(
        SalesOrderDualWriteRepository dualWriteRepository,
        IFeatureFlagService featureFlags)
    {
        _dualWriteRepository = dualWriteRepository;
        _featureFlags = featureFlags;
    }

    /// <summary>
    /// Creates a new sales order using dual-write (when enabled).
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> CreateOrder([FromBody] CreateOrderRequest request)
    {
        // Generate a correlation ID for the entire operation (idempotency + tracing)
        var correlationId = Guid.NewGuid().ToString();

        // Build the dual-write context
        // You can decide at runtime whether dual-write should be active for this request
        var context = new DualWriteContext(
            correlationId: correlationId,
            featureFlagService: _featureFlags
        );

        // Map request to domain model (in real app you'd use AutoMapper or similar)
        var order = new SalesOrder
        {
            SalesOrderID = request.SalesOrderID,
            CustomerID = request.CustomerID,
            CustomerName = request.CustomerName,
            SalesPersonID = request.SalesPersonID,
            SalesPersonName = request.SalesPersonName,
            OrderDate = request.OrderDate,
            TotalDue = request.TotalDue,
            Lines = request.Lines.Select(l => new SalesOrderLine
            {
                SalesOrderDetailID = l.SalesOrderDetailID,
                ProductID = l.ProductID,
                ProductName = l.ProductName,
                OrderQty = l.OrderQty,
                UnitPrice = l.UnitPrice,
                LineTotal = l.LineTotal
            }).ToList()
        };

        try
        {
            await _dualWriteRepository.WriteAsync(order, context);

            return Ok(new
            {
                Message = "Order created (dual-write executed if enabled)",
                CorrelationId = correlationId,
                DualWriteWasEnabled = context.IsFeatureEnabled("DualWrite.SalesOrders")
            });
        }
        catch (Exception ex)
        {
            // In real systems you would log with the correlation ID
            // and potentially trigger compensation / alerting
            return StatusCode(500, new
            {
                Error = "Failed to create order",
                CorrelationId = correlationId,
                Details = ex.Message
            });
        }
    }
}

public record CreateOrderRequest(
    int SalesOrderID,
    int CustomerID,
    string? CustomerName,
    int? SalesPersonID,
    string? SalesPersonName,
    DateTime OrderDate,
    decimal TotalDue,
    List<CreateOrderLineRequest> Lines);

public record CreateOrderLineRequest(
    int SalesOrderDetailID,
    int ProductID,
    string? ProductName,
    short OrderQty,
    decimal UnitPrice,
    decimal LineTotal);
