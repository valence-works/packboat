using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class ApplicationReleases
{
    internal static Task<IResult> StatusAsync(Guid id, Guid? placement, bool? placements, HttpContext http, IConfiguration config,
        ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct) =>
        DeploymentAsync(id, null, BuildEndpoints.Project(http), config, registries, client, ct, placement, placements == true);

    internal static Task<IResult> DeployAsync(Guid id, DeploymentCommand command, HttpContext http, IConfiguration config,
        ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct) =>
        command.Action is "review-setup" or "setup" or "review" or "deploy" or "remove" or "review-change" or "apply-change" or "recover"
            ? DeploymentAsync(id, command, BuildEndpoints.Project(http), config, registries, client, ct)
            : Task.FromResult<IResult>(Results.BadRequest());

    // The local receipt locates the release. Authorize the exact registry bytes again at confirmation.
    private static async Task<IResult> DeploymentAsync(Guid id, DeploymentCommand? command, ImageProject project,
        IConfiguration config, ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct,
        Guid? placement = null, bool list = false)
    {
        if (config["Portal:Artifacts"] is null) return Results.NotFound();
        var path = Path.Combine(Root(config, project), id.ToString("N"), "release.json");
        if (!File.Exists(path)) return Results.NotFound();
        var published = PortalJson.Decode<Published>(await File.ReadAllTextAsync(path, ct));
        var release = published.Release;
        command ??= new(list ? "placements" : "status", published.Reference, Placement: placement);
        if (release.BuildId != id || command.Reference != published.Reference)
            return Results.Conflict(new { error = "Refresh the published release before continuing." });

        ReleaseRequirements? binding = null;
        const string filename = "application-requirements.json";
        var bound = release.Evidence.TryGetValue(filename, out var requirements);
        var setup = command.Action is "review-setup" or "setup";
        if (setup && (!bound || command.Placement is not null || command.Database is not null ||
            command.Environment is not ("Development" or "Staging")) || !setup && command.Environment is not null)
            return Results.BadRequest();
        if (bound) binding = new(requirements!, "", []);
        if (command.Action is "review-setup" or "setup" or "review" or "deploy" or "review-change" or "apply-change")
        {
            var target = await registries.ResolveAsync(project, ct);
            if (target is null || !client.Accepts(target) || target.Image + "/applications" != release.Repository)
                return Results.Conflict(new { error = "The release must belong to this project's local registry." });
            try
            {
                var registry = await registries.ConnectAsync(project.OrganizationId,
                    target with { Repository = target.Repository + "/applications" }, false, ct);
                var digest = published.Reference.Split('@').Last();
                if (published.Reference != release.Repository + "@" + digest || !ContainerRegistryReleases.IsDigest(digest) ||
                    await registry.ReadAsync(digest, ct) is not { } manifest) throw new InvalidDataException();
                var descriptor = JsonSerializer.Deserialize<JsonElement>(manifest.Content).GetProperty("config");
                if (descriptor.GetProperty("mediaType").GetString() != ApplicationRelease.ConfigType ||
                    descriptor.GetProperty("digest").GetString() != ApplicationRelease.ConfigDigest(release))
                    throw new InvalidDataException();
                using var verified = await registry.ReadConfigAsync(ApplicationRelease.ConfigDigest(release), null, ct);
                if (bound)
                {
                    var layer = JsonSerializer.Deserialize<JsonElement>(manifest.Content).GetProperty("layers").EnumerateArray()
                        .Single(l => l.GetProperty("annotations").GetProperty("org.opencontainers.image.title").GetString() == filename);
                    if (layer.GetProperty("digest").GetString() != requirements || !ContainerRegistryReleases.IsDigest(requirements))
                        throw new InvalidDataException();
                    using var document = await registry.ReadConfigAsync(requirements!, null, ct);
                    binding = ReadBinding(document.RootElement, requirements!, release);
                }
                foreach (var image in release.Images)
                {
                    var pin = image.Reference.Split('@').Last();
                    if (image.Reference != release.Repository + "@" + pin || !ContainerRegistryReleases.IsDigest(pin) ||
                        await registry.ReadAsync(pin, ct) is null) throw new InvalidDataException();
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or JsonException or KeyNotFoundException
                or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Conflict(new { error = "Could not verify the pinned release and its images. Check the local registry and review again." });
            }
        }
        return await client.ApplicationAsync(project, new(command, id, release.Preset, release.Revision, project.Revision,
            release.Images.Select(i => new LocalApplicationImage(i.Id, i.Reference, i.Platform)).ToArray(), binding), ct);
    }

    internal static ReleaseRequirements ReadBinding(JsonElement manifest, string digest, ApplicationRelease release)
    {
        static string Value(JsonElement element, string key) => element.GetProperty(key).GetString() ?? throw new InvalidDataException();
        var target = manifest.GetProperty("targets").EnumerateArray().Single();
        var image = release.Images.Single();
        var connection = manifest.GetProperty("connections").EnumerateArray().Single();
        var name = Value(connection, "id");
        var requirements = manifest.GetProperty("requirements").EnumerateArray().ToArray();
        if (Value(manifest, "schema") != "acs/application-requirements/pilot-1" || Value(manifest, "application") != (release.Application ?? release.Preset) ||
            Value(target, "id") != image.Id || Value(target, "platform") != image.Platform ||
            image.Reference != release.Repository + "@" + Value(target, "imageDigest") ||
            Value(connection, "type") != "relational" || Value(connection, "provider") != "postgresql" ||
            connection.GetProperty("roles").EnumerateArray().Single().GetString() != "read-write" || requirements.Length == 0 ||
            requirements.Any(r => Value(r, "target") != image.Id || Value(r, "connection") != name ||
                Value(r, "stage") != "deployment" || Value(r, "role") != "read-write" || Value(r, "provider") != "postgresql" ||
                Value(r, "type") != "relational" || Value(r, "category") != "persistence"))
            throw new InvalidDataException();
        return new(digest, name, requirements.Select(r => Value(r, "consumer")).ToArray());
    }
}
