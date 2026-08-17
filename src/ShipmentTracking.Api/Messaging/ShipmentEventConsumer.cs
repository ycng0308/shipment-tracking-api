using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace ShipmentTracking.Api.Messaging;

// Stands in for a downstream system reacting to shipment events (e.g. a notification
// service). Acks on successful processing; on any failure it nacks without requeue,
// which routes the message to the dead-letter queue configured in RabbitMqTopology
// instead of retrying forever or dropping it silently.
public class ShipmentEventConsumer(
    IConnection connection,
    IOptions<RabbitMqOptions> options,
    ILogger<ShipmentEventConsumer> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            try
            {
                var message = JsonSerializer.Deserialize<ShipmentEventMessage>(
                        ea.Body.Span, MessageSerialization.Options)
                    ?? throw new InvalidOperationException("Empty shipment event message body.");

                logger.LogInformation(
                    "Notification: shipment {TrackingNumber} is now {Status} (event {EventId}, applied={Applied})",
                    message.TrackingNumber, message.CurrentStatus, message.EventId, message.Applied);

                await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to process shipment event message; dead-lettering.");
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
            }
        };

        await channel.BasicConsumeAsync(
            _options.QueueName, autoAck: false, consumer: consumer, cancellationToken: stoppingToken);

        // BasicConsumeAsync only registers the consumer; this keeps the background
        // service alive for as long as the host is running.
        await Task.Delay(Timeout.Infinite, stoppingToken);
    }
}
