using Avw.StranglerFig.Abstractions;
using Avw.DualWrite.Abstractions; // Reusing the feature flag abstraction from Phase 3

namespace Avw.StranglerFig.Strategies;

/// <summary>
/// Routes traffic based on feature flags.
/// 
/// Example feature flag naming convention:
///   "Strangler.{OperationName}.New"         → NewOnly
///   "Strangler.{OperationName}.Shadow"      → Shadow
///   "Strangler.{OperationName}.Dual"        → DualExecution
/// </summary>
public class FeatureFlagRoutingStrategy : IRoutingStrategy
{
    private readonly IFeatureFlagService _featureFlagService;

    public FeatureFlagRoutingStrategy(IFeatureFlagService featureFlagService)
    {
        _featureFlagService = featureFlagService;
    }

    public Task<RoutingDecision?> DecideAsync(RouteContext context)
    {
        var operation = string.IsNullOrWhiteSpace(context.OperationName) ? "Default" : context.OperationName;

        // Check for explicit modes in priority order
        if (_featureFlagService.IsEnabled($"Strangler.{operation}.Dual", context.UserId))
            return Task.FromResult<RoutingDecision?>(RoutingDecision.DualExecution);

        if (_featureFlagService.IsEnabled($"Strangler.{operation}.Shadow", context.UserId))
            return Task.FromResult<RoutingDecision?>(RoutingDecision.Shadow);

        if (_featureFlagService.IsEnabled($"Strangler.{operation}.New", context.UserId))
            return Task.FromResult<RoutingDecision?>(RoutingDecision.NewOnly);

        // Default to legacy if no flag is set for this operation
        return Task.FromResult<RoutingDecision?>(RoutingDecision.LegacyOnly);
    }
}
