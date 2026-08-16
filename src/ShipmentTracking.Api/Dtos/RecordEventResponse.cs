using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Dtos;

public record RecordEventResponse(
    Guid EventId,
    string TrackingNumber,
    bool Duplicate,
    bool Applied,
    ShipmentEventType CurrentStatus);
