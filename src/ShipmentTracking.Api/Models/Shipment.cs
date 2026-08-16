namespace ShipmentTracking.Api.Models;

public class Shipment
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public required string TrackingNumber { get; init; }

    public ShipmentEventType CurrentStatus { get; set; } = ShipmentEventType.Picked;

    // Highest rank reached by a non-Exception event so far. Kept separately from
    // CurrentStatus because an Exception can overwrite CurrentStatus without
    // resetting the progression — a later normal event still has to out-rank
    // whatever the shipment had reached before the exception, not the exception itself.
    public int HighestRankReached { get; set; }

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<ShipmentEvent> Events { get; init; } = [];
}
