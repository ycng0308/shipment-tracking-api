using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShipmentTracking.Api.Data;
using ShipmentTracking.Api.Dtos;
using ShipmentTracking.Api.Messaging;
using ShipmentTracking.Api.Models;
using ShipmentTracking.Api.Services;
using ShipmentTracking.Api.Tests.Fakes;

namespace ShipmentTracking.Api.Tests;

public class ShipmentServiceTests
{
    private static ShipmentService CreateService(out ShipmentDbContext db)
    {
        var options = new DbContextOptionsBuilder<ShipmentDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        db = new ShipmentDbContext(options);

        return new ShipmentService(
            db, new InMemoryShipmentStatusCache(), TimeProvider.System, NullLogger<ShipmentService>.Instance);
    }

    private static RecordEventRequest Event(
        string trackingNumber, ShipmentEventType type, DateTimeOffset occurredAt, Guid? eventId = null) =>
        new(eventId ?? Guid.NewGuid(), trackingNumber, type, occurredAt);

    [Fact]
    public async Task RecordEventAsync_FirstEventForNewShipment_IsAppliedAndSetsStatus()
    {
        var service = CreateService(out _);
        var now = DateTimeOffset.UtcNow;

        var result = await service.RecordEventAsync(Event("TRK1", ShipmentEventType.Picked, now), CancellationToken.None);

        Assert.False(result.Duplicate);
        Assert.True(result.Applied);
        Assert.Equal(ShipmentEventType.Picked, result.CurrentStatus);
    }

    [Fact]
    public async Task RecordEventAsync_SameEventIdSentTwice_SecondCallIsMarkedDuplicateAndDoesNotDuplicateHistory()
    {
        var service = CreateService(out var db);
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        var first = await service.RecordEventAsync(
            Event("TRK2", ShipmentEventType.Picked, now, eventId), CancellationToken.None);
        var second = await service.RecordEventAsync(
            Event("TRK2", ShipmentEventType.Picked, now, eventId), CancellationToken.None);

        Assert.False(first.Duplicate);
        Assert.True(second.Duplicate);
        Assert.Equal(1, await db.ShipmentEvents.CountAsync());
    }

    [Fact]
    public async Task RecordEventAsync_EventsArriveInOrder_StatusAdvancesThroughEachStage()
    {
        var service = CreateService(out _);
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK3", ShipmentEventType.Picked, t0), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK3", ShipmentEventType.InTransit, t0.AddHours(1)), CancellationToken.None);
        var outForDelivery = await service.RecordEventAsync(
            Event("TRK3", ShipmentEventType.OutForDelivery, t0.AddHours(2)), CancellationToken.None);
        var delivered = await service.RecordEventAsync(
            Event("TRK3", ShipmentEventType.Delivered, t0.AddHours(3)), CancellationToken.None);

        Assert.Equal(ShipmentEventType.OutForDelivery, outForDelivery.CurrentStatus);
        Assert.Equal(ShipmentEventType.Delivered, delivered.CurrentStatus);
    }

    [Fact]
    public async Task RecordEventAsync_LateArrivingOutOfOrderEvent_IsStoredButDoesNotMoveStatusBackwards()
    {
        var service = CreateService(out var db);
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK4", ShipmentEventType.Picked, t0), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK4", ShipmentEventType.InTransit, t0.AddHours(1)), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK4", ShipmentEventType.Delivered, t0.AddHours(2)), CancellationToken.None);

        // A carrier scan for "out for delivery" that shows up after "delivered" was
        // already recorded — e.g. a delayed message from a slow depot system.
        var lateEvent = await service.RecordEventAsync(
            Event("TRK4", ShipmentEventType.OutForDelivery, t0.AddHours(1.5)), CancellationToken.None);

        Assert.False(lateEvent.Applied);
        Assert.Equal(ShipmentEventType.Delivered, lateEvent.CurrentStatus);

        var status = await service.GetStatusAsync("TRK4", CancellationToken.None);
        Assert.NotNull(status);
        Assert.Equal(4, status.Events.Count);
        Assert.Contains(status.Events, e => e.EventType == ShipmentEventType.OutForDelivery && !e.Applied);
    }

    [Fact]
    public async Task RecordEventAsync_ExceptionEvent_OverridesDeliveredStatus()
    {
        var service = CreateService(out _);
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK5", ShipmentEventType.Picked, t0), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK5", ShipmentEventType.Delivered, t0.AddHours(1)), CancellationToken.None);

        var exceptionResult = await service.RecordEventAsync(
            Event("TRK5", ShipmentEventType.Exception, t0.AddHours(2)), CancellationToken.None);

        Assert.True(exceptionResult.Applied);
        Assert.Equal(ShipmentEventType.Exception, exceptionResult.CurrentStatus);
    }

    [Fact]
    public async Task RecordEventAsync_NormalEventAfterException_IsComparedAgainstHighestRankReachedNotException()
    {
        var service = CreateService(out _);
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK6", ShipmentEventType.Picked, t0), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK6", ShipmentEventType.Delivered, t0.AddHours(1)), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK6", ShipmentEventType.Exception, t0.AddHours(2)), CancellationToken.None);

        // Rank 2 (InTransit) never out-ranks the rank 4 (Delivered) already reached,
        // even though CurrentStatus is currently Exception rather than Delivered.
        var result = await service.RecordEventAsync(
            Event("TRK6", ShipmentEventType.InTransit, t0.AddHours(3)), CancellationToken.None);

        Assert.False(result.Applied);
        Assert.Equal(ShipmentEventType.Exception, result.CurrentStatus);
    }

    [Fact]
    public async Task RecordEventAsync_QueuesOneOutboxMessagePerNonDuplicateEvent()
    {
        var service = CreateService(out var db);
        var t0 = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await service.RecordEventAsync(Event("TRK7", ShipmentEventType.Picked, t0, eventId), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK7", ShipmentEventType.Picked, t0, eventId), CancellationToken.None);

        Assert.Equal(1, await db.OutboxMessages.CountAsync());
    }

    [Fact]
    public async Task RecordEventAsync_WritesTheOutboxMessageInTheSameSaveAsTheEvent()
    {
        // The whole point of the outbox: the event and the intent to publish it are one
        // atomic write, so there is no window where the event exists but the message
        // was never queued.
        var service = CreateService(out var db);

        await service.RecordEventAsync(
            Event("TRK10", ShipmentEventType.Delivered, DateTimeOffset.UtcNow), CancellationToken.None);

        var storedEvent = await db.ShipmentEvents.SingleAsync();
        var outboxRow = await db.OutboxMessages.SingleAsync();

        Assert.Null(outboxRow.DispatchedAt);
        Assert.Equal(0, outboxRow.AttemptCount);

        var queued = JsonSerializer.Deserialize<ShipmentEventMessage>(
            outboxRow.Payload, MessageSerialization.Options);
        Assert.NotNull(queued);
        Assert.Equal(storedEvent.Id, queued.EventId);
        Assert.Equal("TRK10", queued.TrackingNumber);
        Assert.Equal(ShipmentEventType.Delivered, queued.CurrentStatus);
    }

    // Skipped deliberately, and the reason is the point: the in-memory provider backs
    // each table with a Dictionary, so a duplicate key surfaces as ArgumentException,
    // while SQL Server raises error 2627 wrapped in a DbUpdateException — which is what
    // the service catches. Widening that catch to satisfy the fake provider would mean
    // swallowing unrelated ArgumentExceptions in production, so this is left as a
    // written-out integration test to run against real SQL Server instead.
    [Fact(Skip = "Needs real SQL Server; the in-memory provider throws ArgumentException, not DbUpdateException.")]
    public async Task RecordEventAsync_WhenAnotherRequestWinsTheRaceForTheSameEventId_ReportsDuplicateRatherThanThrowing()
    {
        // The duplicate check passes because the row genuinely isn't there yet; the
        // interceptor then inserts it from another context after the check but before
        // SaveChanges, which is precisely the window the concurrency handling exists
        // to cover. Pre-inserting the row instead would be caught by the earlier
        // FindAsync and would never reach that code.
        var dbName = Guid.NewGuid().ToString();
        var interceptor = new RaceInducingSaveInterceptor();
        var options = new DbContextOptionsBuilder<ShipmentDbContext>()
            .UseInMemoryDatabase(dbName)
            .AddInterceptors(interceptor)
            .Options;

        await using var db = new ShipmentDbContext(options);
        var service = new ShipmentService(
            db, new InMemoryShipmentStatusCache(), TimeProvider.System, NullLogger<ShipmentService>.Instance);

        var eventId = Guid.NewGuid();
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK9", ShipmentEventType.Picked, t0), CancellationToken.None);
        var shipmentId = await db.Shipments.Where(s => s.TrackingNumber == "TRK9").Select(s => s.Id).FirstAsync();

        interceptor.BeforeNextSave = () =>
        {
            using var competingContext = new ShipmentDbContext(
                new DbContextOptionsBuilder<ShipmentDbContext>().UseInMemoryDatabase(dbName).Options);
            competingContext.ShipmentEvents.Add(new ShipmentEvent
            {
                Id = eventId,
                ShipmentId = shipmentId,
                EventType = ShipmentEventType.InTransit,
                OccurredAt = t0.AddHours(1),
                Applied = true,
            });
            competingContext.SaveChanges();
        };

        var result = await service.RecordEventAsync(
            Event("TRK9", ShipmentEventType.InTransit, t0.AddHours(1), eventId), CancellationToken.None);

        Assert.True(result.Duplicate);
        Assert.Equal(1, await db.ShipmentEvents.CountAsync(e => e.Id == eventId));
    }

    [Fact]
    public async Task GetStatusAsync_UnknownTrackingNumber_ReturnsNull()
    {
        var service = CreateService(out _);

        var status = await service.GetStatusAsync("does-not-exist", CancellationToken.None);

        Assert.Null(status);
    }

    [Fact]
    public async Task GetStatusAsync_AfterWrite_ReflectsNewStatusEvenThoughAnOlderReadWasCached()
    {
        var service = CreateService(out _);
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK8", ShipmentEventType.Picked, t0), CancellationToken.None);
        var beforeUpdate = await service.GetStatusAsync("TRK8", CancellationToken.None);
        Assert.Equal(ShipmentEventType.Picked, beforeUpdate!.CurrentStatus);

        await service.RecordEventAsync(Event("TRK8", ShipmentEventType.InTransit, t0.AddHours(1)), CancellationToken.None);
        var afterUpdate = await service.GetStatusAsync("TRK8", CancellationToken.None);

        Assert.Equal(ShipmentEventType.InTransit, afterUpdate!.CurrentStatus);
    }
}
