using System.Text.Json.Serialization;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class ConnectedSystemEndpoints
{
    [JsonConverter(typeof(JsonStringEnumConverter<NodeKind>))]
    private enum NodeKind { Environment, Service, Placement, Project, Feed, Registry }
    [JsonConverter(typeof(JsonStringEnumConverter<RelationshipKind>))]
    private enum RelationshipKind { HasPlacement, AssignedToEnvironment, Observes, UsesImageProject, UsesPackageFeed, PublishesToRegistry }
    private sealed record NodeRef(NodeKind Kind, Guid Id);
    private sealed record Relationship(RelationshipKind Kind, NodeRef Source, NodeRef Target);
    private sealed record NameInput(string? Name, int? ExpectedRevision);
    private sealed record PlacementInput(Guid ServiceId, Guid EnvironmentId, [property: JsonRequired] Guid? ProjectId,
        [property: JsonRequired] Guid? HostedDeploymentId, int? ExpectedRevision, Guid? LocalLaunchId = null, string? Target = null);
    private sealed record DeploymentView(Guid Id, string Image, string Digest, string Revision, Guid PublicationId, DateTime CompletedUtc);

    public static void MapConnectedSystem(this RouteGroupBuilder api)
    {
        var system = api.MapOrganization("/system").RequirePermission(Permission.InfrastructureRead);
        var changes = system.MapGroup("").RequirePermission(Permission.InfrastructureManage).AddEndpointFilter(SerializeLocalChangeAsync);
        system.MapGet("", ReadAsync);
        system.MapGet("/direct-source", DirectSourceAsync);
        system.MapMonitoring();
        system.MapConnectedServiceRuns();
        system.MapGet("/deployment-previews/http-monitor/v1", HttpMonitoringPreviewV1.ReadAsync);
        changes.MapPut("/environments/{id:guid}", PutIdentityAsync<ServiceEnvironment>);
        changes.MapPut("/services/{id:guid}", PutIdentityAsync<LogicalService>);
        changes.MapPut("/placements/{id:guid}", (Guid org, Guid id, PlacementInput input, HttpContext http, PortalDb db,
            TimeProvider clock, LocalBerthClient client, IWebHostEnvironment host, CancellationToken ct) =>
            PutPlacementAsync(org, id, input, http, db, clock, client, host, ct));
        changes.MapDelete("/placements/{id:guid}", DetachAsync);
    }

    private static async ValueTask<object?> SerializeLocalChangeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!http.RequestServices.GetRequiredService<LocalBerthClient>().Enabled) return await next(context);
        var org = Guid.Parse((string)http.Request.RouteValues["org"]!);
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        return await LocalPlacementRuntime.SerializeAsync(db, org, http, async () => (IResult)(await next(context))!, http.RequestAborted);
    }

    private static async Task<IResult> DirectSourceAsync(Guid org, Guid? placement, PortalDb db, LocalBerthClient client, CancellationToken ct)
    {
        if (!client.Enabled) return Results.Ok(new { Available = false });
        if (placement is { } id)
        {
            var environment = await db.ServicePlacements.AsNoTracking().Where(row => row.OrganizationId == org && row.Id == id &&
                    !row.Detached && row.ProjectId == null && row.MonitoringExecutionId == null)
                .Select(row => (Guid?)row.EnvironmentId).SingleOrDefaultAsync(ct);
            if (environment is null) return Results.NotFound();
            var scoped = await client.ReadAsync<LocalApplication>(org, TemplatePlacement.SlotFor(id), "monitoring/target", ct);
            if (scoped?.Run?.Launch.Source?.Template?.Placement is { } binding)
                return scoped.Run.Status == "Running" && binding.Id == id && binding.EnvironmentId == environment && binding.Engine == scoped.Target.Id
                    ? Results.Ok(new { Available = true, Target = binding.TargetId, Launch = scoped.Run.Launch.Id, Name = scoped.Run.Launch.Source.Image, Scoped = true })
                    : Results.Ok(new { Available = false });
        }
        var local = await client.ReadAsync<LocalApplication>(org, Guid.Empty, "monitoring/target", ct);
        if (local?.Run is not { Status: "Running", Launch.Source: not null } run) return Results.Ok(new { Available = false });
        return Results.Ok(new { Available = true, Target = local.Target.Id, Launch = run.Launch.Id, Name = run.Launch.Source.Image });
    }

    private static async Task<IResult> ReadAsync(Guid org, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var canManage = http.Can(Permission.InfrastructureManage);
        var visible = PortalFeature.VisibleProjects(db, http.User).Where(project => project.OrganizationId == org);
        var projects = await visible.OrderBy(project => project.Name).ThenBy(project => project.Id)
            .Select(project => new { project.Id, project.Name, project.FeedId, project.RegistryId }).ToListAsync(ct);
        var resources = await db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org &&
                (resource.Kind == ResourceKind.Feed && visible.Any(project => project.FeedId == resource.Id) ||
                 resource.Kind == ResourceKind.Registry && visible.Any(project => project.RegistryId == resource.Id)))
            .OrderBy(row => row.Name).ThenBy(row => row.Id).Select(row => new { row.Id, row.Name, Kind = row.Kind.ToString() }).ToListAsync(ct);
        var placements = await db.ServicePlacements.AsNoTracking().Where(row => row.OrganizationId == org && !row.Detached &&
                (row.ProjectId == null || visible.Any(project => project.Id == row.ProjectId))).OrderBy(row => row.Id).ToListAsync(ct);
        var operations = new Dictionary<Guid, CloudOperation>();
        if (canManage)
        {
            var ids = placements.Where(row => row.HostedDeploymentId.HasValue).Select(row => row.HostedDeploymentId!.Value).Distinct().ToArray();
            if (ids.Length > 0) operations = await RecordedDeployments(db, org).Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, ct);
        }
        var environments = await Identities<ServiceEnvironment>(db, org, ct);
        var services = await Identities<LogicalService>(db, org, ct);
        // Join only identities present in this authorized response. A concurrent change
        // or a missing resource must never produce a link to a record outside the view.
        var feeds = resources.Where(row => row.Kind == nameof(ResourceKind.Feed)).Select(row => row.Id).ToHashSet();
        var registries = resources.Where(row => row.Kind == nameof(ResourceKind.Registry)).Select(row => row.Id).ToHashSet();
        var projectIds = projects.Select(row => row.Id).ToHashSet();
        var serviceIds = services.Select(row => row.Id).ToHashSet();
        var environmentIds = environments.Select(row => row.Id).ToHashSet();
        var relationships = new List<Relationship>();
        foreach (var project in projects)
        {
            var source = new NodeRef(NodeKind.Project, project.Id);
            if (project.FeedId is { } feed && feeds.Contains(feed))
                relationships.Add(new(RelationshipKind.UsesPackageFeed, source, new(NodeKind.Feed, feed)));
            if (project.RegistryId is { } registry && registries.Contains(registry))
                relationships.Add(new(RelationshipKind.PublishesToRegistry, source, new(NodeKind.Registry, registry)));
        }
        foreach (var placement in placements)
        {
            var location = new NodeRef(NodeKind.Placement, placement.Id);
            if (serviceIds.Contains(placement.ServiceId))
                relationships.Add(new(RelationshipKind.HasPlacement, new(NodeKind.Service, placement.ServiceId), location));
            if (environmentIds.Contains(placement.EnvironmentId))
                relationships.Add(new(RelationshipKind.AssignedToEnvironment, location, new(NodeKind.Environment, placement.EnvironmentId)));
            if (placement.ProjectId is { } sourceProject && projectIds.Contains(sourceProject))
                relationships.Add(new(RelationshipKind.UsesImageProject, location, new(NodeKind.Project, sourceProject)));
        }
        var placementIds = placements.Select(p => p.Id).ToHashSet();
        var monitors = placements.Where(p => p.MonitoringExecutionId.HasValue).ToDictionary(p => p.MonitoringExecutionId!.Value);
        var executionIds = monitors.Keys.ToArray();
        foreach (var e in await db.MonitoringExecutions.Where(e => e.OrganizationId == org && executionIds.Contains(e.Id))
            .Select(e => new { e.Id, e.ApplicationId }).ToListAsync(ct))
            if (placementIds.Contains(e.ApplicationId))
                relationships.Add(new(RelationshipKind.Observes, new(NodeKind.Placement, monitors[e.Id].Id), new(NodeKind.Placement, e.ApplicationId)));
        return Results.Ok(new { OrganizationId = org, Relationships = relationships, CanManage = canManage, Environments = environments.Select(Identity), Services = services.Select(Identity),
            Projects = projects, Resources = resources, Placements = placements.Select(row => Placement(row,
                row.HostedDeploymentId is { } id && operations.TryGetValue(id, out var operation) ? Evidence(operation, row.ProjectId) : null)) });
    }

    private static Task<List<T>> Identities<T>(PortalDb db, Guid org, CancellationToken ct) where T : class, ISystemIdentity =>
        db.Set<T>().AsNoTracking().Where(row => row.OrganizationId == org).OrderBy(row => row.NameKey).ThenBy(row => row.Id).ToListAsync(ct);

    private static object Identity(ISystemIdentity row) => new { row.Id, row.Name, row.Revision, UpdatedUtc = Utc(row.UpdatedUtc) };
    private static object Placement(ServicePlacement row, DeploymentView? evidence) =>
        new { row.Id, row.ServiceId, row.EnvironmentId, row.ProjectId, row.LocalLaunchId, row.MonitoringExecutionId, row.Revision, UpdatedUtc = Utc(row.UpdatedUtc), Deployment = evidence };
    private static DateTime Utc(DateTime instant) => DateTime.SpecifyKind(instant, DateTimeKind.Utc);

    private static IQueryable<CloudOperation> RecordedDeployments(PortalDb db, Guid org) => db.CloudOperations.AsNoTracking()
        .Where(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Deployment &&
            row.Status == CloudOperationStatus.Succeeded && row.CompletedUtc != null && row.Result != null);

    // This is the immutable worker receipt for one project. Reading a receipt does not query any live provider.
    private static DeploymentView? Evidence(CloudOperation operation, Guid? project)
    {
        var input = PortalJson.Decode<DeploymentInput>(operation.Input);
        if (input.ProjectId != project || input.PublicationId == Guid.Empty || !ContainerRegistryReleases.IsDigest(input.Digest) ||
            !input.Image.EndsWith("@" + input.Digest, StringComparison.Ordinal)) return null;
        var result = PortalJson.Decode<DeploymentResult>(operation.Result!);
        return result.Image == input.Image && !string.IsNullOrWhiteSpace(result.Revision)
            ? new(operation.Id, result.Image, input.Digest, result.Revision, input.PublicationId, Utc(operation.CompletedUtc!.Value)) : null;
    }

    private static async Task<IResult> PutIdentityAsync<T>(Guid org, Guid id, NameInput input, HttpContext http, PortalDb db,
        TimeProvider clock, CancellationToken ct) where T : class, ISystemIdentity, new()
    {
        var name = input.Name?.Trim();
        if (id == Guid.Empty || input.ExpectedRevision is not >= 0 || name is not { Length: > 0 and <= 120 } || name.Any(char.IsControl))
            return Bad("Enter a name of up to 120 characters and the revision you reviewed.");
        var rows = db.Set<T>().Where(row => row.OrganizationId == org && row.Id == id);
        var row = await rows.SingleOrDefaultAsync(ct);
        var creating = row is null;
        if (row is not null && row.Name == name && input.ExpectedRevision <= row.Revision) return Results.Ok(Identity(row));
        if (input.ExpectedRevision != (row?.Revision ?? 0)) return Changed();
        if (row is null)
        {
            row = new T { Id = id, OrganizationId = org };
            db.Add(row);
        }
        row.Name = name;
        row.NameKey = name.ToUpperInvariant();
        row.Revision++;
        row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (ConflictingWrite(error))
        {
            var saved = await rows.AsNoTracking().SingleOrDefaultAsync(ct);
            return saved?.Name == name ? Results.Ok(Identity(saved)) : Conflict("This name is already in use or the identity changed. Refresh and review.");
        }
        return creating ? Results.Created(http.Request.Path, Identity(row)) : Results.Ok(Identity(row));
    }

    private static async Task<IResult> PutPlacementAsync(Guid org, Guid id, PlacementInput input, HttpContext http, PortalDb db,
        TimeProvider clock, LocalBerthClient client, IWebHostEnvironment host, CancellationToken ct)
    {
        if (id == Guid.Empty || input.ServiceId == Guid.Empty || input.EnvironmentId == Guid.Empty || input.ProjectId == Guid.Empty ||
            input.HostedDeploymentId == Guid.Empty || input.ExpectedRevision is not >= 0)
            return Bad("Select a service, environment, source project and reviewed revision.");
        if (!await db.LogicalServices.AnyAsync(row => row.OrganizationId == org && row.Id == input.ServiceId, ct) ||
            !await db.ServiceEnvironments.AnyAsync(row => row.OrganizationId == org && row.Id == input.EnvironmentId, ct) ||
            (input.ProjectId.HasValue && !await PortalFeature.VisibleProjects(db, http.User).AnyAsync(row => row.OrganizationId == org && row.Id == input.ProjectId, ct))) return Results.NotFound();
        var rows = db.ServicePlacements.Where(row => row.OrganizationId == org && row.Id == id);
        var row = await rows.SingleOrDefaultAsync(ct);
        if (input.ProjectId.HasValue && row is { ProjectId: null } && host.IsDevelopment())
        {
            if (!client.Enabled) return CannotVerifyDeploymentSource();
            try
            {
                if (await LocalPlacementRuntime.HasLaunchAsync(client, org, id, ct))
                    return Conflict("This placement owns a template deployment. Keep its deployment source or detach the placement and configure a new one.");
            }
            catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return CannotVerifyDeploymentSource();
            }
        }
        if (input.ProjectId == null && (input.LocalLaunchId.HasValue || input.Target is not null))
        {
            if (!client.Enabled || input.LocalLaunchId == null || input.Target == null || input.HostedDeploymentId != null)
                return Bad("Select a running deployment and its target.");
            var direct = await client.ReadAsync<LocalApplication>(org, TemplatePlacement.SlotFor(id), "monitoring/target", ct);
            if (direct?.Run is { Launch.Source.Template.Placement: { } scope } scoped)
            {
                if (scoped.Status != "Running" || scope.Id != id || scope.EnvironmentId != input.EnvironmentId || scoped.Launch.Id != input.LocalLaunchId ||
                    scope.Engine != direct.Target.Id || scope.TargetId != input.Target)
                    return Conflict("The selected placement deployment or target changed.");
            }
            else
            {
                direct = await client.ReadAsync<LocalApplication>(org, Guid.Empty, "monitoring/target", ct);
                if (direct?.Run is not { Status: "Running", Launch.Source: not null } running ||
                    running.Launch.Id != input.LocalLaunchId || direct.Target.Id != input.Target)
                    return Conflict("The selected organization deployment or target changed.");
            }
            if (await LocalPlacementRuntime.IsLinkedElsewhereAsync(db, org, id, input.LocalLaunchId.Value, ct))
                return Conflict("This launch is already linked to another active placement.");
            var environment = await db.ServiceEnvironments.SingleAsync(e => e.OrganizationId == org && e.Id == input.EnvironmentId, ct);
            if (environment.ExecutionTargetId != null && environment.ExecutionTargetId != direct.Target.Id)
                return Conflict("This environment uses a different execution target.");
            if (environment.ExecutionTargetId == null)
            {
                environment.ExecutionTargetId = direct.Target.Id;
                environment.Revision++;
                environment.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            }
        }
        else if (input.ProjectId == null)
        {
            if (input.HostedDeploymentId is not null || row is { LocalLaunchId: not null } or { ProjectId: not null })
                return Bad("An existing deployment must keep its reviewed source.");
        }
        else if (input.LocalLaunchId.HasValue || input.Target != null) return Bad("Use the project's running application binding.");
        DeploymentView? evidence = null;
        if (input.HostedDeploymentId is { } receipt)
        {
            var operation = await RecordedDeployments(db, org).SingleOrDefaultAsync(row => row.Id == receipt, ct);
            if (operation is null || (evidence = Evidence(operation, input.ProjectId)) is null) return Results.NotFound();
        }
        var creating = row is null;
        if (row is not null)
        {
            if (row.Detached || row.ServiceId != input.ServiceId || row.EnvironmentId != input.EnvironmentId)
                return Conflict("This placement identity is retired or belongs to another service and environment.");
            if (Matches(row, input) && input.ExpectedRevision <= row.Revision) return Results.Ok(Placement(row, evidence));
        }
        if (input.ExpectedRevision != (row?.Revision ?? 0)) return Changed();
        if (row is null)
        {
            row = new() { OrganizationId = org, Id = id, ServiceId = input.ServiceId, EnvironmentId = input.EnvironmentId };
            db.ServicePlacements.Add(row);
        }
        if (!creating && row.MonitoringExecutionId.HasValue) return Conflict("This monitor has its own deployment receipt.");
        if (row.ProjectId != input.ProjectId) row.LocalLaunchId = null;
        row.ProjectId = input.ProjectId;
        if (input.ProjectId == null) row.LocalLaunchId = input.LocalLaunchId;
        if (input.HostedDeploymentId != null) row.LocalLaunchId = null;
        row.HostedDeploymentId = input.HostedDeploymentId;
        row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        row.Revision++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (ConflictingWrite(error))
        {
            var saved = await rows.AsNoTracking().SingleOrDefaultAsync(ct);
            return saved is not null && Matches(saved, input) ? Results.Ok(Placement(saved, evidence)) :
                Conflict("This service already has a placement in that environment, or its configuration changed. Refresh and review.");
        }
        return creating ? Results.Created(http.Request.Path, Placement(row, evidence)) : Results.Ok(Placement(row, evidence));
    }

    private static bool Matches(ServicePlacement row, PlacementInput input) => !row.Detached && row.ServiceId == input.ServiceId &&
        row.EnvironmentId == input.EnvironmentId && row.ProjectId == input.ProjectId && (row.ProjectId.HasValue || row.LocalLaunchId == input.LocalLaunchId) && row.HostedDeploymentId == input.HostedDeploymentId;

    private static async Task<IResult> DetachAsync(Guid org, Guid id, int? expectedRevision, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        if (id == Guid.Empty || expectedRevision is not > 0) return Bad("Supply the placement revision you reviewed.");
        var rows = db.ServicePlacements.Where(row => row.OrganizationId == org && row.Id == id);
        var now = clock.GetUtcNow().UtcDateTime;
        var updated = await rows.Where(row => !row.Detached && row.Revision == expectedRevision).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Detached, true).SetProperty(row => row.Revision, row => row.Revision + 1).SetProperty(row => row.UpdatedUtc, now), ct);
        if (updated > 0) return Results.NoContent();
        var saved = await rows.AsNoTracking().SingleOrDefaultAsync(ct);
        if (saved is null) return Results.NotFound();
        return saved.Detached && saved.Revision - 1 == expectedRevision ? Results.NoContent() : Changed();
    }

    private static bool ConflictingWrite(DbUpdateException error) => error is DbUpdateConcurrencyException ||
        error.InnerException is SqlException { Number: 2601 or 2627 or 547 } or SqliteException { SqliteExtendedErrorCode: 1555 or 2067 or 787 };
    private static IResult CannotVerifyDeploymentSource() =>
        Results.Json(new { error = "The deployment source could not be verified. Try again when the local runner is available." }, statusCode: 503);
    private static IResult Changed() => Conflict("The configuration changed. Refresh and review the current revision.");
    private static IResult Bad(string error) => Results.BadRequest(new { error });
    private static IResult Conflict(string error) => Results.Conflict(new { error });
}
