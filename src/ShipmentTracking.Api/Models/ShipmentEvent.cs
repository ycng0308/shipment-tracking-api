namespace ShipmentTracking.Api.Models;

public class ShipmentEvent
{
    // Supplied by the caller, not generated here — this is the idempotency key.
    // Resending the same EventId is how a client safely retries a scan submission.
    public required Guid Id { get; init; }

    public required Guid ShipmentId { get; init; }

    public required ShipmentEventType EventType { get; init; }

    // When the scan actually happened at the source (carrier, depot scanner, etc).
    public required DateTimeOffset OccurredAt { get; init; }

    // When we received and stored it. Can lag OccurredAt for late-arriving events.
    public DateTimeOffset ReceivedAt { get; init; } = DateTimeOffset.UtcNow;

    public string? Description { get; init; }

    // False when the event was stored but arrived out of order and therefore
    // didn't move the shipment's CurrentStatus forward.
    public required bool Applied { get; init; }
}
