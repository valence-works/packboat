using System.Security.Cryptography;
using System.Text;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

if (args is ["--execute-job", var workspace, var inputFile])
{
    Environment.ExitCode = await IsolatedJob.RunAsync(workspace, inputFile);
    return;
}

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsDevelopment())
    throw new InvalidOperationException("The shared-Docker runner is for local development.");
var token = builder.Configuration["Runner:Token"] ?? throw new InvalidOperationException("Set Runner:Token.");
var storage = new ArtifactPaths(builder.Configuration["Portal:Artifacts"]
    ?? throw new InvalidOperationException("Set Portal:Artifacts."));
var registry = builder.Configuration["Runner:Registry"]
    ?? throw new InvalidOperationException("Set Runner:Registry to a test registry host and port.");
builder.Services.AddSingleton(storage);
builder.Services.AddDataProtection();
builder.Services.AddSingleton<IEnvironmentSecretStore, LocalEnvironmentSecretStore>();
builder.Services.AddSingleton<IImageBuildProvider, RivetlineBuildProvider>();
builder.Services.AddSingleton(new ImageOperations(storage, registry));
builder.Services.AddSingleton<IResourceProvider, MongoDatabase>();
builder.Services.AddSingleton<IResourceProvider, PostgresDatabase>();
builder.Services.AddSingleton<LocalBerths>(services => new(storage, registry, builder.Configuration,
    services.GetRequiredService<IHostApplicationLifetime>(), services.GetRequiredService<ILogger<LocalBerths>>(), services.GetServices<IResourceProvider>(), services.GetRequiredService<IEnvironmentSecretStore>()));
builder.Services.AddSingleton<LocalMonitoring>();
builder.Services.AddSingleton<JobJournal>();
builder.Services.AddSingleton<RolloutPermissions>();
KubernetesTarget.Register(builder.Services, builder.Configuration);
builder.Services.AddSingleton<PresetJobs>();
if (builder.Configuration["Testing:ReleaseVerificationFile"] is { Length: > 0 } verificationFile)
    builder.Services.AddSingleton(new VerificationGate(verificationFile));
builder.Services.AddHostedService<JobExecutor>();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok());

var expectedCredential = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token));
ValueTask<object?> AuthorizeRunner(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
{
    var provided = context.HttpContext.Request.Headers.Authorization.ToString();
    return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(provided)), expectedCredential)
        ? next(context) : ValueTask.FromResult<object?>(Results.Unauthorized());
}
var permissions = app.MapGroup("/rollout-permissions").AddEndpointFilter(AuthorizeRunner);
permissions.MapGet("/", (RolloutPermissions service, CancellationToken ct) => service.NextAsync(ct));
permissions.MapPost("/", (RolloutPermissions service, RolloutAnswer answer) => service.Answer(answer));

var jobs = app.MapGroup("/jobs/{org:guid}/{project:guid}/{operation:guid}").AddEndpointFilter(AuthorizeRunner);
jobs.MapPut("/", async (Guid org, Guid project, Guid operation, OperationInput input, JobJournal journal, CancellationToken ct) =>
{
    if (input.OrganizationId != org || input.ProjectId != project || input.OperationId != operation || !RunnerRequest.IsValid(input))
        return Results.BadRequest();

    try { return Results.Ok(await journal.AcceptAsync(input, ct)); }
    catch (InvalidOperationException) { return Results.Conflict(); }
});
jobs.MapGet("/", async (Guid org, Guid project, Guid operation, JobJournal journal, CancellationToken ct) =>
    await journal.ReadAsync(journal.DirectoryFor(org, project, operation), operation, ct) is { } result
        ? Results.Ok(result) : Results.NotFound());

var berths = app.MapGroup("/berths/{org:guid}/{project:guid}").AddEndpointFilter(AuthorizeRunner)
    .AddEndpointFilter(async (context, next) =>
    {
        try { return await next(context); }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            app.Logger.LogWarning(error, "Unable to observe the local Docker berth");
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    });
PresetJobs.Map(berths);
KubernetesTarget.Map(berths, app.Services);
LocalApplications.Map(berths, builder.Configuration, registry);
LocalMonitoring.Map(berths);
LocalBerths.MapEnvironments(berths);
LocalBerths.MapWebsites(app, berths);
ConnectionChanges.Map(berths, builder.Configuration);
berths.MapGet("/templates/{templateId}", async (Guid org, Guid project, string templateId, LocalBerths service, CancellationToken ct) =>
    DeploymentTemplates.ById(templateId) is { } template
        ? Results.Ok(await service.TargetAsync(org, project, template, ct)) : Results.NotFound());
berths.MapPost("/workbench-projection/review", async (Guid org, Guid project, ProjectionReviewRequest request, LocalBerths service, CancellationToken ct) =>
    Results.Ok(await service.ReviewWorkbenchAsync(org, project, request, ct)));
berths.MapGet("/container-volumes/{name}", async (Guid org, Guid project, string name, CancellationToken ct) =>
    project == Guid.Empty && ContainerSettings.ValidVolumeName(name)
        ? Results.Ok(await ClaimedVolume.ForContainer(storage, name).ObserveAsync(org, ct)) : Results.BadRequest());
berths.MapGet("/platform", async (Guid org, IConfiguration config, CancellationToken ct) =>
    Results.Ok(new BerthPlatform(await LocalBerths.PlatformAsync(ct), OciSources.For(org, registry, config).ToArray())));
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

static void MapControls(RouteGroupBuilder routes)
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

app.Run();
