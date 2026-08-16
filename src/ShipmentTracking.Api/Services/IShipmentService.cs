using ShipmentTracking.Api.Dtos;

namespace ShipmentTracking.Api.Services;

public interface IShipmentService
{
    Task<RecordEventResponse> RecordEventAsync(RecordEventRequest request, CancellationToken ct);

    Task<ShipmentStatusResponse?> GetStatusAsync(string trackingNumber, CancellationToken ct);
}
