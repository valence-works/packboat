using System.Security.Cryptography;
using System.Text;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

/// <summary>Plans and builds images. In Development it also publishes them to a local registry and runs applications on local Docker.</summary>
internal static class RunnerApplication
{
    public static WebApplication Create(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var local = builder.Environment.IsDevelopment();
        var token = builder.Configuration["Runner:Token"] ?? throw new InvalidOperationException("Set Runner:Token.");
        var storage = new ArtifactPaths(builder.Configuration["Portal:Artifacts"]
            ?? throw new InvalidOperationException("Set Portal:Artifacts."));
        var registry = !local ? null : builder.Configuration["Runner:Registry"]
            ?? throw new InvalidOperationException("Set Runner:Registry to a test registry host and port.");
        builder.Services.AddSingleton(storage);
        builder.Services.AddSingleton(new ImageOperations(storage, registry, InstallationNamespace.Of(builder.Configuration)));
        builder.Services.AddSingleton<JobJournal>();
        builder.Services.AddHostedService<JobExecutor>();
        if (registry is not null) LocalDocker.Register(builder, storage, registry);

        var app = builder.Build();
        app.MapGet("/health", () => Results.Ok());
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token));
        var authorized = app.MapGroup("").AddEndpointFilter((context, next) =>
        {
            var provided = context.HttpContext.Request.Headers.Authorization.ToString();
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(provided)), expected)
                ? next(context) : ValueTask.FromResult<object?>(Results.Unauthorized());
        });
        MapJobs(authorized, publishes: registry is not null);
        if (registry is not null) LocalDocker.Map(app, authorized, storage, registry);
        return app;
    }

    private static void MapJobs(RouteGroupBuilder routes, bool publishes)
    {
        var jobs = routes.MapGroup("/jobs/{org:guid}/{project:guid}/{operation:guid}");
        jobs.MapPut("/", async (Guid org, Guid project, Guid operation, OperationInput input, JobJournal journal, CancellationToken ct) =>
        {
            if (input.OrganizationId != org || input.ProjectId != project || input.OperationId != operation || !RunnerRequest.IsValid(input) ||
                input.Kind == OperationKind.Publish && !publishes)
                return Results.BadRequest();

            try { return Results.Ok(await journal.AcceptAsync(input, ct)); }
            catch (InvalidOperationException) { return Results.Conflict(); }
        });
        jobs.MapGet("/", async (Guid org, Guid project, Guid operation, JobJournal journal, CancellationToken ct) =>
            await journal.ReadAsync(journal.DirectoryFor(org, project, operation), operation, ct) is { } result
                ? Results.Ok(result) : Results.NotFound());
    }
}
