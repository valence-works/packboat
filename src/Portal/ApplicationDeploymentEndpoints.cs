using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class ApplicationReleases
{
    internal static Task<IResult> StatusAsync(Guid id, HttpContext http, IConfiguration config,
        ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct) =>
        DeploymentAsync(id, null, BuildEndpoints.Project(http), config, registries, client, ct);

    internal static Task<IResult> DeployAsync(Guid id, DeploymentCommand command, HttpContext http, IConfiguration config,
        ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct) =>
        command.Action is "review" or "deploy" or "remove"
            ? DeploymentAsync(id, command, BuildEndpoints.Project(http), config, registries, client, ct)
            : Task.FromResult<IResult>(Results.BadRequest());

    // The local receipt locates the release. Authorize the exact registry bytes again at confirmation.
    private static async Task<IResult> DeploymentAsync(Guid id, DeploymentCommand? command, ImageProject project,
        IConfiguration config, ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct)
    {
        if (config["Portal:Artifacts"] is null) return Results.NotFound();
        var path = Path.Combine(Root(config, project), id.ToString("N"), "release.json");
        if (!File.Exists(path)) return Results.NotFound();
        var published = PortalJson.Decode<Published>(await File.ReadAllTextAsync(path, ct));
        var release = published.Release;
        command ??= new("status", published.Reference);
        if (release.BuildId != id || command.Reference != published.Reference)
            return Results.Conflict(new { error = "Refresh the published release before continuing." });

        if (command.Action is "review" or "deploy")
        {
            var target = await registries.ResolveAsync(project, ct);
            if (target is null || !client.Accepts(target) || target.Image + "/applications" != release.Repository)
                return Results.Conflict(new { error = "The release must belong to this project's local registry." });
            if (release.Evidence.ContainsKey("application-requirements.json"))
                return Results.Conflict(new { error = "This release needs deployment bindings. This local pilot only runs releases without external requirements." });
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
            release.Images.Select(i => new LocalApplicationImage(i.Id, i.Reference, i.Platform)).ToArray()), ct);
    }
}
