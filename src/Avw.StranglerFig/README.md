# Avw.StranglerFig — Read Path & Strangler Fig Layer

This module contains the routing logic needed to gradually shift traffic from the legacy system to the new modern system.

## Phase 4 of the Roadmap

See the main project roadmap for full context.

### Goals
- Safe, controlled rollout of the new system
- Ability to run shadow / comparison traffic
- Clear separation between legacy and modern code paths
- Support for different rollout strategies (feature flags, percentage, customer segments, etc.)

## Current Implementation (Starting Point)

### Core Abstractions
- `IStranglerRouter` — Main entry point for deciding where traffic should go
- `IRoutingStrategy` — Pluggable strategy interface
- `RouteContext` — Carries operation name, user info, and correlation ID
- `RoutingDecision` — LegacyOnly, NewOnly, Shadow, DualExecution

### Built-in Strategy
- `FeatureFlagRoutingStrategy` — Routes based on feature flags using the `IFeatureFlagService` from Phase 3.

### Default Router
- `DefaultStranglerRouter` — Simple composition of a single strategy.

## Usage Example

### Single Strategy (Feature Flags)

```csharp
var router = new DefaultStranglerRouter(
    new FeatureFlagRoutingStrategy(featureFlagService)
);
```

### Composing Multiple Strategies

You can combine strategies (e.g. feature flags for specific users + percentage rollout for everyone else):

```csharp
var router = new DefaultStranglerRouter(new IRoutingStrategy[]
{
    new FeatureFlagRoutingStrategy(featureFlagService),           // Highest priority
    new PercentageRoutingStrategy(percentage: 5, newDecision: RoutingDecision.Shadow) // Fallback rollout
});

var context = new RouteContext
{
    OperationName = "CreateOrder",
    UserId = userId
};

var decision = await router.DecideAsync(context);
```

## Shadow Execution + Comparison

The module now includes a `Shadow` namespace with:

- `IShadowExecutor`
- `DefaultShadowExecutor` (supports both fire-and-forget and awaitable modes)
- `IShadowResultComparer` + `BasicShadowResultComparer`
- `ShadowExecutionResult`

### Usage Example

```csharp
var shadowExecutor = new DefaultShadowExecutor();

var result = await shadowExecutor.ExecuteShadowAsync(
    legacyAction: () => legacyService.GetOrder(orderId),
    newAction:     () => modernService.GetOrder(orderId),
    context:       context,
    onShadowCompleted: comparisonResult => 
    {
        // Send to logging/metrics system
        Console.WriteLine($"Shadow match: {comparisonResult.ResultsMatch}");
    }
);

// Return legacy result to the user immediately
return result;
```

You can also await the shadow call (useful in tests):
```csharp
var comparison = await shadowExecutor.ExecuteShadowAndWaitAsync(...);
```

## Next Steps (in this module)

- Telemetry / metrics for routing decisions
- Header-based and customer-segment strategies
- More sophisticated result comparers (e.g. JSON diff)

See `src/Avw.StranglerFig.Samples/` for a practical ASP.NET Core integration example showing:
- `StranglerFigOrchestrator` service
- Controller usage
- Dependency injection setup
- Combining the router with shadow execution

## References

- Main project roadmap (Phase 4: Read Path & Strangler Fig Pattern)
- Phase 3 Dual-Write Layer (this router often sits in front of dual-write logic)
