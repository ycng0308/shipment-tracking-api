using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ShipmentTracking.Api.Data;
using ShipmentTracking.Api.Messaging;
using ShipmentTracking.Api.Models;
using ShipmentTracking.Api.Tests.Fakes;

namespace ShipmentTracking.Api.Tests;

public class OutboxRelayTests
{
    private static ServiceProvider BuildProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddDbContext<ShipmentDbContext>(o => o.UseInMemoryDatabase(dbName));
        return services.BuildServiceProvider();
    }

    private static OutboxMessage QueuedMessage(Guid eventId, string trackingNumber) => new()
    {
        Payload = JsonSerializer.Serialize(
            new ShipmentEventMessage(
                eventId, trackingNumber, ShipmentEventType.Delivered, DateTimeOffset.UtcNow,
                ShipmentEventType.Delivered, Applied: true),
            MessageSerialization.Options),
    };

    private static OutboxRelay CreateRelay(ServiceProvider provider, IShipmentEventPublisher publisher) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), publisher, TimeProvider.System,
            NullLogger<OutboxRelay>.Instance);

    [Fact]
    public async Task RelayPendingAsync_PublishesPendingMessagesAndMarksThemDispatched()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var provider = BuildProvider(dbName);
        var publisher = new RecordingShipmentEventPublisher();

        await using (var seed = provider.GetRequiredService<IServiceScopeFactory>().CreateScope()
            .ServiceProvider.GetRequiredService<ShipmentDbContext>())
        {
            seed.OutboxMessages.Add(QueuedMessage(Guid.NewGuid(), "TRK-OUTBOX-1"));
            await seed.SaveChangesAsync();
        }

        var dispatched = await CreateRelay(provider, publisher).RelayPendingAsync(CancellationToken.None);

        Assert.Equal(1, dispatched);
        Assert.Single(publisher.Published);
        Assert.Equal("TRK-OUTBOX-1", publisher.Published[0].TrackingNumber);

        using var verifyScope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
        Assert.NotNull((await db.OutboxMessages.SingleAsync()).DispatchedAt);
    }

    [Fact]
    public async Task RelayPendingAsync_AlreadyDispatchedMessagesAreNotPublishedAgain()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var provider = BuildProvider(dbName);
        var publisher = new RecordingShipmentEventPublisher();
        var relay = CreateRelay(provider, publisher);

        using (var scope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
            seed.OutboxMessages.Add(QueuedMessage(Guid.NewGuid(), "TRK-OUTBOX-2"));
            await seed.SaveChangesAsync();
        }

        await relay.RelayPendingAsync(CancellationToken.None);
        var secondPass = await relay.RelayPendingAsync(CancellationToken.None);

        Assert.Equal(0, secondPass);
        Assert.Single(publisher.Published);
    }

    [Fact]
    public async Task RelayPendingAsync_WhenPublishingFails_LeavesTheRowPendingAndRetriesOnTheNextPass()
    {
        // The at-least-once guarantee in practice: a broker outage must not lose the
        // message, so the row stays pending with the failure recorded and goes out on a
        // later pass.
        var dbName = Guid.NewGuid().ToString();
        await using var provider = BuildProvider(dbName);
        var publisher = new FailingShipmentEventPublisher(failuresBeforeSuccess: 1);
        var relay = CreateRelay(provider, publisher);

        using (var scope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
            seed.OutboxMessages.Add(QueuedMessage(Guid.NewGuid(), "TRK-OUTBOX-3"));
            await seed.SaveChangesAsync();
        }

        var firstPass = await relay.RelayPendingAsync(CancellationToken.None);
        Assert.Equal(0, firstPass);
        Assert.Empty(publisher.Published);

        using (var scope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
            var row = await db.OutboxMessages.SingleAsync();
            Assert.Null(row.DispatchedAt);
            Assert.Equal(1, row.AttemptCount);
            Assert.Equal("Broker unavailable.", row.LastError);
        }

        var secondPass = await relay.RelayPendingAsync(CancellationToken.None);

        Assert.Equal(1, secondPass);
        Assert.Single(publisher.Published);
        Assert.Equal(2, publisher.Attempts);
    }

    [Fact]
    public async Task RelayPendingAsync_OneFailingMessageDoesNotBlockTheRestOfTheBatch()
    {
        var dbName = Guid.NewGuid().ToString();
        await using var provider = BuildProvider(dbName);

        // Fails the first publish only, so the first row in the batch fails and the
        // second must still go out on the same pass.
        var publisher = new FailingShipmentEventPublisher(failuresBeforeSuccess: 1);

        using (var scope = provider.GetRequiredService<IServiceScopeFactory>().CreateScope())
        {
            var seed = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
            seed.OutboxMessages.Add(QueuedMessage(Guid.NewGuid(), "TRK-FAILS-FIRST"));
            seed.OutboxMessages.Add(QueuedMessage(Guid.NewGuid(), "TRK-SUCCEEDS"));
            await seed.SaveChangesAsync();
        }

        var dispatched = await CreateRelay(provider, publisher).RelayPendingAsync(CancellationToken.None);

        Assert.Equal(1, dispatched);
        Assert.Single(publisher.Published);
        Assert.Equal("TRK-SUCCEEDS", publisher.Published[0].TrackingNumber);
    }
}
