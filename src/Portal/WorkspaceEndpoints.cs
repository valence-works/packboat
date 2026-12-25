using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class WorkspaceEndpoints
{
    public static void MapWorkspace(this RouteGroupBuilder api)
    {
        api.MapGet("/orgs/{org:guid}/workspace/resources", ReadAssignedResourcesAsync);
        api.MapGet("/orgs/{org:guid}/workspace/registry-facilities", ReadRegistryFacilitiesAsync);
        var workspace = api.MapGroup("/orgs/{org:guid}/workspace").AddEndpointFilter(RequireOwnerAsync);
        workspace.MapGet("", ReadAsync);
        workspace.MapCloudRegistries();
        workspace.MapCloudEnvironments();
        workspace.MapPost("/resources", RegisterAsync);
        workspace.MapPost("/projects", CreateProjectAsync);
        workspace.MapPut("/projects/{project:guid}", UpdateProjectAsync);
    }

    private static async Task<IResult> ReadAssignedResourcesAsync(Guid org, PortalDb db, HttpContext http, CancellationToken ct)
    {
        var projects = PortalFeature.VisibleProjects(db, http.User).Where(project => project.OrganizationId == org);
        if (!await OnboardingEndpoints.MembershipsFor(db, http.User).AnyAsync(row => row.OrganizationId == org, ct))
            return Results.NotFound();
        var resources = await db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org &&
            projects.Any(project => project.BaseImageId == resource.Id || project.FeedId == resource.Id || project.RegistryId == resource.Id))
            .OrderBy(resource => resource.Name).ToListAsync(ct);
        return Results.Ok(resources.Select(PublicResource));
    }

    private static async Task<IResult> ReadRegistryFacilitiesAsync(Guid org, PortalDb db, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var membership = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking()
            .SingleOrDefaultAsync(row => row.OrganizationId == org, ct);
        if (membership is null) return Results.NotFound();
        var consumers = await PortalFeature.VisibleProjects(db, http.User)
            .Where(project => project.OrganizationId == org && project.RegistryId != null)
            .Select(project => new { project.Id, project.Name, project.RegistryId, project.Repository })
            .OrderBy(project => project.Name).ToListAsync(ct);
        var assigned = consumers.Select(project => project.RegistryId!.Value).Distinct().ToArray();
        var registries = db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org && resource.Kind == ResourceKind.Registry);
        if (membership.Role != MembershipRole.Owner) registries = registries.Where(resource => assigned.Contains(resource.Id));
        var entries = await registries.OrderBy(resource => resource.Name)
            .Select(resource => new { resource.Id, resource.Name, resource.Address, Managed = resource.CloudConnectionId != null }).ToListAsync(ct);
        var uses = consumers.ToLookup(project => project.RegistryId);
        return Results.Ok(entries.Select(resource => new { resource.Id, resource.Name, resource.Address, resource.Managed,
            Consumers = uses[resource.Id].Select(project => new { project.Id, project.Name, project.Repository }) }));
    }

    private static async ValueTask<object?> RequireOwnerAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        var org = Guid.Parse((string)http.Request.RouteValues["org"]!);
        var membership = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking()
            .SingleOrDefaultAsync(row => row.OrganizationId == org, http.RequestAborted);
        if (membership is null) return Results.NotFound();
        if (membership.Role != MembershipRole.Owner) return Results.StatusCode(StatusCodes.Status403Forbidden);
        return HttpMethods.IsGet(http.Request.Method) ? await next(context) : await OnboardingEndpoints.ValidateRequestAsync(context, next);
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

    private static async Task<IResult> RegisterAsync(Guid org, RegisterResource request, PortalDb db,
        WorkspaceCredentials credentials, ConfiguredFeed feed, IConfiguration config, IHostEnvironment environment,
        IHttpClientFactory clients, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var address = request.Address?.Trim();
        var kind = request.Kind switch
        {
            "BaseImage" => ResourceKind.BaseImage,
            "Feed" => ResourceKind.Feed,
            "Registry" => ResourceKind.Registry,
            _ => (ResourceKind?)null
        };
        if (kind is null || name is not { Length: > 0 and <= 100 } || address is not { Length: > 0 and <= 512 })
            return Bad("Enter a resource name and address.");

        var username = request.Username?.Trim();
        if (!string.IsNullOrEmpty(username) != !string.IsNullOrEmpty(request.Password) ||
            username is { Length: > 200 } || request.Password is { Length: > 4096 } ||
            (username?.Any(character => char.IsControl(character) || character == ':') ?? false) ||
            (request.Password?.Any(char.IsControl) ?? false))
            return Bad("Enter both a username and a valid password or token, or leave both blank.");
        var credential = string.IsNullOrEmpty(username) ? null : new WorkspaceCredentials.Credential(username, request.Password!);

        if (kind == ResourceKind.BaseImage && (credential is not null || !WorkspaceAddresses.IsBaseImage(address)))
            return Bad("Enter a public image from ghcr.io, mcr.microsoft.com, or docker.io with a tag or SHA-256 digest.");
        var localRegistry = kind == ResourceKind.Registry && WorkspaceNetwork.DevelopmentRegistry(address, environment, config);
        if (kind == ResourceKind.Registry && (localRegistry ? credential is not null :
                !config.GetValue<bool>("Workspace:AzureRegistries") || !WorkspaceAddresses.IsRegistry(address) || credential is null))
            return Bad("Enter a public Azure Container Registry hostname and repository-scoped token credentials.");
        if (credential is not null && !credentials.Enabled)
            return Results.Json(new { error = "Private connections require a workspace credential encryption key on this portal." }, statusCode: 503);

        var key = name.ToUpperInvariant();
        Task<bool> NameTaken() => db.Resources.AnyAsync(row => row.OrganizationId == org && row.Kind == kind && row.NameKey == key, ct);
        if (await NameTaken()) return DuplicateResource();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            if (kind == ResourceKind.Feed) await feed.VerifyAsync(address, credential, timeout.Token);
            if (kind == ResourceKind.Registry)
                await VerifyRegistryAsync(clients, address, credential, localRegistry, timeout.Token);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException ||
            (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Bad(kind == ResourceKind.Feed
                ? "Could not verify the NuGet v3 feed. Check the URL, credentials, and package content endpoint on the same origin."
                : "Could not authenticate to the registry. Check the hostname and credentials.");
        }

        var id = Guid.NewGuid();
        var resource = new WorkspaceResource
        {
            Id = id, OrganizationId = org, Kind = kind.Value, Name = name, NameKey = key, Address = address,
            Credential = credential is null ? null : credentials.Protect(org, id, credential.Username, credential.Password)
        };
        db.Resources.Add(resource);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            if (!await NameTaken()) throw;
            return DuplicateResource();
        }
        return Results.Created($"/api/orgs/{org}/workspace", PublicResource(resource));
    }

    private static async Task VerifyRegistryAsync(IHttpClientFactory clients, string host, WorkspaceCredentials.Credential? credential,
        bool localRegistry, CancellationToken ct)
    {
        using var client = clients.CreateClient(WorkspaceNetwork.Client);
        using var request = localRegistry ? new HttpRequestMessage(HttpMethod.Get, $"http://{host}/v2/") :
            new HttpRequestMessage(HttpMethod.Get, $"https://{host}/oauth2/token?service={host}");
        if (credential is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.Username + ":" + credential.Password)));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<IResult> CreateProjectAsync(Guid org, ProjectInput request, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var project = new ImageProject { OrganizationId = org, Id = Guid.NewGuid(), Name = "", BaseImage = "", ShellSettings = "" };
        var error = await ApplyAsync(project, request with { ShellSettings = request.ShellSettings ?? "{}" }, db, configuration, ct);
        if (error is not null) return error;
        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/orgs/{org}/workspace/projects/{project.Id}", PublicProject(project));
    }

    private static async Task<IResult> UpdateProjectAsync(Guid org, Guid project, ProjectInput request, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var model = await db.Projects.FindAsync([org, project], ct);
        if (model is null) return Results.NotFound();
        if (request.Revision != model.Revision) return ProjectChanged();
        var error = await ApplyAsync(model, request, db, configuration, ct);
        if (error is not null) return error;
        model.Revision++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return ProjectChanged(); }
        return Results.Ok(PublicProject(model));
    }

    private static async Task<IResult?> ApplyAsync(ImageProject project, ProjectInput request, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var repository = (request.Repository ?? "").Trim();
        if (name is not { Length: > 0 and <= 120 }) return Bad("Enter a project name.");
        if (request.RegistryId.HasValue ? !WorkspaceAddresses.IsRepository(repository) : repository.Length != 0)
            return Bad("Choose a destination registry and a lowercase OCI repository path, or leave both blank.");
        if (project.BaseImageId.HasValue && !request.BaseImageId.HasValue)
            return Bad("Choose a base image.");
        if (project.RegistryId.HasValue && !request.RegistryId.HasValue)
            return Bad("Choose a destination registry.");
        if (project.UsesLegacyBaseImage && request.BaseImageId.HasValue && !request.RegistryId.HasValue)
            return Bad("Choose a destination registry when replacing this project's legacy base image.");
        if (request.ShellSettings is not { Length: > 0 and <= 65536 } settings) return Bad("Enter CShells settings as a JSON object.");
        try
        {
            using var document = JsonDocument.Parse(settings);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return Bad("Enter CShells settings as a JSON object.");
        }
        catch (JsonException) { return Bad("Enter CShells settings as a JSON object."); }

        var ids = new[] { request.BaseImageId, request.FeedId, request.RegistryId }.OfType<Guid>().ToArray();
        var resources = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId && ids.Contains(row.Id)).ToListAsync(ct);
        var baseImage = resources.Find(row => row.Id == request.BaseImageId && row.Kind == ResourceKind.BaseImage);
        var registry = resources.Find(row => row.Id == request.RegistryId && row.Kind == ResourceKind.Registry);
        if ((request.BaseImageId.HasValue && baseImage is null) || (request.RegistryId.HasValue && registry is null) || (request.FeedId is not null &&
                !resources.Exists(row => row.Id == request.FeedId && row.Kind == ResourceKind.Feed)))
            return Bad("Choose resources from this organization.");

        if (registry?.CloudConnectionId is not null && !ManagedRegistry.IsRepository(configuration, repository))
            return Bad($"Choose a repository under {ManagedRegistry.RepositoryPrefix(configuration)} for a provisioned registry.");

        if (OciSources.Local(registry?.Address) && OciSources.BelongsToAnother(project.OrganizationId, repository))
            return Bad("That repository belongs to another workspace.");

        project.Name = name;
        if (baseImage is not null) project.BaseImage = baseImage.Address;
        project.BaseImageId = baseImage?.Id;
        project.FeedId = request.FeedId;
        project.RegistryId = registry?.Id;
        project.Repository = registry is null ? null : repository;
        project.ShellSettings = settings;
        return null;
    }

    internal static object PublicResource(WorkspaceResource row) =>
        new ResourceView(row.Id, row.Kind.ToString(), row.Name, row.Address, row.CloudConnectionId.HasValue);
    private static object PublicProject(ImageProject row) => new
    {
        row.Id, row.Name, row.BaseImageId, row.FeedId, row.RegistryId, row.Repository, row.ShellSettings, row.Revision,
        row.UsesLegacyBaseImage
    };

    private static IResult Bad(string error) => Results.BadRequest(new { error });
    private static IResult DuplicateResource() => Results.Conflict(new { error = "That resource name already exists for this type." });
    private static IResult ProjectChanged() => Results.Conflict(new { error = "The project changed. Reload its settings before saving." });

    private sealed record ResourceView(Guid Id, string Kind, string Name, string Address,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Managed);
    private sealed record RegisterResource(string? Kind, string? Name, string? Address, string? Username, string? Password);
    private sealed record ProjectInput(string? Name, Guid? BaseImageId, Guid? FeedId, Guid? RegistryId, string? Repository, string? ShellSettings, int? Revision);
}
