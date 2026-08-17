# Shipment Tracking API

Track a parcel. Carriers report a scan each time it moves — picked up, in transit, out for
delivery, delivered — and customers look up where it is.

.NET 10 minimal API, SQL Server, Redis, RabbitMQ and a React front end, all running from
one `docker compose up`.

![The tracking UI showing a delivered shipment whose out-of-order scan is kept in the
history but marked as not having changed the status](docs/screenshot.png)

**Contents** — [Why this isn't CRUD](#why-this-isnt-crud) ·
[Quick start](#quick-start) · [How it works](#how-it-works) · [API](#api) ·
[Development](#development) · [Known trade-offs](#known-trade-offs)

## Why this isn't CRUD

The scans come from carrier systems you don't control, over networks that drop things. Two
consequences drive the whole design:

**The same scan arrives more than once.** A depot system times out waiting for a response
and resends. Treat that as a new event and the parcel's history fills with phantom
duplicates.

**Scans arrive out of order.** A slow depot reports "out for delivery" *after* a faster one
already reported "delivered". Apply events blindly in arrival order and a delivered parcel
appears to travel backwards.

Handling both correctly — and telling other systems about it without losing messages — is
what this project is.

## Quick start

Requires Docker Desktop.

```bash
docker compose up --build
```

| What | Where |
|---|---|
| Web UI | http://localhost:3000 |
| Swagger | http://localhost:8080/swagger |
| API | http://localhost:8080 |
| RabbitMQ management | http://localhost:15672 (guest/guest) |

### See it work

With the stack up, this walks through every behaviour above and prints what each step
proves — a normal scan sequence, the same event id sent three times, a late out-of-order
scan, and an exception overriding a delivered parcel:

```bash
./scripts/demo.sh
```

Needs `curl` and `jq`.

## How it works

```mermaid
flowchart LR
    Browser[Browser] --> Nginx[nginx :3000]
    Nginx --> Web[React app]
    Web -- REST --> Api[.NET minimal API :8080]
    Api -- read --> Redis[(Redis cache)]
    Api == "event + outbox row,<br/>one transaction" ==> SqlServer[(SQL Server)]
    Relay[Outbox relay] -- poll --> SqlServer
    Relay -- publish --> Exchange{{shipment.events exchange}}
    Exchange --> Queue[[status-projection queue]]
    Queue --> Consumer[Background consumer]
    Queue -. nack, no requeue .-> DLQ[[dead-letter queue]]
```

The thick edge is the one that matters: the request path only ever writes to the database.
It never publishes. That is what removes the dual-write problem described below.

| Piece | Role |
|---|---|
| **API** | .NET 10 minimal API. Every write goes through [`ShipmentService`](src/ShipmentTracking.Api/Services/ShipmentService.cs), which owns the rules below. |
| **SQL Server** | System of record, via EF Core. The caller-supplied `ShipmentEvent.Id` doubles as the idempotency key. |
| **Redis** | Caches status reads. Writes invalidate the entry rather than updating it in place. |
| **RabbitMQ** | [`OutboxRelay`](src/ShipmentTracking.Api/Messaging/OutboxRelay.cs) publishes; [`ShipmentEventConsumer`](src/ShipmentTracking.Api/Messaging/ShipmentEventConsumer.cs) stands in for a downstream system reacting to events. |
| **Web** | React 19 + TypeScript, built to static assets and served by nginx. |

### The two rules

Every incoming scan is checked in this order:

1. **Seen this `eventId` before?** Then it's a duplicate — return the original outcome and
   change nothing.
2. **Is it an exception?** Then it becomes the current status, wherever the parcel had got
   to. An exception is a real-world problem, not a stage in the journey.
3. **Does it out-rank the furthest stage reached?** If yes, the status moves forward. If
   no, the event is *still stored* — it belongs in the history — but the status stays put.

Two details worth knowing:

- **Status decisions use rank, not timestamps.** Depot clocks aren't synchronised, so
  trusting them to order transitions means trusting someone else's clock. Timestamps only
  order the history for display, where being slightly off is harmless.
- **The furthest stage reached is tracked separately from the current status.** After an
  exception overwrites the status, the system still remembers the parcel had reached
  "delivered" — otherwise a later stray "in transit" would wrongly apply.

### Transactional outbox

The obvious way to publish is to commit the event, then publish to the broker. That's a
dual write across two systems with no shared transaction: crash in between and the event
exists but nothing downstream ever hears about it. Publishing first is worse — the message
goes out for a write that may then fail.

So the request path never talks to RabbitMQ. It writes the event *and* the message to an
`OutboxMessages` table in the same `SaveChanges`, so they commit or fail together. The
relay polls for undispatched rows, publishes them, and stamps `DispatchedAt`. A crash
anywhere leaves rows pending for the next pass.

**Buys:** no committed event can be silently lost.
**Costs:** delivery becomes at-least-once — see [Known trade-offs](#known-trade-offs).

## API

### Swagger

Interactive docs, and the fastest way to try the endpoints without writing curl:

| Running via | Swagger |
|---|---|
| `docker compose up` | http://localhost:8080/swagger |
| Locally, `http` launch profile | http://localhost:5292/swagger |

The document is generated from the endpoints by `Microsoft.AspNetCore.OpenApi` and served
at `/openapi/v1.json`; Swashbuckle is present only to render it, so generation isn't done
twice by two libraries. Being generated rather than hand-written, it can't drift from the
code — response codes come from the `Results<...>` unions the handlers already return, and
`eventType` is documented as its names because that's genuinely how it serialises.

It's served in every environment, not just Development: `docker compose` runs Production,
so the usual `IsDevelopment()` guard would hide the docs in the one setup this repo ships.
There's no auth and nothing private behind it; an API with either would gate this the same
way it gates its endpoints.

### Endpoints

**`POST /api/shipments/events`** — record a scan.

```json
{
  "eventId": "5f2c9b1a-3e3a-4b7a-9c8e-1a2b3c4d5e6f",
  "trackingNumber": "TRK-1001",
  "eventType": "Picked",
  "occurredAt": "2026-08-16T09:00:00Z",
  "description": null
}
```

Resending the same `eventId` returns `"duplicate": true` and applies nothing.

**`GET /api/shipments/{trackingNumber}`** — current status plus the full history,
including events stored without moving the status (`"applied": false`).

## Development

```bash
dotnet build
dotnet test

cd web && npm install && npm run lint && npm test && npm run build
```

### Running the API outside Docker

The backing services still have to come from somewhere, so start those and leave the API
container out:

```bash
docker compose up -d sqlserver redis rabbitmq
dotnet run --project src/ShipmentTracking.Api --launch-profile http
```

The launch profile sets `ASPNETCORE_ENVIRONMENT=Development`, and that's the part that
matters — it selects `appsettings.Development.json` and its `localhost` connection
strings. Without it the app reads `appsettings.json`, aims at the compose service names
(`sqlserver`, `redis`, `rabbitmq`), and fails on startup with "No such host is known",
because those hostnames only resolve inside the compose network.

Check the `Now listening on:` line. If it says port 5000 rather than 5292 the profile
wasn't applied — an IDE that had the project open before the profile existed keeps using
its own defaults until the solution is reloaded. Swagger still works, just on that port.

> **Don't run the API locally and in compose at the same time.** Both would run an outbox
> relay against the same database and publish every message twice.

## Known trade-offs

Deliberate limitations, written down because the point of this project is to make the
trade-off visible rather than pretend it isn't there.

### Messaging

- **Delivery is at-least-once, not exactly-once.** The dual-write problem is solved, but a
  crash between a successful publish and the `SaveChanges` marking the row dispatched will
  republish that message. Every message carries the event id as its `MessageId` so a
  consumer can deduplicate. Exactly-once across a broker and a database isn't achievable
  without distributed transactions, so the design chooses duplicates over loss: a repeated
  scan is harmless, a dropped one is invisible.
- **The relay polls rather than being notified.** Up to two seconds of latency before a
  message is published, and the query runs even when the outbox is empty. Fine at this
  volume; a busier system would have the write path signal the relay directly.
- **Only one relay may run at a time.** It claims nothing when it reads a batch — no
  `UPDLOCK`/`READPAST`, no owner column — so two instances against one database both pick
  up the same rows and publish twice. Survivable rather than correct, since delivery is
  already at-least-once, but it means the API can't simply scale to two replicas. The fix
  is to claim rows on read, or run the relay as its own single-instance process.
- **Dispatched rows are never cleaned up.** They stay as evidence of what was sent, so the
  table grows without bound. A real deployment needs a retention job; the filtered index at
  least keeps the relay's query off them.
- **The consumer dead-letters on first failure, with no retry.** Any exception nacks
  without requeue, so a transient blip goes straight to the DLQ. Deliberate — it keeps the
  failure path obvious — but the first thing to change if this handled anything real.
- **A channel per publish.** `IChannel` isn't safe for concurrent use, and a channel pool
  wasn't worth the complexity at this traffic level.

### Caching

- **Consistency relies on invalidate-on-write, not a hard guarantee.** A read that starts
  just before a write can repopulate the cache with the pre-write value *after* the
  invalidation fires, leaving a stale entry until the 5-minute TTL expires. Closing it
  properly needs versioned keys or a read-through lock; the TTL bounds the damage instead.
- **The cache fails open.** A Redis outage costs latency, not availability — reads fall
  through to SQL Server. The cost is that a failed *invalidation* is only logged, which is
  the same staleness window as above.

### Data and deployment

- **New-shipment creation retries on a race rather than locking.** Two concurrent events
  for a brand-new tracking number can both try to insert the row; the unique index makes
  the loser fail, and it re-reads the winner's row instead of taking a distributed lock.
- **Migrations run at API startup.** Convenient for `docker compose up`, and *not* a data
  race — EF Core takes an exclusive `sp_getapplock` on `__EFMigrationsLock`, so replicas
  serialise. The real costs are that the app's own credentials need DDL rights at runtime,
  and a bad migration becomes a crash loop instead of a failed deploy step.

### Testing

- **The concurrent-duplicate path has no automated test.** The unit tests use EF's
  in-memory provider, which signals a duplicate key with `ArgumentException` from a
  `Dictionary`, whereas SQL Server raises error 2627 inside a `DbUpdateException` — the
  thing the service actually catches. The test is written and skipped rather than passing
  against behaviour the real database doesn't have.
