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
                : Results.Ok(new { text = ApplicationFile.WriteSettings(place.Definition, place.Name, new(input.Values, input.Scales)) }));
        library.MapPost("/{id:guid}/settings/{environment:guid}/file/read", async (Guid org, Guid id, Guid environment, ReadFile input,
            PortalDb db, CancellationToken ct) =>
        {
            if (await PlaceAsync(org, id, environment, db, ct) is not { } place) return Results.NotFound();
            try
            {
                var settings = ApplicationFile.ReadSettings(input.Text, place.Definition, place.Name, place.Settings);
                return settings.Validate(place.Definition, place.Settings) is { } error ? Results.BadRequest(new { error }) : Results.Ok(settings);
            }
            catch (ApplicationFileException problem) { return Results.BadRequest(new { error = problem.Message }); }
        });
    }

    private sealed record EnvironmentPlace(ApplicationDefinition Definition, string Name, ApplicationSettings Settings);

    private static async Task<EnvironmentPlace?> PlaceAsync(Guid org, Guid id, Guid environment, PortalDb db, CancellationToken ct) =>
        await LatestDefinition(org, id, db, ct) is { } saved &&
        await db.ServiceEnvironments.Where(row => row.OrganizationId == org && row.Id == environment).Select(row => row.Name).SingleOrDefaultAsync(ct) is { } name
            ? new(saved.Definition, name, (await LoadSettings(org, id, environment, null, db, ct))?.Settings ?? ApplicationSettings.Empty) : null;

    private static async Task<IResult> ReadFileAsync(Guid org, ReadFile input, PortalDb db, IConfiguration config, OciRegistry registries, CancellationToken ct)
    {
        try
        {
            var (definition, lines) = ApplicationFile.Read(input.Text);
            var known = input.Parent is { } parent ? (await LoadDefinition(org, parent.Id, parent.Version, db, ct))?.Definition.Services ?? [] : [];
            var sources = await GrantedSourcesAsync(org, db, config, ct);
            var services = new List<WorkloadSpec>();
            foreach (var service in definition.Services)
                services.Add(known.Any(old => old.Image == service.Image && old.Tag == service.Tag) ? service
                    : service with { Image = await PinAsync(org, service, sources, registries, lines[service.Name], ct) });
            definition = definition with { Services = [.. services] };
            return definition.Validate() is { } error ? Results.BadRequest(new { error }) : Results.Ok(new { definition, text = ApplicationFile.Write(definition) });
        }
        catch (ApplicationFileException problem) { return Results.BadRequest(new { error = problem.Message }); }
    }

    private static async Task<ImageIdentity> PinAsync(Guid org, WorkloadSpec service, IReadOnlyCollection<OciSource> sources, OciRegistry registries, long line, CancellationToken ct)
    {
        var image = service.Image;
        var name = $"{image.Registry}/{image.Repository}";
        var source = sources.FirstOrDefault(source => source.Registry == image.Registry && source.Contains(image.Repository)) ??
            throw new ApplicationFileException($"This workspace has no access to {name}.", line);
        OciArtifact? found;
        try { found = await registries.ReviewAnyAsync(org, source, image.Repository, service.Tag ?? image.Digest, null, ct); }
        catch (InvalidDataException problem) { throw new ApplicationFileException(problem.Message, line); }
        catch (HttpRequestException) { throw new ApplicationFileException($"Packboat can’t reach {image.Registry} now. Try again.", line); }
        if (found is null) throw new ApplicationFileException($"{name} has no {(service.Tag is null ? "image with this digest" : "tag " + service.Tag)}.", line);
        // Somebody who changes the tag and forgets the digest would otherwise keep running the old image.
        if (image.Digest.Length > 0 && found.SourceDigest != image.Digest)
            throw new ApplicationFileException($"The tag {service.Tag} is a different image than the one after @. Remove @sha256:… to use the tag, or remove the tag to keep that image.", line);
        return image with { Digest = found.SourceDigest };
    }
}
