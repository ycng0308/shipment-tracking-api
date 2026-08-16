using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using ShipmentTracking.Api.Caching;
using ShipmentTracking.Api.Data;
using ShipmentTracking.Api.Endpoints;
using ShipmentTracking.Api.Messaging;
using ShipmentTracking.Api.Services;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ShipmentDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("ShipmentDb")));

builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("Missing ConnectionStrings:Redis.")));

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

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IShipmentStatusCache, RedisShipmentStatusCache>();
builder.Services.AddScoped<IShipmentEventPublisher, RabbitMqShipmentEventPublisher>();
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

// Needed so the WebApplicationFactory used by integration tests can find this
// implicit Program class.
public partial class Program;
