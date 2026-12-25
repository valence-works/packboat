using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>Sends the work to a runner that shares a folder with the worker, except for what the worker publishes itself.</summary>
internal sealed class WorkerPublicationRunner(RunnerClient runner, ArtifactStore artifacts, PublicationRule rule) : IRunnerClient
{
    public Task<RunnerReply> CreateOrGetAsync(OperationInput input, CancellationToken ct) => rule.IsForWorker(input)
        ? Task.FromResult(new RunnerReply(input.OperationId.ToString("N"), "Running", Stage: ExecutionStage.PublishingImage))
        : runner.CreateOrGetAsync(input, ct);

    public async Task<RunnerReply> GetAsync(Operation operation, CancellationToken ct)
    {
        if (operation.Kind != OperationKind.Publish || !rule.IsForWorker(operation))
            return await runner.GetAsync(operation, ct);
        await using var result = await artifacts.OpenAsync(operation.OrganizationId, operation.ProjectId, operation.Id, "result.json", ct);
        return result is null ? new RunnerReply(operation.Id.ToString("N"), "Running", Stage: ExecutionStage.PublishingImage)
            : await JsonSerializer.DeserializeAsync<RunnerReply>(result, PortalJson.Options, ct)
                ?? throw new InvalidDataException("The publication returned no result.");
    }
}
