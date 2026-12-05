using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class OciRuntimeEndpoints
{
    private sealed record SelectTemplate(Guid Id, string Name, string? Version = null, string? ContractDigest = null, string? Layout = null);

    private sealed record PlacementReview(ServicePlacement Placement, ServiceEnvironment Environment, string ServiceName)
    {
        public Guid Slot => TemplatePlacement.SlotFor(Placement.Id);
        public bool CanReview => !Placement.Detached;
        public TemplatePlacement Bind(string engine) => new(Placement.Id, Environment.Id, Placement.Revision, Environment.Revision, Environment.Name, ServiceName, engine);
    }

    private static PlacementReview? PlacementContext(HttpContext http) => http.Items[typeof(PlacementReview)] as PlacementReview;
    private static Guid RuntimeSlot(HttpContext http) => PlacementContext(http)?.Slot ?? Slot;

    private static async ValueTask<object?> RequirePlacementAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var org = Guid.Parse((string)http.Request.RouteValues["org"]!);
        var id = Guid.Parse((string)http.Request.RouteValues["placement"]!);
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        var scope = await ReadPlacementAsync(db, org, id, http.RequestAborted);
        if (scope is null) return Results.NotFound();
        http.Items[typeof(PlacementReview)] = scope;
        return await next(context);
    }

    private static Task<PlacementReview?> ReadPlacementAsync(PortalDb db, Guid org, Guid id, CancellationToken ct) =>
        (from placement in db.ServicePlacements.AsNoTracking()
         join environment in db.ServiceEnvironments.AsNoTracking()
             on new { placement.OrganizationId, Id = placement.EnvironmentId } equals new { environment.OrganizationId, environment.Id }
         join service in db.LogicalServices.AsNoTracking()
             on new { placement.OrganizationId, Id = placement.ServiceId } equals new { service.OrganizationId, service.Id }
         where placement.OrganizationId == org && placement.Id == id && placement.ProjectId == null &&
             placement.HostedDeploymentId == null && placement.MonitoringExecutionId == null
         select new PlacementReview(placement, environment, service.Name)).SingleOrDefaultAsync(ct);

    private static async Task<IResult> TemplateDescriptorAsync(Guid org, string templateId, HttpContext http, LocalBerthClient runner, CancellationToken ct)
    {
        if (DeploymentTemplates.ById(templateId) is not { } template) return Results.NotFound();
        TemplateTarget? target = null;
        if (runner.Enabled)
            try { target = await runner.ReadAsync<TemplateTarget>(org, RuntimeSlot(http), $"templates/{templateId}", ct); }
            catch (Exception error) when (error is HttpRequestException || error is OperationCanceledException && !ct.IsCancellationRequested)
            { /* The catalog remains readable while its target is offline. */ }

        var d = template.Definition;
        var a = d.Artifact;
        var scope = PlacementContext(http);
        var placement = scope is not null && target?.Engine is { } engine ? scope.Bind(engine) : null;
        var binding = template.Bind(org, Guid.Empty, target?.Storage.State ?? "Unavailable", placement);
        return Results.Ok(new { d.Id, d.Name, d.Version, d.SchemaVersion, template.ContractDigest, Contract = d,
            a.Registry, a.Repository, a.Reference, a.SourceDigest, a.Digest, a.Platform, TargetPlatform = target?.Platform,
            Compatible = target?.Platform == a.Platform, ContractAvailable = target?.ContractDigest == template.ContractDigest,
            runner.Enabled, CanManage = BerthEndpoints.CanManage(http), VolumeName = template.VolumeName(org, RuntimeSlot(http)), binding.MountPath, binding.Database,
            binding.DatabasePath, binding.Recipe, binding.ReadinessPath, d.Settings.ContainerPort, d.Settings.AppPath, binding.StorageState,
            Placement = scope?.Placement.Id, Environment = scope?.Environment.Name, ServiceName = scope?.ServiceName,
            EngineId = target?.Engine, TargetId = placement?.TargetId, SlotId = scope?.Slot,
            CanLink = scope?.CanReview == true && http.Items[typeof(Membership)] is Membership { Role: MembershipRole.Owner },
            ScopedPlacement = scope is null ? null : new { scope.Placement.ServiceId, scope.Placement.EnvironmentId,
                scope.Placement.Revision, scope.Placement.LocalLaunchId } });
    }

    private static async Task<IResult> ReviewTemplateAsync(Guid org, string templateId, SelectTemplate draft, HttpContext http, LocalBerthClient runner,
        OciRegistry registries, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (DeploymentTemplates.ById(templateId) is not { } template || !runner.Enabled) return Results.NotFound();
        var scope = PlacementContext(http);
        if (scope is not null && !BerthEndpoints.CanManage(http)) return Results.StatusCode(403);
        var d = template.Definition;
        if (draft.Version != d.Version || draft.ContractDigest != template.ContractDigest)
        {
            // Older Orchard clients submit only id/name. Keep this exception tied to the original declaration.
            if (draft.Version is not null || draft.ContractDigest is not null || !DeploymentTemplates.AcceptsLegacyReview(template))
                return Results.Conflict(new { error = "The template version or contract digest changed. Refresh the template and review it again." });
        }
        if (scope is { CanReview: false }) return Results.Conflict(new { error = "This placement is unavailable for new template deployments." });
        var slot = RuntimeSlot(http);
        var target = await runner.ReadAsync<TemplateTarget>(org, slot, $"templates/{templateId}", ct);
        if (target?.Platform != d.Artifact.Platform)
            return Results.Conflict(new { error = $"{d.Name} {d.Version} requires a native {d.Artifact.Platform} local Docker target." });
        if (target.ContractDigest != template.ContractDigest)
            return Results.Conflict(new { error = "The local runner does not have the selected template contract." });
        if (scope is not null && (target.Engine is null ||
            scope.Environment.ExecutionTargetId is { } assigned && target.Engine != assigned ||
            scope.Placement.LocalLaunchId is { } attached &&
                (await runner.ReadAsync<BerthLaunchRecord>(org, slot, $"launches/{attached:D}", ct))?.Run.Launch.Source?.Template?.Placement?.Id != scope.Placement.Id))
            return Results.Conflict(new { error = "This placement already uses a different reviewed launch or target." });
        if (target.Storage.State is not ("New" or "Retained") || target.Storage.VolumeId == Guid.Empty ||
            target.Storage.State == "Retained" && target.Storage.VolumeId is null)
            return Results.Conflict(new { error = "The storage volume is missing or its ownership could not be verified." });
        var placement = scope is null ? null : scope.Bind(target.Engine!);
        ProjectionReview? projection = null;
        if (d.EnvironmentProjection is not null)
        {
            if (placement is null || !WorkbenchProjection.Supports(draft.Layout))
                return Results.BadRequest(new { error = "Choose a supported PostgreSQL layout for an environment placement." });
            projection = await runner.ReviewWorkbenchAsync(org, slot, new(draft.Layout!, placement), ct);
            if (projection is not { State: "resolved" } ||
                !WorkbenchProjection.Matches(template, projection.Projection, projection.Target))
                return ProjectionUnavailable(projection?.State);
        }
        else if (draft.Layout is not null)
            return Results.BadRequest(new { error = "This template has no environment assignment." });
        var a = d.Artifact;
        var artifact = await registries.ReviewAsync(org, template.Source, a.Repository, a.Reference, target.Platform, ct);
        if (artifact is null || !template.MatchesArtifact(artifact))
            return Results.Conflict(new { error = "The upstream registry no longer matches the curated release digests." });
        var binding = template.Bind(org, target.Storage.VolumeId ?? Guid.NewGuid(), target.Storage.State, placement);
        artifact = artifact with { Template = binding with { EnvironmentProjection = projection?.Projection, ProjectionTarget = projection?.Target } };
        return ProtectReview(org, draft.Id, draft.Name, d.Settings.ContainerPort, d.Settings.AppPath, artifact, http, protection);
    }

    private static IResult ProjectionUnavailable(string? state) => Results.Conflict(new { error = state switch
    {
        "unresolved" => "The placement is missing a required named PostgreSQL assignment.",
        "conflicting" => "The placement has conflicting PostgreSQL assignments or targets.",
        "refused" => "The PostgreSQL assignment is incompatible with the reviewed placement.",
        "unsupported" => "This PostgreSQL layout is unsupported on the target.",
        "network-occupied" => "The reviewed Docker bridge must contain only the assigned PostgreSQL server before launch.",
        "bootstrap-refused" => "Bootstrap requires a disposable qualification target and independently verified empty PostgreSQL stores.",
        "auxiliary-required" => "Validate requires a reviewed auxiliary SQLite preparation on this placement.",
        "auxiliary-refused" => "The reviewed auxiliary SQLite file or its disposable target could not be verified.",
        _ => "The reviewed PostgreSQL target or access reference is unavailable."
    } });
}
