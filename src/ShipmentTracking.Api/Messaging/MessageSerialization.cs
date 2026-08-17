using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShipmentTracking.Api.Messaging;

// One set of options for every place a ShipmentEventMessage is written or read: the
// outbox payload and the RabbitMQ body alike.
//
// Enum names rather than ordinals, because a message outlives the process that produced
// it. An outbox row can sit through a deployment, and a queued message can be read by a
// different service entirely — so reordering the enum must not silently reinterpret
// anything already in flight. Ordinals would; names won't.
public static class MessageSerialization
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
