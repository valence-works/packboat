using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Decides which image of a project is stable, and who maintains the project.</summary>
internal static class Releasing
{
    /// <summary>What it takes to choose maintainers. Nobody hands out or takes away more than they have.</summary>
    private static readonly string[] Changing = [Permission.ProjectsManage, Permission.ProjectsMaintain];

    public static void MapReleasing(this IEndpointRouteBuilder api)
    {
        var project = api.MapGroup("/projects/{project}").WithTags("Projects");
        project.MapGet("/releases", ReadAsync).RequirePermission(Permission.ProjectsRead).WithSummary("Lists the images that a project published, and shows which one has the tag stable")
            .Produces<ProjectReleases>().Refuses(StatusCodes.Status404NotFound);
        project.MapPost("/stable", PromoteAsync).RequirePermission(Permission.ProjectsMaintain).WithSummary("Gives an image the tag stable")
            .Produces<StableChange>(StatusCodes.Status202Accepted).Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);
        project.MapGet("/stable/{change:guid}", ProgressAsync).RequirePermission(Permission.ProjectsRead).WithSummary("Shows how far that is")
            .Produces<StableChange>().Refuses(StatusCodes.Status404NotFound);

        project.MapGet("/maintainers", MaintainersAsync).RequirePermission(Permission.ProjectsManage).WithSummary("Lists who maintains a project")
            .Produces<Maintainer[]>().Refuses(StatusCodes.Status404NotFound);
        var changing = project.MapGroup("/maintainers/{member:guid}").RequirePermission(Changing).Refuses(StatusCodes.Status404NotFound);
        changing.MapPut("", AddMaintainerAsync).WithSummary("Lets a member maintain a project").Produces(StatusCodes.Status204NoContent);
        changing.MapDelete("", RemoveMaintainerAsync).WithSummary("Takes that away again").Produces(StatusCodes.Status204NoContent).Refuses(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ReadAsync(string project, HttpContext http, PortalDb db, ContainerRegistryReleases registries, CancellationToken ct) =>
        Results.Ok(await ReleaseEndpoints.ReadPublishedAsync(db, registries, await ProjectAsync(http, db, ct), ct) is var (destination, images, stable, changes)
            ? new ProjectReleases(destination.Image, stable.Digest, stable.Unavailable, [.. images.Select(row => new ReleasedImage(row.Digest, row.PackageId, row.Version, Reading.Utc(row.PublishedUtc)))], [.. changes.Select(Describe)])
            : new ProjectReleases(null, null, false, [], []));

    private static async Task<IResult> PromoteAsync(string project, MakeStable input, HttpContext http, PortalDb db, ContainerRegistryReleases registries, TimeProvider clock, CancellationToken ct)
    {
        var caller = http.Caller();
        var (promotion, refusal) = await ReleaseEndpoints.PromoteAsync(db, registries, await ProjectAsync(http, db, ct), input,
            (caller.Member?.Id ?? caller.Key!.Id, caller.Name), clock.GetUtcNow().UtcDateTime, ct);
        return promotion is null ? refusal!.AsResult() : Results.Accepted($"{PublicApi.Path}/projects/{project}/stable/{promotion.Id}", Describe(promotion));
    }

    private static async Task<IResult> ProgressAsync(string project, Guid change, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (organization, id) = Scope(http);
        return await db.StablePromotions.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization && row.ProjectId == id && row.Id == change, ct) is { } row ? Results.Ok(Describe(row))
            : new Refusal(StatusCodes.Status404NotFound, "unknown-change", $"There is no change {change} of what is stable in {project}.").AsResult();
    }

    private static async Task<IResult> MaintainersAsync(string project, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (organization, id) = Scope(http);
        return Results.Ok((await db.Memberships.AsNoTracking().Where(row => row.OrganizationId == organization && (row.Permissions.Contains(Permission.ProjectsMaintain) ||
                db.ProjectMaintainers.Any(its => its.OrganizationId == organization && its.ProjectId == id && its.MemberId == row.Id)))
            .OrderBy(row => row.DisplayName ?? row.Email).ThenBy(row => row.Id).ToListAsync(ct))
            .Select(row => new Maintainer(row.Id, row.DisplayName ?? row.Email, row.Permissions.Contains(Permission.ProjectsMaintain))));
    }

    private static async Task<IResult> AddMaintainerAsync(string project, Guid member, HttpContext http, PortalDb db, CancellationToken ct) =>
        (await People.ChangeAsync(http, db, Changing, async _ =>
        {
            var (organization, id) = Scope(http);
            if (await db.Memberships.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == member, ct) is not { } found) return Unknown(member);
            if (found.Permissions.Contains(Permission.ProjectsMaintain) || await Assigned(db, organization, id, member).AnyAsync(ct)) return null;
            db.ProjectMaintainers.Add(new() { OrganizationId = organization, ProjectId = id, MemberId = member });
            await db.SaveChangesAsync(ct);
            return null;
        }, ct))?.AsResult() ?? Results.NoContent();

    private static async Task<IResult> RemoveMaintainerAsync(string project, Guid member, HttpContext http, PortalDb db, CancellationToken ct) =>
        (await People.ChangeAsync(http, db, Changing, async _ =>
        {
            var (organization, id) = Scope(http);
            if (await db.Memberships.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == member, ct) is not { } found) return Unknown(member);
            if (found.Permissions.Contains(Permission.ProjectsMaintain))
                return Refusal.Conflict("by-role", $"{found.DisplayName ?? found.Email ?? "This member"} maintains every project through a role. Take away that role instead.");
            await Assigned(db, organization, id, member).ExecuteDeleteAsync(ct);
            return null;
        }, ct))?.AsResult() ?? Results.NoContent();

    private static IQueryable<ProjectMaintainer> Assigned(PortalDb db, Guid organization, Guid project, Guid member) =>
        db.ProjectMaintainers.Where(row => row.OrganizationId == organization && row.ProjectId == project && row.MemberId == member);

    private static (Guid Organization, Guid Project) Scope(HttpContext http) => (http.Caller().OrganizationId, http.Named(NamedKind.Project).Id);

    private static Task<ImageProject> ProjectAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (organization, id) = Scope(http);
        return db.Projects.AsNoTracking().SingleAsync(row => row.OrganizationId == organization && row.Id == id, ct);
    }

    private static Refusal Unknown(Guid member) => new(StatusCodes.Status404NotFound, "unknown-member", $"There is no member {member}.");

    private static StableChange Describe(StablePromotion row) => new(row.Id, row.Digest, row.PreviousDigest,
        row.CompletedUtc is null ? ChangeStatus.Running : row.Error is null ? ChangeStatus.Succeeded : ChangeStatus.Failed,
        row.ActorName, Reading.Utc(row.RequestedUtc), row.CompletedUtc is { } completed ? Reading.Utc(completed) : null, row.Error);
}
