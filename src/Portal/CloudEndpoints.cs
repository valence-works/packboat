using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class CloudEndpoints
{
    public static void MapCloudRegistries(this RouteGroupBuilder workspace)
    {
        var cloud = workspace.MapGroup("/registry-provisioning");
        cloud.MapGet("", ReadRegistriesAsync);
        cloud.MapPost("", RequestRegistryAsync);
        cloud.MapPost("/{id:guid}/apply", (Guid org, Guid id, CloudRequests requests, CancellationToken ct) => ReviewAsync(org, id, CloudOperationKind.Registry, true, requests, ct));
        cloud.MapPost("/{id:guid}/discard", (Guid org, Guid id, CloudRequests requests, CancellationToken ct) => ReviewAsync(org, id, CloudOperationKind.Registry, false, requests, ct));
    }

    public static void MapDeployments(this RouteGroupBuilder project)
    {
        var deployments = project.MapGroup("/deployments").RequirePermission(Permission.InfrastructureManage);
        deployments.MapGet("", ReadDeploymentsAsync);
        deployments.MapPost("/review", ReviewDeploymentAsync);
        deployments.MapPost("", RequestDeploymentAsync);
        deployments.MapPost("/registration/review", ReviewRegistrationAsync);
        deployments.MapPost("/registration", ConfirmRegistrationAsync);
    }

    private static async Task<IResult> ReadRegistriesAsync(Guid org, Guid? resource, PortalDb db, CloudConnections connections, CancellationToken ct)
    {
        var allowed = (await connections.ForOrganizationAsync(db, org, ct)).ToDictionary(connection => connection.Id);
        var query = Operations(db, org, CloudOperationKind.Registry);
        if (resource is not null) query = query.Where(job => job.Id == resource);
        var operations = await query.Take(50).ToListAsync(ct);
        var readyIds = operations.Where(job => job.Status == CloudOperationStatus.Succeeded).Select(job => job.Id).ToArray();
        var resources = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == org && readyIds.Contains(row.Id))
            .ToListAsync(ct);
        return Results.Ok(new
        {
            Connections = allowed.Values.Select(connection => new
            {
                connection.Id, connection.Name, connection.Provider, connection.Scope.Account, connection.Scope.Group,
                connection.Scope.Region, App = connection.Scope.DeploymentTarget?.Name
            }),
            Operations = operations.Select(job =>
            {
                var input = PortalJson.Decode<RegistryProvisionInput>(job.Input);
                var target = allowed.GetValueOrDefault(job.ConnectionId)?.Scope.RegistryTarget(input.RegistryName);
                var changed = allowed.GetValueOrDefault(job.ConnectionId)?.ScopeHash != job.ScopeHash;
                return new
                {
                    job.Id, job.ConnectionId, job.Target, Status = job.Status.ToString(), job.Error, job.Actor,
                    Input = input, ScopeChanged = changed, Description = changed ? null : target?.Description, Host = changed ? null : target?.Host,
                    Preview = job.Status == CloudOperationStatus.ReadyToApply && job.Result is not null ? PortalJson.Decode<CloudPreview>(job.Result) : null,
                    Resource = resources.Find(row => row.Id == job.Id) is { } resource ? WorkspaceEndpoints.PublicResource(resource) : null
                };
            })
        });
    }

    private static async Task<IResult> RequestRegistryAsync(Guid org, RegistryRequest request, HttpContext http, CloudRequests requests, CancellationToken ct) =>
        Queued(await requests.CreateRegistryAsync(org, request.ConnectionId, request.Name, request.RegistryName, new(Actor(http)), ct));

    private static async Task<IResult> ReviewAsync(Guid org, Guid id, CloudOperationKind kind, bool apply, CloudRequests requests, CancellationToken ct) =>
        await requests.ReviewAsync(org, id, kind, apply, ct) is { } refusal ? refusal.AsError() : Results.Accepted(value: new { Id = id });

    private static async Task<CloudConnection?> DeploymentConnectionAsync(ImageProject project, CloudConnections connections, PortalDb db, CancellationToken ct)
    {
        var connectionId = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId &&
            row.Id == project.RegistryId && row.Kind == ResourceKind.Registry).Select(row => row.CloudConnectionId).SingleOrDefaultAsync(ct);
        return connectionId is { } id ? await connections.FindAsync(db, project.OrganizationId, id, ct) : null;
    }

    private static async Task<IResult> QueueAsync<T>(PortalDb db, CloudConnection connection, CloudOperationKind kind,
        CloudOperationStatus status, string target, T input, HttpContext http, TimeProvider clock, CancellationToken ct, Guid? id = null) =>
        Queued(await QueueOperationAsync(db, connection, kind, status, target, input, Actor(http), clock, ct, id));

    private static IResult Queued((Guid? Operation, Refusal? Refusal) queued) => queued.Refusal?.AsError() ?? Results.Accepted(value: new { Id = queued.Operation });

    private static string Actor(HttpContext http) => OrganizationAccess.DisplayName(http.User) ?? "Organization owner";

    /// <param name="id">Lets a sender ask for the same thing twice and get the same operation.</param>
    /// <param name="approved">Whether the worker creates what it planned without asking.</param>
    internal static async Task<(Guid? Operation, Refusal? Refusal)> QueueOperationAsync<T>(PortalDb db, CloudConnection connection, CloudOperationKind kind,
        CloudOperationStatus status, string target, T input, string actor, TimeProvider clock, CancellationToken ct, Guid? id = null, bool approved = false)
    {
        var operation = new CloudOperation
        {
            Id = id ?? Guid.NewGuid(), OrganizationId = connection.OrganizationId, ConnectionId = connection.Id, ScopeHash = connection.ScopeHash,
            Kind = kind, Status = status, Target = target, ActiveTarget = target.ToLowerInvariant(), Input = PortalJson.Encode(input),
            Actor = actor, Approved = approved, RequestedUtc = clock.GetUtcNow().UtcDateTime
        };
        db.CloudOperations.Add(operation);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || error.InnerException is
            SqlException { Number: 2601 or 2627 } or SqliteException { SqliteExtendedErrorCode: 2067 or 1555 })
        {
            if (id.HasValue && await MatchesStoredAsync(db, operation, ct)) return (operation.Id, null);
            return (null, Refusal.Conflict(AzureDeployments.Busy, "A request for this resource is already active."));
        }
        return (operation.Id, null);
    }

    internal static IQueryable<CloudOperation> Operations(PortalDb db, Guid org, CloudOperationKind kind) =>
        db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == org && row.Kind == kind).OrderByDescending(row => row.RequestedUtc);

    private static IResult Conflict(string message) => Results.Conflict(new { error = message });
    private sealed record RegistryRequest(Guid ConnectionId, string? Name, string? RegistryName);
    private sealed record DeployRequest(Guid ConnectionId, Guid PublicationId, string? Image);
}
