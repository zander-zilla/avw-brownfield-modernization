using Avw.StranglerFig.Abstractions;
using System;

namespace Avw.StranglerFig.Strategies;

/// <summary>
/// Routes a percentage of traffic to the new system.
/// Useful for canary releases and gradual rollouts.
/// 
/// The decision is deterministic per CorrelationId so the same user/request
/// consistently gets the same routing decision within a rollout window.
/// </summary>
public class PercentageRoutingStrategy : IRoutingStrategy
{
    private readonly double _percentage; // 0.0 to 100.0
    private readonly RoutingDecision _newDecision;
    private readonly string _operationNameFilter;

    /// <summary>
    /// </summary>
    /// <param name="percentage">Percentage of traffic to route to the new path (0-100)</param>
    /// <param name="newDecision">What decision to return for the "new" percentage (NewOnly or Shadow recommended)</param>
    /// <param name="operationNameFilter">Optional: only apply this strategy to a specific operation</param>
    public PercentageRoutingStrategy(
        double percentage, 
        RoutingDecision newDecision = RoutingDecision.Shadow,
        string? operationNameFilter = null)
    {
        if (percentage < 0 || percentage > 100)
            throw new ArgumentOutOfRangeException(nameof(percentage), "Percentage must be between 0 and 100");

        _percentage = percentage;
        _newDecision = newDecision;
        _operationNameFilter = operationNameFilter ?? string.Empty;
    }

    public Task<RoutingDecision?> DecideAsync(RouteContext context)
    {
        // If an operation filter is set and doesn't match, this strategy doesn't apply
        if (!string.IsNullOrEmpty(_operationNameFilter) &&
            !string.Equals(_operationNameFilter, context.OperationName, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<RoutingDecision?>(null);
        }

        // Use a stable hash of the correlation ID to get deterministic percentage rollout
        var hash = Math.Abs(context.CorrelationId.GetHashCode());
        var bucket = hash % 100;

        if (bucket < _percentage)
        {
            return Task.FromResult<RoutingDecision?>(_newDecision);
        }

        return Task.FromResult<RoutingDecision?>(null); // Let other strategies decide
    }
}
