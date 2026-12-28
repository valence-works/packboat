using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>Who asks, and whether the worker may go on right after its plan. Without that, somebody has to look at the plan first.</summary>
/// <param name="Name">The short name for something new. Without it, it gets one from its title when a program first asks.</param>
internal sealed record CloudRequester(string Actor, bool Approved = false, string? Name = null);

/// <summary>Asks for environments and registries in the cloud, for the portal and for programs.</summary>
internal sealed class CloudRequests(PortalDb db, CloudConnections connections, TimeProvider clock)
{
    public const string NotWaiting = "not-waiting";
    private static readonly Refusal Unknown = new(StatusCodes.Status404NotFound, "unknown-change", "There is no such request, or its connection to Azure is gone.");
    private static Refusal Changed(string message) => Refusal.Conflict("changed", message);

    public Task<(Guid? Operation, Refusal? Refusal)> CreateRegistryAsync(Guid org, Guid connectionId, string? title, string? registry, CloudRequester requester, CancellationToken ct) => InTurnAsync(org, async () =>
    {
        if (await connections.FindAsync(db, org, connectionId, ct) is not { } connection) return (null, Unknown);
        title = title?.Trim();
        registry = registry?.Trim();
        if (title is not { Length: > 0 and <= 100 } || registry is null || connection.Scope.RegistryTarget(registry) is not { } target)
            return (null, Refusal.Invalid("invalid-registry", $"Enter a display name. {connection.Scope.RegistryNameHint}"));
        if (await db.Resources.AnyAsync(row => row.OrganizationId == org && row.Kind == ResourceKind.Registry && (row.NameKey == title.ToUpperInvariant() || row.Address == target.Host), ct))
            return (null, Refusal.Conflict("title-taken", "This registry name or address is already registered."));
        var id = Guid.NewGuid();
        // This one takes over from the attempts at the same registry that failed, also the name. Anything else keeps its name, and then the database refuses this one.
        var earlier = await db.ShortNames.Where(row => row.OrganizationId == org && row.Kind == NamedKind.Registry &&
            db.CloudOperations.Any(attempt => attempt.OrganizationId == org && attempt.Id == row.TargetId && attempt.Target == target.Id && attempt.Status == CloudOperationStatus.Failed)).ToListAsync(ct);
        db.ShortNames.RemoveRange(earlier);
        if ((requester.Name ?? earlier.FirstOrDefault()?.Name) is { } name)
            db.ShortNames.Add(new() { OrganizationId = org, Kind = NamedKind.Registry, TargetId = id, Name = name });
        return await QueueAsync(connection, CloudOperationKind.Registry, target.Id, new RegistryProvisionInput(title, registry), requester, ct, id);
    }, ct);

    public Task<(Guid? Operation, Refusal? Refusal)> CreateEnvironmentAsync(Guid org, Guid connectionId, string? title, bool postgres, CloudRequester requester, CancellationToken ct) => InTurnAsync(org, async () =>
    {
        if (await connections.FindAsync(db, org, connectionId, ct) is not { } connection) return (null, Unknown);
        title = title?.Trim();
        if (title is not { Length: > 0 and <= 120 } || title.Any(char.IsControl)) return (null, Refusal.Invalid("invalid-title", "Enter an environment name of up to 120 characters."));
        var (id, existing) = await IdentifyAsync(org, title, ct);
        if (existing?.ExecutionTargetId is not null) return (null, Refusal.Conflict("title-taken", "This environment already runs somewhere, or its creation has started. Choose another name."));
        // An earlier attempt decides the Azure names, also when the environment was renamed since.
        var earlier = await Attempts(org, id).OrderBy(row => row.RequestedUtc).Select(row => row.Input).FirstOrDefaultAsync(ct);
        var input = earlier is not null ? PortalJson.Decode<EnvironmentProvisionInput>(earlier) : new(existing?.Name ?? title, id);
        return await QueueEnvironmentAsync(connection, input with { Postgres = postgres }, requester, ct);
    }, ct);

    /// <summary>Plans a PostgreSQL server for an environment that is ready.</summary>
    public Task<(Guid? Operation, Refusal? Refusal)> AddPostgresAsync(Guid org, Guid id, CloudRequester requester, CancellationToken ct) => InTurnAsync(org, async () =>
    {
        var ready = await FindAsync(org, id, CloudOperationKind.Environment, ct);
        if (ready is null || await connections.FindAsync(db, org, ready.ConnectionId, ct) is not { } connection) return (null, Unknown);
        var input = PortalJson.Decode<EnvironmentProvisionInput>(ready.Input);
        if (ready.Status != CloudOperationStatus.Succeeded || input.Postgres || await IsReplacedAsync(ready, ct)) return (null, Changed("This environment changed. Refresh and try again."));
        if (connection.ScopeHash != ready.ScopeHash) return (null, Changed("The Azure connection changed after this environment was created."));
        // Its network would have to change, and Packboat never changes what exists.
        if (ready.Result is null || PortalJson.Decode<AzureEnvironment>(ready.Result).StorageAccount is null)
            return (null, Refusal.Conflict("too-old", "This environment was created before Packboat had databases in Azure. Create a new environment."));
        return await QueueEnvironmentAsync(connection, input with { Postgres = true }, requester, ct);
    }, ct);

    /// <param name="postgres">Whether it gets a PostgreSQL server now. Without it, that stays as it was.</param>
    public Task<(Guid? Operation, Refusal? Refusal)> RetryEnvironmentAsync(Guid org, Guid id, CloudRequester requester, CancellationToken ct, bool? postgres = null) => InTurnAsync(org, async () =>
    {
        var failed = await FindAsync(org, id, CloudOperationKind.Environment, ct);
        if (failed is null || await connections.FindAsync(db, org, failed.ConnectionId, ct) is not { } connection) return (null, Unknown);
        if (failed.Status != CloudOperationStatus.Failed || await IsReplacedAsync(failed, ct)) return (null, Changed("Only the last failed attempt can be repeated."));
        var input = PortalJson.Decode<EnvironmentProvisionInput>(failed.Input);
        return await QueueEnvironmentAsync(connection, input with { Postgres = postgres ?? input.Postgres }, requester, ct);
    }, ct);

    /// <summary>Gives an environment that somebody asked for in the portal its short name.</summary>
    public Task<(Guid? Operation, Refusal? Refusal)> NameAsync(CloudOperation asked, Guid environment, string name, CancellationToken ct) => InTurnAsync(asked.OrganizationId, async () =>
    {
        var busy = Refusal.Conflict(AzureDeployments.Busy, $"Somebody else changed {name} at the same moment. Try again.");
        // Without this, a request that somebody just dropped would keep the name.
        if (!await Attempts(asked.OrganizationId, environment).AnyAsync(row => row.Status != CloudOperationStatus.Discarded, ct)) return (null, busy);
        db.ShortNames.Add(new() { OrganizationId = asked.OrganizationId, Kind = NamedKind.Environment, TargetId = environment, Name = name });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return (null, busy); }
        return (asked.Id, null);
    }, ct);

    /// <summary>Goes on with what was planned, or drops it.</summary>
    public async Task<Refusal?> ReviewAsync(Guid org, Guid id, CloudOperationKind kind, bool apply, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, org, ct);
        if (await FindAsync(org, id, kind, ct) is not { } job) return Unknown;
        if (apply && (await connections.FindAsync(db, org, job.ConnectionId, ct))?.ScopeHash != job.ScopeHash)
            return Changed("The cloud connection changed. Discard this preview and request a new one.");
        var status = apply ? CloudOperationStatus.ApplyQueued : CloudOperationStatus.Discarded;
        var updated = await db.CloudOperations.Where(row => row.OrganizationId == org && row.Id == id && row.Status == CloudOperationStatus.ReadyToApply).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, status)
            .SetProperty(row => row.ActiveTarget, row => apply ? row.ActiveTarget : null)
            .SetProperty(row => row.Plan, row => apply ? row.Plan : null)
            .SetProperty(row => row.CompletedUtc, row => apply ? null : clock.GetUtcNow().UtcDateTime), ct);
        if (updated == 0) return Refusal.Conflict(NotWaiting, "This preview is not waiting for a review.");
        if (!apply) await ForgetNameAsync(job, ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    /// <summary>Stops a failed creation and frees the environment, unless it was ready before. Packboat leaves what Azure already created where it is.</summary>
    public async Task<Refusal?> AbandonAsync(Guid org, Guid id, CloudOperationKind kind, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, org, ct);
        if (await FindAsync(org, id, kind, ct) is not { } failed) return Unknown;
        if (failed.Status != CloudOperationStatus.Failed || await IsReplacedAsync(failed, ct)) return Changed("Only the last failed attempt can be stopped.");
        // Earlier failed attempts end with it.
        await db.CloudOperations.Where(row => row.OrganizationId == org && row.Target == failed.Target && row.Status == CloudOperationStatus.Failed)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, CloudOperationStatus.Discarded), ct);
        if (kind == CloudOperationKind.Environment)
        {
            var environment = AzureEnvironment.TargetId(PortalJson.Decode<EnvironmentProvisionInput>(failed.Input).EnvironmentId);
            await db.ServiceEnvironments.Where(row => row.OrganizationId == org && row.ExecutionTargetId == environment &&
                    !db.CloudOperations.Any(done => done.OrganizationId == org && done.Target == failed.Target && done.Status == CloudOperationStatus.Succeeded))
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExecutionTargetId, (string?)null)
                    .SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedUtc, clock.GetUtcNow().UtcDateTime), ct);
        }
        await ForgetNameAsync(failed, ct);
        await transaction.CommitAsync(ct);
        return null;
    }

    /// <summary>The environment with this title, or the ID that it is going to have.</summary>
    // Derived from the name, so trying again after a failure continues with what Azure already created.
    // An environment that was renamed keeps its ID. Skip it when someone reuses the old name.
    public async Task<(Guid Id, ServiceEnvironment? Existing)> IdentifyAsync(Guid org, string title, CancellationToken ct)
    {
        var nameKey = title.ToUpperInvariant();
        if (await db.ServiceEnvironments.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == org && row.NameKey == nameKey, ct) is { } existing) return (existing.Id, existing);
        for (var attempt = 0; ; attempt++)
        {
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{org:N}/{nameKey}/{attempt}")).AsSpan(0, 16));
            if (!await db.ServiceEnvironments.AnyAsync(row => row.OrganizationId == org && row.Id == id, ct)) return (id, null);
        }
    }

    /// <summary>Everything that was asked for this environment.</summary>
    public IQueryable<CloudOperation> Attempts(Guid org, Guid environment)
    {
        var target = Target(org, environment);
        return db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Environment && row.Target == target);
    }

    // Environment IDs are only unique within an organization.
    public static string Target(Guid org, Guid environment) => $"{org:N}/{AzureEnvironment.TargetId(environment)}";

    // The environment is the target, whichever connection creates it. The unique index then allows one active request for it.
    private async Task<(Guid? Operation, Refusal? Refusal)> QueueEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, CloudRequester requester, CancellationToken ct)
    {
        var (org, id) = (connection.OrganizationId, input.EnvironmentId);
        // A failed attempt may have created the network of the server already, and Packboat never deletes anything from an environment.
        if (!input.Postgres && (await Attempts(org, id).Where(row => row.Error != null && row.Result != null).Select(row => row.Input).ToListAsync(ct))
            .Exists(attempt => PortalJson.Decode<EnvironmentProvisionInput>(attempt).Postgres))
            return (null, Refusal.Conflict("postgres-started", "An earlier attempt already started on a PostgreSQL server for this environment. Keep it, or choose another name."));
        if (requester.Name is { } name && !await db.ShortNames.AnyAsync(row => row.OrganizationId == org && row.Kind == NamedKind.Environment && row.TargetId == id, ct))
            db.ShortNames.Add(new() { OrganizationId = org, Kind = NamedKind.Environment, TargetId = id, Name = name });
        return await QueueAsync(connection, CloudOperationKind.Environment, Target(org, id), input, requester, ct);
    }

    // Otherwise somebody could remove the connection, or drop an earlier attempt and its name, between looking and asking.
    private async Task<(Guid? Operation, Refusal? Refusal)> InTurnAsync(Guid org, Func<Task<(Guid? Operation, Refusal? Refusal)>> ask, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, org, ct);
        var asked = await ask();
        if (asked.Refusal is null) await transaction.CommitAsync(ct);
        return asked;
    }

    private Task<(Guid? Operation, Refusal? Refusal)> QueueAsync<T>(CloudConnection connection, CloudOperationKind kind, string target, T input, CloudRequester requester, CancellationToken ct, Guid? id = null) =>
        CloudEndpoints.QueueOperationAsync(db, connection, kind, CloudOperationStatus.PreviewQueued, target, input, requester.Actor, clock, ct, id, requester.Approved);

    private Task<CloudOperation?> FindAsync(Guid org, Guid id, CloudOperationKind kind, CancellationToken ct) =>
        db.CloudOperations.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == org && row.Id == id && row.Kind == kind, ct);

    private Task<bool> IsReplacedAsync(CloudOperation operation, CancellationToken ct) =>
        db.CloudOperations.AnyAsync(row => row.OrganizationId == operation.OrganizationId && row.Target == operation.Target &&
            row.RequestedUtc > operation.RequestedUtc && row.Status != CloudOperationStatus.Discarded, ct);

    // Nothing has this name now, so something else may get it. An environment that was ready or that is being created keeps it.
    private async Task ForgetNameAsync(CloudOperation dropped, CancellationToken ct)
    {
        var org = dropped.OrganizationId;
        if (dropped.Kind == CloudOperationKind.Registry)
        {
            var name = db.ShortNames.Where(row => row.OrganizationId == org && row.Kind == NamedKind.Registry && row.TargetId == dropped.Id);
            // A no to the plan for another attempt doesn't give up on the one that failed.
            if (await db.CloudOperations.Where(row => row.OrganizationId == org && row.Target == dropped.Target && row.Status == CloudOperationStatus.Failed)
                .OrderByDescending(row => row.RequestedUtc).Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct) is { } failed)
                await name.ExecuteUpdateAsync(set => set.SetProperty(row => row.TargetId, failed), ct);
            else await name.ExecuteDeleteAsync(ct);
            return;
        }
        var id = PortalJson.Decode<EnvironmentProvisionInput>(dropped.Input).EnvironmentId;
        if (await db.ServiceEnvironments.AnyAsync(row => row.OrganizationId == org && row.Id == id && row.ExecutionTargetId != null, ct)) return;
        await db.ShortNames.Where(row => row.OrganizationId == org && row.Kind == NamedKind.Environment && row.TargetId == id).ExecuteDeleteAsync(ct);
    }
}
