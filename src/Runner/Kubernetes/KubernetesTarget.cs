using System.Net;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed class KubernetesTarget(NamespaceClient api, ArtifactPaths storage, IConfiguration config)
{
    internal static void Register(IServiceCollection services, IConfiguration config)
    {
        var section = config.GetSection("Runner:Kubernetes");
        if (!section.Exists()) return;
        services.AddSingleton(_ => new NamespaceClient(section));
        services.AddSingleton<KubernetesTarget>();
    }

    internal static void Map(RouteGroupBuilder berths, IServiceProvider services)
    {
        if (services.GetService<KubernetesTarget>() is not { } target) return;
        var group = berths.MapGroup("/kubernetes").AddEndpointFilter(async (ctx, next) =>
        {
            var route = ctx.HttpContext.Request.RouteValues;
            if (Guid.Parse((string)route["project"]!) != Guid.Empty || Guid.Parse((string)route["org"]!) != target.Organization)
                return Results.NotFound();
            try { return await next(ctx); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Conflict) { return Results.Conflict(); }
            catch (Exception e) when (e is IOException or HttpRequestException or JsonException or OperationCanceledException)
            { return Results.StatusCode(503); }
        });
        group.MapGet("/target", target.PlacementAsync);
        group.MapGet("/applications", target.ObserveAsync);
        group.MapPost("/applications", target.StartAsync);
        group.MapPost("/applications/{id:guid}/remove", target.RemoveAsync);
    }

    private Guid Organization => api.Organization;
    // Replacing the namespace or its operator-owned marker invalidates all outstanding approvals.
    private async Task<KubernetesPlacement> PlacementAsync(CancellationToken ct)
    {
        var marker = await api.ReadAsync("configmaps", "packboat-target", ct)
            ?? throw new InvalidDataException("This namespace is no longer enabled.");
        var id = marker.GetProperty("metadata").GetProperty("uid").GetGuid();
        return api.Target with { Identity = api.Target.Identity + "." + id.ToString("N") };
    }
    private readonly SemaphoreSlim guard = new(1, 1);
    private string Root => Path.Combine(storage.Project(api.Organization, Guid.Empty), "kubernetes", api.Target.Identity);
    private string FileFor(Guid id) => Path.Combine(Root, id.ToString("N") + ".json");
    private sealed record ObjectRef(string Kind, string Name, Guid Uid);
    private sealed record Journal(ApplicationReceipt Receipt, List<ObjectRef> Created, string? Pending = null);

    // Keep tombstones to prevent replay. Neither the approved variables nor Secret bodies enter this file.
    private void Save(Journal state, bool create = false)
    {
        Directory.CreateDirectory(Root);
        var path = FileFor(state.Receipt.Application.Id);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, PortalJson.Encode(state));
        File.Move(temp, path, !create);
    }

    private async Task<IResult> StartAsync(KubernetesPlan plan, CancellationToken ct)
    {
        if (!plan.Valid(OciSources.For(api.Organization, config["Runner:Registry"], config).ToArray()))
            return Results.Conflict();
        var app = plan.Request.Application;
        await guard.WaitAsync(ct);
        try
        {
            if (File.Exists(FileFor(app.Id)) || plan.Target != await PlacementAsync(ct)) return Results.Conflict();
            var state = new Journal(new(app, "Deploying"), []);
            Save(state, true);
            try
            {
                for (var i = 0; i < app.Members.Length; i++)
                {
                    var name = app.Members[i].NetworkName!;
                    foreach (var (kind, body) in Workload.Objects(plan.Request, i))
                    {
                        Save(state with { Pending = kind + "/" + name });
                        Guid uid;
                        try { uid = await api.CreateAsync(kind, body, ct); }
                        catch (HttpRequestException ex) when (ex.StatusCode is >= HttpStatusCode.BadRequest and < HttpStatusCode.InternalServerError)
                        {
                            Save(state);
                            throw;
                        }
                        state.Created.Add(new(kind, name, uid));
                        Save(state);
                    }
                }
                state = state with { Receipt = new(app, "Active") };
                Save(state);
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or JsonException)
            {
                state = PortalJson.Decode<Journal>(File.ReadAllText(FileFor(app.Id)));
                state = state with { Receipt = new(app, "Failed", "Creation stopped. Check namespace access and remove the partial deployment before retrying.") };
                Save(state);
            }
            return Results.Ok(state.Receipt);
        }
        finally { guard.Release(); }
    }

    private async Task<IResult> RemoveAsync(Guid id, CancellationToken ct)
    {
        await guard.WaitAsync(ct);
        try
        {
            var path = FileFor(id);
            if (!File.Exists(path)) return Results.NotFound();
            var state = PortalJson.Decode<Journal>(File.ReadAllText(path));
            if (state.Receipt.Phase == "Removed") return Results.Ok(state.Receipt);
            if (state.Pending is not null) return Results.Conflict();
            foreach (var obj in state.Created.AsEnumerable().Reverse())
                await api.RemoveAsync(obj.Kind, obj.Name, obj.Uid, ct);
            state = state with { Receipt = new(state.Receipt.Application, "Removed") };
            Save(state);
            return Results.Ok(state.Receipt);
        }
        finally { guard.Release(); }
    }

    private async Task<ApplicationObservation[]> ObserveAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<ApplicationObservation>();
        await guard.WaitAsync(ct);
        try
        {
            foreach (var path in Directory.EnumerateFiles(Root, "*.json"))
            {
                var state = PortalJson.Decode<Journal>(File.ReadAllText(path));
                if (state.Receipt.Phase == "Removed") continue;
                var receipt = state.Receipt;
                if (state.Pending is { } pending)
                    receipt = new(receipt.Application, "Failed", $"Creation of {pending} is unconfirmed. An operator must reconcile it before removal.");
                else if (receipt.Phase == "Deploying")
                    receipt = new(receipt.Application, "Failed", "Creation was interrupted. Remove this partial deployment before retrying.");
                var members = receipt.Application.Members;
                var states = await Task.WhenAll(members.Select(m => ObserveMemberAsync(state, m, ct)));
                var checks = members.Select((m,i) => m.ReadinessPath is null ? null : states[i] == "Running" ? "Passed" :
                    states[i] == "Pending" ? "Pending" : "Failed").ToArray();
                var status = receipt.Phase != "Active" ? receipt.Phase :
                    states.Any(s => s is not ("Running" or "Pending")) ? "Degraded" :
                    states.Contains("Pending") ? "Deploying" : checks.Contains("Passed") ? "Ready" : "Running";
                result.Add(new(receipt, status, states, null, new int?[members.Length], checks));
            }
        }
        finally { guard.Release(); }
        return result.ToArray();
    }

    private async Task<string> ObserveMemberAsync(Journal journal, ApplicationMember member, CancellationToken ct)
    {
        var name = member.NetworkName!;
        var status = "Missing";
        foreach (var obj in journal.Created.Where(o => o.Name == name && o.Kind != "secrets"))
        {
            if (await api.ReadAsync(obj.Kind, name, ct) is not { } current) return "Missing";
            var metadata = current.GetProperty("metadata");
            if (metadata.GetProperty("uid").GetGuid() != obj.Uid) return "Replaced";
            if (metadata.TryGetProperty("deletionTimestamp", out _)) return "Removing";
            if (obj.Kind != "pods") continue;
            var observed = current.GetProperty("status");
            status = observed.TryGetProperty("phase", out var phase) ? phase.GetString() ?? "Unknown" : "Pending";
            if (status == "Running" && (!observed.TryGetProperty("conditions", out var conditions) ||
                !conditions.EnumerateArray().Any(c => c.GetProperty("type").GetString() == "Ready" && c.GetProperty("status").GetString() == "True")))
                status = metadata.TryGetProperty("creationTimestamp", out var created) &&
                    DateTimeOffset.UtcNow - created.GetDateTimeOffset() < TimeSpan.FromSeconds(15) ? "Pending" : "Unready";
            if (status == "Pending" && observed.TryGetProperty("containerStatuses", out var containers) &&
                containers.EnumerateArray().Any(c => c.GetProperty("state").TryGetProperty("waiting", out var w) &&
                    w.TryGetProperty("reason", out var reason) && reason.GetString() is "ErrImagePull" or "ImagePullBackOff" or "CreateContainerConfigError"))
                status = "Failed";
        }
        return status;
    }
}
