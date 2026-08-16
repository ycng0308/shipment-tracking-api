using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace ShipmentTracking.Api.Messaging;

// Declares exchanges, queues and bindings once at startup so neither the publisher
// nor the consumer has to guess whether the topology already exists. All declarations
// are idempotent (RabbitMQ no-ops a declare that matches what's already there).
public class RabbitMqTopology(IConnection connection, IOptions<RabbitMqOptions> options) : IHostedService
{
    private readonly RabbitMqOptions _options = options.Value;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            _options.DeadLetterExchangeName, ExchangeType.Fanout, durable: true, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(
            _options.DeadLetterQueueName, durable: true, exclusive: false, autoDelete: false, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            _options.DeadLetterQueueName, _options.DeadLetterExchangeName, routingKey: string.Empty, cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            _options.ExchangeName, ExchangeType.Direct, durable: true, cancellationToken: cancellationToken);

        var mainQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = _options.DeadLetterExchangeName,
        };
        await channel.QueueDeclareAsync(
            _options.QueueName, durable: true, exclusive: false, autoDelete: false,
            arguments: mainQueueArgs, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(
            _options.QueueName, _options.ExchangeName, _options.RoutingKey, cancellationToken: cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
