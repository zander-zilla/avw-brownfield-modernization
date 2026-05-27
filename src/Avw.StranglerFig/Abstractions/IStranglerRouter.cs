using System.Threading.Tasks;

namespace Avw.StranglerFig.Abstractions;

/// <summary>
/// The main entry point for the Strangler Fig pattern.
/// Responsible for deciding where an operation should be routed.
/// </summary>
public interface IStranglerRouter
{
    /// <summary>
    /// Decides where to route the given operation.
    /// </summary>
    Task<RoutingDecision> DecideAsync(RouteContext context);
}
