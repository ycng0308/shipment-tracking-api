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

builder.Services.AddDbContext<ShipmentDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("ShipmentDb")));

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

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
app.MapShipmentEndpoints();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ShipmentDbContext>();
    await db.Database.MigrateAsync();
}

app.Run();
