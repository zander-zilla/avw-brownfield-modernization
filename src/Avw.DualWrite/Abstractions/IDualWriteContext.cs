namespace Avw.DualWrite.Abstractions;

/// <summary>
/// Represents the dual-write context for a single logical operation.
/// Used to coordinate writes across legacy SQL and DynamoDB with idempotency.
/// </summary>
public interface IDualWriteContext
{
    /// <summary>
    /// Unique identifier for this write operation (used for idempotency).
    /// </summary>
    string CorrelationId { get; }

    /// <summary>
    /// Whether dual-write is currently enabled for this context.
    /// </summary>
    bool IsDualWriteEnabled { get; }
}
