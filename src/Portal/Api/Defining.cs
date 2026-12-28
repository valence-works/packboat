using Nuplane.Portal.Persistence;
using Packboat.Client;
using ApplicationDefinition = Nuplane.Portal.Persistence.ApplicationDefinition;

namespace Nuplane.Portal.Api;

/// <summary>Saves applications and what environments fill in. A script can send the same thing again, because that changes nothing.</summary>
internal static class Defining
{
    // Somebody else can save at the same moment. A sender that doesn't mind just comes after them.
    private const int Attempts = 10;

    public static void MapDefining(this IEndpointRouteBuilder api)
    {
        var applications = api.MapGroup("/applications").WithTags("Applications");
        applications.MapPost("", SaveAsync).RequirePermission(Permission.ApplicationsEdit)
            .WithSummary("Makes an application, or adds a version to it when something changed").Produces<SavedApplication>().Produces<SavedApplication>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict).ExplainsTrouble();
        applications.MapPost("/{application}/images", UseImagesAsync).RequirePermission(Permission.ApplicationsEdit)
            .WithSummary("Gives services of an application another image, and keeps everything else").Produces<SavedApplication>()
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict).ExplainsTrouble();
        var settings = applications.MapGroup("/{application}/environments/{environment}/settings").RequirePermission(Permission.SettingsEdit);
        settings.MapGet("", ReadSettingsAsync).WithSummary("Shows what an environment fills in for an application").Produces<EnvironmentSettings>().Refuses(StatusCodes.Status404NotFound);
        settings.MapPut("", SaveSettingsAsync).WithSummary("Replaces what an environment fills in for an application").Produces<SavedSettings>()
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> SaveAsync(SaveApplication input, HttpContext http, PortalDb db, LocalBerthClient runner, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        if (input.Name is not null && !ShortName.IsValid(input.Name))
            return Refusal.Invalid("invalid-name", $"Name the application with lowercase letters, digits and hyphens, at most {ShortName.MaxLength} characters.").AsResult();
        if (input.BasedOn < 0) return Impossible;
        string title;
        // The title says which application this is, and the images are looked up after that.
        try { title = ApplicationFile.Read(input.File).Definition.Name; }
        catch (ApplicationFileException problem) { return problem.Refusal.AsResult(); }

        for (var attempt = 1; ; attempt++)
        {
            var all = await http.NamesAsync(NamedKind.Application);
            var same = input.Name is null ? all.FindAll(row => row.Title.Equals(title, StringComparison.OrdinalIgnoreCase)) : [];
            if (same.Count > 1)
                return Refusal.Conflict("name-needed", $"More than one application is called {title}. Send the name of the one that you mean: {string.Join(", ", same.Select(row => row.Name))}.").AsResult();
            var name = input.Name ?? (same is [var only] ? only.Name : ShortName.From(title, NamedKind.Application, new HashSet<string>()));
            var known = all.Find(row => row.Name == name);
            // Two titles can have the same short form. Without a word from the sender, that must not turn one application into the other.
            if (known is not null && input.Name is null && same.Count == 0)
                return Refusal.Conflict("name-taken", $"The name {name} belongs to {known.Title}. Send the name {name} to rename that application, or another name to make a new one.").AsResult();
            if (known is null && input.BasedOn > 0)
                return new Refusal(StatusCodes.Status404NotFound, "unknown-application", $"There is no application {name}.").AsResult();

            var latest = known is null ? null : await OciRuntimeEndpoints.LatestDefinition(organization, known.Id, db, ct);
            var (definition, wrong) = await OciRuntimeEndpoints.ReadDefinitionAsync(organization, input.File, latest?.Reference, runner, db, config, registries, ct);
            if (definition is null) return wrong!.AsResult();
            if (latest is not null && Meaning(definition) == Meaning(latest.Definition))
                return Results.Ok(new SavedApplication(name, definition.Name, latest.Reference.Version, Changed: false));
            if (input.BasedOn is { } edited && edited != (latest?.Reference.Version ?? 0)) return Newer(name, latest?.Reference.Version ?? 0);

            var (saved, refusal) = await OciRuntimeEndpoints.StoreVersionAsync(organization, definition, latest?.Reference, null, latest is null ? name : null, runner, db, config, ct);
            if (saved is not null)
                return Results.Json(new SavedApplication(name, definition.Name, saved.Reference.Version, Changed: true), statusCode: latest is null ? StatusCodes.Status201Created : StatusCodes.Status200OK);
            if (refusal!.Code != OciRuntimeEndpoints.NewerVersion) return refusal.AsResult();
            if (attempt == Attempts) return Crowded(name);
        }
    }

    private static async Task<IResult> UseImagesAsync(string application, UseImages input, HttpContext http, PortalDb db, LocalBerthClient runner, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        var (organization, id) = (http.Caller().OrganizationId, http.Named(NamedKind.Application).Id);
        if (input.Images is not { Count: > 0 }) return Refusal.Invalid("invalid-image", "Name at least one service with its image.").AsResult();
        var images = new Dictionary<string, (ImageIdentity Image, string? Tag)>();
        try { foreach (var (service, image) in input.Images) images.Add(service, ApplicationFile.Image(image ?? "")); }
        catch (ApplicationFileException problem) { return Refusal.Invalid("invalid-image", problem.Message).AsResult(); }

        for (var attempt = 1; ; attempt++)
        {
            var latest = (await OciRuntimeEndpoints.LatestDefinition(organization, id, db, ct))!;
            var services = latest.Definition.Services;
            if (images.Keys.FirstOrDefault(name => !services.Any(service => service.Name == name)) is { } missing)
                return Refusal.Conflict("unknown-service", $"{application} has no service {missing}. It has {string.Join(", ", services.Select(service => service.Name))}.").AsResult();
            var changed = latest.Definition with { Services = [.. services.Select(service => images.TryGetValue(service.Name, out var image) ? service with { Image = image.Image, Tag = image.Tag } : service)] };
            var (definition, wrong) = await OciRuntimeEndpoints.LookUpAsync(organization, new(changed, new Dictionary<string, long>()), latest.Reference, runner, db, config, registries, ct);
            if (definition is null) return wrong!.AsResult();
            if (Meaning(definition) == Meaning(latest.Definition)) return Results.Ok(new SavedApplication(application, definition.Name, latest.Reference.Version, Changed: false));
            var (saved, refusal) = await OciRuntimeEndpoints.StoreVersionAsync(organization, definition, latest.Reference, null, null, runner, db, config, ct);
            if (saved is not null) return Results.Ok(new SavedApplication(application, definition.Name, saved.Reference.Version, Changed: true));
            if (refusal!.Code != OciRuntimeEndpoints.NewerVersion) return refusal.AsResult();
            if (attempt == Attempts) return Crowded(application);
        }
    }

    private static async Task<IResult> ReadSettingsAsync(string application, string environment, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var (organization, id, place) = (http.Caller().OrganizationId, http.Named(NamedKind.Application).Id, http.Named(NamedKind.Environment));
        var saved = (await OciRuntimeEndpoints.LatestDefinition(organization, id, db, ct))!;
        var settings = await OciRuntimeEndpoints.LoadSettings(organization, id, place.Id, null, db, ct);
        return Results.Ok(new EnvironmentSettings(settings?.Version ?? 0, ApplicationFile.WriteSettings(saved.Definition, place.Title, settings?.Settings ?? ApplicationSettings.Empty)));
    }

    private static async Task<IResult> SaveSettingsAsync(string application, string environment, SaveEnvironmentSettings input, HttpContext http, PortalDb db, IConfiguration config, CancellationToken ct)
    {
        if (input.BasedOn < 0) return Impossible;
        var (organization, app, place) = (http.Caller().OrganizationId, http.Named(NamedKind.Application), http.Named(NamedKind.Environment));
        for (var attempt = 1; ; attempt++)
        {
            var saved = (await OciRuntimeEndpoints.LatestDefinition(organization, app.Id, db, ct))!;
            var latest = await OciRuntimeEndpoints.LoadSettings(organization, app.Id, place.Id, null, db, ct);
            var (version, before) = (latest?.Version ?? 0, latest?.Settings ?? ApplicationSettings.Empty);
            ApplicationSettings settings;
            try { settings = ApplicationFile.ReadSettings(input.File, saved.Definition, place.Title, before, (app.Name, place.Name)); }
            catch (ApplicationFileException problem) { return problem.Refusal.AsResult(); }
            if (Meaning(settings) == Meaning(before)) return Results.Ok(new SavedSettings(version, Changed: false));
            if (input.BasedOn is { } edited && edited != version) return Newer($"{app.Name} in {place.Name}", version);

            var (stored, refusal) = await OciRuntimeEndpoints.StoreSettingsAsync(organization, saved, place.Id, version, settings.Values, settings.Scales, db, config, ct);
            if (stored is not null) return Results.Ok(new SavedSettings(stored.Version, Changed: true));
            if (refusal!.Code != OciRuntimeEndpoints.NewerVersion) return refusal.AsResult();
            if (attempt == Attempts) return Crowded($"{app.Name} in {place.Name}");
        }
    }

    // The order of settings, services and connections means nothing, and a file always writes them in its own order.
    private static string Meaning(ApplicationDefinition definition) => PortalJson.Encode(definition with
    {
        Services = [.. definition.Services.Select(service => service with { Settings = [.. service.Settings.OrderBy(setting => setting.Name, StringComparer.Ordinal)] }).OrderBy(service => service.Name, StringComparer.Ordinal)],
        Resources = [.. definition.Resources.OrderBy(resource => resource.Name, StringComparer.Ordinal)],
        Connections = [.. definition.Connections.OrderBy(link => link.Consumer, StringComparer.Ordinal).ThenBy(link => link.Variable, StringComparer.Ordinal)]
    });
    private static string Meaning(ApplicationSettings settings) => PortalJson.Encode(new ApplicationSettings(
        [.. settings.Values.OrderBy(value => value.Service, StringComparer.Ordinal).ThenBy(value => value.Name, StringComparer.Ordinal)],
        [.. settings.Scales.OrderBy(scale => scale.Service, StringComparer.Ordinal)]));

    private static IResult Impossible => Refusal.Invalid("invalid-version", "Send the number of a version in basedOn, or 0 when there is none yet.").AsResult();

    private static IResult Crowded(string what) => Refusal.Conflict(AzureDeployments.Busy, $"Others keep saving {what} at the same moment. Try again.").AsResult();

    private static IResult Newer(string what, int version) =>
        Refusal.Conflict(OciRuntimeEndpoints.NewerVersion, $"The newest version of {what} is {version}. Read it, and make your change again.").AsResult();
}
