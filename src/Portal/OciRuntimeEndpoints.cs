using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class OciRuntimeEndpoints
{
    // An organization placement has no backing build project. Real project IDs are nonempty.
    private static readonly Guid Slot = Guid.Empty;
    internal sealed record SelectImage(string SourceId, string Repository, string Reference, Guid Id, string Name, int? ContainerPort, string? AppPath,
        ContainerInput? Container = null);
    internal sealed record ContainerInput(string Restart, string? User, string? Volume, string? MountPath, ContainerVariable[]? Variables,
        string? ServiceName = null, ContainerDependency? Dependency = null, string[]? Command = null);
    private sealed record ReviewedLaunch(BerthLaunch Launch, ContainerVariable[]? Variables);
    private sealed record Confirm(Guid Id, string Name, int? ContainerPort, string? AppPath, OciArtifact? Review);

    /// <summary>Says what went wrong at a registry or in the cloud, instead of answering that Packboat itself is broken.</summary>
    /// <param name="onlyOutside">Leaves out what can also be a fault of Packboat itself, so that it isn't blamed on a registry.</param>
    internal static async ValueTask<object?> ExplainTroubleAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next, Func<Refusal, IResult> answer, bool onlyOutside = false)
    {
        try { return await next(context); }
        catch (Exception error) when (Trouble(error, context.HttpContext.RequestAborted) is { } refusal && (!onlyOutside || error is not (KeyNotFoundException or FormatException or InvalidOperationException)))
        {
            context.HttpContext.RequestServices.GetRequiredService<ILogger<OciRegistry>>().LogWarning(error, "A registry or a cloud was in the way of {Method} {Path}.", context.HttpContext.Request.Method, context.HttpContext.Request.Path);
            return answer(refusal);
        }
    }

    private static Refusal? Trouble(Exception error, CancellationToken stopped) => error switch
    {
        UnsuitableImageException or InvalidDataException => Refusal.Conflict("unexpected-answer", error.Message),
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => new(StatusCodes.Status429TooManyRequests, "registry-limit", "The registry pull limit was reached. Wait before trying again."),
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => new(StatusCodes.Status404NotFound, "unknown-image", "The referenced image or configuration is unavailable."),
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => Refusal.Conflict("registry-denied", "The registry did not authorize this repository pull."),
        OperationCanceledException when stopped.IsCancellationRequested => null,
        HttpRequestException or CryptographicException or Azure.Identity.AuthenticationFailedException or OperationCanceledException =>
            new(StatusCodes.Status503ServiceUnavailable, "unreachable", "The registry or deployment target could not be reached with the configured access."),
        JsonException or KeyNotFoundException or FormatException or InvalidOperationException =>
            Refusal.Conflict("unexpected-answer", "The registry returned unsupported image metadata or unavailable credentials."),
        _ => null
    };

    public static void MapOciRuntime(this RouteGroupBuilder api)
    {
        var group = api.MapOrganization("/runtime").RequirePermission(Permission.ApplicationsRead).AddEndpointFilter((context, next) =>
            ExplainTroubleAsync(context, next, refusal => refusal.AsError()));
        group.MapGet("/sources", async (Guid org, HttpContext http, LocalBerthClient runner, PortalDb db, IConfiguration config, CancellationToken ct) =>
        {
            // Someone who can't change applications only sees the registries of their own projects, under Settings.
            var sources = http.Can(Permission.ApplicationsEdit) ? await GrantedSourcesAsync(org, runner.Enabled, db, config, ct) : await ConfiguredSourcesAsync(org, db, config, ct);
            var connections = new List<object>();
            if (runner.Enabled && config.GetValue<bool>("Berth:RequirementsPilot"))
                foreach (var id in await runner.ReadAsync<Guid[]>(org, Slot, "connection-placements", ct) ?? [])
                    if (await ReadPlacementAsync(db, org, id, ct) is { CanReview: true, Placement.LocalLaunchId: null } scope)
                        connections.Add(new { id, Application = scope.ServiceName, Environment = scope.Environment.Name });
            var catalog = ComposerCatalog.Read(config, org);
            return Results.Ok(new { runner.Enabled, CanManage = http.Can(Permission.ApplicationsDeploy), Connections = connections, Target = "Local Docker", Berth = "Organization Berth",
                Composer = catalog.Discover(sources), ComposerRevision = catalog.Revision,
                DatabaseProviders = DatabaseProviders.All.Where(p => sources.Any(s => s.Id == "docker-hub" &&
                    s.Registry == "docker.io" && s.Contains(p.Repository))).Select(p => new { p.Id, p.Name, p.Port, p.Prefix, p.Repository }),
                KnownImages = KnownImages.All,
                Azure = await db.CloudOperations.AnyAsync(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Environment && row.Status == CloudOperationStatus.Succeeded, ct),
                LocalExample = config["Oci:LocalExample"], Sources = sources.Select(s => new { s.Id, s.Name, s.Registry, s.Namespace }) });
        });
        group.MapGet("/templates", () => Results.Ok(DeploymentTemplates.Current.Select(template =>
            new { template.Definition.Id, template.Definition.Name, template.Definition.Version, template.Definition.SchemaVersion, template.ContractDigest })));
        group.MapGet("/templates/{templateId}/versions/{version}", (string templateId, string version) =>
            DeploymentTemplates.ByVersion(templateId, version) is { } template ? Results.Bytes(template.Manifest, "application/json") : Results.NotFound());
        group.MapPost("/review", ReviewAsync).RequirePermission(Permission.ApplicationsDeploy);
        MapApplications(group);
        MapWebServers(group);
        group.MapAzureApplications();
        group.MapGet("/services", (Guid org, LocalBerthClient runner, CancellationToken ct) =>
            runner.ForwardAsync<ContainerService[]>(org, Slot, HttpMethod.Get, "services", null, Results.Ok, ct));
        MapBerthOperations(group.MapGroup("/services/{serviceName}").AddEndpointFilter(async (context, next) =>
            ContainerSettings.ValidService(context.HttpContext.Request.RouteValues["serviceName"] as string)
                ? await next(context) : Results.NotFound()));
        // Anyone may review a template for the organization's own berth, but launching it takes more.
        MapTemplateBerth(group, Permission.ApplicationsRead);
        var scoped = group.MapGroup("/placements/{placement:guid}").AddEndpointFilter(RequirePlacementAsync);
        MapTemplateBerth(scoped, Permission.ApplicationsDeploy);
        scoped.MapGet("/connection-change", (Guid org, HttpContext http, LocalBerthClient client, CancellationToken ct) =>
            ConnectionChangeAsync(org, "status", null, null, null, http, client, ct));
        foreach (var action in new[] { "review", "apply" })
            scoped.MapPost("/connection-change/" + action, (Guid org, ConfirmChange input, HttpContext http, LocalBerthClient client, CancellationToken ct) =>
                ConnectionChangeAsync(org, action, input.Review, input.Manifest, input.Selection, http, client, ct)).RequirePermission(Permission.InfrastructureManage);
    }

    private sealed record ConfirmChange(string? Review, string? Manifest = null, ImportSelection? Selection = null);

    private static Task<IResult> ConnectionChangeAsync(Guid org, string action, string? review, string? manifest, ImportSelection? selection, HttpContext http,
        LocalBerthClient client, CancellationToken ct)
    {
        if (!http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("Berth:RequirementsPilot") ||
            PlacementContext(http) is not { CanReview: true, Placement.LocalLaunchId: null } scope) return Task.FromResult(Results.NotFound());
        var owner = http.Can(Permission.InfrastructureManage);
        if (selection is not null && (manifest is not null || action == "status") ||
            manifest is not null && (manifest.Length is 0 or > 16384 || action == "status"))
            return Task.FromResult(Results.BadRequest());
        var tickets = http.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(selection is not null ? "packboat.studio.v1" : manifest is null ? "packboat.connections.v1" : "packboat.import.v1", org.ToString("N"), scope.Placement.Id.ToString("N"),
                http.User.FindFirstValue(PortalFeature.IssuerClaim)!, http.User.FindFirstValue("sub")!).ToTimeLimitedDataProtector();
        if (action == "apply")
        {
            if (review is not { Length: > 0 and <= 4096 }) return Task.FromResult(Results.BadRequest());
            try { review = tickets.Unprotect(review); }
            catch (CryptographicException) { return Task.FromResult<IResult>(Results.Ok(new ConnectionChange("stale"))); }
        }
        return client.ConnectionChangeAsync(org, new(scope.Bind(""), action, review, manifest, selection), value =>
            Results.Ok(!owner ? value with { Options = null, Review = null } :
                value.Review is null ? value : value with { Review = tickets.Protect(value.Review, TimeSpan.FromMinutes(15)) }), ct);
    }

    private static void MapTemplateBerth(RouteGroupBuilder group, string review)
    {
        group.MapGet("/templates/{templateId}", TemplateDescriptorAsync);
        group.MapPost("/templates/{templateId}/review", ReviewTemplateAsync).RequirePermission(review);
        group.MapPost("/berth", LaunchAsync).RequirePermission(Permission.ApplicationsDeploy);
        MapBerthOperations(group);
    }

    private static void MapBerthOperations(RouteGroupBuilder group)
    {
        static string Prefix(HttpContext http) => http.Request.RouteValues["serviceName"] is string name ? $"services/{name}/" : "";

        group.MapGet("/berth", (Guid org, HttpContext http, LocalBerthClient runner, CancellationToken ct) =>
            runner.Enabled ? runner.ForwardAsync<BerthState>(org, RuntimeSlot(http), HttpMethod.Get, Prefix(http), null,
                state => Results.Ok(state with { CanManage = http.Can(Permission.ApplicationsDeploy), CanLaunchHere = http.Can(Permission.ApplicationsDeploy) }), ct)
                : Task.FromResult(Results.Ok(new BerthState(false, false, null))));
        foreach (var command in new[] { "stop", "restart", "remove" })
            group.MapPost("/berth/{id:guid}/" + command, (Guid org, Guid id, HttpContext http, LocalBerthClient runner, CancellationToken ct) =>
                runner.ForwardAsync<BerthRun>(org, RuntimeSlot(http), HttpMethod.Post, Prefix(http) + $"{id:D}/{command}", null, run => Results.Accepted(value: run), ct))
                .RequirePermission(Permission.ApplicationsDeploy);
        group.MapGet("/berth/{id:guid}/logs", (Guid org, Guid id, HttpContext http, LocalBerthClient runner, CancellationToken ct) =>
            runner.ForwardAsync<BerthLog>(org, RuntimeSlot(http), HttpMethod.Get, Prefix(http) + $"{id:D}/logs", null, Results.Ok, ct));
        group.MapGet("/berth/launches", (Guid org, HttpContext http, LocalBerthClient runner, CancellationToken ct) =>
            runner.ForwardAsync<BerthLaunchRecord[]>(org, RuntimeSlot(http), HttpMethod.Get, Prefix(http) + "launches", null, Results.Ok, ct, "The local runner’s launch records are unavailable."));
        group.MapGet("/berth/launches/{id:guid}", (Guid org, Guid id, HttpContext http, LocalBerthClient runner, CancellationToken ct) =>
            runner.ForwardAsync<BerthLaunchRecord>(org, RuntimeSlot(http), HttpMethod.Get, Prefix(http) + $"launches/{id:D}", null, Results.Ok, ct, "The local runner’s launch records are unavailable."));
    }

    private static Task<IResult> ReviewAsync(Guid org, SelectImage draft, HttpContext http, LocalBerthClient runner, OciRegistry registries,
        PortalDb db, IConfiguration config, IDataProtectionProvider protection, CancellationToken ct) =>
        Asks(draft) ? Task.FromResult(Results.BadRequest(new { error = MadeForVersions })) : ResolveImageAsync(org, draft, http, runner, registries, db, config, ct, null,
            launch => ProtectReview(org, draft.Id, draft.Name, draft.ContainerPort, draft.AppPath, launch.Source!, http, protection, draft.Container?.Variables));

    /// <summary>Whether a sender asks for a password of an application. Only a saved version can say who gets one.</summary>
    internal static bool Asks(SelectImage? draft) => draft?.Container?.Variables?.Any(variable => variable?.Password is not null) == true;
    internal const string MadeForVersions = "Packboat only makes a password for a saved version.";

    internal static async Task<IResult> ResolveImageAsync(Guid org, SelectImage draft, HttpContext http, LocalBerthClient runner, OciRegistry registries,
        PortalDb db, IConfiguration config, CancellationToken ct, ContainerDependency? planned, Func<BerthLaunch, IResult> resolved,
        Action<JsonElement>? inspect = null, string servicePrefix = "")
    {
        if (!runner.Enabled) return Results.NotFound();
        var source = (await SourcesAsync(org, runner, db, config, ct)).FirstOrDefault(s => s.Id == draft.SourceId);
        if (source is null) return Results.NotFound();
        draft = WithOfficialNamespace(source, draft);
        if (!Selects(source, draft)) return InvalidSelection();
        ContainerSettings? settings = null;
        if (draft.Container is { } input)
        {
            var variables = input.Variables ?? [];
            if (variables.Length > 24 || variables.Any(v => v is null) || PortalJson.Encode(variables).Length > 6000)
                return Results.BadRequest(new { error = "Use up to 24 short environment variables." });
            settings = new(input.Restart, input.User, ContainerSettings.Names(variables, false), ContainerSettings.Names(variables, true), null,
                input.ServiceName, input.Dependency) { Command = StartCommand.Encode(input.Command) };
            if (input.Command is not null && !StartCommand.Allowed(org, config["Workspace:DevelopmentRegistry"], config)) return Results.BadRequest(new { error = StartCommand.Off });
            if (StartCommand.Problem(input.Command) is { } start) return Results.BadRequest(new { error = "Check the start command. " + start });
            if (input.ServiceName is not null && !ContainerSettings.ValidService(input.ServiceName))
                return Results.BadRequest(new { error = "Use a service name of up to 48 lowercase letters, digits or hyphens, starting with a letter and ending with a letter or digit. Localhost is reserved." });
            if (!settings.IsValid() || !settings.Matches(variables))
                return Results.BadRequest(new { error = "Check the restart policy and user. Use unique variable names, single-line values and nonempty secrets." });
            if (input.ServiceName is not null || input.Volume is not null)
            {
                var services = await runner.ReadAsync<ContainerService[]>(org, Slot, servicePrefix + "services", ct);
                if (services is null) return Results.Conflict(new { error = "Cannot check the workspace containers. Try again." });
                if (services.Any(s => s.Occupied && s.ServiceName == input.ServiceName))
                    return Results.Conflict(new { error = "This service name is taken. Choose another or remove its current container first." });
                if (input.Volume is not null && services.Any(s => s.Occupied && s.Volume == input.Volume))
                    return Results.Conflict(new { error = "Another container is using this volume. Use a separate volume or remove its container first." });
                if (input.Dependency is { } provider && provider != planned && services.Any(s => s.LaunchId == provider.LaunchId && s.ManagedResource))
                    return Results.BadRequest(new { error = "Use Add resource in the application composer for a scoped database connection." });
                if (input.Dependency is { } dep && dep != planned && (dep.Next is not null ||
                    !services.Any(s => s.ServiceName == dep.Name && s.LaunchId == dep.LaunchId && s.Status == "Running")))
                    return Results.Conflict(new { error = "The selected service changed or stopped. Choose a running service and review again." });
            }
            if (input.Volume is not null || input.MountPath is not null)
            {
                if (!ContainerSettings.ValidVolumeName(input.Volume) || !ContainerSettings.ValidMount(input.MountPath))
                    return Results.BadRequest(new { error = "Use a lowercase volume name with letters, digits or hyphens and an absolute container path such as /data/db." });
                var storage = await runner.ReadAsync<TemplateStorage>(org, Slot, servicePrefix + "container-volumes/" + input.Volume, ct);
                if (storage is not { State: "New" or "Retained" })
                    return Results.Conflict(new { error = "This volume is missing or its ownership could not be verified. Check storage before continuing." });
                settings = settings with { Volume = new(input.Volume!, input.MountPath!, storage.VolumeId ?? Guid.NewGuid(), storage.State) };
            }
        }
        var target = await runner.ReadAsync<BerthPlatform>(org, Slot, "platform", ct);
        if (target is null || !target.Sources.Any(s => s.Id == source.Id && s.Registry == source.Registry && s.Contains(draft.Repository)))
            return Results.Conflict(new { error = "The local runner does not trust this registry namespace." });
        if (settings?.Command is not null && !target.Commands) return Results.Conflict(new { error = StartCommand.Off });
        var platform = target.Platform;
        if (platform is not ("linux/amd64" or "linux/arm64")) return Results.Conflict(new { error = "A supported local Linux Docker target is required." });
        var artifact = await registries.ReviewAsync(org, source, draft.Repository, draft.Reference, platform, ct, inspect);
        if (artifact is null) return Results.NotFound(new { error = "The registry has no manifest at this reference." });
        var launch = new BerthLaunch(draft.Id, null, draft.ContainerPort, draft.AppPath, artifact with { Container = settings }, draft.Name);
        return launch.IsValid() ? resolved(launch) : Results.BadRequest(new { error = "Check the deployment name, port and application path." });
    }

    private const int MaxTicket = 24000;

    private static IResult ProtectReview(Guid org, Guid id, string name, int? port, string? path, OciArtifact artifact,
        HttpContext http, IDataProtectionProvider protection, ContainerVariable[]? variables = null)
    {
        var launch = new BerthLaunch(id, null, port, path, artifact, name);
        if (!launch.IsValid()) return Results.BadRequest(new { error = "Provide a display name and either no endpoint or a valid port with a root-relative app path." });
        var ticket = Tickets(org, http, protection).Protect(PortalJson.Encode(new ReviewedLaunch(launch, variables)), TimeSpan.FromMinutes(30));
        return ticket.Length > MaxTicket ? Results.BadRequest(new { error = "These settings are too long together. Use a shorter start command or fewer variables." })
            : Results.Ok(artifact with { Ticket = ticket });
    }

    private static async Task<IResult> LaunchAsync(Guid org, Confirm input, HttpContext http, PortalDb db, IConfiguration config,
        LocalBerthClient runner, OciRegistry registries, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (!runner.Enabled) return Results.NotFound();
        if (input.Review?.Ticket is not { Length: > 0 and <= MaxTicket } ticket) return Results.BadRequest(new { error = "Review the image before launching." });
        var artifact = input.Review with { Ticket = null };
        var launch = new BerthLaunch(input.Id, null, input.ContainerPort, input.AppPath, artifact, input.Name);
        ReviewedLaunch approved;
        try
        {
            approved = PortalJson.Decode<ReviewedLaunch>(Tickets(org, http, protection).Unprotect(ticket));
            if (approved.Launch != launch)
                return Results.BadRequest(new { error = "The deployment inputs changed. Review them again." });
        }
        catch (CryptographicException) { return Results.BadRequest(new { error = "The review expired or belongs to a different session. Review the image again." }); }
        var scope = PlacementContext(http);
        if (scope is not null && config.GetValue<bool>("Berth:RequirementsPilot") &&
            (await runner.ReadAsync<Guid[]>(org, Slot, "connection-placements", ct))?.Contains(scope.Placement.Id) == true)
            return Results.Conflict(new { error = "This placement is managed through Deployment connections." });
        if (artifact.Container?.Command is not null && !StartCommand.Allowed(org, config["Workspace:DevelopmentRegistry"], config)) return Results.Conflict(new { error = StartCommand.Off });
        var reviewed = artifact.Template?.Placement;
        if (scope?.Placement.Id != reviewed?.Id)
            return Results.Conflict(new { error = "The review belongs to a different placement." });
        var slot = RuntimeSlot(http);
        var source = artifact.Template is null
            ? (await SourcesAsync(org, runner, db, config, ct)).FirstOrDefault(artifact.Matches)
            : DeploymentTemplates.ForLaunch(org, launch)?.Source;
        if (source is null) return artifact.Template is null ? Results.NotFound()
            : Results.BadRequest(new { error = "Use the reviewed deployment template settings." });
        if (!launch.IsValid()) return Results.BadRequest(new { error = "Provide a display name and either no endpoint or a valid port with a root-relative app path." });
        var image = artifact.Image + "@" + artifact.Digest;
        var prefix = artifact.Container?.ServiceName is { } name ? $"services/{name}/" : "";
        async Task<IResult?> FindExistingAsync() =>
            await runner.ReadAsync<BerthLaunchRecord>(org, slot, prefix + $"launches/{input.Id:D}", ct) is not { } saved ? null
                : saved.IsLatest && saved.Run.Launch == launch && saved.Run.Image == image ? Results.Accepted(value: saved.Run) : Results.Conflict();
        if (await FindExistingAsync() is { } existing) return existing;
        if (reviewed is not null && !MatchesPlacement(scope, reviewed)) return PlacementChanged();
        var access = await registries.OpenAsync(org, source, artifact.Repository, artifact.Digest, ct);
        Task<IResult> ForwardAsync() => runner.ForwardAsync<BerthRun>(org, slot, HttpMethod.Post, "", new BerthRequest(launch, image, access.PullToken, approved.Variables),
            run => Results.Accepted(value: run), ct);
        if (reviewed is null) return await ForwardAsync();
        return await LocalPlacementRuntime.SerializeAsync(db, org, http, async () =>
        {
            if (await FindExistingAsync() is { } saved) return saved;
            var current = await ReadPlacementAsync(db, org, reviewed.Id, ct);
            if (!MatchesPlacement(current, reviewed)) return PlacementChanged();
            if (artifact.Template is { EnvironmentProjection: { } projection } binding)
            {
                var resolved = await runner.ReviewWorkbenchAsync(org, slot, new(projection.Layout, reviewed), ct);
                if (resolved is not { State: "resolved" } || resolved.Projection != projection || resolved.Target != binding.ProjectionTarget)
                    return Results.Conflict(new { error = "The PostgreSQL assignment or access revision changed. Review the deployment again." });
            }
            return await ForwardAsync();
        }, ct, Permission.ApplicationsDeploy);
    }

    private static bool MatchesPlacement(PlacementReview? scope, TemplatePlacement reviewed) =>
        scope is { CanReview: true } && reviewed == scope.Bind(reviewed.Engine) &&
        (scope.Environment.ExecutionTargetId is null || scope.Environment.ExecutionTargetId == reviewed.Engine);

    private static IResult PlacementChanged() => Results.Conflict(new { error = "The reviewed placement or environment changed. Review the deployment again." });

    internal static ITimeLimitedDataProtector Tickets(Guid org, HttpContext http, IDataProtectionProvider provider) =>
        provider.CreateProtector("packboat.external-oci.review.v3", org.ToString("N"), http.User.FindFirstValue(PortalFeature.IssuerClaim)!,
            http.User.FindFirstValue("sub")!).ToTimeLimitedDataProtector();

    // Deploying through the local runner needs a runner. Designing and saving use GrantedSourcesAsync.
    internal static Task<OciSource[]> SourcesAsync(Guid org, LocalBerthClient runner, PortalDb db, IConfiguration config, CancellationToken ct) =>
        runner.Enabled ? ConfiguredSourcesAsync(org, db, config, ct) : Task.FromResult(Array.Empty<OciSource>());

    /// <summary>What people can put in an application: the sources in the settings, and the registries that an owner added to the workspace.</summary>
    /// <param name="localRunner">A development machine starts images itself. That runner has no database, so there only the settings count.</param>
    internal static async Task<OciSource[]> GrantedSourcesAsync(Guid org, bool localRunner, PortalDb db, IConfiguration config, CancellationToken ct)
    {
        var configured = await ConfiguredSourcesAsync(org, db, config, ct);
        if (localRunner) return configured;
        var registries = await db.Resources.AsNoTracking().Where(resource => resource.OrganizationId == org && resource.Kind == ResourceKind.Registry)
            .OrderBy(resource => resource.Name).ToListAsync(ct);
        // An operator who names a registry in the settings decides which part of it is open, also when there is a mistake in the rest.
        var limits = config.GetSection("Oci:Sources").GetChildren().Where(source => !Guid.TryParse(source["OrganizationId"], out var owner) || owner == org).ToArray();
        bool Limited(WorkspaceResource registry) => limits.Any(source => Guid.TryParse(source["RegistryId"], out var id) && id == registry.Id ||
            registry.Address.Equals(source["Registry"], StringComparison.OrdinalIgnoreCase));
        return [.. configured, .. registries.Where(registry => WorkspaceAddresses.IsRegistry(registry.Address) && !Limited(registry))
            .Select(registry => new OciSource(registry.Id.ToString("N"), registry.Name, registry.Address,
                // Packboat's own access to a registry that it made ends at this folder.
                registry.CloudConnectionId is null ? "" : InstallationNamespace.Of(config), registry.Id))];
    }

    private static async Task<OciSource[]> ConfiguredSourcesAsync(Guid org, PortalDb db, IConfiguration config, CancellationToken ct)
    {
        var grants = OciSources.For(org, config["Workspace:DevelopmentRegistry"], config).ToArray();
        if (grants.All(s => s.RegistryId is null)) return grants;
        var resources = await db.Resources.AsNoTracking().Where(r => r.OrganizationId == org && r.Kind == ResourceKind.Registry)
            .Select(r => new { r.Id, r.Address }).ToListAsync(ct);
        return grants.Where(g => g.RegistryId is null || resources.Any(r => r.Id == g.RegistryId && r.Address == g.Registry)).ToArray();
    }
}
