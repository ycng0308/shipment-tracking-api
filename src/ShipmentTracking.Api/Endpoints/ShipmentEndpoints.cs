using Microsoft.AspNetCore.Http.HttpResults;
using ShipmentTracking.Api.Dtos;
using ShipmentTracking.Api.Services;

namespace ShipmentTracking.Api.Endpoints;

public static class ShipmentEndpoints
{
    public static void MapShipmentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/shipments");

        group.MapPost("/events", RecordEventAsync);
        group.MapGet("/{trackingNumber}", GetStatusAsync);
    }

    private static async Task<Results<Ok<RecordEventResponse>, BadRequest<string>>> RecordEventAsync(
        RecordEventRequest request,
        IShipmentService service,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.TrackingNumber))
        {
            return TypedResults.BadRequest("trackingNumber is required.");
        }

        if (request.EventId == Guid.Empty)
        {
            return TypedResults.BadRequest("eventId is required.");
        }

        var result = await service.RecordEventAsync(request, ct);
        return TypedResults.Ok(result);
    }

    private static async Task<Results<Ok<ShipmentStatusResponse>, NotFound>> GetStatusAsync(
        string trackingNumber,
        IShipmentService service,
        CancellationToken ct)
    {
        var status = await service.GetStatusAsync(trackingNumber, ct);
        return status is null ? TypedResults.NotFound() : TypedResults.Ok(status);
    }
}
