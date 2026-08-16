using ShipmentTracking.Api.Models;

namespace ShipmentTracking.Api.Services;

// The normal delivery progression, in order. Exception is deliberately excluded —
// it isn't a step in the sequence, it's an override that can happen at any point
// in it (see ShipmentService.ApplyStatusTransition).
public static class ShipmentStatusRank
{
    private static readonly Dictionary<ShipmentEventType, int> Ranks = new()
    {
        [ShipmentEventType.Picked] = 1,
        [ShipmentEventType.InTransit] = 2,
        [ShipmentEventType.OutForDelivery] = 3,
        [ShipmentEventType.Delivered] = 4,
    };

    public static int Of(ShipmentEventType type) => Ranks.GetValueOrDefault(type, 0);
}
