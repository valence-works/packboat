using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Creates environments and registries in Azure. A script can ask for the same thing again, because that changes nothing or goes on where it stopped.</summary>
internal static class Creating
{
    private const int History = 100;

    public static void MapCreating(this IEndpointRouteBuilder api)
    {
        api.MapPost("/environments", CreateEnvironmentAsync).WithTags("Environments").RequirePermission(Permission.InfrastructureManage)
            .WithSummary("Creates an environment in Azure, or adds a PostgreSQL server to one. Follow the change in the answer").Creates();
        api.MapPost("/azure-registries", CreateRegistryAsync).WithTags("Registries").RequirePermission(Permission.InfrastructureManage)
            .WithSummary("Creates a registry in Azure. Follow the change in the answer").Creates();

        var changes = api.MapGroup("/infrastructure-changes").WithTags("Infrastructure changes");
        changes.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await DescribeAsync(http, await Changes(http, db).OrderByDescending(row => row.RequestedUtc).Take(History).ToListAsync(ct), ct)))
            .RequirePermission(Permission.InfrastructureRead).WithSummary($"Lists the last {History} environments and registries that somebody asked for, newest first").Produces<InfrastructureChange[]>();
        changes.MapGet("/{change:guid}", async (Guid change, HttpContext http, PortalDb db, CancellationToken ct) => await FindAsync(http, db, change, ct) is { } row ? Results.Ok(row) : Unknown(change).AsResult())
            .RequirePermission(Permission.InfrastructureRead).WithSummary("Shows how far a change is, and what Azure is going to create").Produces<InfrastructureChange>().Refuses(StatusCodes.Status404NotFound);
        changes.MapPost("/{change:guid}/approve", ApproveAsync).RequirePermission(Permission.InfrastructureManage)
            .WithSummary("Says yes to a plan. Azure then creates it").Produces<InfrastructureChange>(StatusCodes.Status202Accepted)
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        changes.MapPost("/{change:guid}/discard", DiscardAsync).RequirePermission(Permission.InfrastructureManage)
            .WithSummary("Says no to a plan, or gives up after a failure. Azure keeps what it already created").Produces<InfrastructureChange>()
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static void Creates(this RouteHandlerBuilder address) => address.Produces<InfrastructureChange>().Produces<InfrastructureChange>(StatusCodes.Status202Accepted)
        .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

    private static async Task<IResult> CreateEnvironmentAsync(CreateEnvironment input, HttpContext http, PortalDb db, CloudRequests requests, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        var (connection, refusal) = await CheckAsync(http, input.Name, input.Connection);
        if (connection is null) return refusal!.AsResult();

        // Everything that exists gets its short name here. One that is only planned has its own from the request.
        await http.NamesAsync(NamedKind.Environment);
        var named = await db.ShortNames.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == NamedKind.Environment).ToListAsync(ct);
        var title = input.Title ?? input.Name;
        var id = named.Find(row => row.Name == input.Name)?.TargetId;
        if (id is null)
        {
            id = (await requests.IdentifyAsync(organization, title.Trim(), ct)).Id;
            if (named.Find(row => row.TargetId == id) is { } other) return Refusal.Conflict("title-taken", $"The environment {other.Name} is already called {title}.").AsResult();
        }

        var attempts = await requests.Attempts(organization, id.Value).Where(row => row.Status != CloudOperationStatus.Discarded).OrderByDescending(row => row.RequestedUtc).ToListAsync(ct);
        var requester = new CloudRequester(http.Caller().Name, input.Approve, input.Name);
        if (attempts is not [var last, ..]) return await FollowAsync(await requests.CreateEnvironmentAsync(organization, connection.Id, title, input.Postgres, requester, ct), http, db, ct);

        if (last.ConnectionId != connection.Id) return OtherConnection(input.Name);
        // Somebody asked for it in the portal, where it gets no short name before it exists.
        if (!named.Exists(row => row.TargetId == id))
        {
            db.ShortNames.Add(new() { OrganizationId = organization, Kind = NamedKind.Environment, TargetId = id.Value, Name = input.Name });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return Refusal.Conflict(AzureDeployments.Busy, $"Somebody else asked for {input.Name} at the same moment. Try again.").AsResult(); }
        }
        if (attempts.Find(row => row.Status == CloudOperationStatus.Succeeded) is { } ready && (!input.Postgres || HasPostgres(ready))) return Results.Ok(await DescribeAsync(http, ready, ct));
        return last.Status switch
        {
            CloudOperationStatus.Succeeded => await FollowAsync(await requests.AddPostgresAsync(organization, last.Id, requester, ct), http, db, ct),
            CloudOperationStatus.Failed => await FollowAsync(await requests.RetryEnvironmentAsync(organization, last.Id, requester, ct, input.Postgres), http, db, ct),
            _ when input.Postgres && !HasPostgres(last) => Refusal.Conflict(AzureDeployments.Busy, $"{input.Name} is on its way without a PostgreSQL server. Ask again when it is ready.").AsResult(),
            // Whoever says yes here didn't ask for the server and its bill.
            _ when input.Approve && !input.Postgres && !last.Approved && last.Status != CloudOperationStatus.ApplyQueued && HasPostgres(last) =>
                Refusal.Conflict("other-plan", $"The plan for {input.Name} also has a PostgreSQL server. Ask for that too, or approve or discard the plan itself: {last.Id}.").AsResult(),
            _ => await JoinAsync(last, input.Approve, requests, http, db, ct)
        };

        static bool HasPostgres(CloudOperation row) => PortalJson.Decode<EnvironmentProvisionInput>(row.Input).Postgres;
    }

    private static async Task<IResult> CreateRegistryAsync(CreateRegistry input, HttpContext http, PortalDb db, CloudConnections connections, CloudRequests requests, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        var (connection, refusal) = await CheckAsync(http, input.Name, input.Connection);
        if (connection is null) return refusal!.AsResult();

        await http.NamesAsync(NamedKind.Registry);
        var id = await db.ShortNames.Where(row => row.OrganizationId == organization && row.Kind == NamedKind.Registry && row.Name == input.Name).Select(row => (Guid?)row.TargetId).SingleOrDefaultAsync(ct);
        var last = id is null ? null : await db.CloudOperations.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == id && row.Kind == CloudOperationKind.Registry, ct);
        if (id is not null && last is null) return Refusal.Conflict("name-taken", $"{input.Name} is a registry that Packboat didn't create. Choose another name.").AsResult();
        var requested = last is null ? null : PortalJson.Decode<RegistryProvisionInput>(last.Input);
        if (last is not null && last.Status != CloudOperationStatus.Failed)
        {
            if (last.ConnectionId != connection.Id) return OtherConnection(input.Name);
            if (input.AzureName is not null && input.AzureName != requested!.RegistryName) return Refusal.Conflict("name-taken", $"The registry {input.Name} is called {requested.RegistryName} in Azure.").AsResult();
            return last.Status == CloudOperationStatus.Succeeded ? Results.Ok(await DescribeAsync(http, last, ct)) : await JoinAsync(last, input.Approve, requests, http, db, ct);
        }
        return await FollowAsync(await requests.CreateRegistryAsync(organization, connection.Id, input.Title ?? requested?.Name ?? input.Name, input.AzureName ?? requested?.RegistryName ?? AzureName(organization, input.Name),
            new(http.Caller().Name, input.Approve, input.Name), ct), http, db, ct);
    }

    // The whole world shares these names, so a short one is taken already.
    private static string AzureName(Guid organization, string name)
    {
        var letters = name.Replace("-", "");
        return letters[..Math.Min(letters.Length, 40)] + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{organization:N}/{name}")))[..8];
    }

    private static async Task<(Named? Connection, Refusal? Refusal)> CheckAsync(HttpContext http, string? name, string? connection)
    {
        if (name is null || !ShortName.IsValid(name)) return (null, PublicApi.InvalidName);
        return (await http.NamesAsync(NamedKind.Connection)).Find(row => row.Name == connection) is { } found ? (found, null)
            : (null, new(StatusCodes.Status404NotFound, "unknown-connection", $"There is no Azure connection {connection} that you can reach."));
    }

    private static IResult OtherConnection(string name) => Refusal.Conflict("other-connection", $"{name} already belongs to another Azure connection, and it can't move.").AsResult();

    /// <summary>Somebody already asked for this, and it isn't done.</summary>
    private static async Task<IResult> JoinAsync(CloudOperation active, bool approve, CloudRequests requests, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var waits = active.Status == CloudOperationStatus.ReadyToApply;
        if (!approve || active.Status == CloudOperationStatus.ApplyQueued || active.Approved && !waits) return await FollowAsync((active.Id, null), http, db, ct);
        if (!waits)
            return Refusal.Conflict(AzureDeployments.Busy, "Somebody asked for this without saying yes, and Packboat is still planning it. Try again in a minute.").AsResult();
        // Another program can be faster with the same yes.
        return await requests.ReviewAsync(active.OrganizationId, active.Id, active.Kind, true, ct) is { Code: not CloudRequests.NotWaiting } refusal ? refusal.AsResult() : await FollowAsync((active.Id, null), http, db, ct);
    }

    private static async Task<IResult> ApproveAsync(Guid change, HttpContext http, PortalDb db, CloudRequests requests, CancellationToken ct)
    {
        if (await FindAsync(http, db, change, ct) is not { } row) return Unknown(change).AsResult();
        return await requests.ReviewAsync(http.Caller().OrganizationId, change, Kind(row), true, ct) is { } refusal ? refusal.AsResult() : await FollowAsync((change, null), http, db, ct);
    }

    private static async Task<IResult> DiscardAsync(Guid change, HttpContext http, PortalDb db, CloudRequests requests, CancellationToken ct)
    {
        if (await FindAsync(http, db, change, ct) is not { } row) return Unknown(change).AsResult();
        var refusal = row.Status == InfrastructureStatus.Failed ? await requests.AbandonAsync(http.Caller().OrganizationId, change, Kind(row), ct)
            : await requests.ReviewAsync(http.Caller().OrganizationId, change, Kind(row), false, ct);
        return refusal?.AsResult() ?? Results.Ok(await FindAsync(http, db, change, ct));
    }

    private static CloudOperationKind Kind(InfrastructureChange row) => row.Kind == InfrastructureKind.Registry ? CloudOperationKind.Registry : CloudOperationKind.Environment;
    private static Refusal Unknown(Guid change) => new(StatusCodes.Status404NotFound, "unknown-change", $"There is no change {change} that you can reach.");

    private static async Task<IResult> FollowAsync((Guid? Operation, Refusal? Refusal) queued, HttpContext http, PortalDb db, CancellationToken ct) =>
        queued.Refusal?.AsResult() ?? Results.Accepted($"{PublicApi.Path}/infrastructure-changes/{queued.Operation}", await FindAsync(http, db, queued.Operation!.Value, ct));

    private static IQueryable<CloudOperation> Changes(HttpContext http, PortalDb db)
    {
        var caller = http.Caller();
        var rows = db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == caller.OrganizationId && (row.Kind == CloudOperationKind.Environment || row.Kind == CloudOperationKind.Registry));
        if (caller.Projects is not null) rows = rows.Where(row => row.Kind == CloudOperationKind.Environment);
        if (caller.Environments is not { } environments) return rows;
        string[] targets = [.. environments.Select(environment => CloudRequests.Target(caller.OrganizationId, environment))];
        return rows.Where(row => row.Kind == CloudOperationKind.Registry || targets.Contains(row.Target));
    }

    private static async Task<InfrastructureChange?> FindAsync(HttpContext http, PortalDb db, Guid change, CancellationToken ct) =>
        await Changes(http, db).SingleOrDefaultAsync(row => row.Id == change, ct) is { } row ? await DescribeAsync(http, row, ct) : null;

    private static async Task<InfrastructureChange> DescribeAsync(HttpContext http, CloudOperation row, CancellationToken ct) => (await DescribeAsync(http, [row], ct))[0];

    private static async Task<InfrastructureChange[]> DescribeAsync(HttpContext http, List<CloudOperation> rows, CancellationToken ct)
    {
        var (organization, db) = (http.Caller().OrganizationId, http.RequestServices.GetRequiredService<PortalDb>());
        // Gives what exists a short name first.
        await http.NamesAsync(NamedKind.Environment);
        await http.NamesAsync(NamedKind.Registry);
        var connections = (await http.NamesAsync(NamedKind.Connection)).ToDictionary(row => row.Id, row => row.Name);
        var names = await db.ShortNames.AsNoTracking().Where(row => row.OrganizationId == organization && (row.Kind == NamedKind.Environment || row.Kind == NamedKind.Registry))
            .ToDictionaryAsync(row => (row.Kind, row.TargetId), row => row.Name, ct);
        var titles = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == organization).ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        return [.. rows.Select(row =>
        {
            var (kind, id, title, resource) = Read(row);
            return new InfrastructureChange(row.Id, kind == NamedKind.Registry ? InfrastructureKind.Registry : InfrastructureKind.Environment, names.GetValueOrDefault((kind, id)),
                titles.GetValueOrDefault(id) ?? title, connections.GetValueOrDefault(row.ConnectionId), Status(row.Status), Planned(row, resource),
                row.Actor, Reading.Utc(row.RequestedUtc), row.CompletedUtc is { } completed ? Reading.Utc(completed) : null, row.Error);
        })];
    }

    private static (NamedKind Kind, Guid Id, string Title, CloudResource[] Resource) Read(CloudOperation row)
    {
        if (row.Kind == CloudOperationKind.Registry && PortalJson.Decode<RegistryProvisionInput>(row.Input) is var registry) return (NamedKind.Registry, row.Id, registry.Name, [new("Container registry", registry.RegistryName)]);
        var environment = PortalJson.Decode<EnvironmentProvisionInput>(row.Input);
        return (NamedKind.Environment, environment.EnvironmentId, environment.Name, []);
    }

    // While it is being created, the row still has the plan.
    private static CloudResource[] Planned(CloudOperation row, CloudResource[] resource) =>
        row.Status is not (CloudOperationStatus.ReadyToApply or CloudOperationStatus.ApplyQueued) || row.Result is null ? []
            : PortalJson.Decode<CloudPreview>(row.Result).NewResources is { } planned ? [.. planned.Select(item => new CloudResource(item.Kind, item.Name))] : resource;

    private static InfrastructureStatus Status(CloudOperationStatus status) => status switch
    {
        CloudOperationStatus.PreviewQueued => InfrastructureStatus.Planning,
        CloudOperationStatus.ReadyToApply => InfrastructureStatus.Waiting,
        CloudOperationStatus.ApplyQueued => InfrastructureStatus.Creating,
        CloudOperationStatus.Succeeded => InfrastructureStatus.Succeeded,
        CloudOperationStatus.Failed => InfrastructureStatus.Failed,
        _ => InfrastructureStatus.Discarded
    };
}
