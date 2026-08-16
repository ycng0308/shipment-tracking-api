using Microsoft.EntityFrameworkCore;
using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Data;

public class ShipmentDbContext(DbContextOptions<ShipmentDbContext> options) : DbContext(options)
{
    public DbSet<Shipment> Shipments => Set<Shipment>();

    public DbSet<ShipmentEvent> ShipmentEvents => Set<ShipmentEvent>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Shipment>(entity =>
        {
            entity.HasIndex(s => s.TrackingNumber).IsUnique();
            entity.Property(s => s.TrackingNumber).HasMaxLength(64);
            entity.Property(s => s.CurrentStatus).HasConversion<string>().HasMaxLength(32);
        });

        modelBuilder.Entity<ShipmentEvent>(entity =>
        {
            entity.Property(e => e.EventType).HasConversion<string>().HasMaxLength(32);

            entity.HasOne<Shipment>()
                .WithMany(s => s.Events)
                .HasForeignKey(e => e.ShipmentId)
                .OnDelete(DeleteBehavior.Cascade);

            // Query pattern is always "events for one shipment, in event order".
            entity.HasIndex(e => new { e.ShipmentId, e.OccurredAt });
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.Property(o => o.Id).ValueGeneratedOnAdd();

            // The relay's only query is "undispatched, oldest first". A filtered index
            // keeps it off the dispatched rows, which are the ones that accumulate.
            entity.HasIndex(o => o.OccurredAt)
                .HasFilter("[DispatchedAt] IS NULL")
                .HasDatabaseName("IX_OutboxMessages_Pending");
        });
    }
}
