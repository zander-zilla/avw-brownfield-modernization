using Avw.StranglerFig.Abstractions;
using Avw.StranglerFig.Samples.Examples;
using Microsoft.AspNetCore.Mvc;

namespace Avw.StranglerFig.Samples.Examples;

/// <summary>
/// Example controller showing how a team might integrate the Strangler Fig pattern.
/// </summary>
[ApiController]
[Route("api/orders")]
public class OrdersControllerExample : ControllerBase
{
    private readonly StranglerFigOrchestrator _orchestrator;
    private readonly ILegacyOrderService _legacyService;
    private readonly IModernOrderService _modernService;

    public OrdersControllerExample(
        StranglerFigOrchestrator orchestrator,
        ILegacyOrderService legacyService,
        IModernOrderService modernService)
    {
        _orchestrator = orchestrator;
        _legacyService = legacyService;
        _modernService = modernService;
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetOrder(int id)
    {
        var context = new RouteContext
        {
            OperationName = "GetOrder",
            UserId = User?.Identity?.Name
        };

        var result = await _orchestrator.ExecuteAsync(
            operationName: "GetOrder",
            legacyAction: () => _legacyService.GetOrderAsync(id),
            newAction: () => _modernService.GetOrderAsync(id),
            context: context
        );

        return Ok(result);
    }
}

// These would be your real service interfaces in a real application
public interface ILegacyOrderService
{
    Task<object> GetOrderAsync(int id);
}

public interface IModernOrderService
{
    Task<object> GetOrderAsync(int id);
}
