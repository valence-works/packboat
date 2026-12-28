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
        cloud.MapPost("/{id:guid}/apply", (Guid org, Guid id, CloudRequests requests, CancellationToken ct) => ReviewAsync(org, id, CloudOperationKind.Environment, true, requests, ct));
        cloud.MapPost("/{id:guid}/discard", (Guid org, Guid id, CloudRequests requests, CancellationToken ct) => ReviewAsync(org, id, CloudOperationKind.Environment, false, requests, ct));
        cloud.MapPost("/{id:guid}/retry", async (Guid org, Guid id, HttpContext http, CloudRequests requests, CancellationToken ct) =>
            Queued(await requests.RetryEnvironmentAsync(org, id, new(Actor(http)), ct)));
        cloud.MapPost("/{id:guid}/abandon", async (Guid org, Guid id, CloudRequests requests, CancellationToken ct) =>
            await requests.AbandonAsync(org, id, CloudOperationKind.Environment, ct) is { } refusal ? refusal.AsError() : Results.Accepted(value: new { Id = id }));
        cloud.MapPost("/{id:guid}/postgres", async (Guid org, Guid id, HttpContext http, CloudRequests requests, CancellationToken ct) =>
            Queued(await requests.AddPostgresAsync(org, id, new(Actor(http)), ct)));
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

    private static async Task<IResult> RequestEnvironmentAsync(Guid org, EnvironmentRequest request, HttpContext http, CloudRequests requests, CancellationToken ct) =>
        Queued(await requests.CreateEnvironmentAsync(org, request.ConnectionId, request.Name, request.Postgres, new(Actor(http)), ct));

    private sealed record EnvironmentRequest(Guid ConnectionId, string? Name, bool Postgres = false);
}
