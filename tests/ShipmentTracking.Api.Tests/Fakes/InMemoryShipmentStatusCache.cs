using ShipmentTracking.Api.Caching;
using ShipmentTracking.Api.Dtos;

namespace ShipmentTracking.Api.Tests.Fakes;

// A real in-memory cache rather than a no-op stub, so tests can catch a service that
// forgets to invalidate on write (the bug that matters for this cache) instead of just
// exercising the happy path.
public class InMemoryShipmentStatusCache : IShipmentStatusCache
{
    private readonly Dictionary<string, ShipmentStatusResponse> _entries = [];

    public Task<ShipmentStatusResponse?> GetAsync(string trackingNumber, CancellationToken ct) =>
        Task.FromResult(_entries.GetValueOrDefault(trackingNumber));

    public Task SetAsync(string trackingNumber, ShipmentStatusResponse status, CancellationToken ct)
    {
        _entries[trackingNumber] = status;
        return Task.CompletedTask;
    }

    public Task InvalidateAsync(string trackingNumber, CancellationToken ct)
    {
        _entries.Remove(trackingNumber);
        return Task.CompletedTask;
    }
}
