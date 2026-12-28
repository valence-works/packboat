using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Builds images from packages. That takes minutes, so the answer is a build that the sender can follow.</summary>
internal static class Building
{
    private const int History = 100;

    public static void MapBuilding(this IEndpointRouteBuilder api)
    {
        var project = api.MapGroup("/projects/{project}").WithTags("Projects");
        project.MapPost("/packages", UploadAsync).RequirePermission(Permission.ImagesBuild).WithSummary("Adds a package to a project, up to 32 MB. A build can then use it")
            .Accepts<Stream>("application/octet-stream").Produces<ProjectPackage>().Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        project.MapPost("/builds", StartAsync).RequirePermission(Permission.ImagesBuild, Permission.ImagesPublish).WithSummary("Builds an image with other versions of packages, and publishes it")
            .Produces<Build>(StatusCodes.Status202Accepted).Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);
        var reading = project.MapGroup("/builds").RequirePermission(Permission.ProjectsRead).Refuses(StatusCodes.Status404NotFound);
        reading.MapGet("", ListAsync).WithSummary($"Lists the last {History} builds that programs started, newest first").Produces<Build[]>();
        reading.MapGet("/{build:guid}", ReadAsync).WithSummary("Shows how far a build is").Produces<Build>();
        reading.MapGet("/{build:guid}/log", LogAsync).WithSummary("Shows the log of a build").Produces<string>(contentType: "text/plain");
    }

    private static async Task<IResult> UploadAsync(string project, HttpContext http, PortalDb db, ArtifactStore artifacts, CancellationToken ct)
    {
        var row = await db.Projects.AsNoTracking().SingleAsync(row => row.OrganizationId == http.Caller().OrganizationId && row.Id == http.Named(NamedKind.Project).Id, ct);
        var (package, refusal) = await BuildEndpoints.ReceiveAsync(row, http.Request, db, artifacts, ct);
        return package is null ? refusal!.AsResult() : Results.Ok(new ProjectPackage(package.PackageId, package.Version));
    }

    private static async Task<IResult> StartAsync(string project, StartBuild? input, HttpContext http, PortalDb db, ProjectBuilds builds, CancellationToken ct)
    {
        var (started, refusal) = await builds.StartAsync(http.Caller().OrganizationId, http.Named(NamedKind.Project).Id, input?.Packages ?? [], http.Caller().Name, ct);
        if (started is null) return refusal!.AsResult();
        return Results.Accepted($"{PublicApi.Path}/projects/{project}/builds/{started.Id}", (await DescribeAsync(Builds(http, db).Where(row => row.Id == started.Id), db, ct)).Single());
    }

    private static async Task<IResult> ListAsync(string project, HttpContext http, PortalDb db, CancellationToken ct) =>
        Results.Ok(await DescribeAsync(Builds(http, db).OrderByDescending(row => row.RequestedUtc).Take(History), db, ct));

    private static async Task<IResult> ReadAsync(string project, Guid build, HttpContext http, PortalDb db, CancellationToken ct) =>
        await DescribeAsync(Builds(http, db).Where(row => row.Id == build), db, ct) is [var found] ? Results.Ok(found) : Unknown(project, build);

    private static async Task<IResult> LogAsync(string project, Guid build, HttpContext http, PortalDb db, ArtifactStore artifacts, CancellationToken ct)
    {
        if (await Builds(http, db).SingleOrDefaultAsync(row => row.Id == build, ct) is not { } found) return Unknown(project, build);
        // Each step has its own log, and leads to the one before.
        var steps = new Stack<Guid>();
        for (Guid? step = found.OperationId; step is { } id; step = await db.Operations.Where(row => row.OrganizationId == found.OrganizationId && row.ProjectId == found.ProjectId && row.Id == id).Select(row => row.ParentId).SingleAsync(ct))
            steps.Push(id);
        return Results.Stream(async output =>
        {
            foreach (var step in steps)
            {
                await using var log = await artifacts.OpenAsync(found.OrganizationId, found.ProjectId, step, "build.log", ct);
                if (log is not null) await log.CopyToAsync(output, ct);
            }
        }, "text/plain; charset=utf-8");
    }

    private static IResult Unknown(string project, Guid build) => new Refusal(StatusCodes.Status404NotFound, "unknown-build", $"{project} has no build {build}.").AsResult();

    private static IQueryable<ProjectBuild> Builds(HttpContext http, PortalDb db)
    {
        var (organization, project) = (http.Caller().OrganizationId, http.Named(NamedKind.Project).Id);
        return db.ProjectBuilds.AsNoTracking().Where(row => row.OrganizationId == organization && row.ProjectId == project);
    }

    private static async Task<Build[]> DescribeAsync(IQueryable<ProjectBuild> builds, PortalDb db, CancellationToken ct) => [.. (await builds
        .Select(row => new { Build = row, Input = db.Operations.Where(step => step.OrganizationId == row.OrganizationId && step.ProjectId == row.ProjectId && step.Id == row.Id).Select(step => step.InputJson).Single() })
        .ToListAsync(ct)).Select(row => Describe(row.Build, PortalJson.Decode<OperationInput>(row.Input)))];

    private static Build Describe(ProjectBuild row, OperationInput input) => new(row.Id,
        row switch { { CompletedUtc: null } => BuildStatus.Running, { Error: null } => BuildStatus.Succeeded, _ => BuildStatus.Failed },
        row.Step switch { OperationKind.Plan => BuildStep.Resolve, OperationKind.Build => BuildStep.Build, _ => BuildStep.Publish },
        row.RequestedBy, Reading.Utc(row.RequestedUtc), row.CompletedUtc is { } completed ? Reading.Utc(completed) : null,
        [.. input.DirectPackages().Select(package => new ProjectPackage(package.NuGetId, package.Version))],
        [.. (row.OtherChanges is { } changes ? PortalJson.Decode<DependencyChange[]>(changes) : []).Select(change => new PackageChange(change.PackageId, change.PreviousVersion, change.ProposedVersion))],
        row.Image, row.Error);
}
