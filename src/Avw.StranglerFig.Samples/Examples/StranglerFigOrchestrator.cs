using Avw.StranglerFig.Abstractions;
using Avw.StranglerFig.Shadow;
using System;
using System.Threading.Tasks;

namespace Avw.StranglerFig.Samples.Examples;

/// <summary>
/// Example orchestrator showing how to combine the Strangler Fig router
/// with shadow execution in a real application.
/// 
/// This pattern is typically used inside a service or at the edge of a controller.
/// </summary>
public class StranglerFigOrchestrator
{
    private readonly IStranglerRouter _router;
    private readonly IShadowExecutor _shadowExecutor;

    public StranglerFigOrchestrator(
        IStranglerRouter router,
        IShadowExecutor shadowExecutor)
    {
        _router = router;
        _shadowExecutor = shadowExecutor;
    }

    /// <summary>
    /// Executes an operation using the strangler router + shadow support.
    /// </summary>
    public async Task<TLegacyResult> ExecuteAsync<TLegacyResult, TNewResult>(
        string operationName,
        Func<Task<TLegacyResult>> legacyAction,
        Func<Task<TNewResult>> newAction,
        RouteContext context)
    {
        var decision = await _router.DecideAsync(context);

        switch (decision)
        {
            case RoutingDecision.LegacyOnly:
                return await legacyAction();

            case RoutingDecision.NewOnly:
                // In a real implementation you would cast or handle the new result type
                var newResult = await newAction();
                return (TLegacyResult)(object)newResult!;   // Simplified for example

            case RoutingDecision.Shadow:
                // Legacy path is returned to the caller.
                // New path runs in the background for comparison.
                return await _shadowExecutor.ExecuteShadowAsync(
                    legacyAction,
                    newAction,
                    context,
                    onShadowCompleted: result =>
                    {
                        // Here you would log, send to metrics, or alert on differences.
                        Console.WriteLine($"[Shadow] {context.OperationName} | Match={result.ResultsMatch} | Legacy={result.LegacyDuration} | New={result.NewDuration}");
                    });

            case RoutingDecision.DualExecution:
                // Run both and compare (less common, more expensive)
                var legacy = await legacyAction();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await newAction();
                    }
                    catch { /* swallow in dual execution mode */ }
                });
                return legacy;

            default:
                return await legacyAction();
        }
    }
}
