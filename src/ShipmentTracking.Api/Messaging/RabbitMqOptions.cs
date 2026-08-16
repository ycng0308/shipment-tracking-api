namespace ShipmentTracking.Api.Messaging;

public class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string UserName { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public string ExchangeName { get; set; } = "shipment.events";

    public string RoutingKey { get; set; } = "shipment.scanned";

    public string QueueName { get; set; } = "shipment.events.status-projection";

    public string DeadLetterExchangeName { get; set; } = "shipment.events.dlx";

    public string DeadLetterQueueName { get; set; } = "shipment.events.dlq";
}
