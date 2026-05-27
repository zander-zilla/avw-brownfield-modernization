using Avw.StranglerFig.Abstractions;
using Avw.StranglerFig.Shadow;
using Avw.StranglerFig.Strategies;
using Avw.DualWrite.Abstractions; // Reusing the feature flag service from Phase 3
using Microsoft.Extensions.DependencyInjection;

namespace Avw.StranglerFig.Samples.Registration;

public static class StranglerFigServiceRegistration
{
    public static IServiceCollection AddStranglerFig(this IServiceCollection services)
    {
        // 1. Feature flags (replace with your real implementation)
        services.AddSingleton<IFeatureFlagService, InMemoryFeatureFlagService>(sp =>
        {
            var flags = new InMemoryFeatureFlagService();
            // Example: Enable shadow mode for GetOrder
            flags.SetFlag("Strangler.GetOrder.Shadow", true);
            return flags;
        });

        // 2. Routing strategies
        services.AddSingleton<IRoutingStrategy, FeatureFlagRoutingStrategy>();
        services.AddSingleton<IRoutingStrategy>(sp =>
            new PercentageRoutingStrategy(percentage: 10, newDecision: RoutingDecision.Shadow));

        // 3. Composite router
        services.AddSingleton<IStranglerRouter>(sp =>
        {
            var strategies = sp.GetServices<IRoutingStrategy>();
            return new DefaultStranglerRouter(strategies);
        });

        // 4. Shadow execution
        services.AddSingleton<IShadowResultComparer, BasicShadowResultComparer>();
        services.AddSingleton<IShadowExecutor, DefaultShadowExecutor>();

        // 5. The orchestrator used by controllers/services
        services.AddScoped<StranglerFigOrchestrator>();

        return services;
    }
}
