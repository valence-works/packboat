namespace Packboat.Client;

/// <summary>The places where applications run.</summary>
public sealed class EnvironmentCalls
{
    private readonly Connection connection;
    internal EnvironmentCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the environments.</summary>
    public Task<Result<DeploymentEnvironment[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<DeploymentEnvironment[]>("environments", ct);

    /// <summary>
    /// Creates an environment in Azure, and waits. With Approve it waits until the environment is ready, which takes about ten minutes. Without it, until the plan
    /// is ready for <see cref="InfrastructureCalls.ApproveAsync"/>. When the environment is already as you ask, nothing happens.
    /// </summary>
    /// <param name="environment">What to create.</param>
    /// <param name="ct">Stops waiting. The work goes on.</param>
    public Task<Result<InfrastructureChange>> CreateAsync(CreateEnvironment environment, CancellationToken ct = default) =>
        connection.SendAsync<InfrastructureChange>(HttpMethod.Post, "environments", environment, ct).Then(change => InfrastructureCalls.FollowAsync(connection, change, ct));
}

/// <summary>Registries, which hold images.</summary>
public sealed class RegistryCalls
{
    private readonly Connection connection;
    internal RegistryCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the registries.</summary>
    public Task<Result<Registry[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Registry[]>("registries", ct);

    /// <summary>Tries a registry that already exists and saves it. When Packboat already has it, it gets this username and password.</summary>
    public Task<Result<Registry>> SaveAsync(SaveRegistry registry, CancellationToken ct = default) => connection.SendAsync<Registry>(HttpMethod.Post, "registries", registry, ct);

    /// <summary>
    /// Creates a registry in Azure, and waits. With Approve it waits until the registry is ready. Without it, until the plan is ready for
    /// <see cref="InfrastructureCalls.ApproveAsync"/>. When the registry already exists, nothing happens.
    /// </summary>
    /// <param name="registry">What to create.</param>
    /// <param name="ct">Stops waiting. The work goes on.</param>
    public Task<Result<InfrastructureChange>> CreateInAzureAsync(CreateRegistry registry, CancellationToken ct = default) =>
        connection.SendAsync<InfrastructureChange>(HttpMethod.Post, "azure-registries", registry, ct).Then(change => InfrastructureCalls.FollowAsync(connection, change, ct));
}

/// <summary>NuGet feeds that projects get packages from.</summary>
public sealed class FeedCalls
{
    private readonly Connection connection;
    internal FeedCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the feeds.</summary>
    public Task<Result<Feed[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Feed[]>("feeds", ct);

    /// <summary>Tries a feed and saves it. When it already exists, it gets this username and password.</summary>
    public Task<Result<Feed>> SaveAsync(SaveFeed feed, CancellationToken ct = default) => connection.SendAsync<Feed>(HttpMethod.Post, "feeds", feed, ct);
}

/// <summary>Public images that projects can start from.</summary>
public sealed class BaseImageCalls
{
    private readonly Connection connection;
    internal BaseImageCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the images.</summary>
    public Task<Result<BaseImage[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<BaseImage[]>("base-images", ct);

    /// <summary>Adds an image to the list. When it is there already, nothing happens.</summary>
    public Task<Result<BaseImage>> SaveAsync(SaveBaseImage image, CancellationToken ct = default) => connection.SendAsync<BaseImage>(HttpMethod.Post, "base-images", image, ct);
}

/// <summary>What Packboat creates in Azure, from the plan to the end.</summary>
public sealed class InfrastructureCalls
{
    private readonly Connection connection;
    internal InfrastructureCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the last changes, newest first.</summary>
    public Task<Result<InfrastructureChange[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<InfrastructureChange[]>("infrastructure-changes", ct);

    /// <summary>Shows how far a change is.</summary>
    public Task<Result<InfrastructureChange>> GetAsync(Guid change, CancellationToken ct = default) => connection.GetAsync<InfrastructureChange>(Address(change), ct);

    /// <summary>Says yes to a plan, and waits until Azure is done.</summary>
    /// <param name="change">The change that waits.</param>
    /// <param name="ct">Stops waiting. The work goes on.</param>
    public Task<Result<InfrastructureChange>> ApproveAsync(Guid change, CancellationToken ct = default) =>
        connection.SendAsync<InfrastructureChange>(HttpMethod.Post, Address(change) + "/approve", null, ct).Then(started => FollowAsync(connection, started, ct));

    /// <summary>Says no to a plan, or gives up after a failure. Then its name is free again. What Azure already created stays there.</summary>
    public Task<Result<InfrastructureChange>> DiscardAsync(Guid change, CancellationToken ct = default) =>
        connection.SendAsync<InfrastructureChange>(HttpMethod.Post, Address(change) + "/discard", null, ct);

    internal static Task<Result<InfrastructureChange>> FollowAsync(Connection connection, InfrastructureChange change, CancellationToken ct) =>
        connection.FollowAsync<InfrastructureChange>(Address(change.Id), row => row.CompletedAt is null && row.Status != InfrastructureStatus.Waiting, ct)
            .Then(done => Task.FromResult<Result<InfrastructureChange>>(done.Status is InfrastructureStatus.Succeeded or InfrastructureStatus.Waiting ? new Success<InfrastructureChange>(done)
                : new Failure<InfrastructureChange>(done.Status == InfrastructureStatus.Discarded ? new("discarded", $"Somebody discarded {done.Title}.")
                    : new("creation-failed", done.Error ?? "It failed, and Packboat doesn't know why."))));

    private static string Address(Guid change) => $"infrastructure-changes/{change}";
}
