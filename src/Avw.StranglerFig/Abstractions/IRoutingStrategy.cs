using System.Threading.Tasks;

namespace Avw.StranglerFig.Abstractions;

/// <summary>
/// A pluggable strategy that can make routing decisions.
/// Multiple strategies can be composed (e.g. feature flag + percentage rollout).
/// </summary>
public interface IRoutingStrategy
{
    /// <summary>
    /// Returns a decision for the given context, or null if this strategy does not apply.
    /// </summary>
    Task<RoutingDecision?> DecideAsync(RouteContext context);
}
