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
if (args is ["--create-key", var organization])
{
    // The command for this is for a Packboat with one organization.
    await using var host = builder.Build();
    await using var scope = host.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
    var id = Guid.NewGuid();
    var (secret, hash) = KeySecret.Create(id);
    db.ApiKeys.Add(new()
    {
        Id = id, OrganizationId = Guid.Parse(organization), Name = "pipeline", SecretHash = hash, CreatedBy = "the test", CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddDays(1),
        Permissions = [Permission.ProjectsRead, Permission.ImagesBuild, Permission.ImagesPublish, Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.ApplicationsDeploy]
    });
    await db.SaveChangesAsync();
    Console.WriteLine(secret);
    return;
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
