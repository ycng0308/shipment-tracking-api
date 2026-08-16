using ShipmentTracking.Api.Messaging;

namespace ShipmentTracking.Api.Tests.Fakes;

public class RecordingShipmentEventPublisher : IShipmentEventPublisher
{
    public List<ShipmentEventMessage> Published { get; } = [];

    public Task PublishAsync(ShipmentEventMessage message, CancellationToken ct)
    {
        Published.Add(message);
        return Task.CompletedTask;
    }
}
