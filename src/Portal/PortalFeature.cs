using System.Security.Claims;
using CShells.AspNetCore.Features;
using CShells.Features;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using MinimalEndpoints;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

[ShellFeature("Portal")]
public sealed class PortalFeature : IWebShellFeature
{
    internal const string IssuerClaim = "nuplane:issuer";

    public void ConfigureServices(IServiceCollection services) { }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        var api = endpoints.MapGroup("").RequireAuthorization();
        api.MapEndpointGroup().MapEndpointsFrom(typeof(PortalFeature).Assembly);
        api.MapGet("/projects", ProjectsAsync);
        api.MapOnboarding();
        api.MapWorkspace();
        api.MapConnectedSystem();
        api.MapOciRuntime();

        var project = api.MapOrganization("/projects/{project:guid}").RequirePermission(Permission.ProjectsRead);
        project.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var orgId = Guid.Parse((string)http.Request.RouteValues["org"]!);
            var projectId = Guid.Parse((string)http.Request.RouteValues["project"]!);
            var db = http.RequestServices.GetRequiredService<PortalDb>();
            var model = await db.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.OrganizationId == orgId && p.Id == projectId, http.RequestAborted);
            if (model is null) return Results.NotFound();
            http.Items[typeof(ImageProject)] = model;
            return await next(context);
        });
        var build = project.MapGroup("").RequirePermission(Permission.ImagesBuild);
        build.MapPresets(environment);
        if (environment?.IsDevelopment() == true)
        {
            build.MapGet("/preset/imports", ApplicationReleases.Imports);
            build.MapGet("/preset/releases", ApplicationReleases.History);
            build.MapGet("/preset/{id:guid}/deployment", ApplicationReleases.StatusAsync);
            build.MapPost("/preset/{id:guid}/deployment", ApplicationReleases.DeployAsync);
            build.MapGet("/preset/{id:guid}/release", ApplicationReleases.ReviewAsync);
            build.MapPost("/preset/{id:guid}/release", ApplicationReleases.PublishAsync)
                .RequirePermission(Permission.ImagesBuild, Permission.ImagesPublish);
        }
        build.MapPost("/packages", BuildEndpoints.UploadAsync);
        build.MapPost("/packages/from-feed", BuildEndpoints.ImportAsync);
        build.MapPost("/plans/{package:guid}", BuildEndpoints.PlanAsync);
        build.MapPost("/builds/{plan:guid}", BuildEndpoints.BuildAsync);
        project.MapPost("/publications/{build:guid}", BuildEndpoints.PublishAsync)
            .RequirePermission(Permission.ImagesPublish);
        project.MapGet("/publication-review/{build:guid}", BuildEndpoints.ReviewPublicationAsync)
            .RequirePermission(Permission.ImagesPublish);
        project.MapGet("/packages", BuildEndpoints.PackagesAsync);
        build.MapPost("/profile/plans", ProfileEndpoints.PlanAsync);
        project.MapGet("/profile", ProfileEndpoints.ReadAsync);
        project.MapGet("/packages/{package:guid}/features", ProfileEndpoints.FeaturesAsync);
        project.MapGet("/profile/feeds", async (HttpContext http, PortalDb db, ConfiguredFeed feed, CancellationToken ct) =>
            Results.Ok((await ProfileFeeds.AvailableAsync(http, db, feed, ct)).Select(s => new { s.Id, s.Name })));
        project.MapGet("/feeds/search", ProfileFeeds.SearchAsync);
        project.MapGet("/feed", BuildEndpoints.Feed);
        project.MapGet("/feed/versions", BuildEndpoints.FeedVersionsAsync);
        project.MapGet("/operations/live", OperationProgress.Watch);
        project.MapGet("/operations/{id:guid}", BuildEndpoints.GetAsync);
        project.MapGet("/operations/{id:guid}/logs", BuildEndpoints.LogsAsync);
        project.MapGet("/operations/{id:guid}/inputs", BuildEndpoints.InputsAsync);
        project.MapGet("/publications/{id:guid}/blueprint", BlueprintEndpoint.ReadAsync);
        project.MapReleases();
        project.MapDeployments();
        project.MapBerth();
        project.MapAutomaticBuilds();
    }

    internal static IQueryable<ImageProject> VisibleProjects(PortalDb db, ClaimsPrincipal user)
    {
        var issuer = user.FindFirstValue(IssuerClaim);
        var subject = user.FindFirstValue("sub");
        return db.Projects.AsNoTracking().Where(project => db.Memberships.Any(member =>
            member.OrganizationId == project.OrganizationId && member.Issuer == issuer && member.Subject == subject && member.Permissions.Contains(Permission.ProjectsRead)));
    }

    private static async Task<IResult> ProjectsAsync(PortalDb db, ClaimsPrincipal user, CancellationToken ct)
    {
        var rows = await (from project in VisibleProjects(db, user)
            join org in db.Organizations on project.OrganizationId equals org.Id
            select new
            {
                project.Id, project.OrganizationId, Organization = org.Name, OrganizationSlug = org.Slug, project.Name, project.Revision,
                NeedsBaseImage = project.BaseImage == "",
                LatestBuild = db.Operations.Where(op => op.OrganizationId == project.OrganizationId &&
                        op.ProjectId == project.Id && op.Kind == OperationKind.Build)
                    .OrderByDescending(op => op.CreatedUtc).ThenBy(op => op.Id)
                    .Select(op => new { op.Id, Status = op.Status.ToString(), Stage = op.Stage == null ? null : op.Stage.ToString(),
                        CreatedUtc = DateTime.SpecifyKind(op.CreatedUtc, DateTimeKind.Utc) }).FirstOrDefault()
            }).ToListAsync(ct);
        var names = new Dictionary<Guid, string>();
        foreach (var organization in rows.Select(row => row.OrganizationId).Distinct())
            foreach (var (id, name) in await Names.ReadPlannedAsync(db, organization, NamedKind.Project, ct)) names[id] = name;
        // The public API calls a project by its short name. Somebody can have made this one after the names were read.
        return Results.Ok(rows.Select(row => new
        {
            row.Id, row.OrganizationId, row.Organization, row.OrganizationSlug, row.Name, ShortName = names.GetValueOrDefault(row.Id), row.Revision, row.NeedsBaseImage, row.LatestBuild
        }));
    }
}

public sealed record PortalSession(string Name, string CsrfToken, bool CanProvisionOrganizations, string? Subject, bool WebServers, bool SendsInvitations, bool LocalDocker, string? BackupWarning);

[Get("session")]
public sealed class SessionEndpoint(IAntiforgery antiforgery, PortalDb db) : ApiEndpointWithoutRequest<PortalSession>
{
    public override async Task<PortalSession> HandleAsync(CancellationToken ct)
    {
        var token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken!;
        var user = HttpContext.User;
        var name = OrganizationAccess.DisplayName(user);
        if (name is not null)
            await OnboardingEndpoints.MembershipsFor(db, user).Where(row => row.DisplayName != name)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.DisplayName, name), ct);
        var host = HttpContext.Features.Get<PortalHostServices>()!.Provider;
        var canProvision = await host.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, Permission.InstallationManage);
        return new PortalSession(name ?? "Developer", token, canProvision.Succeeded, user.FindFirstValue("sub"),
            host.GetRequiredService<WebServers>().Enabled, host.GetRequiredService<InvitationEmail>().Enabled, host.GetRequiredService<LocalBerthClient>().Enabled,
            await OnboardingEndpoints.MembershipsFor(db, user).Allowed(Permission.InfrastructureManage).AnyAsync(ct)
                ? await host.GetRequiredService<BackupWarning>().ReadAsync(ct) : null);
    }
}
