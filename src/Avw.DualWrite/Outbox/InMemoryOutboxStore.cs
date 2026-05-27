using System.Collections.Concurrent;

namespace Avw.DualWrite.Outbox;

/// <summary>
/// In-memory implementation of IOutboxStore for demonstration and local development only.
/// In real environments use a transactional outbox table (same DB as legacy) or a durable queue.
/// </summary>
public class InMemoryOutboxStore : IOutboxStore
{
    private readonly ConcurrentDictionary<Guid, OutboxMessage> _messages = new();

    public Task PublishAsync(OutboxMessage message)
    {
        _messages[message.Id] = message;
        Console.WriteLine($"[Outbox] Published message {message.Id} for operation {message.OperationType} (CorrelationId: {message.CorrelationId})");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<OutboxMessage>> GetPendingMessagesAsync(int maxCount)
    {
        var pending = _messages.Values
            .Where(m => m.Status == OutboxMessageStatus.Pending)
            .OrderBy(m => m.CreatedAt)
            .Take(maxCount)
            .ToList();

        return Task.FromResult<IReadOnlyList<OutboxMessage>>(pending);
    }

    public Task MarkAsCompletedAsync(Guid messageId)
    {
        if (_messages.TryGetValue(messageId, out var msg))
        {
            msg.Status = OutboxMessageStatus.Completed;
            Console.WriteLine($"[Outbox] Message {messageId} completed.");
        }
        return Task.CompletedTask;
    }

    public Task RecordFailureAsync(Guid messageId, string error, int nextRetryDelaySeconds)
    {
        if (_messages.TryGetValue(messageId, out var msg))
        {
            msg.RetryCount++;
            msg.LastAttemptAt = DateTime.UtcNow;
            msg.LastError = error;
            Console.WriteLine($"[Outbox] Message {messageId} failed (attempt {msg.RetryCount}). Will retry after {nextRetryDelaySeconds}s. Error: {error}");
        }
        return Task.CompletedTask;
    }

    public Task DeadLetterAsync(Guid messageId, string finalError)
    {
        if (_messages.TryGetValue(messageId, out var msg))
        {
            msg.Status = OutboxMessageStatus.DeadLettered;
            msg.LastError = finalError;
            Console.WriteLine($"[Outbox] Message {messageId} moved to DEAD LETTER. Final error: {finalError}");
        }
        return Task.CompletedTask;
    }
}
