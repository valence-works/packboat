using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;

namespace Packboat.Tests.Support;

/// <summary>A database with one organization, one cloud connection and one finished environment in Azure.</summary>
internal sealed class CloudWorkspace : IAsyncDisposable
{
    private readonly string file = Path.Combine(Path.GetTempPath(), $"packboat-{Guid.NewGuid():N}.db");
    private readonly Guid connection = Guid.NewGuid();
    private readonly ServiceProvider services;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public Guid Organization { get; } = Guid.NewGuid();
    public Guid Environment { get; } = Guid.NewGuid();
    public IServiceScopeFactory Scopes => services.GetRequiredService<IServiceScopeFactory>();
    public CloudConnections Connections => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        [$"Cloud:Connections:{connection}:OrganizationId"] = Organization.ToString(), [$"Cloud:Connections:{connection}:Name"] = "Azure",
        [$"Cloud:Connections:{connection}:Provider"] = "azure"
    }).Build(), [new Definition()], new(new ConfigurationBuilder().Build()));

    private CloudWorkspace(IInterceptor[] interceptors) =>
        services = new ServiceCollection().AddDbContext<SqlitePortalDb>(options => options.UseSqlite($"Data Source={file}").AddInterceptors(interceptors))
            .AddScoped<PortalDb>(provider => provider.GetRequiredService<SqlitePortalDb>()).BuildServiceProvider();

    public static async Task<CloudWorkspace> CreateAsync(params IInterceptor[] interceptors)
    {
        var workspace = new CloudWorkspace(interceptors);
        await workspace.WithAsync(async db =>
        {
            await db.Database.EnsureCreatedAsync(Stop);
            db.Organizations.Add(new Organization { Id = workspace.Organization, Name = "Fixture", Slug = "fixture" });
            return await db.SaveChangesAsync(Stop);
        });
        await workspace.AddEnvironmentAsync("calm-sea.example", Clock.Start.UtcDateTime);
        return workspace;
    }

    /// <summary>The same environment again, for example after it got a database.</summary>
    public Task AddEnvironmentAsync(string domain, DateTime requested)
    {
        var place = Operation(CloudOperationKind.Environment, CloudOperationStatus.Succeeded, $"{Organization:N}/{AzureEnvironment.TargetId(Environment)}",
            new EnvironmentProvisionInput("Staging", Environment), requested);
        place.Result = PortalJson.Encode(new AzureEnvironment("/environments/staging", domain, "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid()));
        return SaveAsync(place);
    }

    /// <summary>An operation on an application in this environment.</summary>
    public CloudOperation Rollout(CloudOperationStatus status, AzureApplicationInput input, DateTime requested)
    {
        var row = Operation(CloudOperationKind.Application, status, AzureApplication.Target(Organization, Environment, input.DefinitionId), input, requested);
        if (status == CloudOperationStatus.DeployQueued) row.ActiveTarget = row.Target;
        else row.CompletedUtc = requested;
        return row;
    }

    private CloudOperation Operation(CloudOperationKind kind, CloudOperationStatus status, string target, object input, DateTime requested) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = Organization, ConnectionId = connection, ScopeHash = Connections.FromServer(Organization).Single().ScopeHash, Kind = kind, Status = status,
        Target = target, Input = PortalJson.Encode(input), Actor = "owner", RequestedUtc = requested
    };

    public Task SaveAsync(CloudOperation row) => WithAsync(db =>
    {
        db.Add(row);
        return db.SaveChangesAsync(Stop);
    });

    public async Task<T> WithAsync<T>(Func<PortalDb, Task<T>> action)
    {
        await using var scope = services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<PortalDb>());
    }

    public async ValueTask DisposeAsync()
    {
        await services.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(file);
    }

    private sealed class Definition : CloudConnectionDefinition
    {
        public override string Provider => "azure";
        public override CloudScope? ReadScope(IConfiguration settings) => new AzureCloudScope(Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    }
}

/// <summary>A cloud where a rollout ends at once and a check sees what the test says.</summary>
internal sealed class FakeCloudProvider : ICloudProvider
{
    public int Runs { get; private set; }
    public int Checks;
    /// <summary>The steps that a rollout reports before it ends.</summary>
    public Func<Func<AzureApplicationProgress, Task>, Task>? Reports { get; set; }
    public Func<AzureRelease, ServiceObservation[]>? Sees { get; set; }
    public Func<AzureRelease, CancellationToken, Task>? Waits { get; set; }
    public AzureEnvironment? Place { get; private set; }
    public string Name => "azure";

    public async Task<AzureApplicationProgress> RollOutAsync(CloudConnection connection, AzureEnvironment environment, AzureApplicationInput input,
        Func<AzureApplicationProgress, Task> report, RolloutOutput output, CancellationToken ct)
    {
        Runs++;
        if (Reports is { } reports) await reports(report);
        foreach (var (service, line) in Says) output.Add(service, line);
        if (Meanwhile is not null) await Meanwhile(output);
        return RollOutFails is { } reason ? throw new CloudOperationException(reason) : new([]);
    }

    /// <summary>What comes in while a rollout runs, and why that fails.</summary>
    public List<(string Service, OutputLine Line)> Says { get; } = [];
    public string? RollOutFails { get; set; }
    public Func<RolloutOutput, Task>? Meanwhile { get; set; }

    public async Task<ServiceObservation[]> ObserveAsync(CloudConnection connection, AzureEnvironment environment, AzureRelease release, CancellationToken ct)
    {
        Place = environment;
        var wait = Waits;
        Interlocked.Increment(ref Checks);
        if (wait is not null) await wait(release, ct);
        return Sees!(release);
    }

    /// <summary>The rules that this cloud has, and what stops a change.</summary>
    public Dictionary<string, MailRule> Mails { get; } = [];
    public Func<Task>? Mailing { get; set; }
    /// <summary>Whether the receiver of the e-mails entered the code.</summary>
    public bool? Confirmed { get; set; } = true;

    public async Task<bool?> MailAsync(CloudConnection connection, AzureEnvironment environment, Guid environmentId, string name, MailRule? rule, CancellationToken ct)
    {
        Runs++;
        if (Mailing is { } mailing) await mailing();
        if (rule is null) Mails.Remove(name);
        else Mails[name] = rule;
        return Confirmed;
    }

    /// <summary>The connections that created something, and why that fails.</summary>
    public List<CloudConnection> Creators { get; } = [];
    public string? Refuses { get; set; }

    public Task<(string Plan, CloudPreview Summary)> PreviewRegistryAsync(CloudConnection connection, RegistryProvisionInput input, CancellationToken ct) =>
        Task.FromResult(("plan", new CloudPreview(new Dictionary<string, int> { ["Create"] = 1 })));

    public Task<RegistryProvisionResult> ProvisionRegistryAsync(CloudConnection connection, RegistryProvisionInput input, Guid operation, string plan, CancellationToken ct) =>
        Task.FromResult(Create(connection, new RegistryProvisionResult(input.RegistryName + ".azurecr.io", "/registries/" + input.RegistryName)));

    public Task<(string Plan, CloudPreview Summary)> PreviewEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct) =>
        Task.FromResult(("plan", new CloudPreview(new Dictionary<string, int> { ["Create"] = 1 }, [new("Container Apps environment", "pb-" + input.Name)])));

    public Task<AzureEnvironment> ProvisionEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, Guid operation, string plan, CancellationToken ct) =>
        Task.FromResult(Create(connection, new AzureEnvironment("/environments/" + input.Name, "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid(), "files",
            input.Postgres ? new("databases.example", "/setup", Guid.NewGuid(), "setup") : null)));

    private T Create<T>(CloudConnection connection, T made)
    {
        if (Refuses is { } reason) throw new CloudOperationException(reason);
        Creators.Add(connection);
        return made;
    }

    public Task<DeploymentResult> DeployAsync(CloudConnection connection, DeploymentInput input, Guid operation, CancellationToken ct) => throw new NotSupportedException();
}
