using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class WorkspaceEndpoints
{
    public static void MapWorkspace(this RouteGroupBuilder api)
    {
        var workspace = api.MapOrganization("/workspace").RequirePermission(Permission.InfrastructureManage);
        workspace.MapGet("/resources", ReadAssignedResourcesAsync).RequirePermission(Permission.InfrastructureRead);
        workspace.MapGet("/registry-facilities", ReadRegistryFacilitiesAsync).RequirePermission(Permission.InfrastructureRead);
        workspace.MapGet("", ReadAsync);
        workspace.MapCloudRegistries();
        workspace.MapCloudEnvironments();
    }

    private static async Task<IResult> ReadAssignedResourcesAsync(Guid org, PortalDb db, HttpContext http, CancellationToken ct)
    {
        var projects = PortalFeature.VisibleProjects(db, http.User).Where(project => project.OrganizationId == org);
        var resources = await db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org &&
            projects.Any(project => project.BaseImageId == resource.Id || project.FeedId == resource.Id || project.RegistryId == resource.Id))
            .OrderBy(resource => resource.Name).ToListAsync(ct);
        return Results.Ok(resources.Select(PublicResource));
    }

    private static async Task<IResult> ReadRegistryFacilitiesAsync(Guid org, PortalDb db, HttpContext http, CancellationToken ct)
    {
        var consumers = await PortalFeature.VisibleProjects(db, http.User)
            .Where(project => project.OrganizationId == org && project.RegistryId != null)
            .Select(project => new { project.Id, project.Name, project.RegistryId, project.Repository })
            .OrderBy(project => project.Name).ToListAsync(ct);
        var assigned = consumers.Select(project => project.RegistryId!.Value).Distinct().ToArray();
        var registries = db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org && resource.Kind == ResourceKind.Registry);
        if (!http.Can(Permission.InfrastructureManage)) registries = registries.Where(resource => assigned.Contains(resource.Id));
        var entries = await registries.OrderBy(resource => resource.Name)
            .Select(resource => new { resource.Id, resource.Name, resource.Address, Managed = resource.CloudConnectionId != null }).ToListAsync(ct);
        var uses = consumers.ToLookup(project => project.RegistryId);
        return Results.Ok(entries.Select(resource => new { resource.Id, resource.Name, resource.Address, resource.Managed,
            Consumers = uses[resource.Id].Select(project => new { project.Id, project.Name, project.Repository }) }));
    }

    private static async Task<IResult> ReadAsync(Guid org, PortalDb db, IConfiguration configuration, IHostEnvironment environment, LocalBerthClient runner, CancellationToken ct)
    {
        var resources = await db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org)
            .OrderBy(resource => resource.Name).ToListAsync(ct);
        var projects = await db.Projects.AsNoTracking().Where(project => project.OrganizationId == org)
            .OrderBy(project => project.Name).ToListAsync(ct);
        var names = new Dictionary<Guid, string>();
        foreach (var kind in new[] { NamedKind.Project, NamedKind.Feed, NamedKind.Registry })
            foreach (var row in await Names.ReadAsync(db, org, kind, ct)) names[row.Id] = row.Name;
        return Results.Ok(new
        {
            Resources = resources.Select(row => PublicResource(row, names.GetValueOrDefault(row.Id))), Projects = projects.Select(row => PublicProject(row, names[row.Id])),
            ManagedRepositoryPrefix = ManagedRegistry.RepositoryPrefix(configuration), SuggestedBaseImage = Seed.BaseImage, StarterSettings = Seed.ShellSettings,
            PublicDockerHub = runner.Enabled && OciSources.For(org, configuration["Workspace:DevelopmentRegistry"], configuration)
                .Any(source => source is { Id: "docker-hub", Registry: "docker.io", Namespace.Length: 0 }),
            DevelopmentRegistry = environment.IsDevelopment() ? configuration["Workspace:DevelopmentRegistry"] : null
        });
    }

    internal static object PublicResource(WorkspaceResource row) => PublicResource(row, null);
    private static ResourceView PublicResource(WorkspaceResource row, string? name) => new(row.Id, row.Kind.ToString(), row.Name, row.Address, row.CloudConnectionId.HasValue, name);
    private static object PublicProject(ImageProject row, string name) => new
    {
        row.Id, ShortName = name, row.Name, row.BaseImageId, row.FeedId, row.RegistryId, row.Repository, row.ShellSettings, row.Revision,
        row.UsesLegacyBaseImage
    };

    private sealed record ResourceView(Guid Id, string Kind, string Name, string Address,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Managed,
        // A base image has none, because its address says which one it is.
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ShortName);
}
