using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Avw.StranglerFig.Abstractions;

/// <summary>
/// Default implementation of IStranglerRouter.
/// Supports both single strategy and multiple strategies (via CompositeRoutingStrategy).
/// </summary>
public class DefaultStranglerRouter : IStranglerRouter
{
    private readonly IRoutingStrategy _strategy;

    public DefaultStranglerRouter(IRoutingStrategy strategy)
    {
        _strategy = strategy;
    }

    public DefaultStranglerRouter(IEnumerable<IRoutingStrategy> strategies)
    {
        var list = strategies?.ToList() ?? new List<IRoutingStrategy>();
        _strategy = list.Count == 1 
            ? list[0] 
            : new Strategies.CompositeRoutingStrategy(list.ToArray());
    }

    public async Task<RoutingDecision> DecideAsync(RouteContext context)
    {
        var decision = await _strategy.DecideAsync(context);
        return decision ?? RoutingDecision.LegacyOnly;
    }
}
