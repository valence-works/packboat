using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

public sealed class RunnerReconciliation(IServiceScopeFactory scopes, ILogger<RunnerReconciliation> logger) : BackgroundService
{
    // The queue normally hands an operation over at once. It gives up when the runner doesn't answer at that moment, such as after a restart of the server.
    private static readonly TimeSpan Overdue = TimeSpan.FromSeconds(30);
    // An old operation shouldn't suddenly publish something when the runner comes back.
    private static readonly TimeSpan Patience = TimeSpan.FromHours(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await ReconcileAsync(stoppingToken); }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not reconcile submitted operations. Retrying.");
            }
        }
    }

    internal async Task ReconcileAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var runner = scope.ServiceProvider.GetRequiredService<IRunnerClient>();
        await ForEachAsync(db.Operations.Where(x => x.Status == OperationStatus.Submitted || x.Status == OperationStatus.Running), job => FollowAsync(job, db, runner, ct), ct);

        var before = DateTime.UtcNow - Overdue;
        await ForEachAsync(db.Operations.Where(x => x.Status == OperationStatus.Queued && x.CreatedUtc < before), async job =>
        {
            if (DateTime.UtcNow - job.CreatedUtc > Patience) await GiveUpAsync(job, db, ct);
            // The runner recognizes an operation that it has already.
            else await DispatchOperationHandler.Handle(new(job.OrganizationId, job.ProjectId, job.Id), db, runner, scope.ServiceProvider.GetRequiredService<DispatchFailpoint>(), ct);
        }, ct);
    }

    // One operation that goes wrong doesn't keep the others waiting.
    private async Task ForEachAsync(IQueryable<Operation> jobs, Func<Operation, Task> action, CancellationToken ct)
    {
        foreach (var job in await jobs.AsNoTracking().OrderBy(x => x.CreatedUtc).ToListAsync(ct))
        {
            try { await action(job); }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not reconcile operation {OperationId}. Retrying.", job.Id);
            }
        }
    }

    private async Task FollowAsync(Operation job, PortalDb db, IRunnerClient runner, CancellationToken ct)
    {
        RunnerReply reply;
        try { reply = await runner.GetAsync(job, ct); }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // It lost its files, so it gets the operation again.
            logger.LogWarning("The runner doesn't know operation {OperationId} any more.", job.Id);
            await Unchanged(db, job).ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, OperationStatus.Queued).SetProperty(x => x.ExternalExecutionId, (string?)null).SetProperty(x => x.Stage, (ExecutionStage?)null), ct);
            return;
        }
        if (reply.ExecutionId != job.ExternalExecutionId) return;
        var current = db.Operations.Where(x => x.OrganizationId == job.OrganizationId && x.ProjectId == job.ProjectId &&
            x.Id == job.Id && x.ExternalExecutionId == reply.ExecutionId &&
            (x.Status == OperationStatus.Submitted || x.Status == OperationStatus.Running));
        if (reply.State == "Running")
        {
            if (job.Status == OperationStatus.Running && job.Stage == reply.Stage) return;
            await current.ExecuteUpdateAsync(set => set
                .SetProperty(x => x.Status, OperationStatus.Running)
                .SetProperty(x => x.Stage, x => reply.Stage != null && (x.Stage == null || x.Stage < reply.Stage)
                    ? reply.Stage : x.Stage), ct);
            return;
        }
        if (reply.State is not ("Succeeded" or "Failed")) return;

        var status = reply.State == "Succeeded" && reply.Result is not null
            ? OperationStatus.Succeeded : OperationStatus.Failed;
        var result = reply.Result is null ? null : PortalJson.Encode(reply.Result);
        var completed = DateTime.UtcNow;
        await current.ExecuteUpdateAsync(set => set
            .SetProperty(x => x.Status, status)
            .SetProperty(x => x.Stage, x => reply.Stage ?? x.Stage)
            .SetProperty(x => x.CompletedUtc, completed)
            .SetProperty(x => x.ResultJson, result)
            .SetProperty(x => x.Error, reply.Error), ct);
    }

    private async Task GiveUpAsync(Operation job, PortalDb db, CancellationToken ct)
    {
        logger.LogWarning("Operation {OperationId} couldn't be handed to the runner in time.", job.Id);
        await Unchanged(db, job).ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, OperationStatus.Failed).SetProperty(x => x.CompletedUtc, DateTime.UtcNow)
            .SetProperty(x => x.Error, $"The build runner didn't take this for more than {Patience.TotalHours:0} hours. Check that it runs, and start again."), ct);
    }

    private static IQueryable<Operation> Unchanged(PortalDb db, Operation job) => db.Operations.Where(x => x.OrganizationId == job.OrganizationId && x.ProjectId == job.ProjectId &&
        x.Id == job.Id && x.ExternalExecutionId == job.ExternalExecutionId && x.Status == job.Status);
}
