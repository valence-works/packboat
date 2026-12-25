using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

internal sealed class PublicationService(IServiceScopeFactory scopes, IConfiguration configuration, IHostEnvironment environment, ILogger<PublicationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await PublishNextAsync(stoppingToken); }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Could not reconcile the publication queue. Retrying.");
            }
        }
    }

    private async Task PublishNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var pending = db.Operations.AsNoTracking().Where(op => op.Kind == OperationKind.Publish &&
                (op.Status == OperationStatus.Submitted || op.Status == OperationStatus.Running))
            .OrderBy(op => op.CreatedUtc);
        var operation = configuration["Azure:BatchEndpoint"] is { Length: > 0 }
            ? await pending.FirstOrDefaultAsync(ct)
            : (await pending.ToListAsync(ct)).Find(row => WorkerPublicationRunner.Publishes(PortalJson.Decode<OperationInput>(row.InputJson), environment));
        if (operation is null) return;
        var input = PortalJson.Decode<OperationInput>(operation.InputJson);
        if (input.OperationId != operation.Id || input.OrganizationId != operation.OrganizationId || input.ProjectId != operation.ProjectId)
            throw new InvalidDataException("Unexpected publication scope.");

        var publisher = scope.ServiceProvider.GetRequiredService<RegistryPublisher>();
        try { await publisher.PublishAsync(input, ct); }
        catch (Exception error) when (!ct.IsCancellationRequested &&
            error is not Azure.RequestFailedException { Status: 408 or 429 or >= 500 } &&
            error is not HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests or >= System.Net.HttpStatusCode.InternalServerError })
        {
            logger.LogWarning("Publication {OperationId} failed ({ErrorType}).", operation.Id, error.GetType().Name);
            var storage = scope.ServiceProvider.GetRequiredService<ArtifactStore>();
            await storage.StorePublicationResultAsync(operation.OrganizationId, operation.ProjectId, operation.Id,
                new RunnerReply(operation.Id.ToString("N"), "Failed", Error: "Could not publish the verified image to the registry.",
                    Stage: ExecutionStage.PublishingImage), ct);
        }
    }
}
