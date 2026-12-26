namespace Packboat.Client;

/// <summary>Shows the places where applications run.</summary>
public sealed class EnvironmentCalls
{
    private readonly Connection connection;
    internal EnvironmentCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the environments.</summary>
    public Task<Result<DeploymentEnvironment[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<DeploymentEnvironment[]>("environments", ct);
}

/// <summary>Makes and revokes keys for programs.</summary>
public sealed class KeyCalls
{
    private readonly Connection connection;
    internal KeyCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the keys that work, without their secrets.</summary>
    public Task<Result<Key[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Key[]>("keys", ct);

    /// <summary>Makes a key. Its secret is in the answer, and nobody can read it again.</summary>
    public Task<Result<CreatedKey>> CreateAsync(NewKey key, CancellationToken ct = default) => connection.SendAsync<CreatedKey>(HttpMethod.Post, "keys", key, ct);

    /// <summary>Revokes a key at once.</summary>
    public Task<Result<Nothing>> RevokeAsync(string name, CancellationToken ct = default) => connection.SendAsync<Nothing>(HttpMethod.Delete, "keys/" + Connection.Part(name), null, ct);
}
