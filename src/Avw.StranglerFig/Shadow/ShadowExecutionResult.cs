using System;

namespace Avw.StranglerFig.Shadow;

/// <summary>
/// Result of a shadow execution. Contains information from both the legacy and new paths
/// for comparison and observability.
/// </summary>
public class ShadowExecutionResult
{
    public string CorrelationId { get; set; } = string.Empty;

    public string OperationName { get; set; } = string.Empty;

    public bool LegacySucceeded { get; set; }
    public object? LegacyResult { get; set; }
    public Exception? LegacyException { get; set; }
    public TimeSpan? LegacyDuration { get; set; }

    public bool NewSucceeded { get; set; }
    public object? NewResult { get; set; }
    public Exception? NewException { get; set; }
    public TimeSpan? NewDuration { get; set; }

    public bool ResultsMatch { get; set; }
    public string? ComparisonNotes { get; set; }

    public DateTime ExecutedAt { get; set; } = DateTime.UtcNow;
}
