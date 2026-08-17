using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShipmentTracking.Api.Data;

namespace ShipmentTracking.Api.Messaging;

// Publishes whatever the request path committed to the outbox, then marks it dispatched.
//
// This is the half of the transactional outbox that makes the guarantee real: the write
// path commits the event and the message together, and this relay is what eventually
// gets the message out. If it crashes mid-batch the rows are simply still pending on the
// next pass.
//
// The consequence is at-least-once delivery, not exactly-once. A crash between a
// successful publish and the SaveChanges that marks the row dispatched leaves the row
// pending, and it is published again. That is why every message carries the event id as
// its MessageId — consumers are expected to deduplicate on it. Trading duplicates for
// possible loss is the right way round: the same event id arriving twice is harmless
// here, whereas a lost scan is invisible.
public class OutboxRelay(
    IServiceScopeFactory scopeFactory,
    IShipmentEventPublisher publisher,
    TimeProvider clock,
    ILogger<OutboxRelay> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private const int BatchSize = 50;
    private const int MaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var dispatched = await RelayPendingAsync(stoppingToken);

                // Only wait when there was nothing to do; a full batch probably means
                // more is queued behind it.
                if (dispatched < BatchSize)
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never let one bad pass kill the relay — if it dies, messages stop
                // flowing silently and the outbox just grows.
                logger.LogError(ex, "Outbox relay pass failed; retrying after the poll interval.");
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
    }

    // Internal rather than private so tests can drive a single pass deterministically
    // instead of starting the service and waiting on the poll interval.
    internal async Task<int> RelayPendingAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();

        var pending = await db.OutboxMessages
            .Where(m => m.DispatchedAt == null && m.AttemptCount < MaxAttempts)
            .OrderBy(m => m.OccurredAt)
            .Take(BatchSize)
            .ToListAsync(ct);

        if (pending.Count == 0)
        {
            return 0;
        }

        var dispatched = 0;
        foreach (var row in pending)
        {
            try
            {
                var message = JsonSerializer.Deserialize<ShipmentEventMessage>(row.Payload, MessageSerialization.Options)
                    ?? throw new InvalidOperationException($"Outbox row {row.Id} deserialised to null.");

                await publisher.PublishAsync(message, ct);

                row.DispatchedAt = clock.GetUtcNow();
                row.LastError = null;
                dispatched++;
            }
            catch (Exception ex)
            {
                // Recorded rather than thrown so one poisonous row can't block the rest
                // of the batch behind it. After MaxAttempts it stops being retried and
                // stays in the table for someone to look at.
                row.AttemptCount++;
                row.LastError = ex.Message;

                logger.LogError(
                    ex, "Failed to publish outbox row {OutboxId} (attempt {Attempt} of {Max}).",
                    row.Id, row.AttemptCount, MaxAttempts);
            }
        }

        await db.SaveChangesAsync(ct);
        return dispatched;
    }
}
