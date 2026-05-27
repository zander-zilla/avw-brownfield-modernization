using System.Threading.Tasks;

namespace Avw.DualWrite.Outbox;

/// <summary>
/// Abstraction for storing and retrieving outbox messages.
/// In production this would typically be a database table (with the same transaction as the primary write)
/// or a reliable queue (Service Bus, SQS, etc.).
/// </summary>
public interface IOutboxStore
{
    /// <summary>
    /// Persists a new outbox message (should be called inside the same transaction as the primary write when possible).
    /// </summary>
    Task PublishAsync(OutboxMessage message);

    /// <summary>
    /// Gets the next batch of pending messages to process.
    /// </summary>
    Task<IReadOnlyList<OutboxMessage>> GetPendingMessagesAsync(int maxCount);

    /// <summary>
    /// Marks a message as successfully processed.
    /// </summary>
    Task MarkAsCompletedAsync(Guid messageId);

    /// <summary>
    /// Records a failed attempt and increments retry count.
    /// </summary>
    Task RecordFailureAsync(Guid messageId, string error, int nextRetryDelaySeconds);

    /// <summary>
    /// Moves a message to dead-letter status after max retries.
    /// </summary>
    Task DeadLetterAsync(Guid messageId, string finalError);
}
