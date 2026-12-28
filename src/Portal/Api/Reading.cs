using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using ApplicationDefinition = Nuplane.Portal.Persistence.ApplicationDefinition;
using ApplicationVersion = Packboat.Client.ApplicationVersion;

namespace Nuplane.Portal.Api;

/// <summary>Shows applications, environments and projects.</summary>
internal static class Reading
{
    public static void MapReading(this IEndpointRouteBuilder api)
    {
        var applications = api.MapGroup("/applications").WithTags("Applications").RequirePermission(Permission.ApplicationsRead);
        applications.MapGet("", async (HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct) =>
                Results.Ok(await ApplicationsAsync(http, db, await http.NamesAsync(NamedKind.Application), null, deployments, ct)))
            .WithSummary("Lists the applications and where they are deployed").Produces<Application[]>();
        applications.MapGet("/{application}", async (string application, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct) =>
                Results.Ok((await ApplicationsAsync(http, db, [http.Named(NamedKind.Application)], http.Named(NamedKind.Application).Id, deployments, ct)).Single()))
            .WithSummary("Shows an application and where it is deployed").Produces<Application>().Refuses(StatusCodes.Status404NotFound);
        applications.MapGet("/{application}/versions", VersionsAsync)
            .WithSummary("Lists the saved versions of an application, newest first").Produces<ApplicationVersion[]>().Refuses(StatusCodes.Status404NotFound);
        // The file has the settings of the application. In the portal, only people who may change it see those.
        applications.MapGet("/{application}/versions/{version:int}", VersionAsync).RequirePermission(Permission.ApplicationsEdit)
            .WithSummary("Shows a saved version as an application file").Produces<ApplicationContent>().Refuses(StatusCodes.Status404NotFound);

        api.MapGet("/environments", EnvironmentsAsync).WithTags("Environments").RequirePermission(Permission.InfrastructureRead)
            .WithSummary("Lists the environments").Produces<DeploymentEnvironment[]>();
        api.MapGet("/projects", ProjectsAsync).WithTags("Projects").RequirePermission(Permission.ProjectsRead)
            .WithSummary("Lists the projects and the newest image of each").Produces<Project[]>();
    }

    private static async Task<Application[]> ApplicationsAsync(HttpContext http, PortalDb db, List<Named> applications, Guid? only, AzureDeployments deployments, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        var environments = (await http.NamesAsync(NamedKind.Environment)).ToDictionary(row => row.Id, row => row.Name);
        // A pipeline asks for its own application again and again, which must not get slower with everybody else's.
        string[]? targets = only is { } id ? [.. environments.Keys.Select(environment => AzureApplication.Target(organization, environment, id))] : null;
        var deployed = (await deployments.ReadAsync(organization, ct, targets)).Where(row => environments.ContainsKey(row.Input.EnvironmentId)).ToLookup(row => row.Input.DefinitionId);
        var newest = Versions(db, organization).Where(row => !db.ApplicationVersions.Any(later => later.OrganizationId == organization && later.DefinitionId == row.DefinitionId && later.Version > row.Version));
        if (only is not null) newest = newest.Where(row => row.DefinitionId == only);
        var versions = await newest.Select(row => new { row.DefinitionId, row.Version, row.CreatedUtc, row.Origin }).ToDictionaryAsync(row => row.DefinitionId, ct);
        return [.. applications.Select(row => new Application(row.Name, row.Title, versions[row.Id].Version, Utc(versions[row.Id].CreatedUtc),
            [.. deployed[row.Id].Select(place => Deploying.Describe(place, environments[place.Input.EnvironmentId])).OrderBy(place => place.Environment, StringComparer.Ordinal)],
            versions[row.Id].Origin is { } origin ? PortalJson.Decode<TemplateOrigin>(origin).Name : null))];
    }

    private static async Task<IResult> VersionsAsync(string application, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var id = http.Named(NamedKind.Application).Id;
        var rows = await Versions(db, http.Caller().OrganizationId).Where(row => row.DefinitionId == id).OrderByDescending(row => row.Version)
            .Select(row => new { row.Version, row.Name, row.CreatedUtc }).ToListAsync(ct);
        return Results.Ok(rows.Select(row => new ApplicationVersion(row.Version, row.Name, Utc(row.CreatedUtc))));
    }

    private static async Task<IResult> VersionAsync(string application, int version, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (id, name, _) = http.Named(NamedKind.Application);
        return await Versions(db, http.Caller().OrganizationId).SingleOrDefaultAsync(row => row.DefinitionId == id && row.Version == version, ct) is { } row
            ? Results.Ok(new ApplicationContent(row.Version, row.Name, Utc(row.CreatedUtc), ApplicationFile.Write(PortalJson.Decode<ApplicationDefinition>(row.Document))))
            : UnknownVersion(name, version).AsResult();
    }

    internal static Refusal UnknownVersion(string application, int version) => new(StatusCodes.Status404NotFound, "unknown-version", $"{application} has no version {version}.");

    private static async Task<IResult> EnvironmentsAsync(HttpContext http, AzureDeployments deployments, CancellationToken ct)
    {
        var places = (await deployments.PlacesAsync(http.Caller().OrganizationId, ct)).ToDictionary(place => place.Id);
        return Results.Ok((await http.NamesAsync(NamedKind.Environment)).Select(row =>
            new DeploymentEnvironment(row.Name, row.Title, places.GetValueOrDefault(row.Id)?.Azure.Domain, places.ContainsKey(row.Id))));
    }

    private static async Task<IResult> ProjectsAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var projects = await http.NamesAsync(NamedKind.Project);
        var images = (await OciRuntimeEndpoints.PublishedImagesAsync(db, http.Caller().OrganizationId, ct)).ToDictionary(row => row.Id);
        return Results.Ok(projects.Select(row =>
            new Project(row.Name, row.Title, images[row.Id].Image, images[row.Id].PublishedUtc is { } at ? Utc(at) : null)));
    }

    private static IQueryable<Persistence.ApplicationVersion> Versions(PortalDb db, Guid organization) =>
        db.ApplicationVersions.AsNoTracking().Where(row => row.OrganizationId == organization);

    // SQLite forgets that a time is UTC.
    internal static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
}
