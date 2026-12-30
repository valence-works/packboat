using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

internal interface ICloudProvider
{
    string Name { get; }
    Task<(string Plan, CloudPreview Summary)> PreviewRegistryAsync(CloudConnection connection, RegistryProvisionInput input, CancellationToken ct);
    Task<RegistryProvisionResult> ProvisionRegistryAsync(CloudConnection connection, RegistryProvisionInput input,
        Guid operation, string plan, CancellationToken ct);
    Task<(string Plan, CloudPreview Summary)> PreviewEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct);
    Task<AzureEnvironment> ProvisionEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input,
        Guid operation, string plan, CancellationToken ct);
    Task<DeploymentResult> DeployAsync(CloudConnection connection, DeploymentInput input, Guid operation, CancellationToken ct);
    /// <param name="report">Receives the state of every service while the rollout runs.</param>
    /// <param name="output">Receives what the cloud and the programs say meanwhile.</param>
    Task<AzureApplicationProgress> RollOutAsync(CloudConnection connection, AzureEnvironment environment, AzureApplicationInput input,
        Func<AzureApplicationProgress, Task> report, RolloutOutput output, CancellationToken ct);
    /// <summary>Looks at every service of a release that runs. It changes nothing, and it throws when the cloud doesn't answer.</summary>
    Task<ServiceObservation[]> ObserveAsync(CloudConnection connection, AzureEnvironment environment, AzureRelease release, CancellationToken ct);
    /// <summary>Lets the cloud test an address and send an e-mail when it is down. Without a rule, it stops that and leaves nothing behind.</summary>
    /// <returns>Whether the receiver confirmed the address, or null when the cloud doesn't say. Repeating a rule changes nothing and reads this again.</returns>
    Task<bool?> MailAsync(CloudConnection connection, AzureEnvironment environment, Guid environmentId, string name, MailRule? rule, CancellationToken ct);
}

internal sealed class CloudOperationException(string message, Exception? cause = null) : Exception(message, cause);
