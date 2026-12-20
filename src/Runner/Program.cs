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
builder.Services.AddSingleton<IImageBuildProvider, RivetlineBuildProvider>();
builder.Services.AddSingleton(services => new ImageOperations(storage, registry, services.GetRequiredService<IImageBuildProvider>()));
builder.Services.AddSingleton<LocalBerths>(services => new(storage, registry, builder.Configuration,
    services.GetRequiredService<IHostApplicationLifetime>(), services.GetRequiredService<ILogger<LocalBerths>>()));
builder.Services.AddSingleton<LocalMonitoring>();
builder.Services.AddSingleton<JobJournal>();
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
LocalApplications.Map(berths, builder.Configuration, registry);
LocalMonitoring.Map(berths);
ConnectionChanges.Map(berths, builder.Configuration);
berths.MapGet("/templates/{templateId}", async (Guid org, Guid project, string templateId, LocalBerths service, CancellationToken ct) =>
    DeploymentTemplates.ById(templateId) is { } template
        ? Results.Ok(await service.TargetAsync(org, project, template, ct)) : Results.NotFound());
berths.MapPost("/workbench-projection/review", async (Guid org, Guid project, ProjectionReviewRequest request, LocalBerths service, CancellationToken ct) =>
    Results.Ok(await service.ReviewWorkbenchAsync(org, project, request, ct)));
berths.MapGet("/platform", async (Guid org, IConfiguration config, CancellationToken ct) =>
    Results.Ok(new BerthPlatform(await LocalBerths.PlatformAsync(ct), OciSources.For(org, registry, config).ToArray())));
berths.MapGet("/", async (Guid org, Guid project, LocalBerths service, CancellationToken ct) =>
    Results.Ok(new BerthState(true, true, await service.ReadAsync(org, project, ct))));
berths.MapGet("/launches", async (Guid org, Guid project, LocalBerths service, CancellationToken ct) =>
    Results.Ok(await service.RecentLaunchesAsync(org, project, ct)));
berths.MapGet("/launches/{launch:guid}", async (Guid org, Guid project, Guid launch, LocalBerths service, CancellationToken ct) =>
    await service.FindLaunchAsync(org, project, launch, ct) is { } record ? Results.Ok(record) : Results.NotFound());
berths.MapPost("/", async (Guid org, Guid project, BerthRequest request, LocalBerths service, CancellationToken ct) =>
{
    if (request.Launch is not { } launch || !launch.IsValid() || !service.Accepts(org, project, request))
        return Results.BadRequest();
    return await service.LaunchAsync(org, project, request, ct) is { } run
        ? Results.Accepted(value: run) : Results.Conflict();
});
foreach (var command in new[] { "stop", "restart", "remove" })
{
    berths.MapPost("/{launch:guid}/" + command, async (Guid org, Guid project, Guid launch, LocalBerths service, CancellationToken ct) =>
        await service.ChangeAsync(org, project, launch, command, ct) is { } run ? Results.Accepted(value: run) : Results.Conflict());
}
berths.MapGet("/{launch:guid}/logs", async (Guid org, Guid project, Guid launch, LocalBerths service, CancellationToken ct) =>
    await service.LogsAsync(org, project, launch, ct) is { } logs ? Results.Ok(logs) : Results.NotFound());

app.Run();
