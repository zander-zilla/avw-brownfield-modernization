namespace Avw.StranglerFig.Abstractions;

/// <summary>
/// The possible decisions the Strangler Fig router can make for a given request/operation.
/// </summary>
public enum RoutingDecision
{
    /// <summary>
    /// Route exclusively to the legacy system.
    /// </summary>
    LegacyOnly,

    /// <summary>
    /// Route exclusively to the new (modern) system.
    /// </summary>
    NewOnly,

    /// <summary>
    /// Route to the new system, but still call the legacy system in the background
    /// for comparison / shadow validation (results from legacy are returned to the caller).
    /// </summary>
    Shadow,

    /// <summary>
    /// Call both systems (dual execution) and compare results.
    /// The "primary" result is returned to the caller.
    /// </summary>
    DualExecution
}
