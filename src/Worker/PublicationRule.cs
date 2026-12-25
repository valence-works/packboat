using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Decides who publishes an image. The worker does, because it holds the registry credentials. A development runner publishes to the
/// registry on its own machine, and there the worker only takes registries that Packboat made with Pulumi.
/// </summary>
internal sealed class PublicationRule(IConfiguration configuration, IHostEnvironment environment)
{
    private readonly bool everything = !environment.IsDevelopment() || configuration["Azure:BatchEndpoint"] is { Length: > 0 };
    private readonly bool managed = configuration["Cloud:PulumiBackend"] is { Length: > 0 };

    public bool IsForWorker(Operation operation) => IsForWorker(PortalJson.Decode<OperationInput>(operation.InputJson));

    public bool IsForWorker(OperationInput input) => input.Kind == OperationKind.Publish &&
        (everything || managed && input.Destination?.Managed == true);
}
