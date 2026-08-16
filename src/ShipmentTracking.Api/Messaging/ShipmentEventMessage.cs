using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Messaging;

// The payload published to RabbitMQ after an event is committed to the database.
// Deliberately a flat, versionless DTO distinct from the internal ShipmentEvent
// entity so that changing the EF model doesn't silently change the wire contract.
public record ShipmentEventMessage(
    Guid EventId,
    string TrackingNumber,
    ShipmentEventType EventType,
    DateTimeOffset OccurredAt,
    ShipmentEventType CurrentStatus,
    bool Applied);
