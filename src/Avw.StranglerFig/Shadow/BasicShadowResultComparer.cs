using System;
using System.Threading.Tasks;

namespace Avw.StranglerFig.Shadow;

/// <summary>
/// Basic implementation of IShadowResultComparer.
/// Performs structural comparison when possible and records mismatches.
/// </summary>
public class BasicShadowResultComparer : IShadowResultComparer
{
    public Task<ShadowExecutionResult> CompareAsync(
        ShadowExecutionResult result,
        object? legacyResult,
        object? newResult)
    {
        result.LegacyResult = legacyResult;
        result.NewResult = newResult;

        if (result.LegacySucceeded != result.NewSucceeded)
        {
            result.ResultsMatch = false;
            result.ComparisonNotes = result.LegacySucceeded 
                ? "Legacy succeeded but new path failed." 
                : "New path succeeded but legacy failed.";
            return Task.FromResult(result);
        }

        if (!result.LegacySucceeded && !result.NewSucceeded)
        {
            // Both failed — consider this a match for now (or compare exception types/messages)
            result.ResultsMatch = true;
            result.ComparisonNotes = "Both paths failed.";
            return Task.FromResult(result);
        }

        // Both succeeded — do a basic equality check
        try
        {
            bool match = object.Equals(legacyResult, newResult) ||
                         (legacyResult?.GetType() == newResult?.GetType() && 
                          legacyResult?.ToString() == newResult?.ToString());

            result.ResultsMatch = match;

            if (!match)
            {
                result.ComparisonNotes = "Results did not match.";
            }

            return Task.FromResult(result);
        }
        catch (Exception ex)
        {
            result.ResultsMatch = false;
            result.ComparisonNotes = $"Comparison failed: {ex.Message}";
            return Task.FromResult(result);
        }
    }
}
