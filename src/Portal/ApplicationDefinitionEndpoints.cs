using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed record SaveDefinition(ApplicationDefinition Definition, DefinitionReference? Parent = null,
    Dictionary<string, CanvasPosition>? Layout = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SecretInput(string Service, string Name, string? Value, Guid? Grant = null, int? Pin = null);
internal sealed record StorageInput(string Service, string Name);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ReadAssignment(string Consumer, Guid GrantId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ResourceAssignment(string Requirement, string Service, Guid? ExistingId, string? Password, ReadAssignment[]? ReadOnly = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record DeploymentInputs(SecretInput[] Secrets, StorageInput[] Storage, ResourceAssignment[] Resources, bool KeepRunning = false);

internal static partial class OciRuntimeEndpoints
{
    private sealed record InspectRequirements(string Manifest);

    private static void MapDefinitions(RouteGroupBuilder applications, RouteGroupBuilder operations)
    {
        // Definitions belong to the organization. Reading or saving one does not select a target.
        var library = applications.MapGroup("/definitions").RequirePermission(Permission.ApplicationsEdit);
        library.MapGet("/", async (Guid org, PortalDb db, CancellationToken ct) =>
        {
            var names = await Names.ReadPlannedAsync(db, org, NamedKind.Application, ct);
            return (await db.ApplicationVersions.AsNoTracking().Where(v => v.OrganizationId == org)
                .OrderByDescending(v => v.CreatedUtc).ThenByDescending(v => v.Version)
                .Select(v => new { Id = v.DefinitionId, v.Version, v.Name, v.CreatedUtc }).ToListAsync(ct))
                .Select(v => new { v.Id, v.Version, v.Name, CreatedUtc = DateTime.SpecifyKind(v.CreatedUtc, DateTimeKind.Utc), ShortName = names.GetValueOrDefault(v.Id) });
        });
        library.MapGet("/{id:guid}/{version:int}", async (Guid org, Guid id, int version, PortalDb db, CancellationToken ct) =>
            await LoadDefinition(org, id, version, db, ct) is { } saved ? Results.Ok(saved) : Results.NotFound());
        library.MapPost("/", SaveVersionAsync);
        MapFiles(library);
        library.MapPut("/{id:guid}/{version:int}/layout", SaveLayoutAsync);
        applications.MapGet("/builds", PublishedBuildsAsync).RequirePermission(Permission.ApplicationsEdit);
        library.MapGet("/{id:guid}/settings", ReadSettingsAsync).RequirePermission(Permission.SettingsEdit);
        library.MapPost("/{id:guid}/settings/{environment:guid}", SaveSettingsAsync).RequirePermission(Permission.SettingsEdit);
        // Reading a declaration does not authorize an image, a placement or a connection.
        applications.MapPost("/requirements", async (Guid org, HttpContext http, InspectRequirements input,
            LocalBerthClient runner, IConfiguration config, PortalDb db, CancellationToken ct) =>
        {
            if (input.Manifest is not { Length: > 0 and <= 16384 })
                return Results.BadRequest(new { error = "Choose a requirements file up to 16 KiB." });
            ServiceMetadata metadata;
            try { metadata = ApplicationRequirements.Import(System.Text.Encoding.UTF8.GetBytes(input.Manifest)); }
            catch (InvalidDataException ex) { return Results.BadRequest(new { error = ex.Message }); }
            var placements = new List<Guid>();
            if (http.Can(Permission.InfrastructureManage) &&
                runner.Enabled && config.GetValue<bool>("Berth:RequirementsPilot"))
            {
                var path = "connection-placements?image=" + Uri.EscapeDataString(metadata.ImageDigest);
                foreach (var id in await runner.ReadAsync<Guid[]>(org, Slot, path, ct) ?? [])
                    if (await ReadPlacementAsync(db, org, id, ct) is { CanReview: true, Placement.LocalLaunchId: null })
                        placements.Add(id);
            }
            return Results.Ok(new { metadata, placements });
        }).RequirePermission(Permission.ApplicationsEdit);
        operations.MapGet("/definitions/{id:guid}/{version:int}/grants", async (Guid org, Guid id, int version,
            PortalDb db, HttpContext http, CancellationToken ct) =>
        {
            if (http.Items[typeof(IApplicationTarget)] is not KubernetesTarget target ||
                await LoadDefinition(org, id, version, db, ct) is not { } saved) return Results.NotFound();
            return Results.Ok(await target.GrantsAsync(org, saved, ct));
        }).RequirePermission(Permission.ApplicationsDeploy);
        operations.MapPost("/definitions/{id:guid}/{version:int}/review", async (Guid org, Guid id, int version,
            DeploymentInputs input, PortalDb db, HttpContext http, CancellationToken ct) =>
        {
            if (await LoadDefinition(org, id, version, db, ct) is not { } saved) return Results.NotFound();
            // A version from before this check can still hold a database that its service can't use.
            if (KnownImages.Problem(saved.Definition) is { } problem) return Results.BadRequest(new { error = problem });
            // The target has already checked this environment. Without one, only the defaults apply.
            Guid? environment = Guid.TryParse(http.Request.Query["environmentId"], out var value) ? value : null;
            var settings = environment is { } place ? await LoadSettings(org, id, place, null, db, ct) : null;
            var resolved = (settings?.Settings ?? ApplicationSettings.Empty).Resolve(saved.Definition);
            if (resolved.Missing is { Length: > 0 } missing)
                return Results.BadRequest(new { error = $"No value for {string.Join(", ", missing)}. " + (environment is null
                    ? "This destination uses only the defaults of a version. Choose a named environment, or give the setting a default in a new version."
                    : "Add it under Environment values. If it isn’t listed there, the newest version no longer has it, so deploy a newer version instead.") });
            if (KnownImages.MissingDatabase(resolved.Definition) is { } lost) return Results.BadRequest(new { error = lost });
            var target = (IApplicationTarget)http.Items[typeof(IApplicationTarget)]!;
            return await target.ReviewDefinitionAsync(org,
                new(saved with { Definition = resolved.Definition }, resolved.Values, settings?.Version), input, http, ct);
        }).RequirePermission(Permission.ApplicationsDeploy).WithMetadata(new SupportsEnvironment());
    }

    internal static async Task<SavedDefinition?> LoadDefinition(Guid org, Guid id, int version, PortalDb db, CancellationToken ct)
    {
        var row = await db.ApplicationVersions.AsNoTracking()
            .Where(x => x.OrganizationId == org && x.DefinitionId == id && x.Version == version)
            .Select(x => new { x.Document, x.Layout, x.Origin }).SingleOrDefaultAsync(ct);
        return row is null ? null : new(new(id, version), PortalJson.Decode<ApplicationDefinition>(row.Document),
            row.Layout is null ? null : PortalJson.Decode<Dictionary<string, CanvasPosition>>(row.Layout),
            row.Origin is null ? null : PortalJson.Decode<TemplateOrigin>(row.Origin));
    }

    // The newest published image of each service built here, when this organization may run it.
    private static async Task<IResult> PublishedBuildsAsync(Guid org, LocalBerthClient runner, PortalDb db, IConfiguration config, CancellationToken ct)
    {
        var sources = await GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        var builds = new List<object>();
        foreach (var project in await PublishedImagesAsync(db, org, ct))
        {
            if (project is not { Image: { } image, Digest: { } digest }) continue;
            var name = image[..^(digest.Length + 1)];
            // The registry of the service has the right token, when the same one is in the workspace twice.
            if (sources.OrderByDescending(s => s.RegistryId == project.RegistryId).FirstOrDefault(s => name.StartsWith(s.Registry + "/", StringComparison.Ordinal) &&
                s.Contains(name[(s.Registry.Length + 1)..])) is { } source)
                builds.Add(new { project.Id, project.Name, SourceId = source.Id, Repository = name[(source.Registry.Length + 1)..], Digest = digest });
        }
        return Results.Ok(builds);
    }

    /// <param name="Image">The newest published image, with its digest. Null when nothing was published yet.</param>
    internal sealed record PublishedImage(Guid Id, string Name, Guid? RegistryId, string? Image, string? Digest, DateTime? PublishedUtc);

    /// <summary>All projects, with the newest image of each.</summary>
    internal static async Task<List<PublishedImage>> PublishedImagesAsync(PortalDb db, Guid org, CancellationToken ct)
    {
        var projects = await db.Projects.AsNoTracking().Where(p => p.OrganizationId == org)
            .OrderBy(p => p.Name).Select(p => new
            {
                p.Id, p.Name, p.RegistryId,
                Last = db.Operations.Where(o => o.OrganizationId == org && o.ProjectId == p.Id &&
                        o.Kind == OperationKind.Publish && o.Status == OperationStatus.Succeeded && o.ResultJson != null)
                    .OrderByDescending(o => o.CompletedUtc).ThenByDescending(o => o.Id).Select(o => new { o.ResultJson, o.CompletedUtc }).FirstOrDefault()
            }).ToListAsync(ct);
        return [.. projects.Select(project => project.Last is { ResultJson: { } result } && PortalJson.Decode<OperationResult>(result) is { Image: { } image, Digest: { } digest } &&
            image.EndsWith("@" + digest, StringComparison.Ordinal)
                ? new PublishedImage(project.Id, project.Name, project.RegistryId, image, digest, project.Last.CompletedUtc)
                : new(project.Id, project.Name, project.RegistryId, null, null, null))];
    }

    // Positions follow names. Entries for services that no longer exist are dropped.
    private static string? EncodeLayout(ApplicationDefinition definition, Dictionary<string, CanvasPosition>? layout)
    {
        if (layout is null) return null;
        var names = definition.Services.Select(s => s.Name).Concat(definition.Resources.Select(r => r.Name)).ToHashSet();
        return PortalJson.Encode(layout.Where(p => names.Contains(p.Key)).ToDictionary());
    }

    private static bool ValidLayout(Dictionary<string, CanvasPosition>? layout) =>
        layout is null || layout.Count <= ContainerApplication.MaxMembers && layout.Values.All(p => p is not null && p.IsValid());

    private static async Task<IResult> SaveLayoutAsync(Guid org, Guid id, int version,
        Dictionary<string, CanvasPosition> layout, PortalDb db, CancellationToken ct)
    {
        if (!ValidLayout(layout)) return Results.BadRequest(new { error = "Place each service inside the canvas." });
        var row = await db.ApplicationVersions.SingleOrDefaultAsync(
            x => x.OrganizationId == org && x.DefinitionId == id && x.Version == version, ct);
        if (row is null) return Results.NotFound();
        row.Layout = EncodeLayout(PortalJson.Decode<ApplicationDefinition>(row.Document), layout);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveVersionAsync(Guid org, SaveDefinition input, LocalBerthClient runner, PortalDb db,
        IConfiguration config, CancellationToken ct)
    {
        if (input.Definition is not { } definition) return Results.BadRequest();
        if (input.Parent is { } parent && !await db.ApplicationVersions.AnyAsync(x => x.OrganizationId == org && x.DefinitionId == parent.Id, ct)) return Results.NotFound();
        var (saved, refusal) = await StoreVersionAsync(org, definition, input.Parent, input.Layout, null, runner, db, config, ct);
        return refusal?.AsError() ?? Results.Ok(saved);
    }

    public const string NewerVersion = "newer-version";

    /// <summary>Checks and saves a version, for the canvas and for the API.</summary>
    /// <param name="parent">The version that was edited. It has to be the newest one. Null makes a new application.</param>
    /// <param name="name">The short name that a new application gets, if it is known already.</param>
    /// <param name="origin">The template that a new application is made from. Later versions keep it.</param>
    internal static async Task<(SavedDefinition? Saved, Refusal? Refusal)> StoreVersionAsync(Guid org, ApplicationDefinition definition, DefinitionReference? parent,
        Dictionary<string, CanvasPosition>? newLayout, string? name, LocalBerthClient runner, PortalDb db, IConfiguration config, CancellationToken ct,
        TemplateOrigin? origin = null)
    {
        static (SavedDefinition?, Refusal?) Invalid(string message) => (null, Refusal.Invalid("invalid-application", message));
        if ((definition.Validate() ?? KnownImages.Problem(definition)) is { } error) return Invalid(error);
        if (!ValidLayout(newLayout)) return Invalid("Place each service inside the canvas.");
        var catalog = ComposerCatalog.Read(config, org);
        foreach (var service in definition.Services)
            if (catalog.CheckSettings(service.Image, service.Settings) is { } problem) return Invalid($"{service.Name} · {problem}");
        var document = PortalJson.Encode(definition);
        if (document.Length > 256000) return Invalid("This application exceeds the definition size limit.");
        var sources = await GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        if (definition.Services.Any(s => !sources.Any(r => r.Registry == s.Image.Registry && r.Contains(s.Image.Repository))))
            return (null, Refusal.Conflict("unknown-registry", "Choose an authorized registry for each image."));

        var id = parent?.Id ?? Guid.NewGuid();
        var versions = db.ApplicationVersions.Where(x => x.OrganizationId == org && x.DefinitionId == id);
        static (SavedDefinition?, Refusal?) Changed() =>
            (null, Refusal.Conflict(NewerVersion, "A newer version was saved. Your edits are still here. Open the latest version before saving again."));
        if (parent is not null && parent.Version != await versions.MaxAsync(x => (int?)x.Version, ct)) return Changed();
        var version = (parent?.Version ?? 0) + 1;
        // A caller that knows nothing about the canvas keeps the positions of the version it edited.
        var before = parent is null ? null : await LoadDefinition(org, id, version - 1, db, ct);
        var layout = newLayout ?? before?.Layout;
        origin ??= before?.Origin;
        var positions = EncodeLayout(definition, layout);
        db.ApplicationVersions.Add(new() { OrganizationId = org, DefinitionId = id, Version = version,
            Name = definition.Name, Document = document, Layout = positions, Origin = origin is null ? null : PortalJson.Encode(origin), CreatedUtc = DateTime.UtcNow });
        // Together, so two scripts that create the same application at the same moment don't make two.
        if (name is not null) db.ShortNames.Add(new() { OrganizationId = org, Kind = NamedKind.Application, TargetId = id, Name = name });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await versions.AnyAsync(v => v.Version == version, ct) ||
                name is not null && await db.ShortNames.AnyAsync(row => row.OrganizationId == org && row.Kind == NamedKind.Application && row.Name == name, ct)) return Changed();
            throw;
        }
        return (new(new(id, version), definition, positions is null ? null : PortalJson.Decode<Dictionary<string, CanvasPosition>>(positions), origin), null);
    }
}
