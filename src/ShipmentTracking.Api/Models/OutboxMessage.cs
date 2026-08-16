namespace ShipmentTracking.Api.Models;

// A message queued for publishing, written in the same transaction as the event it
// describes. The relay picks these up and publishes them; see OutboxRelay.
public class OutboxMessage
{
    public long Id { get; init; }

    // The serialised ShipmentEventMessage. Stored as JSON rather than as columns so the
    // outbox doesn't need a schema change every time the message contract does.
    public required string Payload { get; init; }

    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;

    // Null until the relay has published it. Kept rather than deleted so a dispatched
    // row is still evidence of what was sent.
    public DateTimeOffset? DispatchedAt { get; set; }

    public int AttemptCount { get; set; }

    public string? LastError { get; set; }
}
