namespace ShipmentTracking.Api.Messaging;

public interface IShipmentEventPublisher
{
    Task PublishAsync(ShipmentEventMessage message, CancellationToken ct);
}
