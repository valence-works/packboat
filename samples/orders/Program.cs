using Npgsql;
using RabbitMQ.Client;
using StackExchange.Redis;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;
string Required(string key) => config[key] ?? throw new InvalidOperationException($"Missing {key}.");
var broker = new ConnectionFactory
{
    HostName = Required("Broker:Host"), Port = int.Parse(Required("Broker:Port")),
    UserName = "application", Password = Required("Broker:Password"), AutomaticRecoveryEnabled = true
};
var redisOptions = new ConfigurationOptions
{
    EndPoints = { { Required("Cache:Host"), int.Parse(Required("Cache:Port")) } },
    Password = Required("Cache:Password"), AbortOnConnectFail = false, ConnectTimeout = 3000
};
const string queue = "orders.placed.v1";
using var redis = await ConnectionMultiplexer.ConnectAsync(redisOptions);
var cache = redis.GetDatabase();
var worker = config["ORDERS_ROLE"] == "worker";
var app = builder.Build();
var stop = app.Lifetime.ApplicationStopping;
await using var rabbit = await Connect();
async Task<IConnection> Connect()
{
    for (var attempt = 0; ; attempt++)
    {
        try { return await broker.CreateConnectionAsync(stop); }
        catch (RabbitMQ.Client.Exceptions.BrokerUnreachableException) when (attempt < 45)
        { await Task.Delay(1500, stop); }
    }
}

await using var channel = await rabbit.CreateChannelAsync(new CreateChannelOptions(!worker, !worker));
await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false);
if (worker)
{
    // One consumer, idempotent writes and explicit acknowledgement after the cache update.
    await app.StartAsync();
    try
    {
        while (!stop.IsCancellationRequested)
        {
            var delivery = await channel.BasicGetAsync(queue, autoAck: false, stop);
            if (delivery is null) { await Task.Delay(300, stop); continue; }
            var order = JsonSerializer.Deserialize<Order>(delivery.Body.Span)!;
            await cache.StringSetAsync("order:" + order.Id, order.Item, TimeSpan.FromMinutes(30));
            await channel.BasicAckAsync(delivery.DeliveryTag, false, stop);
            app.Logger.LogInformation("Processed order {Id}", order.Id);
        }
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    return;
}

await using var db = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
{
    Host = Required("PG_HOST"), Database = Required("PG_DATABASE"),
    Username = Required("PG_USER"), Password = Required("PG_PASSWORD")
}.ConnectionString);
await using (var init = db.CreateCommand("""
    CREATE TABLE IF NOT EXISTS orders (id uuid PRIMARY KEY, item text NOT NULL, created timestamptz NOT NULL DEFAULT now())
    """))
    await init.ExecuteNonQueryAsync();

app.MapGet("/", () => Results.File(Path.Combine(app.Environment.ContentRootPath, "wwwroot/index.html"), "text/html"));
app.MapGet("/ready", async () =>
{
    await using var check = db.CreateCommand("SELECT 1");
    return rabbit.IsOpen && channel.IsOpen && redis.IsConnected && (int?)await check.ExecuteScalarAsync() == 1
        ? Results.Ok() : Results.StatusCode(503);
});
app.MapGet("/orders", async () =>
{
    await using var list = db.CreateCommand("SELECT id, item FROM orders ORDER BY created DESC LIMIT 25");
    await using var rows = await list.ExecuteReaderAsync();
    var orders = new List<Order>();
    while (await rows.ReadAsync()) orders.Add(new(rows.GetGuid(0), rows.GetString(1)));
    return orders;
});
app.MapGet("/orders/{id:guid}", async (Guid id) =>
{
    var value = await cache.StringGetAsync("order:" + id);
    if (value.HasValue) return Results.Ok(new { id, item = value.ToString(), source = "Redis" });
    await using var read = db.CreateCommand("SELECT item FROM orders WHERE id=$1");
    read.Parameters.AddWithValue(id);
    return await read.ExecuteScalarAsync() is string item ? Results.Ok(new { id, item, source = "PostgreSQL" }) : Results.NotFound();
});
app.MapPost("/orders", async (NewOrder input) =>
{
    if (input.Item?.Trim() is not { Length: > 0 and <= 100 } item) return Results.BadRequest();
    var order = new Order(Guid.NewGuid(), item);
    await using var write = db.CreateCommand("INSERT INTO orders (id,item) VALUES ($1,$2)");
    write.Parameters.AddWithValue(order.Id);
    write.Parameters.AddWithValue(item);
    await write.ExecuteNonQueryAsync();
    // A separate publishing channel per request avoids concurrent use of the setup channel.
    try
    {
        await using var publisher = await rabbit.CreateChannelAsync(new CreateChannelOptions(true, true));
        await publisher.BasicPublishAsync("", queue, true, new BasicProperties { Persistent = true }, JsonSerializer.SerializeToUtf8Bytes(order));
        return Results.Created("/orders/" + order.Id, order);
    }
    catch (Exception)
    {
        return Results.Json(new { order.Id, error = "Order saved. Broker confirmation unavailable." }, statusCode:503);
    }
});
await app.RunAsync();

record Order(Guid Id, string Item);
record NewOrder(string? Item);
