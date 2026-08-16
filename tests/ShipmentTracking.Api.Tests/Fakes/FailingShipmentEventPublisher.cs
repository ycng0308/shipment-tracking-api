using ShipmentTracking.Api.Messaging;

namespace ShipmentTracking.Api.Tests.Fakes;

// Fails a set number of times before succeeding, so a test can prove the relay retries
// rather than dropping or permanently failing a message on the first hiccup.
public class FailingShipmentEventPublisher(int failuresBeforeSuccess) : IShipmentEventPublisher
{
    private int _failuresRemaining = failuresBeforeSuccess;

    public List<ShipmentEventMessage> Published { get; } = [];

    public int Attempts { get; private set; }

    public Task PublishAsync(ShipmentEventMessage message, CancellationToken ct)
    {
        Attempts++;

        if (_failuresRemaining > 0)
        {
            _failuresRemaining--;
            throw new InvalidOperationException("Broker unavailable.");
        }

        Published.Add(message);
        return Task.CompletedTask;
    }
}
