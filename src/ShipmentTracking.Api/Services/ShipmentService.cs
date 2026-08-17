using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShipmentTracking.Api.Caching;
using ShipmentTracking.Api.Data;
using ShipmentTracking.Api.Dtos;
using ShipmentTracking.Api.Messaging;
using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Services;

public class ShipmentService(
    ShipmentDbContext db,
    IShipmentStatusCache cache,
    TimeProvider clock,
    ILogger<ShipmentService> logger) : IShipmentService
{
    public async Task<RecordEventResponse> RecordEventAsync(RecordEventRequest request, CancellationToken ct)
    {
        // Idempotency: the event's own id is the dedupe key. A client that didn't get
        // a response for a submission (timeout, dropped connection) can safely resend
        // the exact same request and will get back the original outcome, not a second
        // applied event.
        var existingEvent = await db.ShipmentEvents.FindAsync([request.EventId], ct);
        if (existingEvent is not null)
        {
            return await DescribeExistingEventAsync(existingEvent, ct);
        }

        var shipment = await GetOrCreateShipmentAsync(request.TrackingNumber, ct);

        var applied = ApplyStatusTransition(shipment, request.EventType);
        var newEvent = new ShipmentEvent
        {
            Id = request.EventId,
            ShipmentId = shipment.Id,
            EventType = request.EventType,
            OccurredAt = request.OccurredAt,
            ReceivedAt = clock.GetUtcNow(),
            Description = request.Description,
            Applied = applied,
        };
        db.ShipmentEvents.Add(newEvent);
        shipment.UpdatedAt = clock.GetUtcNow();

        // The message goes into the outbox as part of this same SaveChanges, so the
        // event and the intent to publish it commit or fail together. Nothing is sent
        // to RabbitMQ from the request path at all — OutboxRelay does that afterwards.
        db.OutboxMessages.Add(new OutboxMessage
        {
            Payload = JsonSerializer.Serialize(
                new ShipmentEventMessage(
                    newEvent.Id, shipment.TrackingNumber, newEvent.EventType, newEvent.OccurredAt,
                    shipment.CurrentStatus, applied),
                MessageSerialization.Options),
            OccurredAt = clock.GetUtcNow(),
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The check above is read-then-write, so two genuinely simultaneous requests
            // carrying the same event id can both get past it. The primary key is what
            // actually enforces idempotency; losing this race means the other request
            // already recorded the event, so report it as the duplicate it is rather
            // than surfacing a 500.
            db.ChangeTracker.Clear();

            var winner = await db.ShipmentEvents.FirstOrDefaultAsync(e => e.Id == request.EventId, ct);
            if (winner is null)
            {
                throw;
            }

            logger.LogInformation(
                "Lost the race to record event {EventId}; treating as a duplicate.", request.EventId);
            return await DescribeExistingEventAsync(winner, ct);
        }

        // Cache is invalidated, not updated in place, so the next read always goes
        // back to the database. Simpler than trying to keep a cached projection in
        // sync with every write, at the cost of one extra cache miss per update.
        await cache.InvalidateAsync(shipment.TrackingNumber, ct);

        return new RecordEventResponse(newEvent.Id, shipment.TrackingNumber, Duplicate: false, applied, shipment.CurrentStatus);
    }

    public async Task<ShipmentStatusResponse?> GetStatusAsync(string trackingNumber, CancellationToken ct)
    {
        var cached = await cache.GetAsync(trackingNumber, ct);
        if (cached is not null)
        {
            return cached;
        }

        var shipment = await db.Shipments
            .Include(s => s.Events)
            .FirstOrDefaultAsync(s => s.TrackingNumber == trackingNumber, ct);

        if (shipment is null)
        {
            return null;
        }

        var response = new ShipmentStatusResponse(
            shipment.TrackingNumber,
            shipment.CurrentStatus,
            shipment.UpdatedAt,
            [.. shipment.Events
                .OrderBy(e => e.OccurredAt)
                .Select(e => new ShipmentEventResponse(e.Id, e.EventType, e.OccurredAt, e.ReceivedAt, e.Applied, e.Description))]);

        await cache.SetAsync(trackingNumber, response, ct);
        return response;
    }

    private async Task<RecordEventResponse> DescribeExistingEventAsync(ShipmentEvent existing, CancellationToken ct)
    {
        var owningShipment = await db.Shipments.FirstAsync(s => s.Id == existing.ShipmentId, ct);
        return new RecordEventResponse(
            existing.Id, owningShipment.TrackingNumber, Duplicate: true, existing.Applied, owningShipment.CurrentStatus);
    }

    private async Task<Shipment> GetOrCreateShipmentAsync(string trackingNumber, CancellationToken ct)
    {
        var shipment = await db.Shipments.FirstOrDefaultAsync(s => s.TrackingNumber == trackingNumber, ct);
        if (shipment is not null)
        {
            return shipment;
        }

        shipment = new Shipment { TrackingNumber = trackingNumber };
        db.Shipments.Add(shipment);

        try
        {
            // Flush just the insert now so a concurrent request creating the same
            // tracking number fails here, on the unique index, rather than both
            // requests silently creating two shipments for one tracking number.
            await db.SaveChangesAsync(ct);
            return shipment;
        }
        catch (DbUpdateException)
        {
            db.Entry(shipment).State = EntityState.Detached;

            var winner = await db.Shipments.FirstOrDefaultAsync(s => s.TrackingNumber == trackingNumber, ct);
            if (winner is null)
            {
                throw;
            }

            logger.LogInformation(
                "Lost the race to create shipment {TrackingNumber}; using the winner's row.", trackingNumber);
            return winner;
        }
    }

    // The one rule this whole project exists to demonstrate:
    // - An Exception event always becomes the current status, at any point in the
    //   shipment's life, because it represents a real-world problem that needs
    //   attention regardless of where the shipment was in its normal progression.
    // - Any other event only moves the status forward if it out-ranks the highest
    //   rank already reached. A late-arriving "InTransit" that shows up after
    //   "Delivered" was already recorded is stored for the history, but it does not
    //   move the shipment backwards.
    private static bool ApplyStatusTransition(Shipment shipment, ShipmentEventType incoming)
    {
        if (incoming == ShipmentEventType.Exception)
        {
            shipment.CurrentStatus = ShipmentEventType.Exception;
            return true;
        }

        var incomingRank = ShipmentStatusRank.Of(incoming);
        if (incomingRank <= shipment.HighestRankReached)
        {
            return false;
        }

        shipment.CurrentStatus = incoming;
        shipment.HighestRankReached = incomingRank;
        return true;
    }
}
