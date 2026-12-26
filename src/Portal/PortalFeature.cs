using System.Security.Claims;
using CShells.AspNetCore.Features;
using CShells.Features;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using MinimalEndpoints;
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
        api.MapOrganizationAccess();
        api.MapWorkspace();
        api.MapConnectedSystem();
        api.MapOciRuntime();

        var project = api.MapGroup("/orgs/{org:guid}/projects/{project:guid}");
        project.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var orgId = Guid.Parse((string)http.Request.RouteValues["org"]!);
            var projectId = Guid.Parse((string)http.Request.RouteValues["project"]!);
            var db = http.RequestServices.GetRequiredService<PortalDb>();
            var membership = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking()
                .SingleOrDefaultAsync(row => row.OrganizationId == orgId, http.RequestAborted);
            if (membership is null) return Results.NotFound();
            var model = await db.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.OrganizationId == orgId && p.Id == projectId, http.RequestAborted);
            if (model is null) return Results.NotFound();
            if (!HttpMethods.IsGet(http.Request.Method) &&
                !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
                return Results.BadRequest(new { error = "Invalid request verification token." });
            http.Items[typeof(ImageProject)] = model;
            http.Items[typeof(Membership)] = membership;
            return await next(context);
        });
        var build = project.MapGroup("").AddEndpointFilter((context, next) => RequirePermission(context, next, publish: false));
        build.MapPresets(environment);
        if (environment?.IsDevelopment() == true)
        {
            build.MapGet("/preset/imports", ApplicationReleases.Imports);
            build.MapGet("/preset/releases", ApplicationReleases.History);
            build.MapGet("/preset/{id:guid}/deployment", ApplicationReleases.StatusAsync);
            build.MapPost("/preset/{id:guid}/deployment", ApplicationReleases.DeployAsync);
            build.MapGet("/preset/{id:guid}/release", ApplicationReleases.ReviewAsync);
            build.MapPost("/preset/{id:guid}/release", ApplicationReleases.PublishAsync)
                .AddEndpointFilter((context, next) => RequirePermission(context, next, publish: true));
        }
        build.MapPost("/packages", BuildEndpoints.UploadAsync);
        build.MapPost("/packages/from-feed", BuildEndpoints.ImportAsync);
        build.MapPost("/plans/{package:guid}", BuildEndpoints.PlanAsync);
        build.MapPost("/builds/{plan:guid}", BuildEndpoints.BuildAsync);
        project.MapPost("/publications/{build:guid}", BuildEndpoints.PublishAsync)
            .AddEndpointFilter((context, next) => RequirePermission(context, next, publish: true));
        project.MapGet("/publication-review/{build:guid}", BuildEndpoints.ReviewPublicationAsync)
            .AddEndpointFilter((context, next) => RequirePermission(context, next, publish: true));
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

    private static async ValueTask<object?> RequirePermission(EndpointFilterInvocationContext context, EndpointFilterDelegate next, bool publish)
    {
        var membership = (Membership)context.HttpContext.Items[typeof(Membership)]!;
        return membership.Role == MembershipRole.Owner || (publish ? membership.CanPublish : membership.CanBuild)
            ? await next(context) : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    internal static IQueryable<ImageProject> VisibleProjects(PortalDb db, ClaimsPrincipal user)
    {
        var issuer = user.FindFirstValue(IssuerClaim);
        var subject = user.FindFirstValue("sub");
        return db.Projects.AsNoTracking().Where(project => db.Memberships.Any(member =>
            member.OrganizationId == project.OrganizationId && member.Issuer == issuer && member.Subject == subject));
    }

    private static async Task<IResult> ProjectsAsync(PortalDb db, ClaimsPrincipal user, CancellationToken ct) =>
        Results.Ok(await (from project in VisibleProjects(db, user)
            join org in db.Organizations on project.OrganizationId equals org.Id
            select new
            {
                project.Id, project.OrganizationId, Organization = org.Name, project.Name, project.Revision,
                NeedsBaseImage = project.BaseImage == "",
                LatestBuild = db.Operations.Where(op => op.OrganizationId == project.OrganizationId &&
                        op.ProjectId == project.Id && op.Kind == OperationKind.Build)
                    .OrderByDescending(op => op.CreatedUtc).ThenBy(op => op.Id)
                    .Select(op => new { op.Id, Status = op.Status.ToString(), Stage = op.Stage == null ? null : op.Stage.ToString(),
                        CreatedUtc = DateTime.SpecifyKind(op.CreatedUtc, DateTimeKind.Utc) }).FirstOrDefault()
            }).ToListAsync(ct));
}

public sealed record PortalSession(string Name, string CsrfToken, bool CanProvisionOrganizations, string? Subject, bool WebServers, string? BackupWarning);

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
        var canProvision = await host.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, OnboardingEndpoints.OperatorPolicy);
        return new PortalSession(name ?? "Developer", token, canProvision.Succeeded, user.FindFirstValue("sub"),
            host.GetRequiredService<WebServers>().Enabled,
            await OnboardingEndpoints.MembershipsFor(db, user).AnyAsync(row => row.Role == MembershipRole.Owner, ct)
                ? await host.GetRequiredService<BackupWarning>().ReadAsync(ct) : null);
    }
}
