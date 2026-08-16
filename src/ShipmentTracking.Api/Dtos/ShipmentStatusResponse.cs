using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Dtos;

public record ShipmentStatusResponse(
    string TrackingNumber,
    ShipmentEventType CurrentStatus,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ShipmentEventResponse> Events);

public record ShipmentEventResponse(
    Guid EventId,
    ShipmentEventType EventType,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    bool Applied,
    string? Description);
