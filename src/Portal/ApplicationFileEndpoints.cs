using System.Net;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed record WriteFile(ApplicationDefinition Definition);
/// <param name="Parent">The version that was edited. Images that it already has are not looked up again.</param>
internal sealed record ReadFile(string Text, DefinitionReference? Parent = null);
/// <param name="Ask">Settings to ask for and secrets to explain, by service and then by name. The text can be empty.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record WriteTemplate(string? Name = null, string? Summary = null, string? Category = null, string? Website = null, Dictionary<string, Dictionary<string, string?>>? Ask = null);

/// <summary>A template to put in the design that somebody has open.</summary>
/// <param name="Servers">The server of the design to use for a database server of the template, by the name in the template.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record AddTemplate(string? Template, Dictionary<string, Dictionary<string, string>>? Answers = null, Dictionary<string, string>? Images = null,
    Dictionary<string, string>? Servers = null, OpenDesign? Design = null);
/// <summary>The names that a design already uses. It can be unfinished, so this isn't the design itself.</summary>
/// <param name="Names">Its services and database servers.</param>
/// <param name="Databases">The databases on each server, by the name of the server.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record OpenDesign(string[]? Names = null, string[]? Passwords = null, Dictionary<string, string[]>? Databases = null);

internal static partial class OciRuntimeEndpoints
{
    /// <summary>Turns what the screens edit into a file and back. Nothing is saved here, so the usual checks still follow.</summary>
    private static void MapFiles(RouteGroupBuilder library)
    {
        library.MapPost("/file/write", (WriteFile input) => input.Definition is not { } definition ? Results.BadRequest() :
            definition.Validate() is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { text = ApplicationFile.Write(definition) }));
        library.MapPost("/file/read", ReadFileAsync);
        library.MapPost("/template", AddTemplateAsync);
        library.MapPost("/{id:guid}/{version:int}/template", async (Guid org, Guid id, int version, WriteTemplate input, PortalDb db, CancellationToken ct) =>
        {
            if (await LoadDefinition(org, id, version, db, ct) is not { } saved) return Results.NotFound();
            try { return Results.Ok(new { text = ApplicationTemplates.Write(saved.Definition, input) }); }
            catch (ApplicationFileException problem) { return Results.BadRequest(new { error = problem.Reason }); }
        });
        library.MapPost("/{id:guid}/settings/{environment:guid}/file/write", async (Guid org, Guid id, Guid environment, SaveSettings input,
            PortalDb db, CancellationToken ct) => await PlaceAsync(org, id, environment, db, ct) is not { } place ? Results.NotFound() :
            new ApplicationSettings(input.Values, input.Scales).Validate(place.Definition, place.Settings) is { } error ? Results.BadRequest(new { error })
                : Results.Ok(new { text = ApplicationFile.WriteSettings(place.Definition, place.Name, new(input.Values, input.Scales)) })).RequirePermission(Permission.SettingsEdit);
        library.MapPost("/{id:guid}/settings/{environment:guid}/file/read", async (Guid org, Guid id, Guid environment, ReadFile input,
            PortalDb db, CancellationToken ct) =>
        {
            if (await PlaceAsync(org, id, environment, db, ct) is not { } place) return Results.NotFound();
            try
            {
                var settings = ApplicationFile.ReadSettings(input.Text, place.Definition, place.Name, place.Settings);
                return settings.Validate(place.Definition, place.Settings) is { } error ? Results.BadRequest(new { error })
                    : Results.Ok(new { place.Reference, place.Definition, settings.Values, settings.Scales });
            }
            catch (ApplicationFileException problem) { return Results.BadRequest(new { error = problem.Message }); }
        }).RequirePermission(Permission.SettingsEdit);
    }

    private sealed record EnvironmentPlace(DefinitionReference Reference, ApplicationDefinition Definition, string Name, ApplicationSettings Settings);

    private static async Task<EnvironmentPlace?> PlaceAsync(Guid org, Guid id, Guid environment, PortalDb db, CancellationToken ct) =>
        await LatestDefinition(org, id, db, ct) is { } saved &&
        await db.ServiceEnvironments.Where(row => row.OrganizationId == org && row.Id == environment).Select(row => row.Name).SingleOrDefaultAsync(ct) is { } name
            ? new(saved.Reference, saved.Definition, name, (await LoadSettings(org, id, environment, null, db, ct))?.Settings ?? ApplicationSettings.Empty) : null;

    private static async Task<IResult> AddTemplateAsync(Guid org, AddTemplate input, LocalBerthClient runner, PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        if (await ApplicationTemplates.FindAsync(db, org, input.Template ?? "", ct) is not { } found) return Results.NotFound(new { error = "This template is gone. Choose another one." });
        if (found.Content is null) return Results.BadRequest(new { error = "This Packboat can’t read the template. " + found.Problem });
        var design = input.Design ?? new();
        if (input.Servers?.Values.Any(server => server is null || design.Names?.Contains(server) != true) == true) return Results.BadRequest(new { error = "Choose a database server that is in the design." });
        var (application, wrong) = ApplicationTemplates.Fill(found.Content, new(Answers: input.Answers, Images: input.Images));
        if (application is null) return wrong!.AsError();
        var (definition, refusal) = await LookUpAsync(org, application, null, runner, db, config, registries, ct, template: true);
        return definition is null ? refusal!.AsError() : Results.Ok(new { definition = ApplicationTemplates.Fit(definition, input.Servers ?? [], design) });
    }

    private static async Task<IResult> ReadFileAsync(Guid org, ReadFile input, LocalBerthClient runner, PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        var (definition, refusal) = await ReadDefinitionAsync(org, input.Text, input.Parent, runner, db, config, registries, ct);
        return definition is null ? Results.BadRequest(new { error = refusal!.Message }) : Results.Ok(new { definition, text = ApplicationFile.Write(definition) });
    }

    /// <summary>Reads an application file, and looks up the images that it names by a tag.</summary>
    /// <param name="parent">The version that was edited, if any.</param>
    internal static async Task<(ApplicationDefinition? Definition, Refusal? Refusal)> ReadDefinitionAsync(Guid org, string? text, DefinitionReference? parent, LocalBerthClient runner,
        PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        try { return await LookUpAsync(org, ApplicationFile.Read(text), parent, runner, db, config, registries, ct); }
        catch (ApplicationFileException problem) { return (null, problem.Refusal); }
    }

    /// <summary>Looks up the images of an application that have no digest yet, or that this application didn't have before.</summary>
    /// <param name="template">Whether this comes from a template. That can be old, so its digest counts when the tag has moved since.</param>
    internal static async Task<(ApplicationDefinition? Definition, Refusal? Refusal)> LookUpAsync(Guid org, ReadApplication application, DefinitionReference? parent, LocalBerthClient runner,
        PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct, bool template = false)
    {
        try
        {
            var definition = application.Definition;
            // Anything that is wrong without a registry should not cost a call to one.
            if (application.Problem() is { } mistake) return (null, mistake.Refusal);
            // Somebody who merges a newer version into this file may copy an image from it.
            WorkloadSpec[] known = parent is not null ? [.. (await LoadDefinition(org, parent.Id, parent.Version, db, ct))?.Definition.Services ?? [],
                .. (await LatestDefinition(org, parent.Id, db, ct))?.Definition.Services ?? []] : [];
            var sources = await GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
            var services = new List<WorkloadSpec>();
            var found = new Dictionary<(ImageIdentity, string?), ImageIdentity>();
            foreach (var service in definition.Services)
            {
                var written = (service.Image, service.Tag);
                if (!found.TryGetValue(written, out var image))
                    found[written] = image = known.Any(old => (old.Image, old.Tag) == written) ? service.Image
                        : await PinAsync(org, service, sources, registries, application.LineOf(service.Name, "image"), template, ct);
                services.Add(service with { Image = image });
            }
            definition = definition with { Services = [.. services] };
            return definition.Validate() is { } error ? (null, new ApplicationFileException(error).Refusal) : (definition, null);
        }
        catch (ApplicationFileException problem) { return (null, problem.Refusal); }
    }

    /// <summary>What is wrong with each image of a template for this organization. Null means that it can use the image.</summary>
    internal static async Task<List<(WorkloadSpec Service, string? Problem)>> CheckImagesAsync(Guid org, ApplicationDefinition definition, LocalBerthClient runner,
        PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        var sources = await GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        var found = new Dictionary<(ImageIdentity, string?), string?>();
        foreach (var service in definition.Services)
            if (!found.ContainsKey((service.Image, service.Tag)))
                try
                {
                    await PinAsync(org, service, sources, registries, null, true, ct);
                    found.Add((service.Image, service.Tag), null);
                }
                catch (ApplicationFileException problem) { found.Add((service.Image, service.Tag), problem.Message); }
        return [.. definition.Services.Select(service => (service, found[(service.Image, service.Tag)]))];
    }

    private static async Task<ImageIdentity> PinAsync(Guid org, WorkloadSpec service, IReadOnlyCollection<OciSource> sources, OciRegistry registries, long? line, bool template, CancellationToken ct)
    {
        var image = service.Image;
        var name = $"{image.Registry}/{image.Repository}";
        var reference = template && image.Digest.Length > 0 ? image.Digest : service.Tag ?? image.Digest;
        var fitting = sources.Where(source => source.Registry == image.Registry && source.Contains(image.Repository)).ToArray();
        if (fitting.Length == 0) throw new ApplicationFileException($"This workspace has no access to {name}.", line);
        OciArtifact? found;
        try { found = await OciRegistry.FromFirstAsync(fitting, source => registries.ReviewAnyAsync(org, source, image.Repository, reference, null, ct)); }
        catch (UnsuitableImageException problem) { throw new ApplicationFileException(problem.Message, line); }
        catch (InvalidDataException problem) { throw new ApplicationFileException(problem.Message, line) { Code = Trouble(problem, ct)!.Code, Status = Trouble(problem, ct)!.Status }; }
        catch (Exception problem) when (problem is HttpRequestException { StatusCode: not HttpStatusCode.NotFound } || problem is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ApplicationFileException((problem as HttpRequestException)?.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => $"{image.Registry} doesn’t allow more requests now. Wait before you try again.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{image.Registry} doesn’t give Packboat access to {name}.",
                _ => $"Packboat can’t reach {image.Registry} now. Try again."
            }, line)
            { Code = Trouble(problem, ct)!.Code, Status = Trouble(problem, ct)!.Status };
        }
        catch (HttpRequestException) { found = null; }
        if (found is null) throw new ApplicationFileException($"{name} has no {(reference == image.Digest ? "image with this digest" : "tag " + reference)}.", line);
        // Somebody who changes the tag and forgets the digest would otherwise keep running the old image.
        if (image.Digest.Length > 0 && found.SourceDigest != image.Digest)
            throw new ApplicationFileException($"The tag {service.Tag} is a different image than the one after @. Remove @sha256:… to use the tag, or remove the tag to keep that image.", line);
        return image with { Digest = found.SourceDigest };
    }
}
