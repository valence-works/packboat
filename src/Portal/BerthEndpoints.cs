using System.Net;
using System.Net.Http.Headers;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed class LocalBerthClient(HttpClient http, IWebHostEnvironment environment, IConfiguration config)
{
    private string? Token => config["Berth:Token"];
    private Uri? Endpoint => environment.IsDevelopment() && Token is { Length: > 0 } &&
        Uri.TryCreate(config["Berth:Endpoint"], UriKind.Absolute, out var uri) && uri.IsLoopback &&
        uri.Scheme == "http" && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0
        ? uri : null;

    public bool Enabled => Endpoint is not null;
    public bool Accepts(ReleaseDestination destination) => Enabled && destination.Host == config["Workspace:DevelopmentRegistry"];

    public Task<IResult> ForwardAsync<T>(ImageProject project, HttpMethod method, string path, object? body,
        Func<T, IResult> success, CancellationToken ct, string unavailable = "The local Docker runtime is unavailable.") =>
        ForwardAsync(project.OrganizationId, project.Id, method, path, body, success, ct, unavailable);

    public async Task<T?> ReadAsync<T>(Guid org, Guid slot, string path, CancellationToken ct) where T : class
    {
        using var request = Message(org, slot, HttpMethod.Get, path);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
    }

    internal Task<IResult> ApplicationAsync(ImageProject project, LocalApplicationRequest input, CancellationToken ct)
    {
        if (input.Command.Action is "setup" or "deploy" or "apply-change" or "recover") http.Timeout = TimeSpan.FromMinutes(4);
        return ForwardAsync<System.Text.Json.Nodes.JsonObject>(project, HttpMethod.Post, "application", input,
            result => result["error"] is null ? Results.Ok(result) : Results.Conflict(result), ct,
            "The local runner did not respond. Refresh deployment status before trying again.");
    }

    public Task<IResult> ConnectionChangeAsync(Guid org, ConnectionCommand command, Func<ConnectionChange, IResult> success, CancellationToken ct)
    {
        // This typed client is transient. Only an explicit cutover needs the extended recovery deadline.
        if (command.Action == "apply") http.Timeout = TimeSpan.FromMinutes(4);
        return ForwardAsync<ConnectionChange>(org, command.Placement.SlotId, HttpMethod.Post, "connection-change",
            command, success, ct, "Unable to verify the local deployment. Check its status before trying again.");
    }

    public async Task<ProjectionReview?> ReviewWorkbenchAsync(Guid org, Guid slot, ProjectionReviewRequest body, CancellationToken ct)
    {
        using var request = Message(org, slot, HttpMethod.Post, "workbench-projection/review");
        request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ProjectionReview>(cancellationToken: ct) : null;
    }

    public async Task<T?> InspectMonitoringAsync<T>(MonitoringPlan plan, string action, CancellationToken ct)
    {
        using var request = Message(plan.Organization, plan.Endpoint.Slot, HttpMethod.Post, "monitoring/" + action);
        request.Content = JsonContent.Create(plan);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
    }

    private HttpRequestMessage Message(Guid org, Guid slot, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(Endpoint!, $"berths/{org:D}/{slot:D}/{path}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return request;
    }

    public async Task<IResult> ForwardAsync<T>(Guid org, Guid slot, HttpMethod method, string path, object? body,
        Func<T, IResult> success, CancellationToken ct, string unavailable = "The local Docker runtime is unavailable.")
    {
        if (!Enabled) return Results.NotFound();
        using var request = Message(org, slot, method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, ct);
            return response.StatusCode switch
            {
                HttpStatusCode.Conflict when path.EndsWith("/secrets", StringComparison.Ordinal) =>
                    Results.Conflict(new { error = "Check access, current revisions and active consumers. Refresh and review the secret again." }),
                HttpStatusCode.Conflict when path.EndsWith("/settings", StringComparison.Ordinal) || path.EndsWith("/settings/recover", StringComparison.Ordinal) =>
                    Results.Conflict(new { error = "A setting or service changed, or another operation is in progress. Refresh and review again." }),
                HttpStatusCode.Conflict when path.StartsWith("kubernetes/", StringComparison.Ordinal) =>
                    Results.Conflict(new { error = "The Kubernetes destination or workload changed. Check its current state and review again." }),
                HttpStatusCode.Conflict when path.StartsWith("applications/grants", StringComparison.Ordinal) =>
                    Results.Conflict(new { error = "Check the server and current bindings. Refresh access and retry any pending revocation." }),
                HttpStatusCode.Conflict when path.StartsWith("applications", StringComparison.Ordinal) =>
                    Results.Conflict(new { error = path.EndsWith("/remove", StringComparison.Ordinal)
                        ? "Check for active bindings, shared consumers or an operation in progress before removal."
                        : "A service, name or volume changed, or another application operation is in progress. Refresh and review again." }),
                HttpStatusCode.Conflict when path.StartsWith("services/", StringComparison.Ordinal) && path.EndsWith("/remove", StringComparison.Ordinal) =>
                    Results.Conflict(new { error = "Check Applications and Resources for active connections and ownership before removal." }),
                HttpStatusCode.Conflict => Results.Conflict(new { error = "This berth changed. Check its current container before trying again." }),
                HttpStatusCode.NotFound => Results.NotFound(),
                _ when response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct) is { } value => success(value),
                _ => Unavailable(unavailable)
            };
        }
        catch (Exception error) when (error is HttpRequestException or System.Text.Json.JsonException ||
            (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Unavailable(unavailable);
        }
    }

    private static IResult Unavailable(string message) =>
        Results.Json(new { error = message }, statusCode: StatusCodes.Status503ServiceUnavailable);
}

internal static class BerthEndpoints
{
    public static void MapBerth(this RouteGroupBuilder project)
    {
        var berth = project.MapGroup("/berth").AddEndpointFilter((context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return next(context);
        });
        berth.MapGet("", ReadAsync);
        const string journalUnavailable = "The local runner’s launch records are unavailable.";
        berth.MapGet("/launches", (HttpContext http, LocalBerthClient client, CancellationToken ct) =>
            client.ForwardAsync<BerthLaunchRecord[]>(BuildEndpoints.Project(http), HttpMethod.Get, "launches", null,
                records => Results.Ok(records), ct, journalUnavailable));
        berth.MapGet("/launches/{launch:guid}", (Guid launch, HttpContext http, LocalBerthClient client, CancellationToken ct) =>
            client.ForwardAsync<BerthLaunchRecord>(BuildEndpoints.Project(http), HttpMethod.Get, $"launches/{launch:D}", null,
                record => Results.Ok(record), ct, journalUnavailable));
        berth.MapPost("", LaunchAsync);
        foreach (var command in new[] { "stop", "restart", "remove" })
        {
            berth.MapPost("/{launch:guid}/" + command, (Guid launch, HttpContext http, LocalBerthClient client, CancellationToken ct) =>
                ChangeAsync(launch, command, http, client, ct));
        }
        berth.MapGet("/{launch:guid}/logs", LogsAsync);
    }

    private static async Task<IResult> ReadAsync(HttpContext http, LocalBerthClient client, ContainerRegistryReleases registries, CancellationToken ct)
    {
        if (!client.Enabled) return Results.Ok(new BerthState(false, false, null));
        var project = BuildEndpoints.Project(http);
        var destination = await registries.ResolveAsync(project, ct);
        return await client.ForwardAsync<BerthState>(project, HttpMethod.Get, "", null,
            state => Results.Ok(state with { CanManage = CanManage(http), CanLaunchHere = destination is not null && client.Accepts(destination) }), ct);
    }

    private static async Task<IResult> LaunchAsync(BerthLaunch launch, HttpContext http, PortalDb db,
        ContainerRegistryReleases registries, LocalBerthClient client, CancellationToken ct)
    {
        if (!CanManage(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!launch.IsValid() || launch.Source is not null || launch.PublicationId is not { } publication) return Results.BadRequest(new { error = "Enter a valid container port and an app path beginning with /." });
        var project = BuildEndpoints.Project(http);
        var destination = await registries.ResolveAsync(project, ct);
        if (destination is null || !client.Accepts(destination))
            return Results.Conflict(new { error = "Local Docker can launch only images published to the local registry." });
        if (await ReleaseEndpoints.FindCandidateAsync(db, project, destination, publication, ct) is not { } candidate)
            return Results.NotFound();
        return await client.ForwardAsync<BerthRun>(project, HttpMethod.Post, "",
            new BerthRequest(launch, $"{destination.Image}@{candidate.Digest}"), run => Results.Accepted(value: run), ct);
    }

    private static Task<IResult> ChangeAsync(Guid launch, string command, HttpContext http, LocalBerthClient client, CancellationToken ct) =>
        !CanManage(http) ? Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden)) :
        client.ForwardAsync<BerthRun>(BuildEndpoints.Project(http), HttpMethod.Post, $"{launch:D}/{command}", null,
            run => Results.Accepted(value: run), ct);

    private static Task<IResult> LogsAsync(Guid launch, HttpContext http, LocalBerthClient client, CancellationToken ct) =>
        client.ForwardAsync<BerthLog>(BuildEndpoints.Project(http), HttpMethod.Get, $"{launch:D}/logs", null, value => Results.Ok(value), ct);

    internal static bool CanManage(HttpContext http) =>
        http.Items[typeof(Membership)] is Membership { Role: MembershipRole.Owner } or Membership { CanBuild: true };
}
