using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShipmentTracking.Api.Messaging;

// Shared by whatever writes the outbox and whatever reads it. Rows can sit in the table
// across a deployment, so the two ends have to agree even when they aren't the same
// build — enum names rather than ordinals for the same reason as the cache.
public static class OutboxSerialization
{
    public static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
