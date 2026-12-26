using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed record NewResource(string Kind, string Password);
internal sealed record ServiceDraft(string Service, SelectImage? Image, Guid? LaunchId = null, bool Owned = false,
    string? ReadinessPath = null, string? InspectedDigest = null, NewResource? Resource = null, string? RequiredKind = null);
internal sealed record ApplicationDraft(string Name, ServiceDraft[] Services, ApplicationConnection[] Connections,
    Guid? ApplicationId = null, Guid? Revision = null, bool ResourceOnly = false);
internal sealed record ReviewBinding(Guid Revision, string Consumer, string Scope);
internal sealed record ApplyApplication(string Ticket);
internal sealed record TargetInfo(string Id, string Name, bool Enabled, DockerEnvironmentChoice[]? Environments = null, bool Managed = false);

// The catalog of available targets is operator-owned. No request supplies a daemon endpoint.
internal interface IApplicationTarget
{
    TargetInfo Info { get; }
    Task<TargetInfo?> DiscoverAsync(Guid org, CancellationToken ct) => Task.FromResult<TargetInfo?>(Info);
    Task<IResult> ListAsync(Guid org, CancellationToken ct);
    Task<IResult> InspectAsync(Guid org, SelectImage image, HttpContext http, CancellationToken ct);
    Task<IResult> ReviewAsync(Guid org, ApplicationDraft draft, HttpContext http, CancellationToken ct);
    Task<IResult> ReviewDefinitionAsync(Guid org, DeployableDefinition version, DeploymentInputs input, HttpContext http, CancellationToken ct);
    Task<IResult> ApplyAsync(Guid org, ApplyApplication input, HttpContext http, CancellationToken ct);
    Task<IResult> ReviewBindingAsync(Guid org, Guid id, ReviewBinding input, HttpContext http, CancellationToken ct);
    Task<IResult> ApplyBindingAsync(Guid org, Guid id, ApplyApplication input, HttpContext http, CancellationToken ct);
    Task<IResult> RecoverBindingAsync(Guid org, Guid id, CancellationToken ct);
    Task<IResult> RemoveAsync(Guid org, Guid id, bool keepServices, CancellationToken ct);
}

internal static partial class OciRuntimeEndpoints
{
    private static void MapApplications(RouteGroupBuilder runtime)
    {
        var group = runtime.MapGroup("/applications");
        group.MapGet("/targets", async (Guid org, IEnumerable<IApplicationTarget> targets, CancellationToken ct) =>
            (await Task.WhenAll(targets.Select(t => t.DiscoverAsync(org, ct)))).OfType<TargetInfo>());
        var operations = group.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var requested = http.Request.Query["target"];
            if (http.Request.Query.ContainsKey("environment"))
                return Results.BadRequest(new { error = "Choose one environment by ID." });
            if (requested.Count > 1)
                return Results.BadRequest(new { error = "Choose one deployment target." });
            var id = requested.Count == 0 ? "local-docker" : requested[0];
            var target = http.RequestServices.GetServices<IApplicationTarget>().SingleOrDefault(t => t.Info.Id == id && t.Info.Enabled);
            if (target is null && (requested.Count != 0 || http.GetEndpoint()?.Metadata.GetMetadata<WorksWithoutTarget>() is null))
                return Results.NotFound();
            if (http.Request.Query.TryGetValue("environmentId", out var requestedEnvironment))
            {
                if (target is not LocalDockerTarget docker || http.GetEndpoint()?.Metadata.GetMetadata<SupportsEnvironment>() is null ||
                    requestedEnvironment.Count != 1 || !Guid.TryParseExact(requestedEnvironment[0], "D", out var environment) || environment == Guid.Empty)
                    return Results.BadRequest(new { error = "Select a saved version and a compatible Docker environment." });
                var org = Guid.Parse((string)http.Request.RouteValues["org"]!);
                if (await docker.SelectEnvironmentAsync(org, environment, http, http.RequestAborted) is { } failure) return failure;
            }
            http.Items[typeof(IApplicationTarget)] = target;
            return await next(context);
        });
        var changes = operations.MapGroup("").RequirePermission(Permission.ApplicationsDeploy);
        MapDefinitions(group, operations);
        MapDatabaseGrants(operations);
        LocalDockerTarget.MapSettings(operations);
        LocalDockerTarget.MapWebsites(operations);
        LocalDockerTarget.MapSecrets(operations);
        static IApplicationTarget Target(HttpContext http) => (IApplicationTarget)http.Items[typeof(IApplicationTarget)]!;
        operations.MapGet("/", (Guid org, HttpContext http, CancellationToken ct) => Target(http).ListAsync(org, ct)).WithMetadata(new SupportsEnvironment());
        operations.MapPost("/descriptors", SaveDescriptorAsync).RequirePermission(Permission.InfrastructureManage).WithMetadata(new WorksWithoutTarget());
        operations.MapPost("/inspect", (Guid org, SelectImage image, HttpContext http, LocalBerthClient runner, OciRegistry registries, PortalDb db,
            IConfiguration config, CancellationToken ct) => http.Items[typeof(IApplicationTarget)] is IApplicationTarget target
                ? target.InspectAsync(org, image, http, ct) : InspectForDesignAsync(org, image, http, runner, registries, db, config, ct))
            .RequirePermission(Permission.ApplicationsEdit).WithMetadata(new WorksWithoutTarget());
        changes.MapPost("/review", (Guid org, ApplicationDraft draft, HttpContext http, CancellationToken ct) =>
            Target(http).ReviewAsync(org, draft, http, ct)).WithMetadata(new SupportsEnvironment());
        changes.MapPost("/", (Guid org, ApplyApplication input, HttpContext http, CancellationToken ct) =>
            Target(http).ApplyAsync(org, input, http, ct)).WithMetadata(new SupportsEnvironment());
        changes.MapPost("/{id:guid}/binding/review", (Guid org, Guid id, ReviewBinding input, HttpContext http, CancellationToken ct) =>
            Target(http).ReviewBindingAsync(org, id, input, http, ct));
        changes.MapPost("/{id:guid}/binding", (Guid org, Guid id, ApplyApplication input, HttpContext http, CancellationToken ct) =>
            Target(http).ApplyBindingAsync(org, id, input, http, ct));
        changes.MapPost("/{id:guid}/recover", (Guid org, Guid id, HttpContext http, CancellationToken ct) =>
            Target(http).RecoverBindingAsync(org, id, ct));
        changes.MapPost("/{id:guid}/remove", (Guid org, Guid id, HttpContext http, CancellationToken ct) =>
            Target(http).RemoveAsync(org, id, false, ct)).WithMetadata(new SupportsEnvironment());
        changes.MapPost("/{id:guid}/ungroup", (Guid org, Guid id, HttpContext http, CancellationToken ct) =>
            Target(http).RemoveAsync(org, id, true, ct));
    }
}
