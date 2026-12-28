using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class CloudEndpoints
{
    public static void MapCloudEnvironments(this RouteGroupBuilder workspace)
    {
        var cloud = workspace.MapGroup("/environment-provisioning");
        cloud.MapGet("", ReadEnvironmentsAsync);
        cloud.MapPost("", RequestEnvironmentAsync);
        cloud.MapPost("/{id:guid}/apply", (Guid org, Guid id, CloudConnections connections, PortalDb db, CancellationToken ct) =>
            ReviewAsync(org, id, CloudOperationKind.Environment, true, connections, db, ct));
        cloud.MapPost("/{id:guid}/discard", (Guid org, Guid id, CloudConnections connections, PortalDb db, CancellationToken ct) =>
            ReviewAsync(org, id, CloudOperationKind.Environment, false, connections, db, ct));
        cloud.MapPost("/{id:guid}/retry", RetryEnvironmentAsync);
        cloud.MapPost("/{id:guid}/abandon", AbandonEnvironmentAsync);
        cloud.MapPost("/{id:guid}/postgres", AddPostgresAsync);
    }

    private static async Task<IResult> ReadEnvironmentsAsync(Guid org, PortalDb db, CloudConnections connections, IConfiguration configuration, CancellationToken ct)
    {
        var allowed = (await connections.ForOrganizationAsync(db, org, ct)).ToDictionary(connection => connection.Id);
        var operations = await Operations(db, org, CloudOperationKind.Environment)
            .Where(row => row.Status != CloudOperationStatus.Discarded).Take(50).ToListAsync(ct);
        var environments = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org)
            .OrderBy(row => row.NameKey).Select(row => new { row.Id, row.Name, row.ExecutionTargetId }).ToListAsync(ct);
        // An environment that is ready stays ready while its database server is on its way.
        var ready = operations.Where(row => row.Status == CloudOperationStatus.Succeeded).ToLookup(row => row.Target, row => row.RequestedUtc);
        return Results.Ok(new
        {
            Connections = allowed.Values.Select(connection => new
            {
                connection.Id, connection.Name, connection.Scope.Account, connection.Scope.Group, connection.Scope.Region
            }),
            // Only an installation on one server has the packboat command, and only that one makes these backups.
            OneServer = configuration["Portal:BackupStatus"] is not null,
            Unassigned = environments.Where(row => row.ExecutionTargetId is null).Select(row => row.Name),
            Operations = operations.Select(job =>
            {
                var input = PortalJson.Decode<EnvironmentProvisionInput>(job.Input);
                var connection = allowed.GetValueOrDefault(job.ConnectionId);
                var changed = connection?.ScopeHash != job.ScopeHash;
                var created = job.Status == CloudOperationStatus.Succeeded && job.Result is not null ? PortalJson.Decode<AzureEnvironment>(job.Result) : null;
                return new
                {
                    job.Id, job.Actor, job.RequestedUtc, job.CompletedUtc, Status = job.Status.ToString(), job.Error, input.EnvironmentId,
                    Name = environments.Find(row => row.Id == input.EnvironmentId)?.Name ?? input.Name,
                    job.ConnectionId, ScopeChanged = changed, input.Postgres, Adds = input.Postgres && ready[job.Target].Any(done => done < job.RequestedUtc),
                    Description = changed ? null : connection!.Scope.EnvironmentTarget(input.Name, input.EnvironmentId).Description,
                    Resources = job.Status == CloudOperationStatus.ReadyToApply && job.Result is not null
                        ? PortalJson.Decode<CloudPreview>(job.Result).NewResources : null,
                    created?.Domain, Files = created?.StorageAccount is not null, CanAddPostgres = !input.Postgres && created?.StorageAccount is not null
                };
            })
        });
    }

    private static async Task<IResult> RequestEnvironmentAsync(Guid org, EnvironmentRequest request, HttpContext http, CloudConnections connections,
        PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var connection = await connections.FindAsync(db, org, request.ConnectionId, ct);
        if (connection is null) return Results.NotFound();
        var name = request.Name?.Trim();
        if (name is not { Length: > 0 and <= 120 } || name.Any(char.IsControl))
            return Results.BadRequest(new { error = "Enter an environment name of up to 120 characters." });
        var nameKey = name.ToUpperInvariant();
        var existing = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org && row.NameKey == nameKey)
            .Select(row => new { row.Id, row.Name, row.ExecutionTargetId }).SingleOrDefaultAsync(ct);
        if (existing?.ExecutionTargetId is not null) return Conflict("This environment already runs somewhere, or its creation has started. Choose another name.");
        var id = existing?.Id ?? await NewEnvironmentIdAsync(db, org, nameKey, ct);
        var target = Target(org, id);
        // An earlier attempt decides the Azure names, also when the environment was renamed since.
        var earlier = await db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Environment &&
            row.Target == target).OrderBy(row => row.RequestedUtc).Select(row => new { row.Input, Started = row.Error != null && row.Result != null }).ToListAsync(ct);
        // A failed attempt may have created the network of the server already, and Packboat never deletes anything from an environment.
        if (!request.Postgres && earlier.Any(attempt => attempt.Started && PortalJson.Decode<EnvironmentProvisionInput>(attempt.Input).Postgres))
            return Conflict("An earlier attempt already started on a PostgreSQL server for this environment. Keep it, or choose another name.");
        var input = earlier.Count > 0 ? PortalJson.Decode<EnvironmentProvisionInput>(earlier[0].Input) : new(existing?.Name ?? name, id);
        return await QueueEnvironmentAsync(db, connection, input with { Postgres = request.Postgres }, http, clock, ct);
    }

    /// <summary>Plans a PostgreSQL server for an environment that is ready.</summary>
    private static async Task<IResult> AddPostgresAsync(Guid org, Guid id, HttpContext http, CloudConnections connections,
        PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var ready = await Operations(db, org, CloudOperationKind.Environment).SingleOrDefaultAsync(row => row.Id == id, ct);
        if (ready is null || await connections.FindAsync(db, org, ready.ConnectionId, ct) is not { } connection) return Results.NotFound();
        var input = PortalJson.Decode<EnvironmentProvisionInput>(ready.Input);
        if (ready.Status != CloudOperationStatus.Succeeded || input.Postgres || await IsReplacedAsync(db, ready, ct))
            return Conflict("This environment changed. Refresh and try again.");
        if (connection.ScopeHash != ready.ScopeHash) return Conflict("The Azure connection changed after this environment was created.");
        // Its network would have to change, and Packboat never changes what exists.
        if (ready.Result is null || PortalJson.Decode<AzureEnvironment>(ready.Result).StorageAccount is null)
            return Conflict("This environment was created before Packboat had databases in Azure. Create a new environment.");
        return await QueueEnvironmentAsync(db, connection, input with { Postgres = true }, http, clock, ct);
    }

    private static async Task<IResult> RetryEnvironmentAsync(Guid org, Guid id, HttpContext http, CloudConnections connections,
        PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var failed = await Operations(db, org, CloudOperationKind.Environment).SingleOrDefaultAsync(row => row.Id == id, ct);
        if (failed is null || await connections.FindAsync(db, org, failed.ConnectionId, ct) is not { } connection) return Results.NotFound();
        if (failed.Status != CloudOperationStatus.Failed || await IsReplacedAsync(db, failed, ct))
            return Conflict("Only the last failed attempt can be repeated.");
        return await QueueEnvironmentAsync(db, connection, PortalJson.Decode<EnvironmentProvisionInput>(failed.Input), http, clock, ct);
    }

    /// <summary>Stops a failed creation and frees the environment, unless it was ready before. Packboat leaves what Azure already created where it is.</summary>
    private static async Task<IResult> AbandonEnvironmentAsync(Guid org, Guid id, PortalDb db, CancellationToken ct)
    {
        var failed = await Operations(db, org, CloudOperationKind.Environment).SingleOrDefaultAsync(row => row.Id == id, ct);
        if (failed is null) return Results.NotFound();
        if (failed.Status != CloudOperationStatus.Failed || await IsReplacedAsync(db, failed, ct))
            return Conflict("Only the last failed attempt can be stopped.");
        var environment = AzureEnvironment.TargetId(PortalJson.Decode<EnvironmentProvisionInput>(failed.Input).EnvironmentId);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.CloudOperations.Where(row => row.OrganizationId == org && row.Target == failed.Target && row.Status == CloudOperationStatus.Failed)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, CloudOperationStatus.Discarded), ct);
        await db.ServiceEnvironments.Where(row => row.OrganizationId == org && row.ExecutionTargetId == environment &&
                !db.CloudOperations.Any(done => done.OrganizationId == org && done.Target == failed.Target && done.Status == CloudOperationStatus.Succeeded))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExecutionTargetId, (string?)null)
                .SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedUtc, DateTime.UtcNow), ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted(value: new { Id = id });
    }

    private static Task<bool> IsReplacedAsync(PortalDb db, CloudOperation operation, CancellationToken ct) =>
        db.CloudOperations.AnyAsync(row => row.OrganizationId == operation.OrganizationId && row.Target == operation.Target &&
            row.RequestedUtc > operation.RequestedUtc && row.Status != CloudOperationStatus.Discarded, ct);

    // The environment is the target, whichever connection creates it. The unique index then allows one active request for it.
    private static Task<IResult> QueueEnvironmentAsync(PortalDb db, CloudConnection connection, EnvironmentProvisionInput input,
        HttpContext http, TimeProvider clock, CancellationToken ct) =>
        QueueAsync(db, connection, CloudOperationKind.Environment, CloudOperationStatus.PreviewQueued,
            Target(connection.OrganizationId, input.EnvironmentId), input, http, clock, ct);

    // Environment IDs are only unique within an organization.
    internal static string Target(Guid org, Guid environment) => $"{org:N}/{AzureEnvironment.TargetId(environment)}";

    // Derived from the name, so trying again after a failure continues with what Azure already created.
    // An environment that was renamed keeps its ID. Skip it when someone reuses the old name.
    private static async Task<Guid> NewEnvironmentIdAsync(PortalDb db, Guid org, string nameKey, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{org:N}/{nameKey}/{attempt}")).AsSpan(0, 16));
            if (!await db.ServiceEnvironments.AnyAsync(row => row.OrganizationId == org && row.Id == id, ct)) return id;
        }
    }

    private sealed record EnvironmentRequest(Guid ConnectionId, string? Name, bool Postgres = false);
}
