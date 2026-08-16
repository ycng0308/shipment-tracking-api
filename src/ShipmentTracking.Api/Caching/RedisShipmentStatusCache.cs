using System.Text.Json;
using System.Text.Json.Serialization;
using ShipmentTracking.Api.Dtos;
using StackExchange.Redis;

namespace ShipmentTracking.Api.Caching;

public class RedisShipmentStatusCache(
    IConnectionMultiplexer redis,
    ILogger<RedisShipmentStatusCache> logger) : IShipmentStatusCache
{
    // Short TTL as a backstop, not the primary consistency mechanism — writes call
    // InvalidateAsync explicitly. The TTL only protects against a missed invalidation.
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    // Enum names rather than ordinals, matching the HTTP layer. Entries outlive the
    // process that wrote them, so storing ordinals would mean reordering the enum
    // silently reinterprets every cached entry still in Redis.
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private IDatabase Db => redis.GetDatabase();

    private static string KeyFor(string trackingNumber) => $"shipment-status:{trackingNumber}";

    // Every operation below fails open: if Redis is unreachable the request still
    // succeeds against SQL Server, just without the cache. A cache outage should
    // cost latency, not availability.

    public async Task<ShipmentStatusResponse?> GetAsync(string trackingNumber, CancellationToken ct)
    {
        try
        {
            var value = await Db.StringGetAsync(KeyFor(trackingNumber));
            if (value.IsNullOrEmpty)
            {
                return null;
            }

            return JsonSerializer.Deserialize<ShipmentStatusResponse>((string)value!, SerializerOptions);
        }
        catch (RedisConnectionException ex)
        {
            logger.LogWarning(ex, "Redis unavailable on read for {TrackingNumber}; falling back to the database.", trackingNumber);
            return null;
        }
    }

    public async Task SetAsync(string trackingNumber, ShipmentStatusResponse status, CancellationToken ct)
    {
        try
        {
            var json = JsonSerializer.Serialize(status, SerializerOptions);
            await Db.StringSetAsync(KeyFor(trackingNumber), json, Ttl);
        }
        catch (RedisConnectionException ex)
        {
            logger.LogWarning(ex, "Redis unavailable on write for {TrackingNumber}; response is served uncached.", trackingNumber);
        }
    }

    public async Task InvalidateAsync(string trackingNumber, CancellationToken ct)
    {
        try
        {
            await Db.KeyDeleteAsync(KeyFor(trackingNumber));
        }
        catch (RedisConnectionException ex)
        {
            // Worth a louder log than the others: a failed invalidation can leave a
            // stale entry readable until the TTL expires.
            logger.LogError(ex, "Redis unavailable on invalidate for {TrackingNumber}; entry may be stale until it expires.", trackingNumber);
        }
    }
}
