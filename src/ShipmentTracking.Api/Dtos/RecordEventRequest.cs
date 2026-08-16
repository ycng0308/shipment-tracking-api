using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Dtos;

public record RecordEventRequest(
    Guid EventId,
    string TrackingNumber,
    ShipmentEventType EventType,
    DateTimeOffset OccurredAt,
    string? Description = null);
