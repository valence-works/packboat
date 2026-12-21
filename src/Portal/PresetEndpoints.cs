using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class PresetEndpoints
{
    internal static void MapPresets(this RouteGroupBuilder build, IHostEnvironment? environment)
    {
        if (environment?.IsDevelopment() != true) return;
        build.MapGet("/preset", (Guid org, Guid project, LocalBerthClient client, CancellationToken ct) =>
            Forward(org, project, null, client, ct));
        build.MapPost("/preset", (Guid org, Guid project, PresetSelection selection, LocalBerthClient client, CancellationToken ct) =>
            Forward(org, project, selection, client, ct));
        build.MapGet("/preset/{id:guid}/{artifact}", DownloadAsync);
    }

    private static Task<IResult> Forward(Guid org, Guid project, PresetSelection? selection, LocalBerthClient client,
        CancellationToken ct) => client.ForwardAsync<JsonObject>(org, project, selection is null ? HttpMethod.Get : HttpMethod.Post,
            "preset", selection, reply => reply["error"] is null ? Results.Ok(reply) : Results.Conflict(reply), ct,
            "Could not check the installed preset. Check the local runner and review again.");

    private static async Task<IResult> DownloadAsync(Guid org, Guid project, Guid id, string artifact,
        IConfiguration config, CancellationToken ct)
    {
        if (config["Portal:Artifacts"] is not { } root) return Results.NotFound();
        var directory = Path.Combine(new ArtifactPaths(root).Project(org, project), "preset-builds", id.ToString("N"));
        var result = Path.Combine(directory, "result.json");
        if (!File.Exists(result)) return Results.NotFound();
        var job = PortalJson.Decode<RunnerReply>(await File.ReadAllTextAsync(result, ct));
        if (job.State != "Succeeded" || job.Result?.Plan is not { } images) return Results.NotFound();
        if (artifact is "plan.json" or "distribution.lock.json")
            return Results.File(Path.Combine(directory, artifact), "application/json", artifact);
        if (artifact == "application-requirements.json")
        {
            try
            {
                var bytes = ApplicationRelease.ReadRequirements(Path.Combine(directory, "output"), images);
                return bytes is null ? Results.NotFound() : Results.File(bytes, "application/json", artifact);
            }
            catch (InvalidDataException) { return Results.Conflict(new { error = "Requirements no longer match the build." }); }
        }
        if (artifact != "build-receipt.json" &&
            !images.EnumerateArray().Any(i => i.GetProperty("id").GetString() + ".oci.tar" == artifact))
            return Results.NotFound();
        return Results.File(Path.Combine(directory, "output", artifact),
            artifact.EndsWith(".tar", StringComparison.Ordinal) ? "application/x-tar" : "application/json",
            artifact, enableRangeProcessing: true);
    }
}
