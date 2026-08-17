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

![The tracking UI showing a delivered shipment whose out-of-order scan is kept in the
history but marked as not having changed the status](docs/screenshot.png)

## Architecture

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

The thick edge is the important one: the request path only ever writes to the database.
Nothing is published from it, which is what removes the dual-write problem.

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

### Transactional outbox

The obvious way to publish an event is to commit it to the database and then publish to
the broker. That is a dual write across two systems with no shared transaction: crash in
between and the event exists but nothing downstream ever hears about it. Publishing first
is worse — the message goes out for a database write that may then fail.

So the request path never talks to RabbitMQ at all. It writes the event *and* the message
to an `OutboxMessages` table in the same `SaveChanges`, so they commit or fail together.
[`OutboxRelay`](src/ShipmentTracking.Api/Messaging/OutboxRelay.cs) polls for undispatched
rows, publishes them, and stamps `DispatchedAt`. A crash anywhere just leaves rows pending
for the next pass.

What this buys: no committed event can be silently lost. What it costs: delivery becomes
at-least-once, because a crash between publishing and marking the row dispatched will
republish it. That trade is deliberate, and the reasoning is in "Known trade-offs" below.

## Running it

Requires Docker Desktop.

```bash
docker compose up --build
```

- API: http://localhost:8080
- **Swagger UI: http://localhost:8080/swagger** — try the endpoints without writing curl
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

### Swagger

Interactive docs are at **`/swagger`**, which is the quickest way to try the endpoints
without writing any curl:

| How the API is running | Swagger |
|---|---|
| `docker compose up` | http://localhost:8080/swagger |
| Locally, `http` launch profile | http://localhost:5292/swagger |

Swagger is served in every environment rather than only in Development. `docker compose`
runs Production, so the usual `IsDevelopment()` guard would hide the docs in the one setup
this repo actually ships. There is no auth and nothing private behind it; an API with
either would put this behind the same policy as the endpoints it documents.

The document itself is generated from the endpoints by `Microsoft.AspNetCore.OpenApi` and
served at [`/openapi/v1.json`](http://localhost:8080/openapi/v1.json); Swashbuckle is
present only to render it, so document generation isn't done twice by two libraries.

Because it is generated rather than written by hand, it can't drift from the code:

- Response codes come from the `Results<Ok<T>, BadRequest<string>>` unions the handlers
  already return, so the documented statuses cannot disagree with the real ones.
- `eventType` is documented as `Picked`/`InTransit`/… rather than as integers, because
  that is genuinely how the API serialises the enum.

### Endpoints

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

### Running the API outside Docker

The backing services still have to come from somewhere, so start them first and leave the
API container out:

```bash
docker compose up -d sqlserver redis rabbitmq
```

Then start the API on the `http` launch profile, which binds port 5292 and opens Swagger
for you:

```bash
dotnet run --project src/ShipmentTracking.Api --launch-profile http
```

The profile sets `ASPNETCORE_ENVIRONMENT=Development`, and that is the part that matters:
it selects `appsettings.Development.json` with its `localhost` connection strings. Without
it the app reads `appsettings.json`, aims at the compose service names (`sqlserver`,
`redis`, `rabbitmq`), and fails on startup with "No such host is known" — those hostnames
only resolve inside the compose network.

The console line to check is `Now listening on:`. If it reports port 5000 rather than
5292, the launch profile wasn't applied — an IDE that had the project open before the
profile existed will keep using its own defaults until the solution is reloaded. Swagger
still works, just at http://localhost:5000/swagger.

Don't run the API locally *and* in compose at the same time: both would run an outbox
relay against the same database and publish every message twice (see "Known trade-offs").

## Known trade-offs

Deliberate limitations, kept because the point of this project is to make the trade-off
visible rather than to pretend it doesn't exist.

- **Delivery is at-least-once, not exactly-once.** The dual-write problem is solved — see
  "Transactional outbox" above — but the remaining honest limit is that a crash between a
  successful publish and the `SaveChanges` marking the row dispatched republishes that
  message on the next pass. Every message carries the event id as its `MessageId` so a
  consumer can deduplicate; this repo's consumer logs rather than deduplicating, because
  it has no state to corrupt. Exactly-once across a broker and a database isn't achievable
  without distributed transactions, so the design chooses duplicates over loss: a repeated
  scan is harmless, a dropped one is invisible.
- **The relay polls rather than being notified.** A two-second poll adds up to two seconds
  of latency before a message is published, and the query runs even when the outbox is
  empty. Fine at this volume; a busier system would poll less naively or have the write
  path signal the relay directly.
- **Only one relay may run at a time.** The relay claims nothing when it reads a batch —
  no `UPDLOCK`/`READPAST`, no owner column — so two instances pointed at the same database
  will both pick up the same pending rows and publish them twice. That is survivable
  rather than correct, because delivery is at-least-once and every message carries the
  event id for deduplication, but it means the API cannot simply be scaled to two replicas
  as it stands. The fix is to claim rows on read, or to run the relay as its own
  single-instance process rather than inside the API. Worth knowing when running the API
  locally while the compose stack is also up — both relays see the same outbox.
- **Dispatched rows are never cleaned up.** They stay as evidence of what was sent, which
  means the table grows without bound. A real deployment needs a retention job; the
  filtered index at least keeps the relay's query off the dispatched rows.
- **Cache consistency relies on invalidate-on-write, not a hard guarantee.** A write
  invalidates the Redis entry rather than updating it in place, so a read immediately after
  a write normally re-fetches from SQL Server. The specific hole: a read that starts just
  before a write can repopulate the cache with the pre-write value *after* the invalidation
  has already fired, leaving a stale entry readable until the 5-minute TTL expires. Closing
  it properly needs versioned keys or a read-through lock; the TTL bounds the damage
  instead.
- **The cache fails open, so a Redis outage costs latency rather than availability.**
  Reads fall through to SQL Server and the connection is configured not to abort on
  connect failure. The cost is that a failed *invalidation* is only logged, which is the
  same staleness window as above.
- **New-shipment creation is retried once on a race, not locked.** Two concurrent events for
  a brand-new tracking number can both try to insert the `Shipment` row; the unique index on
  `TrackingNumber` makes the loser's insert fail, and it re-reads the winner's row instead of
  using a distributed lock. Fine for this traffic pattern; would need revisiting under much
  higher concurrent-new-shipment volume.
- **A channel per RabbitMQ publish.** `IChannel` isn't safe for concurrent use across
  requests, and a channel pool wasn't worth the complexity at this traffic level. Simple and
  correct beats fast here.
- **The consumer dead-letters on the first failure, with no retry.** Any exception nacks
  without requeue, so a transient downstream blip sends the message straight to the DLQ
  rather than being retried a few times first. Deliberate for now — it keeps the failure
  path obvious — but it's the first thing to change if this handled anything real.
- **Migrations run at API startup.** Convenient for `docker compose up`. This is *not* a
  data race — EF Core takes an exclusive `sp_getapplock` on `__EFMigrationsLock`, so
  replicas starting together serialise rather than collide (visible in the API logs). The
  real costs are that the application's own credentials need DDL rights at runtime, and a
  bad migration turns into a crash loop instead of a failed deploy step. A production
  setup runs migrations as a separate step before rolling the app.
- **The concurrent-duplicate path has no automated test.** The unit tests use EF's
  in-memory provider, which enforces a duplicate key by throwing `ArgumentException` from a
  `Dictionary`, whereas SQL Server raises error 2627 inside a `DbUpdateException` — the
  thing the service actually catches. The test is written and skipped rather than passing
  against behaviour the real database doesn't have.
