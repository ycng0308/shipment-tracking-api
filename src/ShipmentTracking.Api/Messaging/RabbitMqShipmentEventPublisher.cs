using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace ShipmentTracking.Api.Messaging;

public class RabbitMqShipmentEventPublisher(
    IConnection connection,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqShipmentEventPublisher> logger) : IShipmentEventPublisher
{
    private readonly RabbitMqOptions _options = options.Value;

    public async Task PublishAsync(ShipmentEventMessage message, CancellationToken ct)
    {
        // A channel per publish is not the most efficient pattern, but IChannel isn't
        // safe for concurrent use from multiple requests, and this endpoint's traffic
        // doesn't warrant a channel pool. Simple and correct beats fast here.
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);

        var body = JsonSerializer.SerializeToUtf8Bytes(message, MessageSerialization.Options);
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = message.EventId.ToString(),
        };

        await channel.BasicPublishAsync(
            exchange: _options.ExchangeName,
            routingKey: _options.RoutingKey,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: ct);

        logger.LogInformation(
            "Published shipment event {EventId} for {TrackingNumber}", message.EventId, message.TrackingNumber);
    }
}
