using ShipmentTracking.Api.Dtos;

namespace ShipmentTracking.Api.Caching;

public interface IShipmentStatusCache
{
    Task<ShipmentStatusResponse?> GetAsync(string trackingNumber, CancellationToken ct);

    Task SetAsync(string trackingNumber, ShipmentStatusResponse status, CancellationToken ct);

    Task InvalidateAsync(string trackingNumber, CancellationToken ct);
}
