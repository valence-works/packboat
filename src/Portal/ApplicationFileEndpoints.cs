using System.Net;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed record WriteFile(ApplicationDefinition Definition);
/// <param name="Parent">The version that was edited. Images that it already has are not looked up again.</param>
internal sealed record ReadFile(string Text, DefinitionReference? Parent = null);

internal static partial class OciRuntimeEndpoints
{
    /// <summary>Turns what the screens edit into a file and back. Nothing is saved here, so the usual checks still follow.</summary>
    private static void MapFiles(RouteGroupBuilder library)
    {
        library.MapPost("/file/write", (WriteFile input) => input.Definition is not { } definition ? Results.BadRequest() :
            definition.Validate() is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { text = ApplicationFile.Write(definition) }));
        library.MapPost("/file/read", ReadFileAsync);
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

    private static readonly string AnyDigest = "sha256:" + new string('0', 64);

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
    internal static async Task<(ApplicationDefinition? Definition, Refusal? Refusal)> LookUpAsync(Guid org, ReadApplication application, DefinitionReference? parent, LocalBerthClient runner,
        PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        try
        {
            var (definition, lines) = application;
            // Anything that is wrong without a registry should not cost a call to one.
            if ((definition with { Services = [.. definition.Services.Select(service => service.Image.Digest.Length > 0 ? service : service with { Image = service.Image with { Digest = AnyDigest } })] })
                .Validate() is { } mistake) return (null, new ApplicationFileException(mistake).Refusal);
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
                        : await PinAsync(org, service, sources, registries, lines.TryGetValue(service.Name, out var line) ? line : null, ct);
                services.Add(service with { Image = image });
            }
            definition = definition with { Services = [.. services] };
            return definition.Validate() is { } error ? (null, new ApplicationFileException(error).Refusal) : (definition, null);
        }
        catch (ApplicationFileException problem) { return (null, problem.Refusal); }
    }

    private static async Task<ImageIdentity> PinAsync(Guid org, WorkloadSpec service, IReadOnlyCollection<OciSource> sources, OciRegistry registries, long? line, CancellationToken ct)
    {
        var image = service.Image;
        var name = $"{image.Registry}/{image.Repository}";
        var fitting = sources.Where(source => source.Registry == image.Registry && source.Contains(image.Repository)).ToArray();
        if (fitting.Length == 0) throw new ApplicationFileException($"This workspace has no access to {name}.", line);
        OciArtifact? found;
        try { found = await OciRegistry.FromFirstAsync(fitting, source => registries.ReviewAnyAsync(org, source, image.Repository, service.Tag ?? image.Digest, null, ct)); }
        catch (UnsuitableImageException problem) { throw new ApplicationFileException(problem.Message, line); }
        catch (InvalidDataException problem) { throw new ApplicationFileException(problem.Message, line) { Code = Trouble(problem, ct)!.Code, Status = Trouble(problem, ct)!.Status }; }
        catch (HttpRequestException problem) when (problem.StatusCode != HttpStatusCode.NotFound)
        {
            throw new ApplicationFileException(problem.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => $"{image.Registry} doesn’t allow more requests now. Wait before you try again.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{image.Registry} doesn’t give Packboat access to {name}.",
                _ => $"Packboat can’t reach {image.Registry} now. Try again."
            }, line)
            { Code = Trouble(problem, ct)!.Code, Status = Trouble(problem, ct)!.Status };
        }
        catch (HttpRequestException) { found = null; }
        if (found is null) throw new ApplicationFileException($"{name} has no {(service.Tag is null ? "image with this digest" : "tag " + service.Tag)}.", line);
        // Somebody who changes the tag and forgets the digest would otherwise keep running the old image.
        if (image.Digest.Length > 0 && found.SourceDigest != image.Digest)
            throw new ApplicationFileException($"The tag {service.Tag} is a different image than the one after @. Remove @sha256:… to use the tag, or remove the tag to keep that image.", line);
        return image with { Digest = found.SourceDigest };
    }
}
