using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Outside Azure Batch, the runner shares a folder with the worker and does the building. The worker publishes, because it holds the registry
/// credentials. Only a development runner publishes too, to the registry on its own machine.
/// </summary>
internal sealed class WorkerPublicationRunner(RunnerClient runner, ArtifactStore artifacts, IHostEnvironment environment) : IRunnerClient
{
    internal static bool Publishes(OperationInput input, IHostEnvironment environment) => input.Kind == OperationKind.Publish &&
        (!environment.IsDevelopment() || input.Destination?.Managed == true);

    public Task<RunnerReply> CreateOrGetAsync(OperationInput input, CancellationToken ct) => Publishes(input, environment)
        ? Task.FromResult(new RunnerReply(input.OperationId.ToString("N"), "Running", Stage: ExecutionStage.PublishingImage))
        : runner.CreateOrGetAsync(input, ct);

    public async Task<RunnerReply> GetAsync(Operation operation, CancellationToken ct)
    {
        if (operation.Kind != OperationKind.Publish || !Publishes(PortalJson.Decode<OperationInput>(operation.InputJson), environment))
            return await runner.GetAsync(operation, ct);
        await using var result = await artifacts.OpenAsync(operation.OrganizationId, operation.ProjectId, operation.Id, "result.json", ct);
        return result is null ? new RunnerReply(operation.Id.ToString("N"), "Running", Stage: ExecutionStage.PublishingImage)
            : await JsonSerializer.DeserializeAsync<RunnerReply>(result, PortalJson.Options, ct)
                ?? throw new InvalidDataException("The publication returned no result.");
    }
}
