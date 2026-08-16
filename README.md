# Shipment Tracking API

A parcel tracking service built to demonstrate three things that matter more in production
than another CRUD endpoint: **idempotent writes**, **out-of-order event handling**, and
**reliable async messaging with dead-lettering**.

Carriers report shipment scans (picked up, in transit, out for delivery, delivered,
exception) as discrete events. Two things make this harder than "insert a row":

- **The same scan can be reported more than once.** A retried request must not create a
  duplicate event or double-apply a status change.
- **Scans can arrive out of order.** A message can be delayed by a slow depot system and
  show up after a later event already moved the shipment further along. It has to be
  stored for the history, but it must not move the shipment's status backwards.

## Architecture

```mermaid
flowchart LR
    Browser[Browser] --> Nginx[nginx :3000]
    Nginx --> Web[React app]
    Web -- REST --> Api[.NET minimal API :8080]
    Api --> SqlServer[(SQL Server)]
    Api --> Redis[(Redis cache)]
    Api -- publish --> Exchange{{shipment.events exchange}}
    Exchange --> Queue[[status-projection queue]]
    Queue --> Consumer[Background consumer]
    Queue -. nack, no requeue .-> DLQ[[dead-letter queue]]
```

- **API** — .NET 10 minimal API. Every write goes through
  [`ShipmentService`](src/ShipmentTracking.Api/Services/ShipmentService.cs), which owns the
  idempotency and out-of-order rules.
- **SQL Server / EF Core** — system of record. `ShipmentEvent.Id` is the event's own id,
  supplied by the caller, and doubles as the idempotency key.
- **Redis** — caches `GET /api/shipments/{trackingNumber}` responses. Writes invalidate the
  cache entry rather than trying to keep a cached projection in sync.
- **RabbitMQ** — the API publishes a message after each committed event.
  [`ShipmentEventConsumer`](src/ShipmentTracking.Api/Messaging/ShipmentEventConsumer.cs)
  represents a downstream system reacting to it (e.g. a notification service). Failed
  messages are nacked without requeue, which routes them to a dead-letter queue instead of
  retrying forever or silently dropping them.
- **Web** — React 19 + TypeScript, built as static assets and served by nginx.

## Running it

Requires Docker Desktop.

```bash
docker compose up --build
```

- API: http://localhost:8080
- Web UI: http://localhost:3000
- RabbitMQ management UI: http://localhost:15672 (guest/guest)

## See it work

With the stack running, this walks through all four behaviours and prints what each step
is demonstrating:

```bash
./scripts/demo.sh
```

It covers a normal scan sequence, the same event id sent three times (only one event is
stored), a late-arriving out-of-order scan (kept in the history, but the status doesn't
move backwards), and an exception overriding a delivered shipment. Needs `curl` and `jq`.

## API

**`POST /api/shipments/events`**

```json
{
  "eventId": "5f2c9b1a-3e3a-4b7a-9c8e-1a2b3c4d5e6f",
  "trackingNumber": "TRK-1001",
  "eventType": "Picked",
  "occurredAt": "2026-08-16T09:00:00Z",
  "description": null
}
```

Resending the same `eventId` returns `"duplicate": true` instead of applying the event
again.

**`GET /api/shipments/{trackingNumber}`** — current status plus the full event history,
including events that were stored but didn't move the status (`"applied": false`).

## Development

```bash
dotnet build
dotnet test

cd web
npm install
npm run lint
npm test
npm run build
```

## Known trade-offs

Deliberate limitations, kept because the point of this project is to make the trade-off
visible rather than to pretend it doesn't exist.

- **Dual-write between the database and RabbitMQ.** The event is committed to SQL Server,
  then published. A crash between the two leaves the event stored but never published — the
  downstream consumer never hears about it. The alternative (publish first) can lose the
  message entirely if the later database write fails, which is worse. A transactional
  outbox (write to an outbox table in the same transaction, relay it separately) removes
  this gap; it isn't implemented here.
- **Cache consistency relies on invalidate-on-write, not a hard guarantee.** A write
  invalidates the Redis entry rather than updating it in place, so a read immediately after
  a write always re-fetches from SQL Server. The 5-minute TTL is a backstop for a missed
  invalidation, not the primary consistency mechanism.
- **New-shipment creation is retried once on a race, not locked.** Two concurrent events for
  a brand-new tracking number can both try to insert the `Shipment` row; the unique index on
  `TrackingNumber` makes the loser's insert fail, and it re-reads the winner's row instead of
  using a distributed lock. Fine for this traffic pattern; would need revisiting under much
  higher concurrent-new-shipment volume.
- **A channel per RabbitMQ publish.** `IChannel` isn't safe for concurrent use across
  requests, and a channel pool wasn't worth the complexity at this traffic level. Simple and
  correct beats fast here.
