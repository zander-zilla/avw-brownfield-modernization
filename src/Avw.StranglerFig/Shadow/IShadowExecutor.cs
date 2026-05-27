using System;
using System.Threading.Tasks;
using Avw.StranglerFig.Abstractions;

namespace Avw.StranglerFig.Shadow;

/// <summary>
/// Responsible for executing a "shadow" call to the new system while the legacy system
/// remains the primary path for the caller.
/// </summary>
public interface IShadowExecutor
{
    /// <summary>
    /// Executes the new path in the background (fire-and-forget) while returning the legacy result.
    /// Recommended for production shadow traffic.
    /// </summary>
    Task<TLegacyResult> ExecuteShadowAsync<TLegacyResult, TNewResult>(
        Func<Task<TLegacyResult>> legacyAction,
        Func<Task<TNewResult>> newAction,
        RouteContext context,
        Action<ShadowExecutionResult>? onShadowCompleted = null);

    /// <summary>
    /// Executes both paths and awaits the shadow result as well.
    /// Useful in tests or when you explicitly want to wait for the comparison.
    /// </summary>
    Task<ShadowExecutionResult> ExecuteShadowAndWaitAsync<TLegacyResult, TNewResult>(
        Func<Task<TLegacyResult>> legacyAction,
        Func<Task<TNewResult>> newAction,
        RouteContext context);
}
