using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avw.StranglerFig.Abstractions;

namespace Avw.StranglerFig.Shadow;

/// <summary>
/// Default implementation of IShadowExecutor with support for both fire-and-forget
/// and awaitable shadow execution modes.
/// </summary>
public class DefaultShadowExecutor : IShadowExecutor
{
    private readonly IShadowResultComparer _comparer;

    public DefaultShadowExecutor(IShadowResultComparer? comparer = null)
    {
        _comparer = comparer ?? new BasicShadowResultComparer();
    }

    public async Task<TLegacyResult> ExecuteShadowAsync<TLegacyResult, TNewResult>(
        Func<Task<TLegacyResult>> legacyAction,
        Func<Task<TNewResult>> newAction,
        RouteContext context,
        Action<ShadowExecutionResult>? onShadowCompleted = null)
    {
        var stopwatch = Stopwatch.StartNew();
        TLegacyResult legacyResult = default!;
        Exception? legacyException = null;

        try
        {
            legacyResult = await legacyAction();
        }
        catch (Exception ex)
        {
            legacyException = ex;
            throw; // Always surface legacy errors to the caller
        }
        finally
        {
            stopwatch.Stop();
        }

        // Fire the shadow path without awaiting (production mode)
        _ = Task.Run(async () =>
        {
            await ExecuteShadowInternalAsync(legacyResult, newAction, context, stopwatch.Elapsed, onShadowCompleted);
        });

        return legacyResult;
    }

    public async Task<ShadowExecutionResult> ExecuteShadowAndWaitAsync<TLegacyResult, TNewResult>(
        Func<Task<TLegacyResult>> legacyAction,
        Func<Task<TNewResult>> newAction,
        RouteContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        TLegacyResult legacyResult = default!;
        Exception? legacyException = null;

        try
        {
            legacyResult = await legacyAction();
        }
        catch (Exception ex)
        {
            legacyException = ex;
            throw;
        }
        finally
        {
            stopwatch.Stop();
        }

        var result = await ExecuteShadowInternalAsync(legacyResult, newAction, context, stopwatch.Elapsed, null);
        return result;
    }

    private async Task<ShadowExecutionResult> ExecuteShadowInternalAsync<TLegacyResult, TNewResult>(
        TLegacyResult legacyResult,
        Func<Task<TNewResult>> newAction,
        RouteContext context,
        TimeSpan legacyDuration,
        Action<ShadowExecutionResult>? onShadowCompleted)
    {
        var result = new ShadowExecutionResult
        {
            CorrelationId = context.CorrelationId,
            OperationName = context.OperationName,
            LegacySucceeded = true,
            LegacyResult = legacyResult,
            LegacyDuration = legacyDuration
        };

        var shadowStopwatch = Stopwatch.StartNew();

        try
        {
            var newResult = await newAction();
            shadowStopwatch.Stop();

            result.NewSucceeded = true;
            result.NewResult = newResult;
            result.NewDuration = shadowStopwatch.Elapsed;

            result = await _comparer.CompareAsync(result, legacyResult, newResult);
        }
        catch (Exception ex)
        {
            shadowStopwatch.Stop();
            result.NewSucceeded = false;
            result.NewException = ex;
            result.NewDuration = shadowStopwatch.Elapsed;
            result.ResultsMatch = false;
            result.ComparisonNotes = $"New path threw exception: {ex.GetType().Name}";
        }

        onShadowCompleted?.Invoke(result);

        // In a real system you would log this result or send it to a metrics system here.
        // For now we just return it.

        return result;
    }
}
