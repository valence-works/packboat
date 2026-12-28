using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;
using Nuplane.Portal.Persistence;
using Wolverine.EntityFrameworkCore;

namespace Nuplane.Portal;

internal static class AutomaticBuildEndpoints
{
    internal static void MapAutomaticBuilds(this RouteGroupBuilder project)
    {
        project.MapGet("/automatic-builds", ReadAsync);
        project.MapPut("/automatic-builds", SaveAsync).RequirePermission(Permission.ProjectsMaintain);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var watch = await db.PackageWatches.FindAsync([project.OrganizationId, project.Id], ct);
        var baseline = await AutomaticBuildService.BaselineAsync(db, project, ct);
        var snapshot = baseline is null ? null : PortalJson.Decode<OperationInput>(baseline.InputJson);
        return Results.Ok(new
        {
            Watch = watch is null ? null : new { watch.Enabled, watch.PackageId, watch.VersionRange, watch.IncludePrerelease, watch.Revision },
            HasAssignedFeed = project.FeedId is not null,
            CanConfigure = http.Can(Permission.ProjectsMaintain),
            Baseline = snapshot is null ? null : new
            {
                BuildId = baseline!.Id, PackageId = snapshot.NuGetId, snapshot.Version,
                MatchesProject = snapshot.ProjectRevision == project.Revision
            }
        });
    }

    private static async Task<IResult> SaveAsync(WatchChange request, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (watch, refusal) = await StoreAsync(BuildEndpoints.Project(http), request with { Revision = request.Revision ?? 0 }, db, ct);
        return watch is null ? refusal!.AsError() : Results.Ok(new { watch.Revision });
    }

    internal static async Task<(ProjectPackageWatch? Watch, Refusal? Refusal)> StoreAsync(ImageProject project, WatchChange request, PortalDb db, CancellationToken ct)
    {
        var id = request.PackageId?.Trim().ToLowerInvariant();
        var range = request.VersionRange?.Trim();
        if (id is null || !PackageIdentity.IsId(id) || range is not { Length: > 0 and <= 240 } || !VersionRange.TryParse(range, out var versions) || versions.IsFloating)
            return (null, Refusal.Invalid("invalid-package", "Enter an exact package ID and a NuGet version range such as [1.0,2.0)."));
        if (request.Enabled && project.FeedId is null) return (null, Refusal.Conflict("no-feed", "Assign a source package feed to enable automatic builds."));
        if (request.Enabled && await AutomaticBuildService.BaselineAsync(db, project, ct) is { } baseline && PortalJson.Decode<OperationInput>(baseline.InputJson).NuGetId != id)
            return (null, Refusal.Conflict("other-package", "Watch the package used by the latest verified explicit build."));

        var changed = Refusal.Conflict(AzureDeployments.Busy, "The package watch changed. Refresh and retry.");
        var watch = await db.PackageWatches.FindAsync([project.OrganizationId, project.Id], ct);
        // A program sends everything it wants, and has no page that can be out of date.
        if (request.Revision is { } revision && (watch?.Revision ?? 0) != revision) return (null, changed);
        if (watch is null) db.PackageWatches.Add(watch = new() { OrganizationId = project.OrganizationId, ProjectId = project.Id, PackageId = id, VersionRange = range });
        else if (watch.Enabled == request.Enabled && watch.PackageId == id && watch.VersionRange == range && watch.IncludePrerelease == request.IncludePrerelease) return (watch, null);
        (watch.PackageId, watch.VersionRange, watch.Enabled, watch.IncludePrerelease) = (id, range, request.Enabled, request.IncludePrerelease);
        watch.Revision++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return (null, changed); }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 } or
            Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 1555 or 2067 }) { return (null, changed); }
        return (watch, null);
    }

    internal sealed record WatchChange(bool Enabled, string? PackageId, string? VersionRange, bool IncludePrerelease, int? Revision);
}

internal sealed class AutomaticBuildService(IServiceScopeFactory scopes, IConfiguration configuration, IHostEnvironment environment,
    ILogger<AutomaticBuildService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = environment.IsDevelopment() ? Math.Clamp(configuration.GetValue("AutomaticBuilds:PollSeconds", 30), 1, 120) : 30;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(interval));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await ScanAsync(stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Automatic build polling will retry ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        await using var scan = scopes.CreateAsyncScope();
        var watches = await scan.ServiceProvider.GetRequiredService<PortalDb>().PackageWatches
            .AsNoTracking().Where(watch => watch.Enabled).ToListAsync(ct);
        foreach (var watch in watches)
        {
            await using var scope = scopes.CreateAsyncScope();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try { await PollAsync(scope.ServiceProvider, watch, timeout.Token); }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Automatic build polling for project {ProjectId} will retry ({ErrorType}).", watch.ProjectId, error.GetType().Name);
            }
        }
    }

    private static async Task PollAsync(IServiceProvider services, ProjectPackageWatch watch, CancellationToken ct)
    {
        var db = services.GetRequiredService<PortalDb>();
        var project = await db.Projects.FindAsync([watch.OrganizationId, watch.ProjectId], ct);
        if (project is null || await BaselineAsync(db, project, ct) is not { ParentId: { } planId } baseline) return;
        var approved = PortalJson.Decode<OperationInput>(baseline.InputJson);
        if (approved.ProjectRevision != project.Revision || approved.NuGetId != watch.PackageId ||
            await BuildEndpoints.AssignedFeedAsync(db, project, ct) is not { } resource)
            return;

        var operations = BuildEndpoints.ProjectOperations(db, project);
        if (await operations.AnyAsync(op => op.AutomaticBaselineId != null && op.Kind != OperationKind.Publish &&
            op.Status != OperationStatus.Succeeded && op.Status != OperationStatus.Failed, ct)) return;

        var pendingPlan = await operations.Where(op => op.Kind == OperationKind.Plan && op.AutomaticBaselineId == baseline.Id &&
                op.Status == OperationStatus.Succeeded && !operations.Any(child => child.ParentId == op.Id && child.Kind == OperationKind.Build))
            .OrderByDescending(op => op.CreatedUtc).ThenByDescending(op => op.Id).FirstOrDefaultAsync(ct);
        if (pendingPlan is not null)
        {
            var input = PortalJson.Decode<OperationInput>(pendingPlan.InputJson);
            var result = PortalJson.Decode<OperationResult>(pendingPlan.ResultJson!);
            if (input.Automatic?.WatchRevision == watch.Revision && result is { Plan: not null, AutomaticReviewReason: null })
            {
                await QueueIfCurrentAsync(input with
                {
                    OperationId = Guid.NewGuid(), ParentId = pendingPlan.Id, Kind = OperationKind.Build
                }, db, services, project, watch, ct);
                return;
            }
        }

        if (baseline.ResultJson is null || !NuGetVersion.TryParse(approved.Version, out var current) ||
            !VersionRange.TryParse(watch.VersionRange, out var range)) return;
        var baselinePlan = await operations.SingleOrDefaultAsync(op => op.Id == planId && op.Kind == OperationKind.Plan &&
            op.Status == OperationStatus.Succeeded, ct);
        if (baselinePlan?.ResultJson is null) return;
        var plan = PortalJson.Decode<OperationResult>(baselinePlan.ResultJson).Plan;
        if (plan is null || !plan.Value.TryGetProperty("baseImageDigest", out var image) || image.GetString() is not { } pinnedBase ||
            !WorkspaceAddresses.IsBaseImage(pinnedBase) || !pinnedBase.Contains("@sha256:", StringComparison.Ordinal)) return;

        var feed = services.GetRequiredService<ConfiguredFeed>();
        var versions = await feed.ReadVersionsAsync(watch.PackageId, resource, ct);
        if (versions is null) return;
        var version = versions.Select(value => NuGetVersion.TryParse(value, out var parsed) ? parsed : null).OfType<NuGetVersion>()
            .Where(value => value > current && (watch.IncludePrerelease || !value.IsPrerelease) && range.Satisfies(value))
            .OrderByDescending(value => value, VersionComparer.VersionRelease)
            .Select(value => value.ToNormalizedString().ToLowerInvariant()).FirstOrDefault(PackageIdentity.IsVersion);
        if (version is null) return;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{watch.OrganizationId:N}/{watch.ProjectId:N}/{baseline.Id:N}/{watch.Revision}/{watch.PackageId}/{version}")));
        if (await operations.AnyAsync(op => op.AutomaticPlanKey == key, ct)) return;
        var package = await BuildEndpoints.ImportWatchedAsync(project, resource, watch.PackageId, version, db,
            services.GetRequiredService<ArtifactStore>(), feed, ct);
        if (package is null) return;

        var draft = approved with
        {
            OperationId = Guid.NewGuid(), ParentId = null, Kind = OperationKind.Plan, PackageId = package.Id,
            Version = package.Version, Sha512 = package.Sha512, SourceFeed = resource.Address, BaseImage = pinnedBase,
            DependencyFeedId = resource.Id, FeedAccess = null, Automatic = new(baseline.Id, planId, watch.Revision)
        };
        await QueueIfCurrentAsync(draft, db, services, project, watch, ct, key);
    }

    private static async Task QueueIfCurrentAsync(OperationInput input, PortalDb db, IServiceProvider services, ImageProject project,
        ProjectPackageWatch watch, CancellationToken ct, string? key = null)
    {
        var current = await db.PackageWatches.SingleOrDefaultAsync(row => row.OrganizationId == watch.OrganizationId &&
            row.ProjectId == watch.ProjectId && row.Enabled && row.Revision == watch.Revision, ct);
        if (current is null) return;

        // Include both revision checks in the outbox save so a concurrent edit rolls back the operation and its message.
        db.Entry(current).Property(row => row.Enabled).IsModified = true;
        db.Entry(project).Property(row => row.Revision).IsModified = true;
        try { await BuildEndpoints.QueueAsync(input, db, services.GetRequiredService<IDbContextOutbox>(), ct, key); }
        catch (DbUpdateConcurrencyException) { }
    }

    internal static Task<Operation?> BaselineAsync(PortalDb db, ImageProject project, CancellationToken ct) =>
        BuildEndpoints.ProjectOperations(db, project)
            .Where(op => op.Kind == OperationKind.Build && op.Status == OperationStatus.Succeeded && op.AutomaticBaselineId == null)
            .OrderByDescending(op => op.CompletedUtc).ThenByDescending(op => op.CreatedUtc).ThenByDescending(op => op.Id)
            .FirstOrDefaultAsync(ct);
}
