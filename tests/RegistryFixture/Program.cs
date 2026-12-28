using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;

if (args is ["--verify-system-upgrade"])
{
    await ConnectedSystemUpgrade.RunAsync();
    return;
}

if (Environment.GetEnvironmentVariable("Fixture__Host") == "Portal")
{
    await HostedPortal.RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Portal") ?? throw new InvalidOperationException("Set the fixture database.");
switch (builder.Configuration["Portal:Database"])
{
    case "Sqlite":
        builder.Services.AddDbContext<PortalDb, SqlitePortalDb>(options => options.UseSqlite(connection));
        break;
    case "SqlServer":
        builder.Services.AddDbContext<PortalDb, SqlServerPortalDb>(options => options.UseSqlServer(connection));
        break;
    default:
        throw new InvalidOperationException("Use a supported fixture database.");
}
builder.Services.AddSingleton<CloudConnectionDefinition, AzureCloudConnectionDefinition>();
builder.Services.AddSingleton<CloudConnections>();
builder.Services.AddSingleton<WorkspaceCredentials>();
builder.Services.AddSingleton<AzureCloudAuthentication>();
builder.Services.AddHttpClient<ContainerRegistryReleases>();
builder.Services.AddHttpClient<FixtureHostedTarget>();
builder.Services.AddSingleton<IHostedBerthObserver>(services => services.GetRequiredService<FixtureHostedTarget>());
builder.Services.AddSingleton<ICloudProvider, FixtureRegistryProvider>();
builder.Services.AddHostedService<CloudOperationService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new HealthPace(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)));
builder.Services.AddHostedService<ApplicationHealthService>();
builder.Services.AddHostedService<ApplicationMailService>();
var app = builder.Build();
app.MapGet("/health", (PortalDb db, CancellationToken ct) => db.Database.CanConnectAsync(ct));
await app.RunAsync();
