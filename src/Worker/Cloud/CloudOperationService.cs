using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

internal sealed class CloudOperationService(IServiceScopeFactory scopes, IEnumerable<ICloudProvider> providers,
    CloudConnections connections, IHostEnvironment environment, ILogger<CloudOperationService> logger) : BackgroundService
{
    private static readonly CloudOperationStatus[] Queued =
        [CloudOperationStatus.PreviewQueued, CloudOperationStatus.ApplyQueued, CloudOperationStatus.DeployQueued];
    /// <summary>How long a rollout waits at most for its output to be read before it starts, or saved after it ended.</summary>
    private static readonly TimeSpan OutputPatience = TimeSpan.FromSeconds(10);
    private readonly Dictionary<string, ICloudProvider> implementations = providers.ToDictionary(provider => provider.Name);

    // Creating an environment and rolling out an application take long. Each gets a queue of its own and holds up nothing else.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        RunQueueAsync([CloudOperationKind.Registry, CloudOperationKind.Deployment], stoppingToken),
        RunQueueAsync([CloudOperationKind.Environment], stoppingToken), RunQueueAsync([CloudOperationKind.Application], stoppingToken));

    private async Task RunQueueAsync(CloudOperationKind[] kinds, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunNextAsync(kinds, stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Cloud job queue is waiting to retry ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    private async Task RunNextAsync(CloudOperationKind[] kinds, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var now = DateTime.UtcNow;
        var query = db.CloudOperations.Where(row => kinds.Contains(row.Kind) &&
            Queued.Contains(row.Status) && (row.LeaseUntilUtc == null || row.LeaseUntilUtc < now));
        var id = await query.OrderBy(row => row.RequestedUtc).Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct);
        if (id is null) return;
        var lease = Guid.NewGuid();
        if (await query.Where(row => row.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.LeaseId, lease).SetProperty(row => row.LeaseUntilUtc, now.AddMinutes(2)), ct) == 0) return;

        var job = await db.CloudOperations.SingleAsync(row => row.Id == id.Value && row.LeaseId == lease, ct);
        using var completed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Azure takes several minutes to create a Container Apps environment in its own network.
        execution.CancelAfter(TimeSpan.FromMinutes(job.Kind switch { CloudOperationKind.Environment => 40, CloudOperationKind.Application => 50, _ => 12 }));
        var rolledOut = false;
        var renewal = RenewAsync(job.Id, lease, execution, completed.Token);
        try
        {
            await ExecuteJobAsync(db, scope.ServiceProvider, job, execution.Token);
            rolledOut = job.Kind == CloudOperationKind.Application;
            if (job.Status == CloudOperationStatus.Succeeded)
            {
                job.CompletedUtc = DateTime.UtcNow;
                job.ActiveTarget = null;
                job.Plan = null;
            }
            await FinishAsync(db, job, lease, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && (renewal.IsCompleted || rolledOut))
        {
            // This worker lost its claim halfway, or could not save that the new version is live. The job keeps its status, so a
            // worker repeats it when the claim ends. It finds what is already done.
            logger.LogWarning("Cloud job {JobId} will be repeated ({ErrorType}).", job.Id, error.GetType().Name);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            var message = error switch
            {
                CloudOperationException known => known.Message,
                HostedTargetException target => target.Message,
                OperationCanceledException => "The operation timed out. Check its state in the cloud provider before retrying.",
                HttpRequestException { StatusCode: { } status } => $"The cloud provider returned HTTP {(int)status}. Check the connection and permissions.",
                _ => "The cloud operation failed. Share the operation ID with your administrator to check the worker logs."
            };
            if (environment.IsDevelopment() && (await connections.FindAsync(db, job.OrganizationId, job.ConnectionId, ct))?.Scope is AzureCloudScope { CliUser: true })
                logger.LogWarning(error, "Cloud job {JobId} failed.", job.Id);
            else logger.LogWarning("Cloud job {JobId} failed ({ErrorType}). {Reason}", job.Id, (error.InnerException ?? error).GetType().Name, message);
            if (message.Length > 300) message = message[..299] + "…";
            // Commit a failure independently of tracked changes from the job, including partially prepared resources.
            await db.CloudOperations.Where(row => row.Id == id.Value && row.LeaseId == lease).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Status, CloudOperationStatus.Failed).SetProperty(row => row.Error, message)
                .SetProperty(row => row.CompletedUtc, DateTime.UtcNow).SetProperty(row => row.Plan, (string?)null)
                .SetProperty(row => row.ActiveTarget, (string?)null).SetProperty(row => row.LeaseId, (Guid?)null)
                .SetProperty(row => row.LeaseUntilUtc, (DateTime?)null), ct);
        }
        finally
        {
            await completed.CancelAsync();
            await renewal;
        }
    }

    private async Task RenewAsync(Guid id, Guid lease, CancellationTokenSource execution, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(25));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
                var now = DateTime.UtcNow;
                if (await db.CloudOperations.Where(row => row.Id == id && row.LeaseId == lease && row.LeaseUntilUtc > now)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseUntilUtc, now.AddMinutes(2)), ct) > 0) continue;
                await execution.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning("Could not renew cloud job {JobId} ({ErrorType}).", id, error.GetType().Name);
            await execution.CancelAsync();
        }
    }

    private static async Task FinishAsync(PortalDb db, CloudOperation job, Guid lease, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // The portal also locks the organization first. In another order, SQL Server could end one of the two.
        await Rights.LockAsync(db, job.OrganizationId, ct);
        var now = DateTime.UtcNow;
        if (await db.CloudOperations.Where(row => row.Id == job.Id && row.LeaseId == lease && row.LeaseUntilUtc > now)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseId, (Guid?)null).SetProperty(row => row.LeaseUntilUtc, (DateTime?)null), ct) == 0)
            return;
        // EF tracks the claimed row. The provider result and workspace registration commit together.
        await db.SaveChangesAsync(ct);
        // Somebody can deploy it again before the worker takes the rule away, and must not get the choice from before.
        if (job is { Kind: CloudOperationKind.Application, Status: CloudOperationStatus.Succeeded } && PortalJson.Decode<AzureApplicationInput>(job.Input).Release is null)
            await db.ApplicationMails.Where(row => row.Target == job.Target).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Email, (string?)null).SetProperty(row => row.ChangedUtc, now), ct);
        await transaction.CommitAsync(ct);
    }

    private async Task ExecuteJobAsync(PortalDb db, IServiceProvider services, CloudOperation job, CancellationToken ct)
    {
        var connection = await connections.FindAsync(db, job.OrganizationId, job.ConnectionId, ct);
        if (connection?.ScopeHash != job.ScopeHash || !implementations.TryGetValue(connection.Provider, out var provider))
            throw new CloudOperationException("The approved cloud connection changed or is unavailable. Request a new operation.");
        switch (job.Status)
        {
            case CloudOperationStatus.PreviewQueued when job.Kind == CloudOperationKind.Environment:
            {
                var preview = await provider.PreviewEnvironmentAsync(connection, PortalJson.Decode<EnvironmentProvisionInput>(job.Input), ct);
                job.Plan = preview.Plan;
                job.Result = PortalJson.Encode(preview.Summary);
                job.Status = job.Approved ? CloudOperationStatus.ApplyQueued : CloudOperationStatus.ReadyToApply;
                break;
            }
            case CloudOperationStatus.ApplyQueued when job.Kind == CloudOperationKind.Environment:
            {
                var input = PortalJson.Decode<EnvironmentProvisionInput>(job.Input);
                await ReserveEnvironmentAsync(db, job.OrganizationId, input, ct);
                var result = await provider.ProvisionEnvironmentAsync(connection, input, job.Id,
                    job.Plan ?? throw new InvalidDataException("The approved Pulumi plan is unavailable."), ct);
                job.Result = PortalJson.Encode(result);
                job.Status = CloudOperationStatus.Succeeded;
                break;
            }
            case CloudOperationStatus.DeployQueued when job.Kind == CloudOperationKind.Application:
            {
                var input = PortalJson.Decode<AzureApplicationInput>(job.Input);
                var place = await AzurePlace.FindAsync(db, connection, input.EnvironmentId, ct) ??
                    throw new CloudOperationException("This environment is no longer available through the approved cloud connection.");
                var earlier = AzureApplicationState.Progress(job);
                var output = await OpenOutputAsync(job, ct);
                using var ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var saving = SaveOutputAsync(job, output, ended.Token);
                try
                {
                    job.Result = PortalJson.Encode(await provider.RollOutAsync(connection, place, input,
                        progress => SaveProgressAsync(job, PortalJson.Encode(progress.After(earlier)), ct), output, ct));
                }
                finally
                {
                    await ended.CancelAsync();
                    await saving;
                }
                job.Status = CloudOperationStatus.Succeeded;
                break;
            }
            case CloudOperationStatus.PreviewQueued:
            {
                var input = PortalJson.Decode<RegistryProvisionInput>(job.Input);
                var preview = await provider.PreviewRegistryAsync(connection, input, ct);
                job.Plan = preview.Plan;
                job.Result = PortalJson.Encode(preview.Summary);
                job.Status = job.Approved ? CloudOperationStatus.ApplyQueued : CloudOperationStatus.ReadyToApply;
                break;
            }
            case CloudOperationStatus.ApplyQueued:
            {
                var input = PortalJson.Decode<RegistryProvisionInput>(job.Input);
                var nameKey = input.Name.ToUpperInvariant();
                if (await db.Resources.AnyAsync(row => row.OrganizationId == job.OrganizationId && row.Kind == ResourceKind.Registry &&
                    row.NameKey == nameKey, ct))
                    throw new CloudOperationException("Another registry already uses this display name.");
                var result = await provider.ProvisionRegistryAsync(connection, input, job.Id,
                    job.Plan ?? throw new InvalidDataException("The approved Pulumi plan is unavailable."), ct);
                db.Resources.Add(new WorkspaceResource
                {
                    Id = job.Id, OrganizationId = job.OrganizationId, CloudConnectionId = job.ConnectionId,
                    Kind = ResourceKind.Registry, Name = input.Name, NameKey = nameKey, Address = result.Host
                });
                job.Result = PortalJson.Encode(result);
                job.Status = CloudOperationStatus.Succeeded;
                break;
            }
            case CloudOperationStatus.DeployQueued:
            {
                var input = PortalJson.Decode<DeploymentInput>(job.Input);
                var registries = services.GetRequiredService<ContainerRegistryReleases>();
                var project = await db.Projects.AsNoTracking().SingleAsync(row => row.OrganizationId == job.OrganizationId && row.Id == input.ProjectId, ct);
                var target = await registries.ResolveAsync(project, ct);
                if (target?.RegistryId != input.RegistryId || input.Image != $"{target.Image}@{input.Digest}" ||
                    !await db.Resources.AsNoTracking().AnyAsync(row => row.OrganizationId == job.OrganizationId && row.Id == input.RegistryId &&
                        row.CloudConnectionId == connection.Id && row.Kind == ResourceKind.Registry, ct) ||
                    await DeploymentPublication.FindAsync(db, project, target, input.PublicationId, ct) != input.Image)
                    throw new CloudOperationException("The project registry changed. Review the candidate before deploying.");
                var registry = await registries.ConnectAsync(job.OrganizationId, target, write: false, ct);
                if (await registry.ReadAsync(input.Digest, ct) is null)
                    throw new CloudOperationException("The approved image digest is no longer available in the registry.");
                job.Result = PortalJson.Encode(await provider.DeployAsync(connection, input, job.Id, ct));
                job.Status = CloudOperationStatus.Succeeded;
                break;
            }
            default:
                throw new InvalidDataException("Unknown queued cloud operation.");
        }
    }

    /// <summary>Shows how far a rollout is. A failure keeps the last progress, which says which service failed.</summary>
    private async Task SaveProgressAsync(CloudOperation job, string progress, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<PortalDb>().CloudOperations.Where(row => row.Id == job.Id && row.LeaseId == job.LeaseId)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Result, progress), ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Somebody misses one step on the page. That is no reason to stop a rollout.
            logger.LogWarning("Could not save the progress of cloud job {JobId} ({ErrorType}).", job.Id, error.GetType().Name);
        }
    }

    /// <summary>Only the last deployment to a place keeps its output. A worker that takes over goes on with what the one before it saved.</summary>
    private async Task<RolloutOutput> OpenOutputAsync(CloudOperation job, CancellationToken ct)
    {
        var output = new RolloutOutput(job.RequestedUtc);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(OutputPatience);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            await db.ApplicationOutputs.Where(row => row.OperationId != job.Id && db.CloudOperations.Any(other =>
                other.Id == row.OperationId && other.OrganizationId == job.OrganizationId && other.Target == job.Target)).ExecuteDeleteAsync(limit.Token);
            foreach (var row in await db.ApplicationOutputs.AsNoTracking().Where(row => row.OperationId == job.Id).ToListAsync(limit.Token))
                foreach (var line in PortalJson.Decode<OutputLine[]>(row.Lines)) output.Add(row.Service, line);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Somebody misses earlier lines on the page. That is no reason to stop a rollout.
            logger.LogWarning("Could not prepare the output of cloud job {JobId} ({ErrorType}).", job.Id, error.GetType().Name);
        }
        return output;
    }

    /// <summary>Saves new lines every second. The last lines matter most, so it tries again for a moment after the rollout ended.</summary>
    private async Task SaveOutputAsync(CloudOperation job, RolloutOutput output, CancellationToken ended)
    {
        using var limit = new CancellationTokenSource();
        using var end = ended.Register(() => limit.CancelAfter(OutputPatience));
        while (!ended.IsCancellationRequested)
        {
            await PauseAsync(ended);
            await SaveLinesAsync(job, output, limit.Token);
        }
        // More lines can have come in during the save before this one.
        while (!await SaveLinesAsync(job, output, limit.Token) && !limit.IsCancellationRequested) await PauseAsync(limit.Token);

        static async Task PauseAsync(CancellationToken ct)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
            catch (OperationCanceledException) { }
        }
    }

    /// <returns>Whether nothing is left to save.</returns>
    private async Task<bool> SaveLinesAsync(CloudOperation job, RolloutOutput output, CancellationToken ct)
    {
        var changed = output.Take();
        if (changed.Length == 0) return true;
        var saved = 0;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            // Another worker took over, and saves its own.
            if (!await db.CloudOperations.AnyAsync(row => row.Id == job.Id && row.LeaseId == job.LeaseId, ct)) return true;
            for (; saved < changed.Length; saved++)
            {
                var (service, text) = (changed[saved].Service, PortalJson.Encode(changed[saved].Lines));
                if (await db.ApplicationOutputs.Where(row => row.OperationId == job.Id && row.Service == service)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.Lines, text), ct) > 0) continue;
                db.Add(new ApplicationOutput { OperationId = job.Id, Service = service, Lines = text });
                await db.SaveChangesAsync(ct);
            }
            return true;
        }
        catch (Exception error)
        {
            foreach (var (service, _) in changed[saved..]) output.Again(service);
            logger.LogWarning("Could not save the output of cloud job {JobId} ({ErrorType}).", job.Id, error.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Saves the environment before Azure is touched. Creating it takes minutes, and until then nobody else may take
    /// its name or connect it to another target. A repeated attempt finds the reservation of the first one.
    /// </summary>
    private static async Task ReserveEnvironmentAsync(PortalDb db, Guid organization, EnvironmentProvisionInput input, CancellationToken ct)
    {
        var target = AzureEnvironment.TargetId(input.EnvironmentId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, organization, ct);
        var row = await db.ServiceEnvironments.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == input.EnvironmentId, ct);
        if (row?.ExecutionTargetId == target) return;
        if (row?.ExecutionTargetId is not null)
            throw new CloudOperationException("This environment already runs somewhere else. Choose another name.");
        if (row is null)
        {
            row = new() { OrganizationId = organization, Id = input.EnvironmentId, Name = input.Name, NameKey = input.Name.ToUpperInvariant() };
            db.Add(row);
        }
        else
        {
            row.Revision++;
            row.UpdatedUtc = DateTime.UtcNow;
        }
        row.ExecutionTargetId = target;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            throw new CloudOperationException("Another environment took this name, or this environment changed after the preview. Request a new preview.");
        }
        await transaction.CommitAsync(ct);
    }
}
