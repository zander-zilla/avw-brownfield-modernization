using Avw.DualWrite.Abstractions;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Avw.DualWrite.Outbox;

/// <summary>
/// Background processor that reads from the outbox and applies secondary writes (DynamoDB).
/// This would typically run as a hosted service, Azure Function, or separate process.
/// 
/// This is a simplified sketch for the reference project.
/// </summary>
public class OutboxProcessor
{
    private readonly IOutboxStore _outboxStore;
    private readonly IDualWriteCompensationService _compensationService;

    public OutboxProcessor(IOutboxStore outboxStore, IDualWriteCompensationService compensationService)
    {
        _outboxStore = outboxStore;
        _compensationService = compensationService;
    }

    /// <summary>
    /// Main processing loop. In real life this would run continuously with proper shutdown handling.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine("[OutboxProcessor] Started...");

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var messages = await _outboxStore.GetPendingMessagesAsync(10);

                foreach (var message in messages)
                {
                    await ProcessMessageAsync(message);
                }

                await Task.Delay(500, cancellationToken); // Polling interval
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[OutboxProcessor] Unexpected error in loop: {ex.Message}");
                await Task.Delay(2000, cancellationToken);
            }
        }

        Console.WriteLine("[OutboxProcessor] Stopped.");
    }

    private async Task ProcessMessageAsync(OutboxMessage message)
    {
        try
        {
            Console.WriteLine($"[OutboxProcessor] Processing {message.Id} ({message.OperationType}) - Attempt {message.RetryCount + 1}");

            // In a real implementation, you would deserialize the Payload
            // and call the appropriate secondary system (DynamoDB in this case).

            // Simulate the secondary write
            // await _dynamoDbService.ApplyOperationAsync(message);

            // If successful:
            await _outboxStore.MarkAsCompletedAsync(message.Id);
        }
        catch (Exception ex)
        {
            var retryDelay = Math.Min(30, (int)Math.Pow(2, message.RetryCount)); // Simple exponential backoff

            await _outboxStore.RecordFailureAsync(message.Id, ex.Message, retryDelay);

            if (message.RetryCount >= 5) // Configurable max retries
            {
                await _outboxStore.DeadLetterAsync(message.Id, ex.Message);
                await _compensationService.CompensateAfterPrimarySuccessAsync(
                    message, 
                    new DualWriteContext(message.CorrelationId), 
                    ex);
            }
        }
    }
}
