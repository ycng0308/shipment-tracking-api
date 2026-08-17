using Microsoft.AspNetCore.Http.HttpResults;
using ShipmentTracking.Api.Dtos;
using ShipmentTracking.Api.Services;

namespace ShipmentTracking.Api.Endpoints;

public static class ShipmentEndpoints
{
    public static void MapShipmentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/shipments").WithTags("Shipments");

        group.MapPost("/events", RecordEventAsync)
            .WithSummary("Record a carrier scan")
            .WithDescription(
                "The eventId is the idempotency key: resending an identical request returns "
                + "duplicate=true and records nothing further, so a client that timed out can "
                + "safely retry. An event that does not out-rank the stage already reached is "
                + "stored in the history with applied=false and leaves the status alone, while "
                + "an Exception event always becomes the current status.");

        group.MapGet("/{trackingNumber}", GetStatusAsync)
            .WithSummary("Get current status and history")
            .WithDescription(
                "Served from Redis when warm, otherwise read from SQL Server and cached. Events "
                + "are ordered by when they occurred, not when they were received, so a "
                + "late-arriving scan appears in its true chronological position.");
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
