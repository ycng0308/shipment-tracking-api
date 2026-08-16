using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ShipmentTracking.Api.Data;
using ShipmentTracking.Api.Dtos;
using ShipmentTracking.Api.Models;
using ShipmentTracking.Api.Services;
using ShipmentTracking.Api.Tests.Fakes;

namespace ShipmentTracking.Api.Tests;

public class ShipmentServiceTests
{
    private static ShipmentService CreateService(out ShipmentDbContext db, out RecordingShipmentEventPublisher publisher)
    {
        var options = new DbContextOptionsBuilder<ShipmentDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        db = new ShipmentDbContext(options);
        publisher = new RecordingShipmentEventPublisher();

        return new ShipmentService(
            db, new InMemoryShipmentStatusCache(), publisher, TimeProvider.System, NullLogger<ShipmentService>.Instance);
    }

    private static RecordEventRequest Event(
        string trackingNumber, ShipmentEventType type, DateTimeOffset occurredAt, Guid? eventId = null) =>
        new(eventId ?? Guid.NewGuid(), trackingNumber, type, occurredAt);

    [Fact]
    public async Task RecordEventAsync_FirstEventForNewShipment_IsAppliedAndSetsStatus()
    {
        var service = CreateService(out _, out _);
        var now = DateTimeOffset.UtcNow;

        var result = await service.RecordEventAsync(Event("TRK1", ShipmentEventType.Picked, now), CancellationToken.None);

        Assert.False(result.Duplicate);
        Assert.True(result.Applied);
        Assert.Equal(ShipmentEventType.Picked, result.CurrentStatus);
    }

    [Fact]
    public async Task RecordEventAsync_SameEventIdSentTwice_SecondCallIsMarkedDuplicateAndDoesNotDuplicateHistory()
    {
        var service = CreateService(out var db, out _);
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
        var service = CreateService(out _, out _);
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
        var service = CreateService(out var db, out _);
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
        var service = CreateService(out _, out _);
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
        var service = CreateService(out _, out _);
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
    public async Task RecordEventAsync_PublishesOneMessagePerNonDuplicateEvent()
    {
        var service = CreateService(out _, out var publisher);
        var t0 = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        await service.RecordEventAsync(Event("TRK7", ShipmentEventType.Picked, t0, eventId), CancellationToken.None);
        await service.RecordEventAsync(Event("TRK7", ShipmentEventType.Picked, t0, eventId), CancellationToken.None);

        Assert.Single(publisher.Published);
    }

    [Fact]
    public async Task GetStatusAsync_UnknownTrackingNumber_ReturnsNull()
    {
        var service = CreateService(out _, out _);

        var status = await service.GetStatusAsync("does-not-exist", CancellationToken.None);

        Assert.Null(status);
    }

    [Fact]
    public async Task GetStatusAsync_AfterWrite_ReflectsNewStatusEvenThoughAnOlderReadWasCached()
    {
        var service = CreateService(out _, out _);
        var t0 = DateTimeOffset.UtcNow;

        await service.RecordEventAsync(Event("TRK8", ShipmentEventType.Picked, t0), CancellationToken.None);
        var beforeUpdate = await service.GetStatusAsync("TRK8", CancellationToken.None);
        Assert.Equal(ShipmentEventType.Picked, beforeUpdate!.CurrentStatus);

        await service.RecordEventAsync(Event("TRK8", ShipmentEventType.InTransit, t0.AddHours(1)), CancellationToken.None);
        var afterUpdate = await service.GetStatusAsync("TRK8", CancellationToken.None);

        Assert.Equal(ShipmentEventType.InTransit, afterUpdate!.CurrentStatus);
    }
}
