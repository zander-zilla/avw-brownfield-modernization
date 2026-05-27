using Avw.StranglerFig.Abstractions;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Avw.StranglerFig.Strategies;

/// <summary>
/// Allows composing multiple routing strategies.
/// Strategies are evaluated in order. The first one that returns a non-null decision wins.
/// </summary>
public class CompositeRoutingStrategy : IRoutingStrategy
{
    private readonly IReadOnlyList<IRoutingStrategy> _strategies;

    public CompositeRoutingStrategy(params IRoutingStrategy[] strategies)
    {
        _strategies = strategies?.ToList() ?? new List<IRoutingStrategy>();
    }

    public async Task<RoutingDecision?> DecideAsync(RouteContext context)
    {
        foreach (var strategy in _strategies)
        {
            var decision = await strategy.DecideAsync(context);
            if (decision.HasValue)
            {
                return decision.Value;
            }
        }

        return null;
    }
}
