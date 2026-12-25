using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

internal sealed class CloudOperationService(IServiceScopeFactory scopes, IEnumerable<ICloudProvider> providers,
    CloudConnections connections, IHostEnvironment environment, ILogger<CloudOperationService> logger) : BackgroundService
{
    private static readonly CloudOperationStatus[] Queued =
        [CloudOperationStatus.PreviewQueued, CloudOperationStatus.ApplyQueued, CloudOperationStatus.DeployQueued];
    private readonly Dictionary<string, ICloudProvider> implementations = providers.ToDictionary(provider => provider.Name);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunNextAsync(stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Cloud job queue is waiting to retry ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    private async Task RunNextAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var now = DateTime.UtcNow;
        var query = db.CloudOperations.Where(row => Queued.Contains(row.Status) && (row.LeaseUntilUtc == null || row.LeaseUntilUtc < now));
        var id = await query.OrderBy(row => row.RequestedUtc).Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct);
        if (id is null) return;
        var lease = Guid.NewGuid();
        if (await query.Where(row => row.Id == id).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.LeaseId, lease).SetProperty(row => row.LeaseUntilUtc, now.AddMinutes(2)), ct) == 0) return;

        var job = await db.CloudOperations.SingleAsync(row => row.Id == id.Value && row.LeaseId == lease, ct);
        using var completed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Azure takes several minutes to create a Container Apps environment in its own network.
        execution.CancelAfter(TimeSpan.FromMinutes(job.Kind == CloudOperationKind.Environment ? 40 : 12));
        var renewal = RenewAsync(job.Id, lease, execution, completed.Token);
        try
        {
            await ExecuteJobAsync(db, scope.ServiceProvider, job, execution.Token);
            if (job.Status == CloudOperationStatus.Succeeded)
            {
                job.CompletedUtc = DateTime.UtcNow;
                job.ActiveTarget = null;
                job.Plan = null;
            }
            await FinishAsync(db, job, lease, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Commit a failure independently of tracked changes from the job, including partially prepared resources.
            if (environment.IsDevelopment() && connections.Find(job.OrganizationId, job.ConnectionId)?.Scope is AzureCloudScope { CliUser: true })
                logger.LogWarning(error, "Cloud job {JobId} failed.", job.Id);
            else logger.LogWarning("Cloud job {JobId} failed ({ErrorType}).", job.Id, error.GetType().Name);
            var message = error switch
            {
                CloudOperationException known => known.Message,
                HostedTargetException target => target.Message,
                OperationCanceledException => "The operation timed out. Check its state in the cloud provider before retrying.",
                HttpRequestException { StatusCode: { } status } => $"The cloud provider returned HTTP {(int)status}. Check the connection and permissions.",
                _ => "The cloud operation failed. Share the operation ID with your administrator to check the worker logs."
            };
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
        var now = DateTime.UtcNow;
        if (await db.CloudOperations.Where(row => row.Id == job.Id && row.LeaseId == lease && row.LeaseUntilUtc > now)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseId, (Guid?)null).SetProperty(row => row.LeaseUntilUtc, (DateTime?)null), ct) == 0)
            return;
        // EF tracks the claimed row. The provider result and workspace registration commit together.
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private async Task ExecuteJobAsync(PortalDb db, IServiceProvider services, CloudOperation job, CancellationToken ct)
    {
        var connection = connections.Find(job.OrganizationId, job.ConnectionId);
        if (connection?.ScopeHash != job.ScopeHash || !implementations.TryGetValue(connection.Provider, out var provider))
            throw new CloudOperationException("The approved cloud connection changed or is unavailable. Request a new operation.");
        switch (job.Status)
        {
            case CloudOperationStatus.PreviewQueued when job.Kind == CloudOperationKind.Environment:
            {
                var preview = await provider.PreviewEnvironmentAsync(connection, PortalJson.Decode<EnvironmentProvisionInput>(job.Input), ct);
                job.Plan = preview.Plan;
                job.Result = PortalJson.Encode(preview.Summary);
                job.Status = CloudOperationStatus.ReadyToApply;
                break;
            }
            case CloudOperationStatus.ApplyQueued when job.Kind == CloudOperationKind.Environment:
            {
                var input = PortalJson.Decode<EnvironmentProvisionInput>(job.Input);
                var environment = await AvailableEnvironmentAsync(db, job.OrganizationId, input, ct);
                var result = await provider.ProvisionEnvironmentAsync(connection, input, job.Id,
                    job.Plan ?? throw new InvalidDataException("The approved Pulumi plan is unavailable."), ct);
                environment.ExecutionTargetId = AzureEnvironment.TargetId(input.EnvironmentId);
                environment.Revision++;
                environment.UpdatedUtc = DateTime.UtcNow;
                job.Result = PortalJson.Encode(result);
                job.Status = CloudOperationStatus.Succeeded;
                break;
            }
            case CloudOperationStatus.PreviewQueued:
            {
                var input = PortalJson.Decode<RegistryProvisionInput>(job.Input);
                var preview = await provider.PreviewRegistryAsync(connection, input, ct);
                job.Plan = preview.Plan;
                job.Result = PortalJson.Encode(preview.Summary);
                job.Status = CloudOperationStatus.ReadyToApply;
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

    // Checked before Azure is touched. The caller saves the record together with the result.
    private static async Task<ServiceEnvironment> AvailableEnvironmentAsync(PortalDb db, Guid organization, EnvironmentProvisionInput input, CancellationToken ct)
    {
        var nameKey = input.Name.ToUpperInvariant();
        var row = await db.ServiceEnvironments.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == input.EnvironmentId, ct);
        if (row?.ExecutionTargetId is not null)
            throw new CloudOperationException("This environment already runs somewhere else. Choose another name.");
        if (row is not null) return row;
        if (await db.ServiceEnvironments.AnyAsync(row => row.OrganizationId == organization && row.NameKey == nameKey, ct))
            throw new CloudOperationException("Another environment took this name after the preview. Request a new preview.");
        row = new() { OrganizationId = organization, Id = input.EnvironmentId, Name = input.Name, NameKey = nameKey };
        db.Add(row);
        return row;
    }
}
