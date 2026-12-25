using Nuplane.Portal.Persistence;

/// <summary>Accepts the local test registry and never stores a value, only a new address for each version.</summary>
internal sealed class FixtureAzureAccess : IAzureApplicationAccess
{
    public bool CanPull(string registry, bool signIn) => true;

    public Task<string> WriteSecretAsync(CloudConnection connection, AzureEnvironment environment, string name, string value, CancellationToken ct) =>
        value == "refused" ? throw new HostedTargetException("The Key Vault did not accept the secret (HTTP 403). Check the permissions of this cloud connection.")
            : Task.FromResult($"{environment.VaultUri}secrets/{name}/{Guid.NewGuid():N}");
}
