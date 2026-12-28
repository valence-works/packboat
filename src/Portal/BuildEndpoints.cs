using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NuGet.Versioning;
using Nuplane.Portal.Persistence;
using Wolverine.EntityFrameworkCore;

namespace Nuplane.Portal;

public static partial class BuildEndpoints
{
    internal const int UploadLimit = 32 * 1024 * 1024;
    private const string InvalidPackage = "invalid-package";

    public static async Task<IResult> UploadAsync(HttpContext http, PortalDb db, ArtifactStore artifacts, CancellationToken ct) =>
        Registered(await ReceiveAsync(Project(http), http.Request, db, artifacts, ct));

    internal static async Task<(PackageVersion? Package, Refusal? Refusal)> ReceiveAsync(ImageProject project, HttpRequest request, PortalDb db, ArtifactStore artifacts, CancellationToken ct)
    {
        if (request.ContentLength is not (> 0 and <= UploadLimit) || request.ContentType != "application/octet-stream")
            return (null, Refusal.Invalid(InvalidPackage, "Upload a .nupkg using application/octet-stream (32 MiB maximum)."));
        return await RegisterPackageAsync(project, db, artifacts, async (stream, token) =>
        {
            await request.Body.CopyToAsync(stream, token);
            return true;
        }, ct);
    }

    private static IResult Registered((PackageVersion? Package, Refusal? Refusal) result) =>
        result.Package is { } package ? Results.Ok(new { package.Id, package.PackageId, package.Version }) : result.Refusal!.AsError();

    internal static async Task<IResult> Feed(HttpContext http, PortalDb db, ConfiguredFeed feed, CancellationToken ct)
    {
        var project = Project(http);
        var assigned = await AssignedFeedAsync(db, project, ct);
        var source = FeedAddress(project, assigned, feed);
        return Results.Ok(new { Enabled = source is not null, Name = assigned?.Name ?? (source is null ? null : "Portal default feed") });
    }

    internal static async Task<IResult> PackagesAsync(HttpContext http, PortalDb db, ArtifactStore artifacts,
        ILogger<PackageVersion> logger, ConfiguredFeed feed, CancellationToken ct)
    {
        var project = Project(http);
        var packages = await db.Packages
            .Where(item => item.OrganizationId == project.OrganizationId && item.ProjectId == project.Id)
            .OrderBy(item => item.PackageId).ThenByDescending(item => item.Version).ToListAsync(ct);

        // Versions registered before manifest metadata was stored still have their original archive.
        foreach (var package in packages.Where(item => item.Title is null))
        {
            try
            {
                await using var archive = await artifacts.OpenPackageAsync(project.OrganizationId, project.Id, package.Id, ct);
                var manifest = PackageManifest.Read(archive);
                if (manifest is null) continue;
                package.Title = manifest.Title;
                package.Description = manifest.Description;
            }
            catch (Exception error) when (PackageManifest.IsInvalid(error) || error is IOException or Azure.RequestFailedException or UnauthorizedAccessException)
            {
                logger.LogWarning(error, "Could not read the manifest for stored package {Id}.", package.Id);
            }
        }
        if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
        var sources = await ProfileFeeds.AvailableAsync(http, db, feed, ct);
        return Results.Ok(packages.Select(item => new
        {
            item.Id, item.PackageId, item.Version, item.Sha512, item.SourceFeed,
            FeedId = item.SourceFeed is null ? null : sources.FirstOrDefault(s => (s.Resource?.Address ?? feed.IndexUrl) == item.SourceFeed)?.Id,
            Title = item.Title ?? PackageManifest.TitleFromId(item.PackageId), item.Description
        }));
    }

    internal static async Task<IResult> ImportAsync(FeedPackage request, HttpContext http, PortalDb db,
        ArtifactStore artifacts, ConfiguredFeed feed, CancellationToken ct)
    {
        var project = Project(http);
        var selected = request.FeedId is { } sourceId
            ? (await ProfileFeeds.AvailableAsync(http, db, feed, ct)).SingleOrDefault(s => s.Id == sourceId)
            : null;
        if (request.FeedId.HasValue && selected is null) return Results.NotFound();
        var resource = selected is null ? await AssignedFeedAsync(db, project, ct) : selected.Resource;
        var source = selected is not null ? resource?.Address ?? feed.IndexUrl : FeedAddress(project, resource, feed);
        if (source is null) return Results.NotFound();
        return Identify(request.PackageId, request.Version) is { } identity
            ? Registered(await FetchAsync(project, identity, resource, source, db, artifacts, feed, ct))
            : Results.BadRequest(new { error = "Enter a valid NuGet package ID and exact version." });
    }

    /// <summary>The form in which Packboat stores a package. Null when this isn't a package ID with an exact version.</summary>
    internal static (string Id, string Version)? Identify(string? id, string? version)
    {
        id = id?.Trim().ToLowerInvariant();
        return id is not null && PackageIdPattern().IsMatch(id) && NuGetVersion.TryParse(version, out var parsed) &&
            parsed.ToNormalizedString().ToLowerInvariant() is { Length: <= 100 } normalized ? (id, normalized) : null;
    }

    /// <summary>Copies a package from a feed into the project.</summary>
    /// <param name="resource">The feed. Null is the default one of the installation.</param>
    internal static async Task<(PackageVersion? Package, Refusal? Refusal)> FetchAsync(ImageProject project, (string Id, string Version) package, WorkspaceResource? resource, string source,
        PortalDb db, ArtifactStore artifacts, ConfiguredFeed feed, CancellationToken ct)
    {
        if (source.Length > 512) return (null, new(StatusCodes.Status503ServiceUnavailable, "feed-unreachable", "The address of the package feed is too long."));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            return await RegisterPackageAsync(project, db, artifacts,
                (stream, token) => feed.CopyPackageAsync(package.Id, package.Version, resource, stream, UploadLimit, token), deadline.Token, package, source);
        }
        catch (Exception error) when (RunnerFeedEndpoints.IsFeedFailure(error, ct))
        {
            return (null, new(StatusCodes.Status502BadGateway, "feed-unreachable", "The configured feed could not return the package. Check the connection or try again."));
        }
    }

    internal static async Task<IResult> FeedVersionsAsync(string? packageId, Guid? feedId, bool? prerelease, int? skip, HttpContext http, PortalDb db, ConfiguredFeed feed, CancellationToken ct)
    {
        var id = packageId?.Trim().ToLowerInvariant();
        if (id is null || !PackageIdPattern().IsMatch(id)) return Results.BadRequest(new { error = "Enter a valid NuGet package ID." });
        var project = Project(http);
        var selected = feedId is null ? null : (await ProfileFeeds.AvailableAsync(http, db, feed, ct)).SingleOrDefault(s => s.Id == feedId);
        if (feedId.HasValue && selected is null) return Results.NotFound();
        var resource = selected is null ? await AssignedFeedAsync(db, project, ct) : selected.Resource;
        if (selected is null && FeedAddress(project, resource, feed) is null) return Results.NotFound();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var versions = await feed.ReadVersionsAsync(id, resource, timeout.Token);
            return versions is null ? Results.NotFound(new { error = $"The package was not found in {resource?.Name ?? "the portal default feed"}." }) : Results.Ok(ConfiguredFeed.EligibleVersions(versions, prerelease ?? true).Skip(Math.Max(0, skip ?? 0)).Take(200).Select(v => v.ToNormalizedString()));
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException or CryptographicException ||
            (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Results.Json(new { error = "Could not read versions from the assigned feed." }, statusCode: 502);
        }
    }

    internal static string? FeedAddress(ImageProject project, WorkspaceResource? resource, ConfiguredFeed feed) =>
        resource?.Address ?? (project.UsesLegacyBaseImage && project.FeedId is null ? feed.IndexUrl : null);

    internal static Task<WorkspaceResource?> AssignedFeedAsync(PortalDb db, ImageProject project, CancellationToken ct) =>
        project.FeedId is { } id ? db.Resources.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == project.OrganizationId &&
            row.Id == id && row.Kind == ResourceKind.Feed, ct) : Task.FromResult<WorkspaceResource?>(null);

    internal sealed record FeedPackage(string? PackageId, string? Version, Guid? FeedId = null);

    internal static async Task<PackageVersion?> ImportWatchedAsync(ImageProject project, WorkspaceResource resource,
        string id, string version, PortalDb db, ArtifactStore artifacts, ConfiguredFeed feed, CancellationToken ct)
    {
        var (package, _) = await RegisterPackageAsync(project, db, artifacts,
            (stream, token) => feed.CopyPackageAsync(id, version, resource, stream, UploadLimit, token), ct,
            (id, version), resource.Address);
        return package;
    }

    private static async Task<(PackageVersion? Package, Refusal? Refusal)> RegisterPackageAsync(ImageProject project, PortalDb db, ArtifactStore artifacts,
        Func<Stream, CancellationToken, Task<bool>> copy, CancellationToken ct,
        (string Id, string Version)? expected = null, string? sourceFeed = null)
    {
        var id = Guid.NewGuid();
        await using var file = new FileStream(Path.Combine(Path.GetTempPath(), $"nuplane-{id:N}.nupkg"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 8192, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        if (!await copy(file, ct)) return (null, new(StatusCodes.Status404NotFound, "unknown-package", "The package version was not found in the configured feed."));
        string packageId;
        string version;
        string digest;
        PackageManifest? manifest;
        try
        {
            file.Position = 0;
            digest = Convert.ToBase64String(await SHA512.HashDataAsync(file, ct));
            file.Position = 0;
            manifest = PackageManifest.Read(file);
            if (manifest is null)
                return (null, Refusal.Invalid(InvalidPackage, "The package requires one valid NuGet manifest."));
            packageId = manifest.Identity.Id.ToLowerInvariant();
            version = manifest.Identity.Version.ToNormalizedString().ToLowerInvariant();
            if (!PackageIdPattern().IsMatch(packageId) || version.Length > 100 ||
                (expected is { } identityFromFeed && identityFromFeed != (packageId, version)))
                return (null, Refusal.Invalid(InvalidPackage, "The package identity is invalid or differs from the requested version."));
        }
        catch (Exception error) when (PackageManifest.IsInvalid(error))
        {
            return (null, Refusal.Invalid(InvalidPackage, "The archive is not a valid NuGet package."));
        }

        var current = await FindVersionAsync(db, project, packageId, version, ct);
        if (current is not null) return ExistingPackage(current, digest);
        var package = new PackageVersion
        {
            Id = id, OrganizationId = project.OrganizationId, ProjectId = project.Id, PackageId = packageId,
            Version = version, Sha512 = digest, SourceFeed = sourceFeed, Title = manifest.Title, Description = manifest.Description
        };
        var committed = false;
        try
        {
            file.Position = 0;
            await artifacts.PutPackageAsync(project.OrganizationId, project.Id, id, file, ct);
            db.Packages.Add(package);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException)
            {
                db.Entry(package).State = EntityState.Detached;
                current = await FindVersionAsync(db, project, packageId, version, ct);
                if (current is null) throw;
                return ExistingPackage(current, digest);
            }
            committed = true;
            return (package, null);
        }
        finally
        {
            if (!committed) await artifacts.DeletePackageAsync(project.OrganizationId, project.Id, id, CancellationToken.None);
        }
    }

    internal static Task<PackageVersion?> FindVersionAsync(PortalDb db, ImageProject project, string id, string version, CancellationToken ct) =>
        db.Packages.SingleOrDefaultAsync(x => x.OrganizationId == project.OrganizationId && x.ProjectId == project.Id &&
            x.PackageId == id && x.Version == version, ct);

    private static (PackageVersion?, Refusal?) ExistingPackage(PackageVersion package, string digest) => package.Sha512 == digest ? (package, null)
        : (null, Refusal.Conflict("package-differs", "This package version already exists with different contents. Upload the original archive or pack it with a new version."));

    public static async Task<IResult> PlanAsync(Guid package, HttpContext http, PortalDb db, IConfiguration config, ArtifactStore artifacts, CancellationToken ct)
    {
        var project = Project(http);
        var upload = await db.Packages.FindAsync([project.OrganizationId, project.Id, package], ct);
        if (upload is null) return Results.NotFound();
        using var settings = JsonDocument.Parse(project.ShellSettings);
        var error = await ProfileEndpoints.ValidateSettingsAsync(settings.RootElement, project, [upload], artifacts, ct);
        if (error is not null) return Results.BadRequest(new { error });
        return await QueuePlanAsync(project, upload, http, db, config, ct, project.ShellSettings, null, project.FeedId is { } id ? [id] : []);
    }

    internal static async Task<IResult> QueuePlanAsync(ImageProject project, PackageVersion upload, HttpContext http, PortalDb db,
        IConfiguration config, CancellationToken ct, string shellSettings, ProfilePackage[]? additional, Guid[] sources)
    {
        var (input, refusal) = await PlanInputAsync(project, upload, db, config, shellSettings, additional, sources, ct);
        if (input is null) return refusal!.AsError();
        if (additional is not null)
        {
            db.Projects.Attach(project);
            project.ProfilePlanId = input.OperationId;
        }
        return await EnqueueAsync(input, http, db, ct);
    }

    /// <summary>Everything that resolving these packages for this project needs.</summary>
    /// <param name="additional">The packages after the first one. Null when the project has no reviewed set of packages.</param>
    internal static async Task<(OperationInput? Input, Refusal? Refusal)> PlanInputAsync(ImageProject project, PackageVersion upload, PortalDb db,
        IConfiguration config, string shellSettings, ProfilePackage[]? additional, Guid[] sources, CancellationToken ct)
    {
        if (project.BaseImage.Length == 0)
            return (null, Refusal.Conflict("no-base-image", "Choose a base image in project settings before reviewing the plan."));
        var destination = await PublicationTargetAsync(project, db, ct);
        if (project.RegistryId.HasValue && destination is null)
            return (null, Refusal.Conflict("no-registry", "The configured destination registry is unavailable."));
        var platform = config["Portal:Platform"] ?? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux/arm64" : "linux/amd64");
        return (new OperationInput(project.OrganizationId, project.Id, Guid.NewGuid(), upload.Id, OperationKind.Plan,
            null, upload.PackageId, upload.Version, upload.Sha512, project.BaseImage, shellSettings, platform, upload.SourceFeed,
            project.Revision, destination, sources.Length > 0 ? sources[0] : null, AdditionalPackages: additional, AdditionalFeedIds: sources.Length > 1 ? sources[1..] : null,
            ProjectSettingsHash: additional is null ? null : ProfileEndpoints.Hash(project.ShellSettings),
            PublicationDeferred: destination is null && !project.UsesLegacyBaseImage), null);
    }

    public static Task<IResult> BuildAsync(Guid plan, HttpContext http, PortalDb db, CancellationToken ct) =>
        ContinueAsync(plan, OperationKind.Plan, OperationKind.Build, http, db, ct);

    public static Task<IResult> PublishAsync(Guid build, int? destinationRevision, HttpContext http, PortalDb db, CancellationToken ct) =>
        ContinueAsync(build, OperationKind.Build, OperationKind.Publish, http, db, ct, destinationRevision);

    public static async Task<IResult> ReviewPublicationAsync(Guid build, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var parent = await FindAsync(build, http, db, ct);
        if (parent is not { Kind: OperationKind.Build, Status: OperationStatus.Succeeded, ResultJson: not null } ||
            !PortalJson.Decode<OperationInput>(parent.InputJson).PublicationDeferred) return Results.NotFound();
        var project = Project(http);
        var existing = await FindChildAsync(db, parent.OrganizationId, parent.ProjectId, parent.Id, OperationKind.Publish, ct);
        var target = existing is null ? await PublicationTargetAsync(project, db, ct)
            : PortalJson.Decode<OperationInput>(existing.InputJson).Destination;
        return Results.Ok(new { BuildId = parent.Id, Image = PortalJson.Decode<OperationResult>(parent.ResultJson).Image,
            ProjectRevision = project.Revision, Destination = target, PublicationId = existing?.Id });
    }

    private static async Task<PublicationTarget?> PublicationTargetAsync(ImageProject project, PortalDb db, CancellationToken ct)
    {
        if (project.RegistryId is not { } id || project.Repository is not { } repository) return null;
        var registry = await db.Resources.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == project.OrganizationId &&
            row.Id == id && row.Kind == ResourceKind.Registry, ct);
        return registry is null ? null : new PublicationTarget(registry.Id, registry.Address, repository, registry.CloudConnectionId.HasValue);
    }

    private static async Task<IResult> ContinueAsync(Guid id, OperationKind prior, OperationKind next, HttpContext http,
        PortalDb db, CancellationToken ct, int? destinationRevision = null)
    {
        var parent = await FindAsync(id, http, db, ct);
        if (parent is null || parent.Kind != prior) return Results.NotFound();
        if (parent.Status != OperationStatus.Succeeded)
            return Results.Conflict(new { error = "The prerequisite operation has not succeeded." });

        var approved = PortalJson.Decode<OperationInput>(parent.InputJson);
        var deferred = next == OperationKind.Publish && approved.PublicationDeferred;
        var existing = await FindChildAsync(db, parent.OrganizationId, parent.ProjectId, id, next, ct);
        if (existing is not null) return ExistingContinuation(existing, deferred ? destinationRevision : null);
        if (next == OperationKind.Build && approved.Automatic is not null)
            return Results.Conflict(new { error = "Review an explicit build to build this package manually." });
        if (next == OperationKind.Build && approved.ProjectRevision != Project(http).Revision)
            return Results.Conflict(new { error = "Project settings changed. Review a new plan before building." });

        if (deferred)
        {
            var project = Project(http);
            if (await PublicationTargetAsync(project, db, ct) is not { } destination)
                return Results.Conflict(new { error = "Connect a destination registry before publishing this build." });
            if (destinationRevision != project.Revision)
                return Results.Conflict(new { error = "Review the current publication destination before confirming." });
            approved = approved with { Destination = destination, PublicationRevision = destinationRevision };
            // Check the reviewed project revision in the same commit that records the publication.
            db.Projects.Attach(project).Property(row => row.Revision).IsModified = true;
        }

        var input = approved with
        {
            OperationId = Guid.NewGuid(), ParentId = parent.Id, Kind = next
        };
        return await EnqueueAsync(input, http, db, ct);
    }

    internal static Task<Operation?> FindChildAsync(PortalDb db, Guid org, Guid project, Guid id, OperationKind kind, CancellationToken ct) =>
        db.Operations.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == org && x.ProjectId == project &&
            x.ParentId == id && x.Kind == kind, ct);

    private static IResult ExistingContinuation(Operation existing, int? publicationRevision)
    {
        var recorded = PortalJson.Decode<OperationInput>(existing.InputJson);
        return recorded.PublicationRevision == publicationRevision ? Accepted(existing)
            : Results.Conflict(new { error = "This build already has a publication. Refresh the review to open it." });
    }

    private static async Task<IResult> EnqueueAsync(OperationInput input, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var outbox = http.Features.Get<PortalHostServices>()!.Provider.GetRequiredService<IDbContextOutbox>();
        try { return Accepted(await QueueAsync(input, db, outbox, ct)); }
        catch (DbUpdateException error) when (input.ParentId.HasValue)
        {
            var existing = await FindChildAsync(db, input.OrganizationId, input.ProjectId, input.ParentId.Value, input.Kind, ct);
            if (existing is not null) return ExistingContinuation(existing, input.PublicationRevision);
            if (error is DbUpdateConcurrencyException && input.PublicationRevision.HasValue)
                return Results.Conflict(new { error = "Review the current publication destination before confirming." });
            throw;
        }
    }

    internal static async Task<Operation> QueueAsync(OperationInput input, PortalDb db, IDbContextOutbox outbox,
        CancellationToken ct, string? automaticKey = null)
    {
        var operation = new Operation
        {
            OrganizationId = input.OrganizationId, ProjectId = input.ProjectId, Id = input.OperationId, Kind = input.Kind,
            PackageId = input.PackageId, ParentId = input.ParentId, InputJson = PortalJson.Encode(input),
            AutomaticBaselineId = input.Automatic?.BaselineBuildId, AutomaticPlanKey = automaticKey
        };
        db.Operations.Add(operation);
        outbox.Enroll(db);
        await outbox.PublishAsync(new DispatchOperation(input.OrganizationId, input.ProjectId, input.OperationId));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return operation;
    }

    public static async Task<IResult> GetAsync(Guid id, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var operation = await FindAsync(id, http, db, ct);
        return operation is null ? Results.NotFound() : Results.Ok(OperationDetails.From(operation));
    }

    public static async Task<IResult> LogsAsync(Guid id, HttpContext http, PortalDb db, ArtifactStore artifacts, CancellationToken ct)
    {
        var operation = await FindAsync(id, http, db, ct);
        if (operation is null) return Results.NotFound();
        var log = await artifacts.OpenAsync(operation.OrganizationId, operation.ProjectId, id, "build.log", ct);
        return log is null ? Results.Text("", "text/plain") : Results.Stream(log, "text/plain");
    }

    public static async Task<IResult> InputsAsync(Guid id, HttpContext http, PortalDb db, ArtifactStore artifacts, CancellationToken ct)
    {
        var operation = await FindAsync(id, http, db, ct);
        if (operation is not { Kind: OperationKind.Plan, Status: OperationStatus.Succeeded }) return Results.NotFound();
        var input = await artifacts.OpenAsync(operation.OrganizationId, operation.ProjectId, id, "inputs.zip", ct);
        return input is null ? Results.NotFound() : Results.Stream(input, "application/zip", "packboat-build-inputs.zip");
    }

    private static IResult Accepted(Operation op) =>
        Results.Accepted($"/api/orgs/{op.OrganizationId}/projects/{op.ProjectId}/operations/{op.Id}", new { op.Id });

    internal static ImageProject Project(HttpContext http) => (ImageProject)http.Items[typeof(ImageProject)]!;

    internal static IQueryable<Operation> ProjectOperations(PortalDb db, ImageProject project) =>
        db.Operations.AsNoTracking().Where(x => x.OrganizationId == project.OrganizationId && x.ProjectId == project.Id);

    private static Task<Operation?> FindAsync(Guid id, HttpContext http, PortalDb db, CancellationToken ct) =>
        ProjectOperations(db, Project(http)).SingleOrDefaultAsync(x => x.Id == id, ct);

    [GeneratedRegex(@"\A[a-z0-9_][a-z0-9_.-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageIdPattern();
}
