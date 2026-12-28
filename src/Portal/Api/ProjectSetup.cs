using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Sets up projects, which turn packages into images.</summary>
internal static class ProjectSetup
{
    public static void MapProjectSetup(this IEndpointRouteBuilder api)
    {
        var projects = api.MapGroup("/projects").WithTags("Projects");
        projects.MapPost("", SaveAsync).RequirePermission(Permission.ProjectsManage)
            .WithSummary("Makes a project, or changes what you send. What you leave out stays as it is").Produces<ProjectSettings>().Produces<ProjectSettings>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        projects.MapGet("/{project}/settings", async (string project, HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await DescribeAsync(http, db, http.Named(NamedKind.Project).Id, ct)))
            .RequirePermission(Permission.ProjectsRead).WithSummary("Shows how a project makes its images").Produces<ProjectSettings>().Refuses(StatusCodes.Status404NotFound);
        projects.MapPut("/{project}/automatic-builds", AutomateAsync).RequirePermission(Permission.ProjectsMaintain)
            .WithSummary("Builds an image when the feed has a new version of a package").Produces<AutomaticBuilds>()
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        projects.MapDelete("/{project}/automatic-builds", StopAsync).RequirePermission(Permission.ProjectsMaintain)
            .WithSummary("Stops the automatic builds").Produces(StatusCodes.Status204NoContent).Refuses(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> SaveAsync(SaveProject input, HttpContext http, PortalDb db, IConfiguration configuration, CancellationToken ct)
    {
        if (input.Name is null || !ShortName.IsValid(input.Name)) return PublicApi.InvalidName.AsResult();
        var key = http.Key();
        var organization = key.OrganizationId;
        var known = (await http.NamesAsync(NamedKind.Project)).Find(row => row.Name == input.Name);
        if (known is null && (key.Projects is not null || key.Environments is not null))
            return new Refusal(StatusCodes.Status404NotFound, "unknown-project", $"There is no project {input.Name} that this key can reach, and a key with a limit can't make projects.").AsResult();
        var (feeds, registries) = (await http.NamesAsync(NamedKind.Feed), await http.NamesAsync(NamedKind.Registry));
        if (input.Registry is not null && !registries.Exists(row => row.Name == input.Registry)) return Unknown("registry", input.Registry);
        if (input.Feed is { Length: > 0 } && !feeds.Exists(row => row.Name == input.Feed)) return Unknown("feed", input.Feed);

        var project = known is null ? new ImageProject { OrganizationId = organization, Id = Guid.NewGuid(), Name = input.Title ?? input.Name, BaseImage = "", ShellSettings = "{}" }
            : await db.Projects.SingleAsync(row => row.OrganizationId == organization && row.Id == known.Id, ct);
        if (known is null && input.Registry is null) return Refusal.Invalid("no-registry", "A new project needs a registry for its images. Send its short name.").AsResult();
        // Refusing the project also takes back a base image that is new.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One project at a time. Otherwise two of them could both find a repository free.
        await db.Organizations.Where(row => row.Id == organization).ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, row => row.Name), ct);
        if (known is null && await db.ShortNames.AnyAsync(row => row.OrganizationId == organization && row.Kind == NamedKind.Project && row.Name == input.Name, ct)) return Changed(input.Name);
        var baseImage = project.BaseImageId;
        if ((input.BaseImage ?? (known is null ? Seed.BaseImage : null)) is { } image && (baseImage is null || image.Trim() != project.BaseImage))
        {
            (baseImage, var refusal) = await BaseImageAsync(db, key, image.Trim(), ct);
            if (refusal is not null) return refusal.AsResult();
        }
        var registry = input.Registry is null ? project.RegistryId : registries.Find(row => row.Name == input.Registry)!.Id;
        var repository = input.Repository?.Trim() ?? project.Repository ?? (registry is null ? null : await RepositoryAsync(db, configuration, organization, registry, input.Name, ct));
        // Two projects in one repository would replace each other's tags.
        if ((registry, repository) != (project.RegistryId, project.Repository) && registry is not null &&
            await db.Projects.AnyAsync(row => row.OrganizationId == organization && row.Id != project.Id && row.Repository == repository &&
                // The same registry can be in the list twice.
                db.Resources.Any(its => its.OrganizationId == organization && its.Id == row.RegistryId && db.Resources.Any(mine => mine.OrganizationId == organization && mine.Id == registry && mine.Address == its.Address)), ct))
            return Refusal.Conflict("repository-taken", $"Another project already puts its images in {repository}. Send another repository.").AsResult();
        var wanted = new WorkspaceEndpoints.ProjectInput(input.Title ?? project.Name, baseImage, input.Feed switch { null => project.FeedId, "" => null, var feed => feeds.Find(row => row.Name == feed)!.Id },
            registry, repository, Settings(input.Settings, project.ShellSettings), null);
        if (await WorkspaceEndpoints.ApplyAsync(project, wanted, db, configuration, ct) is { } wrong) return wrong.AsResult();

        if (known is null)
        {
            db.Projects.Add(project);
            db.ShortNames.Add(new() { OrganizationId = organization, Kind = NamedKind.Project, TargetId = project.Id, Name = input.Name });
        }
        // A new revision ends the builds that are going on, so nothing may look like a change when it isn't.
        else if (db.Entry(project).State == EntityState.Modified) project.Revision++;
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || known is null)
        {
            db.ChangeTracker.Clear();
            if (error is not DbUpdateConcurrencyException && !await db.ShortNames.AnyAsync(row => row.OrganizationId == organization && row.Kind == NamedKind.Project && row.Name == input.Name, ct)) throw;
            return Changed(input.Name);
        }
        return Results.Json(await DescribeAsync(http, db, project.Id, ct), statusCode: known is null ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static IResult Changed(string name) => Refusal.Conflict(AzureDeployments.Busy, $"Somebody else changed {name} at the same moment. Try again.").AsResult();

    // Other spaces are no other settings.
    private static string Settings(JsonElement? wanted, string current)
    {
        using var known = JsonDocument.Parse(current);
        return wanted is { } sent && !JsonElement.DeepEquals(sent, known.RootElement) ? sent.GetRawText() : current;
    }

    private static async Task<string> RepositoryAsync(PortalDb db, IConfiguration configuration, Guid organization, Guid? registry, string name, CancellationToken ct) =>
        await db.Resources.AnyAsync(row => row.OrganizationId == organization && row.Id == registry && row.CloudConnectionId != null, ct) ? ManagedRegistry.RepositoryPrefix(configuration) + name : name;

    /// <summary>The portal keeps a list of base images to choose from. A program only sends the image.</summary>
    private static async Task<(Guid? Id, Refusal? Refusal)> BaseImageAsync(PortalDb db, ApiKey key, string image, CancellationToken ct)
    {
        var organization = key.OrganizationId;
        var rows = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == ResourceKind.BaseImage).OrderBy(row => row.NameKey).ToListAsync(ct);
        // Not in the database, because SQL Server sees no difference between the tags RC1 and rc1.
        if (rows.Find(row => row.Address == image) is { } known) return (known.Id, null);
        if (!WorkspaceAddresses.IsBaseImage(image)) return (null, Refusal.Invalid("invalid-base-image", "Send a public image from ghcr.io, mcr.microsoft.com or docker.io, with a tag or a digest."));
        // Every project can choose from this list, so adding to it takes more than one project does.
        if (image != Seed.BaseImage && !key.Permissions.Contains(Permission.InfrastructureManage)) return (null, KeySignIn.MissingPermission([Permission.InfrastructureManage]) with
        {
            Message = $"{image} isn't in the list of base images yet, and adding it takes {Permission.InfrastructureManage}. Somebody can also add it in the portal."
        });
        // Its name is only for the list in the portal. The end says most, because that has the version.
        var name = image[Math.Max(0, image.Length - 90)..];
        for (var number = 2; rows.Exists(row => row.NameKey == name.ToUpperInvariant()); number++) name = $"{image[Math.Max(0, image.Length - 90)..]} ({number})";
        var row = new WorkspaceResource { Id = Guid.NewGuid(), OrganizationId = organization, Kind = ResourceKind.BaseImage, Name = name, NameKey = name.ToUpperInvariant(), Address = image };
        db.Resources.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return (null, Refusal.Conflict(AzureDeployments.Busy, "Somebody else saved a base image with this name. Try again."));
        }
        return (row.Id, null);
    }

    private static async Task<IResult> AutomateAsync(string project, SaveAutomaticBuilds input, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (watch, refusal) = await AutomaticBuildEndpoints.StoreAsync(await ProjectAsync(http, db, http.Named(NamedKind.Project).Id, ct), new(true, input.Package, input.Versions, input.Prereleases, null), db, ct);
        return watch is null ? refusal!.AsResult() : Results.Ok(Describe(watch));
    }

    private static async Task<IResult> StopAsync(string project, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (organization, id) = (http.Key().OrganizationId, http.Named(NamedKind.Project).Id);
        await db.PackageWatches.Where(row => row.OrganizationId == organization && row.ProjectId == id && row.Enabled)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Enabled, false).SetProperty(row => row.Revision, row => row.Revision + 1), ct);
        return Results.NoContent();
    }

    private static Task<ImageProject> ProjectAsync(HttpContext http, PortalDb db, Guid id, CancellationToken ct)
    {
        var organization = http.Key().OrganizationId;
        return db.Projects.AsNoTracking().SingleAsync(row => row.OrganizationId == organization && row.Id == id, ct);
    }

    private static async Task<ProjectSettings> DescribeAsync(HttpContext http, PortalDb db, Guid id, CancellationToken ct)
    {
        var project = await ProjectAsync(http, db, id, ct);
        var watch = await db.PackageWatches.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == project.OrganizationId && row.ProjectId == id && row.Enabled, ct);
        using var settings = JsonDocument.Parse(project.ShellSettings);
        return new((await http.NamesAsync(NamedKind.Project)).Single(row => row.Id == id).Name, project.Name, await NameAsync(NamedKind.Registry, project.RegistryId), project.Repository,
            await NameAsync(NamedKind.Feed, project.FeedId), project.BaseImage.Length > 0 ? project.BaseImage : null, settings.RootElement.Clone(), watch is null ? null : Describe(watch));

        async Task<string?> NameAsync(NamedKind kind, Guid? target) => (await http.NamesAsync(kind)).Find(row => row.Id == target)?.Name;
    }

    private static AutomaticBuilds Describe(ProjectPackageWatch watch) => new(watch.PackageId, watch.VersionRange, watch.IncludePrerelease);
    private static IResult Unknown(string kind, string name) => new Refusal(StatusCodes.Status404NotFound, "unknown-" + kind, $"There is no {kind} {name} that this key can reach.").AsResult();
}
