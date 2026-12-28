using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Wolverine.EntityFrameworkCore;

namespace Nuplane.Portal;

/// <summary>Builds and publishes an image from start to end, for programs. In the portal, a person confirms each step instead.</summary>
internal sealed class ProjectBuilds(PortalDb db, ArtifactStore artifacts, ConfiguredFeed feed, IConfiguration config, IDbContextOutbox outbox)
{
    private const int MaxPackages = 32;
    // A step can wait for a server that restarts or a registry that doesn't answer. After this, the project is free for the next build.
    private static readonly TimeSpan Patience = TimeSpan.FromHours(2);

    /// <summary>What the next image starts from.</summary>
    private sealed record Baseline(Guid PlanId, DateTime PlannedUtc, OperationInput Input);

    /// <summary>Starts a build with other versions of these packages. The other packages stay as they are in the newest published image.</summary>
    /// <param name="versions">Versions by package ID. A package that the project doesn't have yet is added.</param>
    public async Task<(ProjectBuild? Build, Refusal? Refusal)> StartAsync(Guid organization, Guid id, IReadOnlyDictionary<string, string> versions, string actor, CancellationToken ct)
    {
        var named = new Dictionary<string, string>();
        foreach (var (package, version) in versions)
        {
            if (BuildEndpoints.Identify(package, version) is not { } identity) return (null, Refusal.Invalid("invalid-package", $"“{package}” with version “{version}” isn't a NuGet package ID with an exact version."));
            if (!named.TryAdd(identity.Id, identity.Version)) return (null, Refusal.Invalid("invalid-package", $"Name {identity.Id} once."));
        }
        if (await IsBuildingAsync(organization, id, ct)) return (null, Busy);

        var project = await db.Projects.SingleAsync(row => row.OrganizationId == organization && row.Id == id, ct);
        if (project is { RegistryId: null, UsesLegacyBaseImage: false }) return (null, Refusal.Conflict("no-registry", "Choose in the project settings where its images go."));
        var baseline = await BaselineAsync(project, ct);
        var before = baseline?.Input.DirectPackages() ?? [];
        // The first package stays first, because automatic builds watch that one.
        string[] ids = [.. before.Select(package => package.NuGetId).Union(named.Keys)];
        if (ids.Length == 0) return (null, Refusal.Conflict("no-packages", "This project has no packages yet. Name at least one with its version."));
        if (ids.Length > MaxPackages) return (null, Refusal.Invalid("too-many-packages", $"An image can have up to {MaxPackages} packages of its own."));

        var feeds = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == ResourceKind.Feed).OrderBy(row => row.NameKey).ToListAsync(ct);
        var packages = new List<PackageVersion>();
        foreach (var package in ids)
        {
            var current = Array.Find(before, row => row.NuGetId == package);
            var (found, refusal) = named.TryGetValue(package, out var version) ? await ObtainAsync(project, (package, version), current?.SourceFeed, feeds, ct)
                : (await db.Packages.AsNoTracking().SingleAsync(row => row.OrganizationId == organization && row.ProjectId == id && row.Id == current!.PackageId, ct), null);
            if (found is null) return (null, refusal);
            packages.Add(found);
        }

        var settings = baseline is null ? project.ShellSettings : ProfileEndpoints.SettingsOf(baseline.Input, project);
        using (var parsed = JsonDocument.Parse(settings))
            if (await ProfileEndpoints.ValidateSettingsAsync(parsed.RootElement, project, [.. packages], artifacts, ct) is { } wrong) return (null, Refusal.Conflict("invalid-settings", wrong));
        var sources = packages.Select(package => package.SourceFeed).ToHashSet();
        var (input, impossible) = await BuildEndpoints.PlanInputAsync(project, packages[0], db, config, settings, ProfileEndpoints.Others(packages),
            [.. feeds.Where(row => row.Id == project.FeedId || sources.Contains(row.Address)).OrderByDescending(row => row.Id == project.FeedId).Select(row => row.Id)], ct);
        if (input is null) return (null, impossible);

        // Getting packages can take minutes, and this image has to replace the newest one.
        if ((await BaselineAsync(project, ct))?.PlanId != baseline?.PlanId) return (null, Refusal.Conflict(AzureDeployments.Busy, "Another image of this project was published at the same moment. Try again."));

        var build = new ProjectBuild
        {
            OrganizationId = organization, ProjectId = id, Id = input.OperationId, BaselineId = baseline?.PlanId, RequestedBy = actor, RequestedUtc = DateTime.UtcNow,
            Step = OperationKind.Plan, OperationId = input.OperationId
        };
        db.ProjectBuilds.Add(build);
        // The portal then shows this build. It keeps showing a review that somebody started after the newest image, so that nobody loses their work.
        if (await IsSeenAsync(project, baseline, ct)) project.ProfilePlanId = input.OperationId;
        // Refuse when somebody changed the settings since they were read.
        db.Entry(project).Property(row => row.Revision).IsModified = true;
        try { await BuildEndpoints.QueueAsync(input, db, outbox, ct); }
        catch (DbUpdateException error)
        {
            db.ChangeTracker.Clear();
            if (await IsBuildingAsync(organization, id, ct)) return (null, Busy);
            if (error is not DbUpdateConcurrencyException) throw;
            return (null, Refusal.Conflict(AzureDeployments.Busy, "Somebody changed this project at the same moment. Try again."));
        }
        return (build, null);
    }

    private static Refusal Busy => Refusal.Conflict(AzureDeployments.Busy, "Another build of this project is going on. Try again when it is done.");

    private Task<bool> IsBuildingAsync(Guid organization, Guid project, CancellationToken ct) =>
        db.ProjectBuilds.AnyAsync(row => row.OrganizationId == organization && row.ProjectId == project && row.CompletedUtc == null, ct);

    /// <summary>The newest published image. A project that never published starts from the last image that somebody built.</summary>
    private async Task<Baseline?> BaselineAsync(ImageProject project, CancellationToken ct)
    {
        var operations = BuildEndpoints.ProjectOperations(db, project);
        var published = await NewestAsync(operations, ct);
        var build = published is null ? await AutomaticBuildService.BaselineAsync(db, project, ct) : await operations.SingleAsync(row => row.Id == published, ct);
        if (build is null) return null;
        var plan = await operations.SingleAsync(row => row.Id == build.ParentId, ct);
        return new(plan.Id, plan.CreatedUtc, PortalJson.Decode<OperationInput>(plan.InputJson));
    }

    /// <summary>The build whose image was published last.</summary>
    private static Task<Guid?> NewestAsync(IQueryable<Operation> operations, CancellationToken ct) =>
        operations.Where(row => row.Kind == OperationKind.Publish && row.Status == OperationStatus.Succeeded)
            .OrderByDescending(row => row.CompletedUtc).ThenByDescending(row => row.Id).Select(row => row.ParentId).FirstOrDefaultAsync(ct);

    /// <summary>Why a build has to stop here: it would undo what somebody did in the portal in the meantime.</summary>
    private async Task<string?> OvertakenAsync(ProjectBuild build, Operation step, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(row => row.OrganizationId == build.OrganizationId && row.Id == build.ProjectId, ct);
        // The portal asks for a new review in that case.
        if (project.Revision != PortalJson.Decode<OperationInput>(step.InputJson).ProjectRevision) return "Somebody changed the settings of the project during this build. Start it again.";
        if (step.Kind == OperationKind.Plan) return null;
        var operations = BuildEndpoints.ProjectOperations(db, project);
        var overtaken = await operations.AnyAsync(row => row.Kind == OperationKind.Publish && row.CompletedUtc == null, ct) ||
            await NewestAsync(operations, ct) is { } newest && (await operations.SingleAsync(row => row.Id == newest, ct)).ParentId != build.BaselineId;
        return overtaken ? "Somebody published another image of this project during this build. Start it again, so that it starts from that image." : null;
    }

    private async Task<(PackageVersion? Package, Refusal? Refusal)> ObtainAsync(ImageProject project, (string Id, string Version) package, string? previousFeed, List<WorkspaceResource> feeds, CancellationToken ct)
    {
        if (await BuildEndpoints.FindVersionAsync(db, project, package.Id, package.Version, ct) is { } known) return (known, null);
        // The feed of the project, and else the one that the previous version came from.
        var assigned = feeds.Find(row => row.Id == project.FeedId);
        WorkspaceResource?[] candidates = assigned is null ? [feeds.Find(row => row.Address == previousFeed)] : [assigned, .. feeds.Where(row => row.Address == previousFeed && row.Address != assigned.Address).Take(1)];
        (PackageVersion? Package, Refusal? Refusal)? first = null;
        foreach (var candidate in candidates)
        {
            var answer = await FetchAsync(project, package, candidate, ct);
            if (answer.Package is not null) return answer;
            // The feed of the project is the one that somebody expects to have it.
            first ??= answer;
        }
        return first!.Value;
    }

    private async Task<(PackageVersion? Package, Refusal? Refusal)> FetchAsync(ImageProject project, (string Id, string Version) package, WorkspaceResource? resource, CancellationToken ct)
    {
        if (BuildEndpoints.FeedAddress(project, resource, feed) is not { } source)
            return (null, Refusal.Conflict("unknown-package", $"The project doesn't have {package.Id} {package.Version}, and no package feed to get it from. Upload it first."));
        var (found, refusal) = await BuildEndpoints.FetchAsync(project, package, resource, source, db, artifacts, feed, ct);
        return refusal?.Status switch
        {
            null => (found, null),
            StatusCodes.Status404NotFound => (null, Refusal.Conflict(refusal.Code, $"{resource?.Name ?? "The package feed"} has no {package.Id} {package.Version}. A feed can need a few minutes to show a new version.")),
            StatusCodes.Status502BadGateway => (null, new(StatusCodes.Status503ServiceUnavailable, refusal.Code, $"{resource?.Name ?? "The package feed"} couldn't give {package.Id} {package.Version}. Check its connection, or try again.")),
            _ => (null, refusal with { Message = $"{package.Id} {package.Version}: {refusal.Message}" })
        };
    }

    // An image that was published later says that this review is finished or was given up. So does another build by a program.
    private async Task<bool> IsSeenAsync(ImageProject project, Baseline? baseline, CancellationToken ct) =>
        project.ProfilePlanId is not { } current || current == baseline?.PlanId ||
        await db.ProjectBuilds.AnyAsync(row => row.OrganizationId == project.OrganizationId && row.ProjectId == project.Id && row.Id == current, ct) ||
        baseline is not null && !await BuildEndpoints.ProjectOperations(db, project).AnyAsync(row => row.Id == current && row.CreatedUtc > baseline.PlannedUtc, ct);

    /// <summary>Starts the next step of a build when the last one is done, or ends it.</summary>
    public async Task ContinueAsync(ProjectBuild build, CancellationToken ct)
    {
        var step = await db.Operations.AsNoTracking().SingleAsync(row => row.OrganizationId == build.OrganizationId && row.ProjectId == build.ProjectId && row.Id == build.OperationId, ct);
        var result = step is { Status: OperationStatus.Succeeded, ResultJson: { } json } ? PortalJson.Decode<OperationResult>(json) : null;
        var late = DateTime.UtcNow - build.RequestedUtc < Patience ? null
            : $"This took more than {Patience.TotalHours:0} hours. Check on the server whether everything works, with sudo packboat status, and start again.";
        if (result is null && step.Status is not OperationStatus.Failed)
        {
            if (late is null) return;
            // Otherwise a step that still waits could publish its image later, over a newer one.
            var stopped = await db.Operations.Where(row => row.OrganizationId == step.OrganizationId && row.ProjectId == step.ProjectId && row.Id == step.Id && row.Status == step.Status)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, OperationStatus.Failed).SetProperty(row => row.CompletedUtc, DateTime.UtcNow).SetProperty(row => row.Error, late), ct);
            if (stopped == 1) await EndAsync(build, DateTime.UtcNow, null, late, ct);
            return;
        }

        if (result is null || step.Kind == OperationKind.Publish)
        {
            await EndAsync(build, step.CompletedUtc ?? DateTime.UtcNow, result?.Image, result is null ? step.Error ?? "The build failed. Its log says why." : null, ct);
            return;
        }
        // The portal can have been away for hours. Whoever waited for this has given up.
        if (late is not null)
        {
            await EndAsync(build, DateTime.UtcNow, null, late, ct);
            return;
        }
        if (step.Kind == OperationKind.Plan) build.OtherChanges = PortalJson.Encode(await CompareAsync(build, PortalJson.Decode<OperationInput>(step.InputJson), result, ct));
        build.Step = step.Kind == OperationKind.Plan ? OperationKind.Build : OperationKind.Publish;
        // Nobody can publish between this look and the next step. Queueing that step also commits this.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        // Somebody can be faster in the portal.
        if (await BuildEndpoints.FindChildAsync(db, build.OrganizationId, build.ProjectId, step.Id, build.Step, ct) is { } started)
        {
            build.OperationId = started.Id;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return;
        }
        if (await OvertakenAsync(build, step, ct) is { } reason)
        {
            await EndAsync(build, DateTime.UtcNow, null, reason, ct);
            await transaction.CommitAsync(ct);
            return;
        }
        var next = PortalJson.Decode<OperationInput>(step.InputJson) with { OperationId = Guid.NewGuid(), ParentId = step.Id, Kind = build.Step };
        build.OperationId = next.OperationId;
        await BuildEndpoints.QueueAsync(next, db, outbox, ct);
    }

    private Task EndAsync(ProjectBuild build, DateTime completed, string? image, string? error, CancellationToken ct)
    {
        (build.CompletedUtc, build.Image, build.Error) = (completed, image, error);
        return db.SaveChangesAsync(ct);
    }

    private async Task<List<DependencyChange>> CompareAsync(ProjectBuild build, OperationInput input, OperationResult result, CancellationToken ct)
    {
        if (build.BaselineId is null) return [];
        var before = await db.Operations.AsNoTracking().Where(row => row.OrganizationId == build.OrganizationId && row.ProjectId == build.ProjectId && row.Id == build.BaselineId)
            .Select(row => row.ResultJson).SingleAsync(ct);
        var own = input.DirectPackages().Select(package => package.NuGetId).ToHashSet();
        var (old, now) = (Versions(PortalJson.Decode<OperationResult>(before!)), Versions(result));
        return [.. old.Keys.Union(now.Keys).Where(id => !own.Contains(id) && old.GetValueOrDefault(id) != now.GetValueOrDefault(id)).Order(StringComparer.Ordinal)
            .Select(id => new DependencyChange(id, old.GetValueOrDefault(id), now.GetValueOrDefault(id), false))];
    }

    private static Dictionary<string, string> Versions(OperationResult plan) => plan.Plan is { } resolved && resolved.TryGetProperty("packages", out var packages)
        ? packages.EnumerateArray().Select(row => (Id: row.GetProperty("id").GetString()!.ToLowerInvariant(), Version: row.GetProperty("version").GetString()!))
            .GroupBy(row => row.Id).ToDictionary(group => group.Key, group => string.Join(", ", group.Select(row => row.Version).Order(StringComparer.Ordinal))) : [];
}

/// <summary>Keeps the builds of programs going, also after a restart.</summary>
internal sealed class ProjectBuildService(IServiceScopeFactory scopes, ILogger<ProjectBuildService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await RunAsync(stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not look for builds to continue. Trying again.");
            }
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        await using var scan = scopes.CreateAsyncScope();
        foreach (var build in await scan.ServiceProvider.GetRequiredService<PortalDb>().ProjectBuilds.AsNoTracking().Where(row => row.CompletedUtc == null).ToListAsync(ct))
        {
            await using var scope = scopes.CreateAsyncScope();
            try
            {
                scope.ServiceProvider.GetRequiredService<PortalDb>().Attach(build);
                await scope.ServiceProvider.GetRequiredService<ProjectBuilds>().ContinueAsync(build, ct);
            }
            // Another portal was first, or somebody started this step at the same moment. The next look finds that.
            catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 } or
                Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 1555 or 2067 }) { }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(error, "Could not continue build {Build}. Trying again.", build.Id);
            }
        }
    }
}
