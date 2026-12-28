using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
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
        workspace.MapPost("/resources", RegisterAsync);
        workspace.MapPost("/projects", CreateProjectAsync).RequirePermission(Permission.ProjectsManage);
        workspace.MapPut("/projects/{project:guid}", UpdateProjectAsync).RequirePermission(Permission.ProjectsManage);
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
        return Results.Ok(new
        {
            Resources = resources.Select(PublicResource), Projects = projects.Select(PublicProject),
            ManagedRepositoryPrefix = ManagedRegistry.RepositoryPrefix(configuration), SuggestedBaseImage = Seed.BaseImage, StarterSettings = Seed.ShellSettings,
            PublicDockerHub = runner.Enabled && OciSources.For(org, configuration["Workspace:DevelopmentRegistry"], configuration)
                .Any(source => source is { Id: "docker-hub", Registry: "docker.io", Namespace.Length: 0 }),
            DevelopmentRegistry = environment.IsDevelopment() ? configuration["Workspace:DevelopmentRegistry"] : null
        });
    }

    private static async Task<IResult> RegisterAsync(Guid org, RegisterResource request, ResourceRegistration resources, CancellationToken ct)
    {
        if (!Enum.TryParse<ResourceKind>(request.Kind, out var kind) || Enum.GetName(kind) != request.Kind) return Bad("Enter a resource name and address.");
        var (saved, refusal) = await resources.AddAsync(org, kind, new(request.Name, request.Address, request.Username, request.Password), null, ct);
        return saved is null ? refusal!.AsError() : Results.Created($"/api/orgs/{org}/workspace", PublicResource(saved));
    }

    private static async Task<IResult> CreateProjectAsync(Guid org, ProjectInput request, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var project = new ImageProject { OrganizationId = org, Id = Guid.NewGuid(), Name = "", BaseImage = "", ShellSettings = "" };
        if (await ApplyAsync(project, request with { ShellSettings = request.ShellSettings ?? "{}" }, db, configuration, ct) is { } refusal) return refusal.AsError();
        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/orgs/{org}/workspace/projects/{project.Id}", PublicProject(project));
    }

    private static async Task<IResult> UpdateProjectAsync(Guid org, Guid project, ProjectInput request, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var model = await db.Projects.FindAsync([org, project], ct);
        if (model is null) return Results.NotFound();
        if (request.Revision != model.Revision) return ProjectChanged();
        if (await ApplyAsync(model, request, db, configuration, ct) is { } refusal) return refusal.AsError();
        model.Revision++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ProjectChanged(); }
        return Results.Ok(PublicProject(model));
    }

    /// <summary>Gives a project these settings, without saving it.</summary>
    internal static async Task<Refusal?> ApplyAsync(ImageProject project, ProjectInput request, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var repository = (request.Repository ?? "").Trim();
        if (name is not { Length: > 0 and <= 120 }) return Wrong("Enter a project name.");
        if (request.RegistryId.HasValue ? !WorkspaceAddresses.IsRepository(repository) : repository.Length != 0)
            return Wrong("Choose a destination registry and a lowercase OCI repository path, or leave both blank.");
        if (project.BaseImageId.HasValue && !request.BaseImageId.HasValue)
            return Wrong("Choose a base image.");
        if (project.RegistryId.HasValue && !request.RegistryId.HasValue)
            return Wrong("Choose a destination registry.");
        if (project.UsesLegacyBaseImage && request.BaseImageId.HasValue && !request.RegistryId.HasValue)
            return Wrong("Choose a destination registry when replacing this project's legacy base image.");
        if (request.ShellSettings is not { Length: > 0 and <= 65536 } settings) return Wrong("Enter CShells settings as a JSON object.");
        try
        {
            using var document = JsonDocument.Parse(settings);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Wrong("Enter CShells settings as a JSON object.");
        }
        catch (JsonException) { return Wrong("Enter CShells settings as a JSON object."); }

        var ids = new[] { request.BaseImageId, request.FeedId, request.RegistryId }.OfType<Guid>().ToArray();
        var resources = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId && ids.Contains(row.Id)).ToListAsync(ct);
        var baseImage = resources.Find(row => row.Id == request.BaseImageId && row.Kind == ResourceKind.BaseImage);
        var registry = resources.Find(row => row.Id == request.RegistryId && row.Kind == ResourceKind.Registry);
        if ((request.BaseImageId.HasValue && baseImage is null) || (request.RegistryId.HasValue && registry is null) || (request.FeedId is not null &&
                !resources.Exists(row => row.Id == request.FeedId && row.Kind == ResourceKind.Feed)))
            return Wrong("Choose resources from this organization.");

        if (registry?.CloudConnectionId is not null && !ManagedRegistry.IsRepository(configuration, repository))
            return Wrong($"Choose a repository under {ManagedRegistry.RepositoryPrefix(configuration)} for a provisioned registry.");

        if (OciSources.Local(registry?.Address) && OciSources.BelongsToAnother(project.OrganizationId, repository))
            return Wrong("That repository belongs to another workspace.");

        project.Name = name;
        if (baseImage is not null) project.BaseImage = baseImage.Address;
        project.BaseImageId = baseImage?.Id;
        project.FeedId = request.FeedId;
        project.RegistryId = registry?.Id;
        project.Repository = registry is null ? null : repository;
        project.ShellSettings = settings;
        return null;
    }

    private static Refusal Wrong(string message) => Refusal.Invalid("invalid-project", message);

    internal static object PublicResource(WorkspaceResource row) =>
        new ResourceView(row.Id, row.Kind.ToString(), row.Name, row.Address, row.CloudConnectionId.HasValue);
    private static object PublicProject(ImageProject row) => new
    {
        row.Id, row.Name, row.BaseImageId, row.FeedId, row.RegistryId, row.Repository, row.ShellSettings, row.Revision,
        row.UsesLegacyBaseImage
    };

    private static IResult Bad(string error) => Results.BadRequest(new { error });
    private static IResult ProjectChanged() => Results.Conflict(new { error = "The project changed. Reload its settings before saving." });

    private sealed record ResourceView(Guid Id, string Kind, string Name, string Address,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Managed);
    private sealed record RegisterResource(string? Kind, string? Name, string? Address, string? Username, string? Password);
    internal sealed record ProjectInput(string? Name, Guid? BaseImageId, Guid? FeedId, Guid? RegistryId, string? Repository, string? ShellSettings, int? Revision);
}
