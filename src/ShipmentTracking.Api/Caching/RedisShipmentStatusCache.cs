using System.Text.Json;
using ShipmentTracking.Api.Dtos;
using StackExchange.Redis;

namespace ShipmentTracking.Api.Caching;

public class RedisShipmentStatusCache(IConnectionMultiplexer redis) : IShipmentStatusCache
{
    // Short TTL as a backstop, not the primary consistency mechanism — writes call
    // InvalidateAsync explicitly. The TTL only protects against a missed invalidation.
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private IDatabase Db => redis.GetDatabase();

    private static string KeyFor(string trackingNumber) => $"shipment-status:{trackingNumber}";

    public async Task<ShipmentStatusResponse?> GetAsync(string trackingNumber, CancellationToken ct)
    {
        var value = await Db.StringGetAsync(KeyFor(trackingNumber));
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        return JsonSerializer.Deserialize<ShipmentStatusResponse>((string)value!);
    }

    public async Task SetAsync(string trackingNumber, ShipmentStatusResponse status, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(status);
        await Db.StringSetAsync(KeyFor(trackingNumber), json, Ttl);
    }

    public async Task InvalidateAsync(string trackingNumber, CancellationToken ct)
    {
        await Db.KeyDeleteAsync(KeyFor(trackingNumber));
    }
}
