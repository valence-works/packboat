using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class MonitoringEndpoints
{
    [System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Selection(Guid Application, Guid Environment, string Target, Guid Launch,
        string Template, string Version, string Path);
    internal sealed record Bind(string Target, Guid Launch, int PlacementRevision, int EnvironmentRevision);
    internal sealed record Approval(string Fingerprint, string Ticket);
    private sealed record Source(ServiceEnvironment Environment, ServicePlacement Placement, LogicalService Service, ImageProject? Project, LocalApplication Runtime);
    private sealed class ReviewProblem(string detail) : Exception(detail);

    public static void MapMonitoring(this RouteGroupBuilder system)
    {
        var group = system.MapGroup("/monitoring").AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (ReviewProblem e) { return Results.Conflict(new { error = e.Message }); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !context.HttpContext.RequestAborted.IsCancellationRequested)
            { return Results.Json(new { error = "The controlled local target is unavailable." }, statusCode: 503); }
        });
        var changes = group.MapGroup("").RequirePermission(Permission.InfrastructureManage);
        group.MapGet("/options", OptionsAsync);
        changes.MapPut("/placements/{application:guid}/binding", (Guid org, Guid application, Bind input, HttpContext http, PortalDb db, LocalBerthClient client, CancellationToken ct) =>
            LocalPlacementRuntime.SerializeAsync(db, org, http, () => BindAsync(org, application, input, db, client, ct), ct));
        changes.MapPost("/reviews", ReviewAsync);
        group.MapGet("/executions/open", OpenExecutionsAsync);
        group.MapGet("/executions/{id:guid}", ReadAsync);
        group.MapGet("/environments/{environment:guid}/observations/{monitor:guid}", PlacementObservations.ReadAsync);
        changes.MapPost("/executions/{id:guid}/approval-review", ReviewApprovalAsync);
        changes.MapPost("/executions/{id:guid}/approve", ApproveAsync);
        changes.MapPost("/executions/{id:guid}/resume", ResumeAsync);
    }

    private static async Task<Source?> SourceAsync(Guid org, Guid application, PortalDb db, LocalBerthClient client, CancellationToken ct)
    {
        var placement = await db.ServicePlacements.SingleOrDefaultAsync(p => p.OrganizationId == org && p.Id == application && !p.Detached, ct);
        if (placement == null) return null;
        if (!client.Enabled) throw new ReviewProblem("Connect a controlled local Docker target to deploy monitoring here.");
        var environment = await db.ServiceEnvironments.SingleAsync(e => e.OrganizationId == org && e.Id == placement.EnvironmentId, ct);
        var service = await db.LogicalServices.SingleAsync(s => s.OrganizationId == org && s.Id == placement.ServiceId, ct);
        var project = placement.ProjectId.HasValue ? await db.Projects.AsNoTracking().SingleAsync(p => p.OrganizationId == org && p.Id == placement.ProjectId, ct) : null;
        if (placement.ProjectId is null && await LocalPlacementRuntime.HasLaunchAsync(client, org, application, ct))
            throw new ReviewProblem("Monitoring is unavailable for placement-scoped template deployments.");
        var runtime = await client.ReadAsync<LocalApplication>(org, placement.ProjectId ?? Guid.Empty, "monitoring/target", ct)
            ?? throw new ReviewProblem("The selected target is unavailable.");
        return new(environment, placement, service, project, runtime);
    }

    private static async Task<IResult> OptionsAsync(Guid org, Guid application, PortalDb db, LocalBerthClient client, CancellationToken ct)
    {
        var source = await SourceAsync(org, application, db, client, ct);
        if (source == null) return Results.NotFound();
        var run = source.Runtime.Run;
        return Results.Ok(new { Application = source.Service.Name, Environment = source.Environment.Name, source.Runtime.Target,
            source.Runtime.Endpoints, Launch = run?.Launch.Id, RunName = run?.Launch.Name ?? source.Project?.Name,
            Artifact = run?.Image, RunStatus = run?.Status, PlacementRevision = source.Placement.Revision, EnvironmentRevision = source.Environment.Revision,
            PreviousLaunch = source.Placement.LocalLaunchId,
            Bound = run != null && source.Placement.LocalLaunchId == run.Launch.Id && source.Environment.ExecutionTargetId == source.Runtime.Target.Id,
            Template = MonitoringContract.Release(source.Runtime.Target.Platform),
            Templates = new[] { MonitoringContract.Release(source.Runtime.Target.Platform),
                MonitoringContract.Release(source.Runtime.Target.Platform, MonitoringContract.KumaId) }.OfType<ComponentRelease>() });
    }

    private static async Task<IResult> BindAsync(Guid org, Guid application, Bind input, PortalDb db, LocalBerthClient client, CancellationToken ct)
    {
        var s = await SourceAsync(org, application, db, client, ct);
        if (s == null) return Results.NotFound();
        if (s.Runtime.Run is not { Status: "Running", ContainerId: not null } run || run.Launch.Id != input.Launch ||
            s.Runtime.Target.Id != input.Target || s.Placement.MonitoringExecutionId != null || s.Placement.HostedDeploymentId != null)
            throw new ReviewProblem("Choose a running local application and its authorized target. An existing hosted placement keeps its deployment.");
        if (s.Environment.ExecutionTargetId != null && s.Environment.ExecutionTargetId != input.Target)
            throw new ReviewProblem("This environment is already assigned to a different target.");
        if (s.Environment.ExecutionTargetId == input.Target && s.Placement.LocalLaunchId == input.Launch) return Results.NoContent();
        if (await LocalPlacementRuntime.IsLinkedElsewhereAsync(db, org, application, input.Launch, ct))
            throw new ReviewProblem("This launch is already linked to another active placement.");
        if (s.Environment.Revision != input.EnvironmentRevision || s.Placement.Revision != input.PlacementRevision)
            throw new ReviewProblem("The placement changed. Refresh and review the current application.");
        if (s.Environment.ExecutionTargetId == null)
        {
            s.Environment.ExecutionTargetId = input.Target; s.Environment.Revision++; s.Environment.UpdatedUtc = DateTime.UtcNow;
        }
        s.Placement.LocalLaunchId = input.Launch; s.Placement.Revision++; s.Placement.UpdatedUtc = DateTime.UtcNow;
        try { await db.SaveChangesAsync(ct); } catch (DbUpdateConcurrencyException) { throw new ReviewProblem("The target binding changed. Review again."); }
        return Results.NoContent();
    }

    private static async Task<MonitoringPlan?> ResolveAsync(Guid org, Selection choice, PortalDb db, LocalBerthClient client, CancellationToken ct, int version = 2)
    {
        var s = await SourceAsync(org, choice.Application, db, client, ct);
        if (s == null || s.Environment.Id != choice.Environment) return null;
        var run = s.Runtime.Run;
        if (s.Environment.ExecutionTargetId != choice.Target || s.Runtime.Target.Id != choice.Target || run?.Status != "Running" ||
            run.ContainerId == null || run.Launch.ContainerPort is not int port || s.Placement.LocalLaunchId != choice.Launch ||
            run.Launch.Id != choice.Launch || !s.Runtime.Endpoints.Contains(choice.Path) || !MonitoringContract.StaticPath(choice.Path))
            throw new ReviewProblem("The application, route or authorized target changed. Reopen the selection.");
        var release = MonitoringContract.Release(s.Runtime.Target.Platform, choice.Template, choice.Version);
        if (release == null || release.Version != choice.Version || (version == 1 && (release.Id != MonitoringContract.HistoryId || MonitoringContract.HasBindingSamples(release))))
            throw new ReviewProblem("Choose a qualified template version for this target.");
        var endpoint = new ReviewedEndpoint(s.Placement.ProjectId ?? Guid.Empty, choice.Launch, run.ContainerId, run.Image, port, choice.Path);
        var monitor = MonitoringContract.MonitorIdentity(version, org, s.Environment.Id, s.Placement.Id, release, endpoint);
        var dashboard = release.Id == MonitoringContract.KumaId ? MonitoringContract.KumaSettings(monitor) : null;
        return new(version, org, s.Environment.Id, s.Environment.Revision, s.Placement.Id, s.Service.Name, s.Environment.Name, s.Placement.Revision, s.Service.Revision,
            s.Project?.Id, s.Project?.Revision, s.Runtime.Target, endpoint, release, monitor,
            dashboard != null ? "Retain the Kuma SQLite database on a dedicated volume for this application instance." :
                version == 1 ? "Keep the last 10,080 checks in a dedicated volume. Retain the volume across monitor replacement." :
                "Create a dedicated volume for this application instance and retain its last 10,080 checks. Earlier deployments keep their own history.",
            MonitoringContract.Actions(release.Id), version == 1 ? null : MonitoringContract.SameInstanceReconnect, dashboard);
    }

    private static ITimeLimitedDataProtector Tickets(IDataProtectionProvider provider, Membership actor) =>
        provider.CreateProtector("connected-monitoring/v1", actor.OrganizationId.ToString(), actor.Id.ToString(), actor.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToTimeLimitedDataProtector();
    private static Membership Actor(HttpContext http) => http.Member();
    private static async Task<IResult> ReviewAsync(Guid org, Selection choice, HttpContext http, PortalDb db, LocalBerthClient client,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        var plan = await ResolveAsync(org, choice, db, client, ct);
        if (plan == null) return Results.NotFound();
        var fingerprint = MonitoringContract.Fingerprint(plan);
        var id = MonitoringContract.Identity(org.ToString(), fingerprint);
        var record = await db.MonitoringExecutions.FindAsync([org, id], ct);
        if (record == null)
        {
            foreach (var action in plan.Actions.Where(a => a.Id != "application"))
            {
                var current = await client.InspectMonitoringAsync<ActionObservation>(plan, action.Id + "/inspect", ct);
                if (current?.State != "Absent") throw new ReviewProblem("A proposed resource already exists or could not be verified. Inspect the existing deployment.");
            }
            record = new() { OrganizationId = org, Id = id, EnvironmentId = plan.Environment, ApplicationId = plan.Application,
                Plan = PortalJson.Encode(plan), Fingerprint = fingerprint, ReviewedUtc = DateTime.UtcNow, RequestedBy = Actor(http).Id };
            foreach (var a in plan.Actions) record.Steps.Add(new() { OrganizationId = org, ExecutionId = id, ActionId = a.Id });
            db.Add(record);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                if (!await db.MonitoringExecutions.AnyAsync(e => e.OrganizationId == org && e.Id == id && e.Fingerprint == fingerprint, ct)) throw;
            }
        }
        return Results.Ok(new { Id = id, Fingerprint = fingerprint, Ticket = Tickets(protection, Actor(http)).Protect(fingerprint, TimeSpan.FromMinutes(30)) });
    }

    private static Task<MonitoringExecution?> ExecutionAsync(PortalDb db, Guid org, Guid id, CancellationToken ct) =>
        db.MonitoringExecutions.Include(e => e.Steps).SingleOrDefaultAsync(e => e.OrganizationId == org && e.Id == id, ct);

    // Read the approved journal independently of runner availability or the eventual monitor placement.
    private static async Task<IResult> OpenExecutionsAsync(Guid org, PortalDb db, CancellationToken ct)
    {
        var open = await db.MonitoringExecutions.AsNoTracking()
            .Where(e => e.OrganizationId == org && e.ApprovedUtc != null && e.Status != "Succeeded")
            .OrderByDescending(e => e.ApprovedUtc).ThenBy(e => e.Id)
            .Select(e => new { e.Id, e.Plan, e.Status, e.ApprovedUtc }).ToListAsync(ct);
        return Results.Ok(open.Select(e =>
        {
            var plan = PortalJson.Decode<MonitoringPlan>(e.Plan);
            return new { e.Id, plan.Application, plan.Environment, plan.ApplicationName, plan.EnvironmentName,
                plan.Endpoint.Path, e.Status, e.ApprovedUtc };
        }));
    }

    private static async Task<IResult> ReadAsync(Guid org, Guid id, HttpContext http, PortalDb db, LocalBerthClient client, CancellationToken ct)
    {
        var record = await ExecutionAsync(db, org, id, ct);
        if (record == null) return Results.NotFound();
        var plan = PortalJson.Decode<MonitoringPlan>(record.Plan);
        AvailabilityObservation? health = null;
        if (record.ApprovedUtc != null && client.Enabled)
            try { health = await client.InspectMonitoringAsync<AvailabilityObservation>(plan, "availability", ct); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            { health = new("Unknown", null, null); }
        var lastReconnection = await db.Set<RelayReconnection>().AsNoTracking()
            .Where(r => r.OrganizationId == org && r.ExecutionId == id).OrderByDescending(r => r.ReconnectedUtc)
            .Select(r => new { r.RelayId, r.NetworkReceipt, ReconnectedUtc = DateTime.SpecifyKind(r.ReconnectedUtc, DateTimeKind.Utc) }).FirstOrDefaultAsync(ct);
        var actor = Actor(http);
        var savedCheck = record.Steps.SingleOrDefault(step => step.ActionId == "check");
        if (savedCheck is { State: "Succeeded" } && health?.ProviderId is { } reportedCheck && reportedCheck != savedCheck.ProviderId)
            health = new("Unknown", null, null, "CheckChanged");
        if (savedCheck?.State != "Succeeded" && health?.Connection == "CheckChanged")
            health = health with { Connection = null };
        var currentPlacement = await MonitoringContract.CurrentPlacement(db, plan).AnyAsync(ct);
        if (!currentPlacement && health != null && health.Connection != "ApplicationChanged")
            health = health with { Connection = "PlacementChanged" };
        var canRenew = currentPlacement && CanRenew(record, plan, actor);
        var canResume = currentPlacement && http.Can(Permission.InfrastructureManage) && actor.Id == record.RequestedBy && actor.OwnerGeneration == record.ApprovedOwnerGeneration &&
            record.ApprovedUtc != null && CanReconcile(record);
        return Results.Ok(new { record.Id, record.Fingerprint, record.Status, record.Detail, record.ReviewedUtc, record.ApprovedUtc,
            ReapprovedUtc = record.ReapprovedUtc is DateTime renewed ? DateTime.SpecifyKind(renewed, DateTimeKind.Utc) : (DateTime?)null,
            CanResume = canResume, CanRenew = canRenew,
            record.ConnectionState, LastReconnection = lastReconnection,
            Plan = plan, Availability = health, Steps = plan.Actions.Select(a => { var s = record.Steps.Single(r => r.ActionId == a.Id);
                var blocked = s.State == "Pending" && a.DependsOn.Any(k => record.Steps.Any(dep => dep.ActionId == k && dep.State is "Failed" or "Uncertain" or "NeedsReview"));
                return new { a.Id, State = blocked ? "Blocked" : s.State, s.ProviderId, s.Detail, s.Attempts, s.CompletedUtc }; }) });
    }

    private static bool CanRenew(MonitoringExecution record, MonitoringPlan plan, Membership actor) =>
        Rights.Of(actor).Contains(Permission.InfrastructureManage) && actor.Id == record.RequestedBy && record.ApprovedUtc != null &&
        record.ApprovedOwnerGeneration != actor.OwnerGeneration &&
        (record.Status != "Executing" || record.LeaseUntilUtc <= DateTime.UtcNow) &&
        (record.Status != "Succeeded" || plan.ReconnectionPolicy == MonitoringContract.SameInstanceReconnect);

    private static async Task VerifyCurrentPlanAsync(MonitoringExecution record, MonitoringPlan plan, PortalDb db, LocalBerthClient client, CancellationToken ct)
    {
        var fresh = await ResolveAsync(record.OrganizationId, new(plan.Application, plan.Environment, plan.Target.Id, plan.Endpoint.Launch,
            plan.Template.Id, plan.Template.Version, plan.Endpoint.Path), db, client, ct, plan.Version);
        if (fresh == null || MonitoringContract.Fingerprint(fresh) != record.Fingerprint) throw new ReviewProblem("Reviewed inputs changed. Review again.");
    }

    private static async Task<IResult> ReviewApprovalAsync(Guid org, Guid id, HttpContext http, PortalDb db, LocalBerthClient client,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        var record = await ExecutionAsync(db, org, id, ct);
        if (record == null) return Results.NotFound();
        var plan = PortalJson.Decode<MonitoringPlan>(record.Plan);
        var actor = Actor(http);
        if (!CanRenew(record, plan, actor)) throw new ReviewProblem("This execution is unavailable for renewed approval.");
        await VerifyCurrentPlanAsync(record, plan, db, client, ct);
        return Results.Ok(new { record.Id, Ticket = Tickets(protection, actor).Protect("renew/" + record.Fingerprint, TimeSpan.FromMinutes(30)) });
    }

    private static async Task<IResult> ApproveAsync(Guid org, Guid id, Approval approval, HttpContext http, PortalDb db, LocalBerthClient client,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        var record = await ExecutionAsync(db, org, id, ct);
        if (record == null) return Results.NotFound();
        if (record.Fingerprint != approval.Fingerprint) throw new ReviewProblem("The reviewed plan differs. Review again.");
        var plan = PortalJson.Decode<MonitoringPlan>(record.Plan);
        var actor = Actor(http);
        var renewing = record.ApprovedUtc != null;
        var approvers = db.Memberships.Allowed(Permission.InfrastructureManage);
        var acceptedApprovals = db.MonitoringExecutions.Where(e => e.OrganizationId == org && e.Id == id && e.ApprovedUtc != null &&
            approvers.Any(m => m.OrganizationId == org && m.Id == e.RequestedBy && m.OwnerGeneration == e.ApprovedOwnerGeneration));
        if (renewing && await acceptedApprovals.AnyAsync(ct))
            return Results.Accepted(value: new { record.Id });
        if (renewing && !CanRenew(record, plan, actor)) throw new ReviewProblem("The original approver must review this execution again.");
        if (string.IsNullOrEmpty(approval.Ticket)) throw new ReviewProblem("Review the current plan before approving.");
        try { if (Tickets(protection, actor).Unprotect(approval.Ticket) != (renewing ? "renew/" : "") + record.Fingerprint) throw new ReviewProblem("Review the current plan."); }
        catch (System.Security.Cryptography.CryptographicException) { throw new ReviewProblem("The review expired. Review the current plan."); }
        await VerifyCurrentPlanAsync(record, plan, db, client, ct);
        var eligible = MonitoringContract.Approvers(db, plan, actor.Id).Where(m => m.Revision == actor.Revision && m.OwnerGeneration == actor.OwnerGeneration);
        var executions = db.MonitoringExecutions.Where(e => e.OrganizationId == org && e.Id == id && eligible.Any());
        if (renewing)
        {
            // Keep the original confirmation, plan bytes, owned resources and completed action receipts.
            // A successful installation can only resume the reconnection already present in its plan.
            bool installed = record.Status == "Succeeded";
            var renewed = await executions.Where(e => e.Revision == record.Revision && e.RequestedBy == actor.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.ApprovedOwnerGeneration, actor.OwnerGeneration)
                    .SetProperty(e => e.ReapprovedUtc, DateTime.UtcNow).SetProperty(e => e.Status, installed ? "Succeeded" : "Pending")
                    .SetProperty(e => e.ConnectionState, installed ? "Checking" : null)
                    .SetProperty(e => e.NextConnectionCheckUtc, installed ? DateTime.UtcNow : (DateTime?)null)
                    .SetProperty(e => e.Detail, (string?)null).SetProperty(e => e.Revision, e => e.Revision + 1), ct);
            if (renewed == 0 && !await executions.AnyAsync(e => e.RequestedBy == actor.Id && e.ApprovedOwnerGeneration == actor.OwnerGeneration, ct))
                throw new ReviewProblem("The deployment changed. Review its current approval.");
            return Results.Accepted(value: new { record.Id });
        }
        // Inspect every proposed resource before accepting an operation. The runner repeats the check at apply.
        foreach (var action in plan.Actions.Where(a => a.Id != "application"))
        {
            var observed = await client.InspectMonitoringAsync<ActionObservation>(plan, action.Id + "/inspect", ct);
            if (observed?.State != "Absent")
            {
                if (await acceptedApprovals.AnyAsync(ct))
                    return Results.Accepted(value: new { record.Id });
                throw new ReviewProblem("A proposed resource already exists or could not be verified. Review the target.");
            }
        }
        var accepted = await executions.Where(e => e.ApprovedUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.ApprovedUtc, DateTime.UtcNow).SetProperty(e => e.RequestedBy, actor.Id)
                .SetProperty(e => e.ApprovedOwnerGeneration, actor.OwnerGeneration)
                .SetProperty(e => e.Status, "Pending").SetProperty(e => e.Revision, e => e.Revision + 1), ct);
        if (accepted == 0 && !await acceptedApprovals.AnyAsync(ct))
            throw new ReviewProblem("The placement or your permissions changed before confirmation. Review again.");
        return Results.Accepted(value: new { record.Id });
    }

    private static bool CanReconcile(MonitoringExecution record) =>
        record.Status is "Failed" or "Uncertain" or "AwaitingSetup" ||
        (record.Status == "NeedsReview" && record.Steps.Any(step => step.ActionId == "check" &&
            step.State == "NeedsReview" && step.ProviderId == null));

    private static async Task<IResult> ResumeAsync(Guid org, Guid id, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var record = await ExecutionAsync(db, org, id, ct);
        if (record == null) return Results.NotFound();
        if (record.ApprovedUtc == null || (record.Status == "NeedsReview" && !CanReconcile(record))) throw new ReviewProblem("Review the current application and target before deploying.");
        if (record.RequestedBy != Actor(http).Id) throw new ReviewProblem("Only the owner who approved this deployment can resume it.");
        var owners = MonitoringContract.AuthorizedOwners(db, PortalJson.Decode<MonitoringPlan>(record.Plan), record);
        var eligible = db.MonitoringExecutions.Where(e => e.OrganizationId == org && e.Id == id && owners.Any());
        var resumed = CanReconcile(record) ? await eligible.Where(e => e.Revision == record.Revision)
            .ExecuteUpdateAsync(set => set.SetProperty(e => e.Status, "Pending").SetProperty(e => e.Detail, (string?)null)
                .SetProperty(e => e.Revision, e => e.Revision + 1), ct) : 0;
        if (resumed == 0 && !await eligible.AnyAsync(e => e.Status == "Pending" || e.Status == "Executing" || e.Status == "Succeeded", ct))
            throw new ReviewProblem("The approval or placement changed. Read the current receipt.");
        return Results.Accepted(value: new { record.Id });
    }
}
