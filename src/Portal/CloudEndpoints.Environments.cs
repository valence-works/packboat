using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class CloudEndpoints
{
    public static void MapCloudEnvironments(this RouteGroupBuilder workspace)
    {
        workspace.MapGet("/environment-provisioning", ReadEnvironmentsAsync);
    }

    private static async Task<IResult> ReadEnvironmentsAsync(Guid org, PortalDb db, CloudConnections connections, IConfiguration configuration, CancellationToken ct)
    {
        var allowed = (await connections.ForOrganizationAsync(db, org, ct)).ToDictionary(connection => connection.Id);
        var operations = await Operations(db, org, CloudOperationKind.Environment)
            .Where(row => row.Status != CloudOperationStatus.Discarded).Take(50).ToListAsync(ct);
        var environments = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org)
            .OrderBy(row => row.NameKey).Select(row => new { row.Id, row.Name, row.ExecutionTargetId }).ToListAsync(ct);
        var names = await Names.ReadPlannedAsync(db, org, NamedKind.Environment, ct);
        var places = (await Names.ReadConnectionsAsync(db, org, allowed.Values, ct)).ToDictionary(row => row.Id, row => row.Name);
        // An environment that is ready stays ready while its database server is on its way.
        var ready = operations.Where(row => row.Status == CloudOperationStatus.Succeeded).ToLookup(row => row.Target, row => row.RequestedUtc);
        return Results.Ok(new
        {
            Connections = allowed.Values.Select(connection => new
            {
                connection.Id, ShortName = places[connection.Id], connection.Name, connection.Scope.Account, connection.Scope.Group, connection.Scope.Region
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
                    job.Id, job.Actor, job.RequestedUtc, job.CompletedUtc, Status = job.Status.ToString(), job.Error, input.EnvironmentId, ShortName = names.GetValueOrDefault(input.EnvironmentId),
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
}
