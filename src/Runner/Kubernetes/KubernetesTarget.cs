using System.Net;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed class KubernetesTarget(NamespaceClient api, ArtifactPaths storage, IConfiguration config, IHostApplicationLifetime lifetime)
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
            catch (Exception e) when (e is InvalidDataException or IOException or HttpRequestException or JsonException or OperationCanceledException)
            { return Results.StatusCode(503); }
        });
        // Keep configured managed targets discoverable when access fails. Reviews still require the live marker.
        group.MapGet("/target", (CancellationToken ct) => target.ConfiguredTarget.Managed is null
            ? target.PlacementAsync(ct) : Task.FromResult(target.ConfiguredTarget));
        group.MapGet("/preflight", target.PreflightAsync);
        group.MapGet("/grants/{id:guid}/{version:int}", target.GrantsAsync);
        group.MapGet("/applications", target.ObserveAsync);
        group.MapPost("/applications", target.StartAsync);
        group.MapPost("/applications/{id:guid}/remove", target.RemoveAsync);
    }

    private KubernetesPlacement ConfiguredTarget => api.Target;
    private Guid Organization => api.Organization;
    // Replacing the namespace or its operator-owned marker invalidates all outstanding approvals.
    private async Task<KubernetesPlacement> PlacementAsync(CancellationToken ct) => (await MarkerAsync(ct)).Placement;

    private async Task<KubernetesPreflight> PreflightAsync(CancellationToken ct)
    {
        var target = await PlacementAsync(ct);
        if (target.Managed is not { } profile) return new(target);
        if (await NamespaceReadiness.PermissionErrorAsync(api, ct) is { } problem) return new(target, problem);
        var revision = await NamespaceReadiness.IngressRevisionAsync(api, ct);
        if (revision is null)
            return new(target, "Ask the namespace operator to restore packboat-isolation, the default deny ingress policy.");
        return new(target with { Managed = profile with { Isolation = revision } });
    }

    private async Task<(KubernetesPlacement Placement, KubernetesGrant[] Grants)> MarkerAsync(CancellationToken ct)
    {
        var marker = await api.ReadAsync("configmaps", "packboat-target", ct)
            ?? throw new InvalidDataException("This namespace is no longer enabled.");
        var meta = marker.GetProperty("metadata");
        var identity = $"{api.Target.Identity}.{meta.GetProperty("uid").GetGuid():N}.{meta.GetProperty("resourceVersion").GetString()}";
        if (meta.TryGetProperty("deletionTimestamp", out _)) throw new InvalidDataException("Target is being removed.");
        KubernetesGrant[] grants = marker.TryGetProperty("data", out var data) && data.TryGetProperty("bindings.json", out var value)
            ? PortalJson.Decode<KubernetesGrant[]>(value.GetString() ?? "[]") : [];
        if (grants.Length > 256 || grants.Any(g => g is null || !g.Valid()) || grants.Select(g => g.Id).Distinct().Count() != grants.Length)
            throw new InvalidDataException("Invalid namespace grants.");
        return (api.Target with { Identity = identity }, grants);
    }

    private async Task<bool> AvailableAsync(KubernetesGrant grant, CancellationToken ct)
    {
        if (await api.ReadAsync("services", grant.Host, ct) is not { } service) return false;
        var meta = service.GetProperty("metadata");
        var spec = service.GetProperty("spec");
        return meta.GetProperty("uid").GetGuid() == grant.ServiceUid && !meta.TryGetProperty("deletionTimestamp", out _) &&
            meta.GetProperty("resourceVersion").GetString() == grant.ServiceVersion && spec.GetProperty("type").GetString() == "ClusterIP" &&
            spec.TryGetProperty("ports", out var ports) && ports.EnumerateArray().Any(p =>
                p.GetProperty("port").GetInt32() == DatabaseProviders.Find(grant.Kind)!.Port && p.GetProperty("protocol").GetString() == "TCP");
    }

    private async Task<KubernetesGrant[]> GrantsAsync(Guid id, int version, CancellationToken ct)
    {
        var grants = (await MarkerAsync(ct)).Grants;
        var available = new List<KubernetesGrant>();
        foreach (var grant in grants.Where(g => g.Definition == new DefinitionReference(id, version)))
            if (await AvailableAsync(grant, ct)) available.Add(grant);
        return available.ToArray();
    }

    private async Task<bool> CurrentAsync(KubernetesPlan plan, CancellationToken ct)
    {
        var (placement, grants) = await MarkerAsync(ct);
        if (placement.Managed is { } profile)
        {
            if (await NamespaceReadiness.IngressRevisionAsync(api, ct) is not { } revision) return false;
            placement = placement with { Managed = profile with { Isolation = revision } };
        }
        if (placement != plan.Target) return false;
        foreach (var member in plan.Request.Application.Members)
            if (member.DatabaseGrant is { } grant && (!grants.Contains(grant) || !await AvailableAsync(grant, ct))) return false;
        return true;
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
            if (File.Exists(FileFor(app.Id)) || !await CurrentAsync(plan, ct) ||
                plan.Target.Managed is not null && await NamespaceReadiness.PermissionErrorAsync(api, ct) is not null)
                return Results.Conflict();
            var state = new Journal(new(app, "Deploying"), []);
            Save(state, true);
            // A closed tab or portal timeout must not abandon a create without its acknowledgement.
            // NamespaceClient bounds each call. Shutdown stops between objects.
            ct = CancellationToken.None;
            try
            {
                for (var i = 0; i < app.Members.Length; i++)
                {
                    var name = app.Members[i].NetworkName!;
                    foreach (var (kind, body) in Workload.Objects(plan, i))
                    {
                        if ((kind == "deployments" || kind == "pods" && app.Members[i].DatabaseGrant is not null) && !await CurrentAsync(plan, lifetime.ApplicationStopping))
                            throw new IOException("The database assignment changed.");
                        lifetime.ApplicationStopping.ThrowIfCancellationRequested();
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
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidDataException or IOException or JsonException)
            {
                state = PortalJson.Decode<Journal>(File.ReadAllText(FileFor(app.Id)));
                state = state with { Receipt = new(app, "Failed", e is HttpRequestException { StatusCode: HttpStatusCode.Forbidden } ? "Creation was denied. Check namespace permissions, quota and admission rules before retrying." : "Creation stopped. Check namespace access and remove the partial deployment before retrying.") };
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
            var isolationMissing = api.Target.Managed is not null && await NamespaceReadiness.IngressRevisionAsync(api, ct) is null;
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
                var states = isolationMissing ? Enumerable.Repeat("Isolation missing", members.Length).ToArray() :
                    await Task.WhenAll(members.Select(m => ObserveMemberAsync(state, m, ct)));
                var checks = members.Select((m,i) => m.ReadinessPath is null || states[i] == "Access changed" ? null : states[i] == "Running" ? "Passed" :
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
        if (member.DatabaseGrant is { } grant && (!(await MarkerAsync(ct)).Grants.Contains(grant) || !await AvailableAsync(grant, ct)))
            return "Access changed";
        var status = "Missing";
        foreach (var obj in journal.Created.Where(o => o.Name == name && o.Kind != "secrets"))
        {
            if (await api.ReadAsync(obj.Kind, name, ct) is not { } current) return "Missing";
            var metadata = current.GetProperty("metadata");
            if (metadata.GetProperty("uid").GetGuid() != obj.Uid) return "Replaced";
            if (metadata.TryGetProperty("deletionTimestamp", out _)) return "Removing";
            if (obj.Kind == "deployments")
            {
                var spec = current.GetProperty("spec");
                var workloadContainers = spec.GetProperty("template").GetProperty("spec").GetProperty("containers");
                if (api.Target.Managed is not { } managed || spec.GetProperty("replicas").GetInt32() != 1 ||
                    !workloadContainers.EnumerateArray().Any(c => c.GetProperty("name").GetString() == "workload" &&
                        c.GetProperty("image").GetString() == managed.Image(member.Launch.Source!)))
                    return "Workload changed";
                var pods = await api.PodsAsync(journal.Receipt.Application.Id, member.Launch.Id, ct);
                var active = pods.Where(p => !p.GetProperty("metadata").TryGetProperty("deletionTimestamp", out _)).ToArray();
                if (current.TryGetProperty("status", out var rollout))
                {
                    if (rollout.TryGetProperty("conditions", out var flags) && flags.EnumerateArray().Any(f =>
                        f.TryGetProperty("reason", out var r) && r.GetString() is "ProgressDeadlineExceeded" or "FailedCreate"))
                        return "Rollout blocked";
                    if (active.Length == 1 && rollout.TryGetProperty("observedGeneration", out var observedGeneration) &&
                        observedGeneration.GetInt64() == metadata.GetProperty("generation").GetInt64() &&
                        rollout.TryGetProperty("readyReplicas", out var ready) && ready.GetInt32() == 1 &&
                        rollout.TryGetProperty("updatedReplicas", out var updated) && updated.GetInt32() == 1 &&
                        active[0].TryGetProperty("status", out var live) && Ready(live))
                        return "Running";
                }
                return active.Select(Problem).FirstOrDefault(p => p is not null) ?? "Pending";
            }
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

    private static bool Ready(JsonElement status) => status.TryGetProperty("conditions", out var flags) &&
        flags.EnumerateArray().Any(f => f.GetProperty("type").GetString() == "Ready" && f.GetProperty("status").GetString() == "True");

    // Map known reasons to short status codes. Never expose raw Pod messages or registry responses.
    private static string? Problem(JsonElement pod)
    {
        if (!pod.TryGetProperty("status", out var status)) return null;
        if (status.TryGetProperty("conditions", out var flags) && flags.EnumerateArray().Any(f =>
            f.TryGetProperty("reason", out var reason) && reason.GetString() == "Unschedulable")) return "Unschedulable";
        if (status.TryGetProperty("containerStatuses", out var containers))
            foreach (var container in containers.EnumerateArray())
                if (container.GetProperty("state").TryGetProperty("waiting", out var waiting) &&
                    waiting.TryGetProperty("reason", out var reason))
                    switch (reason.GetString())
                    {
                        case "ErrImagePull": case "ImagePullBackOff": case "InvalidImageName": return "Pull failed";
                        case "CreateContainerConfigError": return "Inputs missing";
                        case "CrashLoopBackOff": return "Restarting";
                    }
        return !Ready(status) && pod.GetProperty("metadata").TryGetProperty("creationTimestamp", out var created) &&
            DateTimeOffset.UtcNow - created.GetDateTimeOffset() > TimeSpan.FromSeconds(45) ? "Unready" : null;
    }
}
