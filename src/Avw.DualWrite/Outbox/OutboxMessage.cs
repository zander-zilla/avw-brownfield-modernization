namespace Avw.DualWrite.Outbox;

/// <summary>
/// Represents a pending secondary write that should be applied to the new system (DynamoDB).
/// This is the core of the outbox pattern for reliable dual-write during cutover.
/// </summary>
public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// The same correlation ID used in the dual-write context (ensures idempotency).
    /// </summary>
    public string CorrelationId { get; set; } = string.Empty;

    /// <summary>
    /// Type of operation (e.g. "CreateSalesOrder", "UpdateCustomer", etc.).
    /// </summary>
    public string OperationType { get; set; } = string.Empty;

    /// <summary>
    /// Serialized payload (usually the same data that was written to the legacy system).
    /// </summary>
    public string Payload { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public int RetryCount { get; set; }

    public DateTime? LastAttemptAt { get; set; }

    public string? LastError { get; set; }

    public OutboxMessageStatus Status { get; set; } = OutboxMessageStatus.Pending;
}

public enum OutboxMessageStatus
{
    Pending,
    Processing,
    Completed,
    DeadLettered
}
