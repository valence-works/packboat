using System.Collections.Concurrent;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Support;

/// <summary>Accepts every registry, and remembers what was written to a Key Vault. It refuses the value "refused", and can't be reached for the value "later". The value "broken" is a fault in Packboat.</summary>
internal sealed class SimulatedKeyVault : IAzureApplicationAccess
{
    /// <summary>The value at each address.</summary>
    public ConcurrentDictionary<string, string> Values { get; } = new();

    public bool CanPull(string registry, bool signIn) => true;

    public Task<string> WriteSecretAsync(CloudConnection connection, AzureEnvironment environment, string name, string value, CancellationToken ct)
    {
        if (value == "refused") throw new HostedTargetException("The Key Vault did not accept the secret (HTTP 403).");
        if (value == "later") throw new HostedTargetException("Packboat could not reach the Key Vault.") { Temporary = true };
        if (value == "broken") throw new InvalidOperationException("Broken");
        var address = $"{environment.VaultUri}/secrets/{name}/{Guid.NewGuid():N}";
        Values[address] = value;
        return Task.FromResult(address);
    }
}
