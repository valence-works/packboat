using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;

namespace Packboat.Tests.Hosting;

public sealed class CloudOperationServiceTests : IAsyncLifetime
{
    private readonly string file = Path.Combine(Path.GetTempPath(), $"packboat-{Guid.NewGuid():N}.db");
    private readonly Guid organization = Guid.NewGuid(), connection = Guid.NewGuid(), environment = Guid.NewGuid();
    private readonly UnreliableDatabase database = new();
    private readonly Provider provider = new();
    private ServiceProvider services = null!;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_live_version_is_not_recorded_as_failed_when_the_database_is_away()
    {
        database.Fails = true;
        var id = await QueueAsync();
        using var worker = new CloudOperationService(services.GetRequiredService<IServiceScopeFactory>(), [provider], Connections,
            new HostingEnvironment { EnvironmentName = Environments.Production }, NullLogger<CloudOperationService>.Instance);
        await worker.StartAsync(Stop);
        await UntilAsync(() => Task.FromResult(database.Failures == 1));
        var row = await ReadAsync(id);
        Assert.Equal((CloudOperationStatus.DeployQueued, null), (row.Status, row.Error));

        // The claim ends by itself after two minutes.
        await WithAsync(db => db.CloudOperations.Where(row => row.Id == id).ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseUntilUtc, DateTime.UtcNow.AddMinutes(-1)), Stop));
        await UntilAsync(async () => (await ReadAsync(id)).Status == CloudOperationStatus.Succeeded);
        await worker.StopAsync(Stop);
        Assert.Equal(2, provider.Runs);
    }

    private CloudConnections Connections => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        [$"Cloud:Connections:{connection}:OrganizationId"] = organization.ToString(), [$"Cloud:Connections:{connection}:Name"] = "Azure",
        [$"Cloud:Connections:{connection}:Provider"] = "azure"
    }).Build(), [new Definition()]);

    private async Task<Guid> QueueAsync()
    {
        var hash = Connections.Find(organization, connection)!.ScopeHash;
        CloudOperation Row(CloudOperationKind kind, CloudOperationStatus status, string target, object input) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = organization, ConnectionId = connection, ScopeHash = hash, Kind = kind, Status = status,
            Target = target, Input = PortalJson.Encode(input), Actor = "owner", RequestedUtc = DateTime.UtcNow
        };
        var place = Row(CloudOperationKind.Environment, CloudOperationStatus.Succeeded, $"{organization:N}/{AzureEnvironment.TargetId(environment)}", new EnvironmentProvisionInput("Staging", environment));
        place.Result = PortalJson.Encode(new AzureEnvironment("/environments/staging", "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid()));
        var definition = Guid.NewGuid();
        var rollout = Row(CloudOperationKind.Application, CloudOperationStatus.DeployQueued, AzureApplication.Target(organization, environment, definition),
            new AzureApplicationInput(definition, environment, "Orders", AzureApplicationAction.Deploy, new(Guid.NewGuid(), new(definition, 1), "Orders", null, []), null));
        rollout.ActiveTarget = rollout.Target;
        await WithAsync(async db =>
        {
            db.Organizations.Add(new Organization { Id = organization, Name = "Fixture", Slug = "fixture" });
            db.CloudOperations.AddRange(place, rollout);
            return await db.SaveChangesAsync(Stop);
        });
        return rollout.Id;
    }

    private Task<CloudOperation> ReadAsync(Guid id) => WithAsync(db => db.CloudOperations.AsNoTracking().SingleAsync(row => row.Id == id, Stop));

    private async Task<T> WithAsync<T>(Func<PortalDb, Task<T>> action)
    {
        await using var scope = services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<PortalDb>());
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await done()) await Task.Delay(50, limit.Token);
    }

    public async ValueTask InitializeAsync()
    {
        services = new ServiceCollection().AddDbContext<SqlitePortalDb>(options => options.UseSqlite($"Data Source={file}").AddInterceptors(database))
            .AddScoped<PortalDb>(provider => provider.GetRequiredService<SqlitePortalDb>()).BuildServiceProvider();
        await WithAsync(db => db.Database.EnsureCreatedAsync(Stop));
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(file);
    }

    /// <summary>Refuses to record one success.</summary>
    private sealed class UnreliableDatabase : SaveChangesInterceptor
    {
        public bool Fails { get; set; }
        public int Failures { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Fails || !eventData.Context!.ChangeTracker.Entries<CloudOperation>().Any(row => row.State == EntityState.Modified)) return new(result);
            Fails = false;
            Failures++;
            throw new TimeoutException();
        }
    }

    private sealed class Definition : CloudConnectionDefinition
    {
        public override string Provider => "azure";
        public override CloudScope? ReadScope(IConfigurationSection settings) => new AzureCloudScope(Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    }

    private sealed class Provider : ICloudProvider
    {
        public int Runs { get; private set; }
        public string Name => "azure";

        public Task<AzureApplicationProgress> RollOutAsync(CloudConnection connection, AzureEnvironment environment, AzureApplicationInput input,
            Func<AzureApplicationProgress, Task> report, CancellationToken ct)
        {
            Runs++;
            return Task.FromResult(new AzureApplicationProgress([]));
        }

        public Task<(string Plan, CloudPreview Summary)> PreviewRegistryAsync(CloudConnection connection, RegistryProvisionInput input, CancellationToken ct) => throw new NotSupportedException();
        public Task<RegistryProvisionResult> ProvisionRegistryAsync(CloudConnection connection, RegistryProvisionInput input, Guid operation, string plan, CancellationToken ct) => throw new NotSupportedException();
        public Task<(string Plan, CloudPreview Summary)> PreviewEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct) => throw new NotSupportedException();
        public Task<AzureEnvironment> ProvisionEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, Guid operation, string plan, CancellationToken ct) => throw new NotSupportedException();
        public Task<DeploymentResult> DeployAsync(CloudConnection connection, DeploymentInput input, Guid operation, CancellationToken ct) => throw new NotSupportedException();
    }
}
