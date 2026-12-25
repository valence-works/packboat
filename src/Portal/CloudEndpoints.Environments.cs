using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class CloudEndpoints
{
    public static void MapCloudEnvironments(this RouteGroupBuilder workspace)
    {
        var cloud = workspace.MapGroup("/environment-provisioning").AddEndpointFilter(NoStoreAsync);
        cloud.MapGet("", ReadEnvironmentsAsync);
        cloud.MapPost("", RequestEnvironmentAsync);
        cloud.MapPost("/{id:guid}/apply", (Guid org, Guid id, CloudConnections connections, PortalDb db, CancellationToken ct) =>
            ReviewAsync(org, id, CloudOperationKind.Environment, true, connections, db, ct));
        cloud.MapPost("/{id:guid}/discard", (Guid org, Guid id, CloudConnections connections, PortalDb db, CancellationToken ct) =>
            ReviewAsync(org, id, CloudOperationKind.Environment, false, connections, db, ct));
    }

    private static async Task<IResult> ReadEnvironmentsAsync(Guid org, PortalDb db, CloudConnections connections, CancellationToken ct)
    {
        var allowed = connections.ForOrganization(org).ToDictionary(connection => connection.Id);
        var operations = await Operations(db, org, CloudOperationKind.Environment).Take(50).ToListAsync(ct);
        var unassigned = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org && row.ExecutionTargetId == null)
            .OrderBy(row => row.NameKey).Select(row => row.Name).ToListAsync(ct);
        return Results.Ok(new
        {
            Connections = allowed.Values.Select(connection => new
            {
                connection.Id, connection.Name, connection.Scope.Account, connection.Scope.Group, connection.Scope.Region
            }),
            Unassigned = unassigned,
            Operations = operations.Select(job =>
            {
                var input = PortalJson.Decode<EnvironmentProvisionInput>(job.Input);
                var connection = allowed.GetValueOrDefault(job.ConnectionId);
                var changed = connection?.ScopeHash != job.ScopeHash;
                return new
                {
                    job.Id, job.Actor, job.RequestedUtc, job.CompletedUtc, Status = job.Status.ToString(), job.Error, input.Name, input.EnvironmentId,
                    job.ConnectionId, ScopeChanged = changed,
                    Description = changed ? null : connection!.Scope.EnvironmentTarget(input.Name, input.EnvironmentId).Description,
                    Resources = job.Status == CloudOperationStatus.ReadyToApply && job.Result is not null
                        ? PortalJson.Decode<CloudPreview>(job.Result).NewResources : null,
                    Domain = job.Status == CloudOperationStatus.Succeeded && job.Result is not null
                        ? PortalJson.Decode<AzureEnvironment>(job.Result).Domain : null
                };
            })
        });
    }

    private static async Task<IResult> RequestEnvironmentAsync(Guid org, EnvironmentRequest request, HttpContext http, CloudConnections connections,
        PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var connection = connections.Find(org, request.ConnectionId);
        if (connection is null) return Results.NotFound();
        var name = request.Name?.Trim();
        if (name is not { Length: > 0 and <= 60 } || name.Any(char.IsControl))
            return Results.BadRequest(new { error = "Enter an environment name of up to 60 characters." });
        var nameKey = name.ToUpperInvariant();
        var existing = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org && row.NameKey == nameKey)
            .Select(row => new { row.Id, row.Name, row.ExecutionTargetId }).SingleOrDefaultAsync(ct);
        if (existing?.ExecutionTargetId is not null) return Conflict("This environment already runs somewhere. Choose another name.");
        var id = existing?.Id ?? await NewEnvironmentIdAsync(db, org, nameKey, ct);
        var input = new EnvironmentProvisionInput(existing?.Name ?? name, id);
        // The same environment can only be prepared once at a time, whichever connection it uses.
        var active = await db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Environment &&
            row.ActiveTarget != null).Select(row => row.Input).ToListAsync(ct);
        if (active.Any(row => PortalJson.Decode<EnvironmentProvisionInput>(row).EnvironmentId == id))
            return Conflict("A request for this environment is already active.");
        return await QueueAsync(db, connection, CloudOperationKind.Environment, CloudOperationStatus.PreviewQueued,
            connection.Scope.EnvironmentTarget(input.Name, id).Id, input, http, clock, ct);
    }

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

    private sealed record EnvironmentRequest(Guid ConnectionId, string? Name);
}
