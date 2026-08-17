using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using ShipmentTracking.Api.Caching;
using ShipmentTracking.Api.Data;
using ShipmentTracking.Api.Endpoints;
using ShipmentTracking.Api.Messaging;
using ShipmentTracking.Api.Services;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

// Enums cross the wire as their names ("Delivered"), not their ordinals. Without this
// the API silently rejects the documented request shape with an empty 400, and every
// response hands the front end a number its status labels can't look up. Names also
// mean reordering the enum can't change what an existing payload means.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info = new()
        {
            Title = "Shipment Tracking API",
            Version = "v1",
            Description =
                "Records carrier scan events and exposes the resulting status. Scans are "
                + "idempotent on eventId, and an event that arrives out of order is kept in "
                + "the history without moving the status backwards.",
        };
        return Task.CompletedTask;
    });
});

builder.Services.AddDbContext<ShipmentDbContext>(options =>
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("ShipmentDb"),
        // A dropped connection or a database still coming up shouldn't surface as a 500.
        // This matters more than it looks: the outbox relay queries every couple of
        // seconds for the life of the process, and managed databases fail over as routine
        // maintenance, so "transient" here means "will happen", not "might".
        //
        // Safe to switch on only because nothing in this codebase opens an explicit
        // transaction — EF retries a whole operation, so a BeginTransaction block would
        // need wrapping in an execution strategy to avoid replaying half a unit of work.
        sql => sql.EnableRetryOnFailure(
            maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(10),
            errorNumbersToAdd: null)));

builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
{
    var options = ConfigurationOptions.Parse(
        builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("Missing ConnectionStrings:Redis."));

    // Without this, Connect() throws when Redis is unreachable and the cache class
    // can never even be constructed — so the fail-open handling inside it would never
    // get a chance to run. Instead, hand back a multiplexer that reconnects in the
    // background while reads fall through to the database.
    options.AbortOnConnectFail = false;

    return ConnectionMultiplexer.Connect(options);
});

builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<IConnection>(sp =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RabbitMqOptions>>().Value;
    var factory = new ConnectionFactory
    {
        HostName = options.HostName,
        Port = options.Port,
        UserName = options.UserName,
        Password = options.Password,
    };

    // The DI container needs this factory synchronously; RabbitMQ.Client's connection
    // API is async-only in v7. Blocking once at startup is the standard workaround and
    // is confined to this one registration.
    return factory.CreateConnectionAsync().GetAwaiter().GetResult();
});

builder.Services.AddHostedService<RabbitMqTopology>();
builder.Services.AddHostedService<ShipmentEventConsumer>();
builder.Services.AddHostedService<OutboxRelay>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IShipmentStatusCache, RedisShipmentStatusCache>();

// Singleton because the outbox relay is a hosted service and can't depend on a scoped
// registration. Safe here: every dependency it holds is itself a singleton, and it
// opens a fresh channel per publish rather than keeping mutable state.
builder.Services.AddSingleton<IShipmentEventPublisher, RabbitMqShipmentEventPublisher>();
builder.Services.AddScoped<IShipmentService, ShipmentService>();

builder.Services.AddCors(options =>
{
    options.AddPolicy("WebFrontend", policy =>
    {
        var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
        policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod();
    });
});

var app = builder.Build();

app.UseCors("WebFrontend");

// Served in every environment on purpose. `docker compose up` runs Production, so
// gating this on IsDevelopment() would hide the API docs in the one setup anyone
// cloning this repo actually runs. There is no auth and no private data to leak; a
// service with either would gate this behind the same policy as the endpoints.
app.MapOpenApi();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/openapi/v1.json", "Shipment Tracking API v1");
    options.RoutePrefix = "swagger";
    options.DocumentTitle = "Shipment Tracking API";
});

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }))
    .WithSummary("Liveness probe")
    .WithDescription("Returns 200 while the process is serving. Does not check SQL Server, Redis or RabbitMQ.")
    .WithTags("Diagnostics");
app.MapShipmentEndpoints();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
    await db.Database.MigrateAsync();
}

app.Run();
