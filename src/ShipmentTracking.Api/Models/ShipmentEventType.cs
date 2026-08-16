namespace ShipmentTracking.Api.Models;

public enum ShipmentEventType
{
    Picked,
    InTransit,
    OutForDelivery,
    Delivered,
    Exception,
}
