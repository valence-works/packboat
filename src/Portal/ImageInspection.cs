using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

// The parts of an image configuration that help a person fill in a service.
// Environment values and labels stay on the server because they can hold credentials.
internal sealed record ImageFacts(string[] Variables, int[] Ports, string[] Volumes)
{
    internal static readonly ImageFacts None = new([], [], []);

    internal static ImageFacts Read(JsonElement config)
    {
        static IEnumerable<string> Keys(JsonElement value, string key) =>
            value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Object
                ? item.EnumerateObject().Select(p => p.Name) : [];
        var variables = config.TryGetProperty("Env", out var env) && env.ValueKind == JsonValueKind.Array
            ? env.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String)
                .Select(v => v.GetString()!.Split('=', 2)[0]).Where(ContainerSettings.ValidKey)
                .Distinct().Order().Take(256).ToArray()
            : [];
        return new(variables,
            Keys(config, "ExposedPorts").Where(p => p.EndsWith("/tcp", StringComparison.Ordinal))
                .Select(p => int.TryParse(p[..^4], out var port) ? port : 0)
                .Where(p => p is >= 1 and <= 65535).Distinct().Order().Take(64).ToArray(),
            Keys(config, "Volumes").Where(ContainerSettings.ValidMount).Take(32).ToArray());
    }
}

internal static partial class OciRuntimeEndpoints
{
    // Marks work on a design that needs a registry but no deployment target.
    internal sealed class WorksWithoutTarget;

    private static Task<IResult> InspectForDesignAsync(Guid org, SelectImage image, HttpContext http, LocalBerthClient runner, OciRegistry registries,
        PortalDb db, IConfiguration config, CancellationToken ct) =>
        ResolveForDesignAsync(org, image, http, runner, registries, db, config, ct,
            (source, facts) => Results.Ok(new { source, facts.Variables, facts.Ports, facts.Volumes }));

    private static async Task<IResult> ResolveForDesignAsync(Guid org, SelectImage draft, HttpContext http, LocalBerthClient runner, OciRegistry registries,
        PortalDb db, IConfiguration config, CancellationToken ct, Func<OciArtifact, ImageFacts, IResult> resolved)
    {
        var sources = await GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        var source = sources.FirstOrDefault(s => s.Id == draft.SourceId);
        if (source is null) return Results.NotFound();
        draft = WithOfficialNamespace(source, draft);
        if (!Selects(source, draft)) return InvalidSelection();
        var facts = ImageFacts.None;
        // Prefer the platform this workspace deploys to. A version pins the whole image index, so describing another
        // platform's build still saves the same reference.
        // A described image doesn't remember which token read it, so another one of the same registry may be needed.
        OciSource[] fitting = [source, .. sources.Where(s => s != source && s.Registry == source.Registry && s.Contains(draft.Repository))];
        var artifact = await OciRegistry.FromFirstAsync(fitting, s => registries.ReviewAnyAsync(org, s, draft.Repository, draft.Reference,
            ServerHost(http).Platform(org), ct, config => facts = ImageFacts.Read(config)));
        return artifact is null ? Results.NotFound(new { error = "The registry has no manifest at this reference." })
            : resolved(artifact, facts);
    }

    private static SelectImage WithOfficialNamespace(OciSource source, SelectImage draft) =>
        source.Registry == "docker.io" && draft.Repository is { Length: > 0 } repository && !repository.Contains('/')
            ? draft with { Repository = "library/" + repository } : draft;

    private static bool Selects(OciSource source, SelectImage draft) =>
        draft.Repository is not null && source.Contains(draft.Repository) && OciSources.Reference(draft.Reference);

    private static IResult InvalidSelection() =>
        Results.BadRequest(new { error = "Select a repository inside the authorized namespace and enter a valid tag or SHA-256 digest." });
}
