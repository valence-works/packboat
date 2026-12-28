using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal;

internal static class ReleaseEndpoints
{
    internal static void MapReleases(this RouteGroupBuilder project)
    {
        var releases = project.MapGroup("/releases");
        releases.MapGet("", ReadAsync);
        releases.MapGet("/candidates/{id:guid}", CompareAsync);
        releases.MapGet("/candidates/{id:guid}/availability", CandidateAvailabilityAsync);
        releases.MapGet("/maintainers", MaintainersAsync).RequirePermission(Permission.ProjectsManage);
    }

    /// <summary>Everybody who can be a maintainer, for the page on which somebody chooses them.</summary>
    private static async Task<IResult> MaintainersAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var assigned = db.ProjectMaintainers.Where(row => row.OrganizationId == project.OrganizationId && row.ProjectId == project.Id);
        var members = await db.Memberships.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId)
            .OrderBy(row => row.DisplayName ?? row.Email).ThenBy(row => row.Id).Select(row => new
            {
                row.Id, Name = row.DisplayName ?? row.Email,
                IsOwner = row.Permissions.Contains(Permission.ProjectsMaintain),
                Assigned = assigned.Any(grant => grant.MemberId == row.Id)
            }).ToListAsync(ct);
        return Results.Ok(members);
    }

    private static async Task<IResult> CandidateAvailabilityAsync(Guid id, HttpContext http, PortalDb db,
        ContainerRegistryReleases registries, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var destination = await registries.ResolveAsync(project, ct);
        if (destination is null || await FindCandidateAsync(db, project, destination, id, ct) is not { } candidate)
            return Results.NotFound();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var connection = await registries.ConnectAsync(project.OrganizationId, destination, write: false, deadline.Token);
            var manifest = await connection.ReadAsync(candidate.Digest, deadline.Token);
            return Results.Ok(new { Status = manifest is null ? "Missing" : "Available" });
        }
        catch (Exception error) when (RegistryReadFailed(error, ct))
        {
            return Results.Ok(new { Status = "Unavailable" });
        }
    }

    internal static async Task<Candidate?> FindCandidateAsync(PortalDb db, ImageProject project, ReleaseDestination destination,
        Guid id, CancellationToken ct) =>
        await PublishedOperations(db, project).SingleOrDefaultAsync(row => row.Id == id, ct) is { } row
            ? ToCandidate(row, destination) : null;

    private static async Task<IResult> ReadAsync(HttpContext http, PortalDb db, ContainerRegistryReleases registries, CancellationToken ct)
    {
        var canPromote = http.Can(Permission.ProjectsMaintain);
        if (await ReadPublishedAsync(db, registries, BuildEndpoints.Project(http), ct) is not var (destination, images, stable, changes)) return Results.Ok(new { CanPromote = canPromote, Destination = (string?)null });
        return Results.Ok(new
        {
            CanPromote = canPromote,
            Destination = destination.Image,
            StableDigest = stable.Digest,
            RegistryUnavailable = stable.Unavailable,
            Candidates = images,
            Promotions = changes.Select(PublicPromotion)
        });
    }

    private static async Task<IResult> CompareAsync(Guid id, HttpContext http, PortalDb db, ContainerRegistryReleases registries, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var destination = await registries.ResolveAsync(project, ct);
        if (destination is null) return Results.NotFound();
        var history = await CandidatesAsync(db, project, destination, ct);
        var candidate = history.Find(item => item.Id == id);
        if (candidate is null || await ReadBuildAsync(db, project, candidate, ct) is not { } proposed) return Results.NotFound();
        var stable = await ReadStableAsync(registries, project, destination, ct);
        var stableCandidate = history.Find(item => item.Digest == stable.Digest);
        var baseline = stableCandidate is null ? null : await ReadBuildAsync(db, project, stableCandidate, ct);
        return Results.Ok(new { Destination = destination.Image, StableDigest = stable.Digest,
            RegistryUnavailable = stable.Unavailable, Baseline = baseline, Proposed = proposed });
    }

    /// <summary>The images that a project published to its registry of now, and what has the tag stable there. Null when it has no registry.</summary>
    internal static async Task<(ReleaseDestination Destination, List<Candidate> Images, StableTag Stable, List<StablePromotion> Changes)?> ReadPublishedAsync(PortalDb db, ContainerRegistryReleases registries,
        ImageProject project, CancellationToken ct)
    {
        if (await registries.ResolveAsync(project, ct) is not { } destination) return null;
        var images = await CandidatesAsync(db, project, destination, ct);
        var changes = await db.StablePromotions.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId && row.ProjectId == project.Id && row.Destination == destination.Image)
            .OrderByDescending(row => row.RequestedUtc).ThenByDescending(row => row.Id).Take(50).ToListAsync(ct);
        return (destination, images, await ReadStableAsync(registries, project, destination, ct), changes);
    }

    /// <summary>Asks the worker to give an image the tag stable.</summary>
    internal static async Task<(StablePromotion? Promotion, Refusal? Refusal)> PromoteAsync(PortalDb db, ContainerRegistryReleases registries, ImageProject project,
        MakeStable input, (Guid Id, string Name) actor, DateTime now, CancellationToken ct)
    {
        if (await registries.ResolveAsync(project, ct) is not { } destination) return (null, Refusal.Conflict("no-registry", "Choose in the project settings where its images go."));
        if (input.Repository is not null && input.Repository != destination.Image) return (null, Refusal.Conflict("changed", $"The project publishes to {destination.Image} now. Look at its images there."));
        var digest = input.Digest;
        var candidate = (await CandidatesAsync(db, project, destination, ct)).Find(row => row.Digest == digest);
        if (candidate is null || await ReadBuildAsync(db, project, candidate, ct) is null)
            return (null, Refusal.Conflict("unknown-image", $"This project didn't publish {digest} to {destination.Image}."));
        var stable = await ReadStableAsync(registries, project, destination, ct);
        if (stable.Unavailable) return (null, new(StatusCodes.Status503ServiceUnavailable, "registry-unavailable", "The registry is unavailable. Try again after checking the registry connection."));
        if (input.BasedOn is not null && input.BasedOn != (stable.Digest ?? "")) return (null, Refusal.Conflict("changed", "Stable changed. Look at the current image and try again."));
        if (stable.Digest == digest) return (null, Refusal.Conflict("already-stable", "This image is already stable."));

        var promotion = new StablePromotion
        {
            Id = Guid.NewGuid(), OrganizationId = project.OrganizationId, ProjectId = project.Id,
            PublicationId = candidate.Id, RegistryId = destination.RegistryId, Destination = destination.Image,
            Digest = digest, PreviousDigest = stable.Digest, ActorId = actor.Id, ActorName = actor.Name, RequestedUtc = now
        };
        db.StablePromotions.Add(promotion);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is
            SqlException { Number: 2601 or 2627 } or SqliteException { SqliteExtendedErrorCode: 2067 })
        {
            return (null, Refusal.Conflict(AzureDeployments.Busy, "Another image of this repository is becoming stable right now. Try again when that is done."));
        }
        return (promotion, null);
    }

    private static async Task<StableTag> ReadStableAsync(ContainerRegistryReleases registries, ImageProject project,
        ReleaseDestination destination, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var connection = await registries.ConnectAsync(project.OrganizationId, destination, write: false, deadline.Token);
            return new((await connection.ReadAsync("stable", deadline.Token))?.Digest, false);
        }
        catch (Exception error) when (RegistryReadFailed(error, ct))
        {
            return new(null, true);
        }
    }

    private static bool RegistryReadFailed(Exception error, CancellationToken ct) =>
        error is HttpRequestException or InvalidDataException or JsonException or CryptographicException or
            Azure.Identity.AuthenticationFailedException || (error is OperationCanceledException && !ct.IsCancellationRequested);

    private static async Task<List<Candidate>> CandidatesAsync(PortalDb db, ImageProject project,
        ReleaseDestination destination, CancellationToken ct)
    {
        var publications = await PublishedOperations(db, project)
            .OrderByDescending(row => row.CompletedUtc).ThenByDescending(row => row.Id).ToListAsync(ct);
        return publications.Select(row => ToCandidate(row, destination)).OfType<Candidate>().ToList();
    }

    private static Candidate? ToCandidate(PublishedOperation row, ReleaseDestination destination)
    {
        if (row.ParentId is not { } build || row.CompletedUtc is not { } completed || row.ResultJson is null) return null;
        var result = PortalJson.Decode<OperationResult>(row.ResultJson);
        if (result.Digest is not { } digest || !ContainerRegistryReleases.IsDigest(digest) ||
            result.Image != $"{destination.Image}@{digest}") return null;
        return new(row.Id, build, row.PackageId, row.Version, digest, Utc(completed));
    }

    private static async Task<BuildSnapshot?> ReadBuildAsync(PortalDb db, ImageProject project, Candidate candidate, CancellationToken ct)
    {
        var operations = ProjectOperations(db, project);
        var pair = await (from build in operations
            join plan in operations on build.ParentId equals (Guid?)plan.Id
            where build.Id == candidate.BuildId && build.Kind == OperationKind.Build && build.Status == OperationStatus.Succeeded &&
                plan.Kind == OperationKind.Plan && plan.Status == OperationStatus.Succeeded && plan.ResultJson != null
            select new { Input = plan.InputJson, Result = plan.ResultJson! }).SingleOrDefaultAsync(ct);
        if (pair is null || PortalJson.Decode<OperationResult>(pair.Result).Plan is not { } planData) return null;

        var input = PortalJson.Decode<OperationInput>(pair.Input);
        using var settings = JsonDocument.Parse(input.ShellSettings);
        var packages = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        if (planData.TryGetProperty("nuGetLock", out var lockFile) && lockFile.TryGetProperty("dependencies", out var dependencies))
        {
            foreach (var framework in dependencies.EnumerateObject())
            foreach (var entry in framework.Value.EnumerateObject())
                Add(entry.Name, entry.Value.GetProperty("resolved").GetString()!);
        }
        else
        {
            foreach (var entry in planData.GetProperty("packages").EnumerateArray())
                Add(entry.GetProperty("id").GetString()!, entry.GetProperty("version").GetString()!);
        }
        var snapshot = packages.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(entry => new LockedPackage(entry.Key, entry.Value.ToArray())).ToArray();
        return new(candidate, input.BaseImage, planData.GetProperty("baseImageDigest").GetString()!, snapshot, settings.RootElement.Clone());

        void Add(string id, string version)
        {
            if (!packages.TryGetValue(id, out var versions))
                packages[id] = versions = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            versions.Add(version);
        }
    }

    private static IQueryable<Operation> ProjectOperations(PortalDb db, ImageProject project) =>
        db.Operations.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId && row.ProjectId == project.Id);

    private static IQueryable<PublishedOperation> PublishedOperations(PortalDb db, ImageProject project) =>
        from operation in ProjectOperations(db, project)
        join package in db.Packages.AsNoTracking()
            on new { operation.OrganizationId, operation.ProjectId, Id = operation.PackageId }
            equals new { package.OrganizationId, package.ProjectId, package.Id }
        where operation.Kind == OperationKind.Publish && operation.Status == OperationStatus.Succeeded
        select new PublishedOperation
        {
            Id = operation.Id, ParentId = operation.ParentId, CompletedUtc = operation.CompletedUtc,
            ResultJson = operation.ResultJson, PackageId = package.PackageId, Version = package.Version
        };

    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private static object PublicPromotion(StablePromotion row) => new
    {
        row.Id, row.PublicationId, row.PreviousDigest, row.Digest, row.ActorName, row.Error,
        RequestedUtc = Utc(row.RequestedUtc), CompletedUtc = row.CompletedUtc is { } finished ? Utc(finished) : (DateTime?)null,
        Status = row.CompletedUtc is null ? "Pending" : row.Error is null ? "Succeeded" : "Failed"
    };

    internal sealed record Candidate(Guid Id, Guid BuildId, string PackageId, string Version, string Digest, DateTime PublishedUtc);
    private sealed class PublishedOperation
    {
        public Guid Id { get; init; }
        public Guid? ParentId { get; init; }
        public DateTime? CompletedUtc { get; init; }
        public string? ResultJson { get; init; }
        public required string PackageId { get; init; }
        public required string Version { get; init; }
    }
    private sealed record LockedPackage(string Id, string[] Versions);
    private sealed record BuildSnapshot(Candidate Candidate, string BaseImage, string BaseDigest, LockedPackage[] Packages, JsonElement ShellSettings);
    internal sealed record StableTag(string? Digest, bool Unavailable);
}
