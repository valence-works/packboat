using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using ApplicationVersion = Packboat.Client.ApplicationVersion;
using Deployed = Nuplane.Portal.CloudEndpoints.DeployedApplication;

namespace Nuplane.Portal.Api;

/// <summary>Shows applications, environments and projects.</summary>
internal static class Reading
{
    public static void MapReading(this IEndpointRouteBuilder api)
    {
        var applications = api.MapGroup("/applications").WithTags("Applications").RequirePermission(Permission.ApplicationsRead);
        applications.MapGet("", async (HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct) =>
                Results.Ok(await ApplicationsAsync(http, db, await http.NamesAsync(NamedKind.Application), null, clock, ct)))
            .WithSummary("Lists the applications and where they are deployed").Produces<Application[]>();
        applications.MapGet("/{application}", async (string application, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct) =>
                Results.Ok((await ApplicationsAsync(http, db, [http.Named(NamedKind.Application)], http.Named(NamedKind.Application).Id, clock, ct)).Single()))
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

    private static async Task<Application[]> ApplicationsAsync(HttpContext http, PortalDb db, List<Named> applications, Guid? only, TimeProvider clock, CancellationToken ct)
    {
        var organization = http.Key().OrganizationId;
        var environments = (await http.NamesAsync(NamedKind.Environment)).ToDictionary(row => row.Id, row => row.Name);
        // A pipeline asks for its own application again and again, which must not get slower with everybody else's.
        string[]? targets = only is { } id ? [.. environments.Keys.Select(environment => AzureApplication.Target(organization, environment, id))] : null;
        var deployed = (await CloudEndpoints.DeployedAsync(db, organization, clock, ct, targets)).Where(row => environments.ContainsKey(row.Input.EnvironmentId)).ToLookup(row => row.Input.DefinitionId);
        var newest = Versions(db, organization).Where(row => !db.ApplicationVersions.Any(later => later.OrganizationId == organization && later.DefinitionId == row.DefinitionId && later.Version > row.Version));
        if (only is not null) newest = newest.Where(row => row.DefinitionId == only);
        var versions = await newest.Select(row => new { row.DefinitionId, row.Version, row.CreatedUtc }).ToDictionaryAsync(row => row.DefinitionId, ct);
        return [.. applications.Select(row => new Application(row.Name, row.Title, versions[row.Id].Version, Utc(versions[row.Id].CreatedUtc),
            [.. deployed[row.Id].Select(place => Describe(place, environments[place.Input.EnvironmentId])).OrderBy(place => place.Environment, StringComparer.Ordinal)]))];
    }

    private static async Task<IResult> VersionsAsync(string application, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var id = http.Named(NamedKind.Application).Id;
        var rows = await Versions(db, http.Key().OrganizationId).Where(row => row.DefinitionId == id).OrderByDescending(row => row.Version)
            .Select(row => new { row.Version, row.Name, row.CreatedUtc }).ToListAsync(ct);
        return Results.Ok(rows.Select(row => new ApplicationVersion(row.Version, row.Name, Utc(row.CreatedUtc))));
    }

    private static async Task<IResult> VersionAsync(string application, int version, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (id, name, _) = http.Named(NamedKind.Application);
        return await Versions(db, http.Key().OrganizationId).SingleOrDefaultAsync(row => row.DefinitionId == id && row.Version == version, ct) is { } row
            ? Results.Ok(new ApplicationContent(row.Version, row.Name, Utc(row.CreatedUtc), ApplicationFile.Write(PortalJson.Decode<ApplicationDefinition>(row.Document))))
            : new Refusal(StatusCodes.Status404NotFound, "unknown-version", $"{name} has no version {version}.").AsResult();
    }

    private static async Task<IResult> EnvironmentsAsync(HttpContext http, PortalDb db, CloudConnections connections, CancellationToken ct)
    {
        var places = (await CloudEndpoints.PlacesAsync(http.Key().OrganizationId, db, connections, ct)).ToDictionary(place => place.Id);
        return Results.Ok((await http.NamesAsync(NamedKind.Environment)).Select(row =>
            new DeploymentEnvironment(row.Name, row.Title, places.GetValueOrDefault(row.Id)?.Azure.Domain, places.ContainsKey(row.Id))));
    }

    private static async Task<IResult> ProjectsAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var projects = await http.NamesAsync(NamedKind.Project);
        var images = (await OciRuntimeEndpoints.PublishedImagesAsync(db, http.Key().OrganizationId, ct)).ToDictionary(row => row.Id);
        return Results.Ok(projects.Select(row =>
            new Project(row.Name, row.Title, images[row.Id].Image, images[row.Id].PublishedUtc is { } at ? Utc(at) : null)));
    }

    private static IQueryable<Persistence.ApplicationVersion> Versions(PortalDb db, Guid organization) =>
        db.ApplicationVersions.AsNoTracking().Where(row => row.OrganizationId == organization);

    private static Deployment Describe(Deployed row, string environment)
    {
        var (state, last) = (row.State, row.State.Last!);
        var health = row.Check?.Services.ToDictionary(service => service.Service);
        return new(environment, state.Current?.Version.Version, state.Previous?.Version.Version, state.Address, Read(row.Check?.State),
            new(row.Input.Action switch
                {
                    AzureApplicationAction.Deploy => ChangeKind.Deploy,
                    AzureApplicationAction.Rollback => ChangeKind.Rollback,
                    _ => ChangeKind.Remove
                }, row.Input.Release?.Version.Version, last.Status switch
                {
                    CloudOperationStatus.Succeeded => ChangeStatus.Succeeded,
                    CloudOperationStatus.Failed => ChangeStatus.Failed,
                    _ => ChangeStatus.Running
                }, last.Actor, Utc(last.RequestedUtc), last.CompletedUtc is { } completed ? Utc(completed) : null, last.Error, AzureApplicationState.Progress(last)?.Changed ?? []),
            [.. (state.Current?.Services ?? []).Select(service =>
            {
                var check = health?.GetValueOrDefault(service.Name);
                return new DeployedService(service.Name, service.Image, service.Copies, Read((HealthReading?)check?.State), check?.Reason);
            })]);
    }

    private static Health? Read(HealthReading? reading) => reading switch
    {
        null => null,
        HealthReading.Ready => Health.Ready,
        HealthReading.Degraded => Health.Degraded,
        HealthReading.Down => Health.Down,
        HealthReading.Checking => Health.Checking,
        _ => Health.Unknown
    };

    // SQLite forgets that a time is UTC.
    internal static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));
}
