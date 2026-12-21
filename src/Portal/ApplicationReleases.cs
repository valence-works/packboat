using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class ApplicationReleases
{
    internal sealed record Approval(string Reference, int Revision);
    private sealed record Published(string Reference, ApplicationRelease Release);
    private static readonly SemaphoreSlim Publisher = new(1, 1);
    private static string Root(IConfiguration config, ImageProject project) =>
        Path.Combine(new ArtifactPaths(config["Portal:Artifacts"]!).Project(project.OrganizationId, project.Id), "preset-builds");

    internal static IResult Imports(HttpContext http, IConfiguration config)
    {
        var project = BuildEndpoints.Project(http);
        if (config["Portal:Artifacts"] is null) return Results.NotFound();
        var root = Root(config, project);
        if (!Directory.Exists(root)) return Results.Ok(Array.Empty<object>());
        return Results.Ok(Directory.EnumerateDirectories(root).Select(dir => Path.Combine(dir, "import.json"))
            .Where(File.Exists).Select(path => PortalJson.Decode<ApplicationRelease.Imported>(File.ReadAllText(path)))
            .Where(i => i.Org == project.OrganizationId && i.Project == project.Id).Select(i => new { i.BuildId, i.Title }));
    }

    internal static IResult History(HttpContext http, IConfiguration config)
    {
        if (config["Portal:Artifacts"] is null) return Results.NotFound();
        var root = Root(config, BuildEndpoints.Project(http));
        if (!Directory.Exists(root)) return Results.Ok(Array.Empty<Published>());
        var releases = Directory.EnumerateDirectories(root).Select(dir => Path.Combine(dir, "release.json"))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(path => PortalJson.Decode<Published>(File.ReadAllText(path))).ToArray();
        return Results.Ok(releases);
    }

    internal static Task<IResult> ReviewAsync(Guid id, HttpContext http, IConfiguration config, IWebHostEnvironment env,
        ContainerRegistryReleases registries, CancellationToken ct) =>
        HandleAsync(id, null, BuildEndpoints.Project(http), config, env, registries, ct);

    internal static async Task<IResult> PublishAsync(Guid id, Approval approval, HttpContext http, IConfiguration config,
        IWebHostEnvironment env, ContainerRegistryReleases registries, CancellationToken ct)
    {
        if (!await Publisher.WaitAsync(0, ct))
            return Results.Conflict(new { error = "Another release is publishing. Review again shortly." });
        try { return await HandleAsync(id, approval, BuildEndpoints.Project(http), config, env, registries, ct); }
        finally { Publisher.Release(); }
    }

    private static async Task<IResult> HandleAsync(Guid id, Approval? approval, ImageProject project, IConfiguration config,
        IWebHostEnvironment env, ContainerRegistryReleases registries, CancellationToken ct)
    {
        if (config["Portal:Artifacts"] is null) return Results.NotFound();
        var directory = Path.Combine(Root(config, project), id.ToString("N"));
        var imported = File.Exists(Path.Combine(directory, "import.json"));
        if (!imported && !File.Exists(Path.Combine(directory, "result.json"))) return Results.NotFound();
        var destination = await registries.ResolveAsync(project, ct);
        if (destination is null || !WorkspaceNetwork.DevelopmentRegistry(destination.Host, env, config) ||
            !WorkspaceAddresses.IsRepository(destination.Repository))
            return Results.Conflict(new { error = "This pilot requires a project using the local development registry." });
        destination = destination with { Repository = destination.Repository + "/applications" };
        try
        {
            var prepared = imported ? ApplicationRelease.PrepareImport(directory, project.OrganizationId, project.Id, id, destination.Image)
                : ApplicationRelease.Prepare(directory, project.OrganizationId, project.Id, id, destination.Image);
            var path = Path.Combine(directory, "release.json");
            var published = File.Exists(path) ? PortalJson.Decode<Published>(await File.ReadAllTextAsync(path, ct)) : null;
            if (published is not null && published.Reference != prepared.Reference ||
                approval is not null && (approval.Reference != prepared.Reference || approval.Revision != project.Revision))
                return Results.Conflict(new { error = "The release or destination changed. Review the build again." });

            if (approval is not null && published is null)
            {
                var registry = await registries.ConnectAsync(project.OrganizationId, destination, true, ct);
                await ApplicationRelease.PushAsync(prepared, directory, registry, ct);
                published = new(prepared.Reference, prepared.Release);
                var temp = path + ".tmp";
                await File.WriteAllTextAsync(temp, PortalJson.Encode(published), ct);
                File.Move(temp, path);
            }
            return Results.Ok(new { prepared.Reference, prepared.Release, project.Revision, published = published is not null });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return Results.Conflict(new { error = "Could not verify the local registry. Check it and retry this build." });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or KeyNotFoundException
            or ArgumentException or InvalidOperationException)
        {
            return Results.Conflict(new { error = "Could not verify the build or release. Check the archives and registry before retrying." });
        }
    }
}
