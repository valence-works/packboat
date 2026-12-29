using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

/// <summary>
/// Runs applications, databases and websites in the Docker of the developer's own machine. Only a development runner offers it.
/// </summary>
internal static class LocalDocker
{
    public static void Register(WebApplicationBuilder builder, ArtifactPaths storage, string registry)
    {
        builder.Services.AddEnvironmentSecrets();
        builder.Services.AddSingleton<IImageBuildProvider, RivetlineBuildProvider>();
        builder.Services.AddSingleton<IResourceProvider, MongoDatabase>();
        builder.Services.AddSingleton<IResourceProvider, PostgresDatabase>();
        builder.Services.AddSingleton<LocalBerths>(services => new(storage, registry, builder.Configuration,
            services.GetRequiredService<IHostApplicationLifetime>(), services.GetRequiredService<ILogger<LocalBerths>>(), services.GetServices<IResourceProvider>(), services.GetRequiredService<IEnvironmentSecretStore>()));
        builder.Services.AddSingleton<LocalMonitoring>();
        builder.Services.AddSingleton<RolloutPermissions>();
        KubernetesTarget.Register(builder.Services, builder.Configuration);
        builder.Services.AddSingleton<PresetJobs>();
        if (builder.Configuration["Testing:ReleaseVerificationFile"] is { Length: > 0 } verificationFile)
            builder.Services.AddSingleton(new VerificationGate(verificationFile));
    }

    public static void Map(WebApplication app, RouteGroupBuilder routes, ArtifactPaths storage, string registry)
    {
        var permissions = routes.MapGroup("/rollout-permissions");
        permissions.MapGet("/", (RolloutPermissions service, CancellationToken ct) => service.NextAsync(ct));
        permissions.MapPost("/", (RolloutPermissions service, RolloutAnswer answer) => service.Answer(answer));

        var berths = routes.MapGroup("/berths/{org:guid}/{project:guid}")
            .AddEndpointFilter(async (context, next) =>
            {
                try { return await next(context); }
                catch (PasswordKeyException error)
                {
                    app.Logger.LogError(error, "Applications with a password that Packboat makes can't be deployed.");
                    return Results.StatusCode(StatusCodes.Status424FailedDependency);
                }
                catch (Exception error) when (error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
                {
                    app.Logger.LogWarning(error, "Unable to observe the local Docker berth");
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                }
            });
        PresetJobs.Map(berths);
        KubernetesTarget.Map(berths, app.Services);
        LocalApplications.Map(berths, app.Configuration, registry);
        LocalMonitoring.Map(berths);
        LocalBerths.MapEnvironments(berths);
        LocalBerths.MapWebsites(app, berths);
        ConnectionChanges.Map(berths, app.Configuration);
        berths.MapGet("/templates/{templateId}", async (Guid org, Guid project, string templateId, LocalBerths service, CancellationToken ct) =>
            DeploymentTemplates.ById(templateId) is { } template
                ? Results.Ok(await service.TargetAsync(org, project, template, ct)) : Results.NotFound());
        berths.MapPost("/workbench-projection/review", async (Guid org, Guid project, ProjectionReviewRequest request, LocalBerths service, CancellationToken ct) =>
            Results.Ok(await service.ReviewWorkbenchAsync(org, project, request, ct)));
        berths.MapGet("/container-volumes/{name}", async (Guid org, Guid project, string name, CancellationToken ct) =>
            project == Guid.Empty && ContainerSettings.ValidVolumeName(name)
                ? Results.Ok(await ClaimedVolume.ForContainer(storage, name).ObserveAsync(org, ct)) : Results.BadRequest());
        berths.MapGet("/platform", async (Guid org, IConfiguration config, CancellationToken ct) =>
            Results.Ok(new BerthPlatform(await DockerCli.PlatformAsync(ct), OciSources.For(org, registry, config).ToArray(), StartCommand.Allowed(org, registry, config))));
        berths.MapPost("/", async (Guid org, Guid project, BerthRequest request, LocalBerths service, CancellationToken ct) =>
        {
            if (request.Launch is not { } launch || !launch.IsValid() || !service.Accepts(org, project, request))
                return Results.BadRequest();
            return await service.LaunchAsync(org, project, request, ct) is { } run
                ? Results.Accepted(value: run) : Results.Conflict();
        });
        berths.MapGet("/services", async (Guid org, Guid project, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty ? Results.Ok(await service.ServicesAsync(org, ct)) : Results.NotFound());
        berths.MapGet("/applications", async (Guid org, Guid project, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty ? Results.Ok(await service.ObserveGroupsAsync(org, ct)) : Results.NotFound());
        berths.MapGet("/applications/grants", (Guid org, Guid project, LocalBerths service) =>
            project == Guid.Empty ? Results.Ok(service.Grants(org)) : Results.NotFound());
        berths.MapPost("/applications/grants", async (Guid org, Guid project, IssueDatabaseGrant input, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty && await service.IssueGrantAsync(org, input, ct) is { } grant ? Results.Ok(grant) : Results.Conflict());
        berths.MapPost("/applications/grants/revoke", async (Guid org, Guid project, RevokeDatabaseGrant input, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty && await service.RevokeGrantAsync(org, input, ct) is { } grant ? Results.Ok(grant) : Results.Conflict());
        berths.MapPost("/applications", async (Guid org, Guid project, ApplicationRequest request, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty && await service.StartGroupAsync(org, request, ct) is { } saved ? Results.Ok(saved) : Results.Conflict());
        berths.MapPost("/applications/{id:guid}/binding", async (Guid org, Guid project, Guid id, BindingChange change, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty && id == change.AppId && await service.ChangeBindingAsync(org, change, ct) is { } saved ? Results.Ok(saved) : Results.Conflict());
        berths.MapPost("/applications/{id:guid}/recover", async (Guid org, Guid project, Guid id, LocalBerths service, CancellationToken ct) =>
            project == Guid.Empty && await service.RecoverBindingAsync(org, id, ct) is { } saved ? Results.Ok(saved) : Results.Conflict());
        foreach (var action in new[] { "remove", "ungroup" })
            berths.MapPost("/applications/{id:guid}/" + action, async (Guid org, Guid project, Guid id, LocalBerths service, CancellationToken ct) =>
                project == Guid.Empty && await service.RemoveGroupAsync(org, id, action == "ungroup", ct) is { } saved ? Results.Ok(saved) : Results.Conflict());
        MapControls(berths);
        MapControls(berths.MapGroup("/services/{serviceName}").AddEndpointFilter(async (context, next) =>
        {
            var values = context.HttpContext.Request.RouteValues;
            return Guid.Parse((string)values["project"]!) == Guid.Empty && ContainerSettings.ValidService(values["serviceName"] as string)
                ? await next(context) : Results.NotFound();
        }));
    }

    private static void MapControls(RouteGroupBuilder routes)
    {
        static string? Name(HttpContext http) => http.Request.RouteValues["serviceName"] as string;

        routes.MapGet("/", async (Guid org, Guid project, HttpContext http, LocalBerths service, CancellationToken ct) =>
            Results.Ok(new BerthState(true, true, await service.ReadAsync(org, project, ct, serviceName: Name(http)))));
        routes.MapGet("/launches", async (Guid org, Guid project, HttpContext http, LocalBerths service, CancellationToken ct) =>
            Results.Ok(await service.RecentLaunchesAsync(org, project, ct, Name(http))));
        routes.MapGet("/launches/{launch:guid}", async (Guid org, Guid project, Guid launch, HttpContext http, LocalBerths service, CancellationToken ct) =>
            await service.FindLaunchAsync(org, project, launch, ct, Name(http)) is { } record ? Results.Ok(record) : Results.NotFound());
        foreach (var command in new[] { "stop", "restart", "remove" })
        {
            routes.MapPost("/{launch:guid}/" + command, async (Guid org, Guid project, Guid launch, HttpContext http, LocalBerths service, CancellationToken ct) =>
                await service.ChangeAsync(org, project, launch, command, ct, Name(http)) is { } run ? Results.Accepted(value: run) : Results.Conflict());
        }
        routes.MapGet("/{launch:guid}/logs", async (Guid org, Guid project, Guid launch, HttpContext http, LocalBerths service, CancellationToken ct) =>
            await service.LogsAsync(org, project, launch, ct, Name(http)) is { } logs ? Results.Ok(logs) : Results.NotFound());
    }
}
