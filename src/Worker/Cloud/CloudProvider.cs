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
}

internal sealed class CloudOperationException(string message) : Exception(message);
