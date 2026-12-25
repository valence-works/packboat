using System.Collections.Concurrent;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    // One instance per workspace and environment keeps reservations, journals and locks together.
    // The unscoped instance retains the original directory layout for Local.
    private readonly ConcurrentDictionary<(Guid, Guid), LocalBerths> environments = new();
    private Guid? environmentId;
    private string? environmentEngine;
    private string RuntimeDirectory(Guid org) => environmentId is { } id
        ? Path.Combine(paths.Project(org, Guid.Empty), "environments", id.ToString("N"))
        : paths.Project(org, Guid.Empty);

    internal static void MapEnvironments(RouteGroupBuilder berths)
    {
        berths.MapGet("/docker-target", async (Guid org, CancellationToken ct) => await LocalMonitoring.TargetAsync(org, ct));
        var scoped = berths.MapGroup("/environments/{environment:guid}/{engine:guid}").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var route = http.Request.RouteValues;
            var org = Guid.Parse((string)route["org"]!);
            var id = Guid.Parse((string)route["environment"]!);
            if (id == Guid.Empty || Guid.Parse((string)route["project"]!) != Guid.Empty) return Results.NotFound();
            var target = await LocalMonitoring.TargetAsync(org, http.RequestAborted);
            if (target.Id != route["engine"] as string) return Results.Conflict();
            var root = http.RequestServices.GetRequiredService<LocalBerths>();
            var runtime = root.ForEnvironment(org, id, target.Id);
            if (runtime.environmentEngine != target.Id) return Results.Conflict();
            http.Items[typeof(LocalBerths)] = runtime;
            return await next(context);
        });
        static LocalBerths Runtime(HttpContext http) => (LocalBerths)http.Items[typeof(LocalBerths)]!;
        scoped.MapGet("/secrets", (Guid org, HttpContext http, CancellationToken ct) => Runtime(http).SecretSnapshotAsync(org, ct));
        scoped.MapPost("/secrets", (Guid org, HttpContext http, SecretCommand command, CancellationToken ct) =>
            Runtime(http).ChangeSecretAsync(org, command, ct));
        scoped.MapGet("/connections/{server:guid}", (Guid org, Guid server, HttpContext http, CancellationToken ct) =>
            Runtime(http).CheckConnectionAsync(org, server, ct));
        scoped.MapGet("/settings", (Guid org, HttpContext http, CancellationToken ct) => Runtime(http).SettingsAsync(org, ct));
        scoped.MapPost("/settings", (Guid org, HttpContext http, SettingChange change, RolloutPermissions permits, CancellationToken ct) =>
            Runtime(http).BeginSettingsAsync(org, change, null, permits, ct));
        scoped.MapGet("/settings/recovery", (Guid org, HttpContext http, CancellationToken ct) =>
            Runtime(http).ReviewRecoveryAsync(org, ct));
        scoped.MapPost("/settings/recover", (Guid org, HttpContext http, SettingRecovery recovery, RolloutPermissions permits, CancellationToken ct) =>
            Runtime(http).BeginSettingsAsync(org, null, recovery, permits, ct));
        scoped.MapGet("/services/{name}/", async (Guid org, string name, HttpContext http, CancellationToken ct) =>
            ContainerSettings.ValidService(name) ? Results.Ok(new BerthState(true, true,
                await Runtime(http).ReadAsync(org, Guid.Empty, ct, serviceName:name))) : Results.BadRequest());
        scoped.MapGet("/applications/grants", (Guid org, HttpContext http) => Runtime(http).Grants(org));
        scoped.MapPost("/applications/grants", async (Guid org, IssueDatabaseGrant input, HttpContext http, CancellationToken ct) =>
            await Runtime(http).IssueGrantAsync(org, input, ct) is { } grant ? Results.Ok(grant) : Results.Conflict());
        scoped.MapPost("/applications/grants/revoke", async (Guid org, RevokeDatabaseGrant input, HttpContext http, CancellationToken ct) =>
            await Runtime(http).RevokeGrantAsync(org, input, ct) is { } grant ? Results.Ok(grant) : Results.Conflict());
        scoped.MapGet("/services", (Guid org, HttpContext http, CancellationToken ct) => Runtime(http).ServicesAsync(org, ct));
        scoped.MapGet("/container-volumes/{name}", async (Guid org, Guid environment, string name, ArtifactPaths storage, CancellationToken ct) =>
            ContainerSettings.ValidVolumeName(name) ? Results.Ok(await ClaimedVolume.ForContainer(storage, name, environment).ObserveAsync(org, ct)) : Results.BadRequest());
        scoped.MapGet("/applications", (Guid org, HttpContext http, CancellationToken ct) => Runtime(http).ObserveGroupsAsync(org, ct));
        scoped.MapPost("/applications", async (Guid org, HttpContext http, ApplicationRequest request, CancellationToken ct) =>
            await Runtime(http).StartGroupAsync(org, request, ct) is { } saved ? Results.Ok(saved) : Results.Conflict());
        scoped.MapPost("/applications/{id:guid}/remove", async (Guid org, Guid id, HttpContext http, CancellationToken ct) =>
            await Runtime(http).RemoveGroupAsync(org, id, false, ct) is { } saved ? Results.Ok(saved) : Results.Conflict());
    }

    private LocalBerths ForEnvironment(Guid org, Guid id, string engine) => environments.GetOrAdd((org, id), _ =>
        new LocalBerths(paths, registry, configuration, lifetime, logger, providers, secrets) { environmentId = id, environmentEngine = engine });
}
