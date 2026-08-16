import type { ShipmentEventType, ShipmentStatusResponse } from '../api/shipments';

const STATUS_LABELS: Record<ShipmentEventType, string> = {
  Picked: 'Picked up',
  InTransit: 'In transit',
  OutForDelivery: 'Out for delivery',
  Delivered: 'Delivered',
  Exception: 'Exception',
};

interface ShipmentTimelineProps {
  status: ShipmentStatusResponse;
}

export function ShipmentTimeline({ status }: ShipmentTimelineProps) {
  const sortedEvents = [...status.events].sort(
    (a, b) => new Date(a.occurredAt).getTime() - new Date(b.occurredAt).getTime(),
  );

  return (
    <section className="shipment-timeline" aria-label={`Timeline for ${status.trackingNumber}`}>
      <header className="shipment-timeline__header">
        <h2>{status.trackingNumber}</h2>
        <span className={`status-badge status-badge--${status.currentStatus.toLowerCase()}`}>
          {STATUS_LABELS[status.currentStatus]}
        </span>
      </header>

      <ol className="shipment-timeline__events">
        {sortedEvents.map((event) => (
          <li
            key={event.eventId}
            className={event.applied ? 'shipment-event' : 'shipment-event shipment-event--unapplied'}
          >
            <div className="shipment-event__type">{STATUS_LABELS[event.eventType]}</div>
            <time dateTime={event.occurredAt}>{new Date(event.occurredAt).toLocaleString()}</time>
            {event.description && <p className="shipment-event__description">{event.description}</p>}
            {!event.applied && (
              <p className="shipment-event__note">
                Recorded out of order — did not change the shipment&apos;s status.
              </p>
            )}
          </li>
        ))}
      </ol>
    </section>
  );
}
