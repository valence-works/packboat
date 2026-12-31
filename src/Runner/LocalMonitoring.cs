using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalMonitoring(LocalBerths berths, ArtifactPaths paths)
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/monitoring/target", (Guid org, Guid project, LocalMonitoring local, CancellationToken ct) =>
            local.ApplicationAsync(org, project, ct));
        group.MapPost("/monitoring/{action}/inspect", (Guid org, Guid project, string action, MonitoringPlan plan,
            LocalMonitoring local, CancellationToken ct) => local.StepAsync(org, project, plan, action, false, ct));
        group.MapPost("/monitoring/{action}/apply", (Guid org, Guid project, string action, MonitoringPlan plan,
            LocalMonitoring local, string? recordReceipt, CancellationToken ct) => local.StepAsync(org, project, plan, action, true, ct, recordReceipt));
        group.MapPost("/monitoring/connections/relay/{mode}", (Guid org, Guid project, string mode, MonitoringPlan plan, LocalMonitoring local, CancellationToken ct) =>
            !Valid(org, project, plan) || plan.ReconnectionPolicy != MonitoringContract.SameInstanceReconnect || mode is not ("inspect" or "advance")
                ? Task.FromResult(Results.BadRequest() as IResult) : local.RelayConnectionAsync(plan, mode == "advance", ct));
        group.MapPost("/monitoring/placement-observation", async (Guid org, Guid project, MonitoringPlan plan, LocalMonitoring local, CancellationToken ct) =>
        {
            if (!Valid(org, project, plan)) return Results.BadRequest();
            return Results.Ok(await local.BoundSampleAsync(plan, ct));
        });
        group.MapPost("/monitoring/availability", async (Guid org, Guid project, MonitoringPlan plan, LocalMonitoring local, CancellationToken ct) =>
        {
            if (!Valid(org, project, plan)) return Results.BadRequest();
            return Results.Ok(await local.SampleAsync(plan, ct));
        });
    }

    internal static async Task<ExecutionTarget> TargetAsync(Guid org, CancellationToken ct)
    {
        var platform = await DockerCli.PlatformAsync(ct);
        var engine = (await DockerCli.RequireAsync(["info", "--format", "{{.ID}}"], "The local engine identity is unavailable.", ct)).Out.Trim();
        if (string.IsNullOrEmpty(engine)) throw new InvalidOperationException("The engine has no stable identity.");
        return new("LocalDocker", MonitoringContract.Identity(org.ToString("D"), engine).ToString("D"), platform);
    }

    public async Task<LocalApplication> ApplicationAsync(Guid org, Guid slot, CancellationToken ct)
    {
        var target = await TargetAsync(org, ct);
        // Identifying a placement must never send a readiness request to a prospective replacement.
        var run = await berths.ReadAsync(org, slot, ct, probeReadiness: false);
        var paths = new[] { run?.Launch.AppPath, run?.Launch.Source?.Template?.ReadinessPath }
            .Where(s => MonitoringContract.StaticPath(s)).OfType<string>().Distinct().ToArray();
        return new(target, run, paths);
    }

    private static bool Valid(Guid org, Guid slot, MonitoringPlan plan) => org != Guid.Empty &&
        ((plan.Version == 1 && plan.ReconnectionPolicy == null) || (plan.Version == 2 && plan.ReconnectionPolicy == MonitoringContract.SameInstanceReconnect)) &&
        plan.Organization == org && plan.Endpoint.Slot == slot && plan.Application != Guid.Empty && plan.Environment != Guid.Empty &&
        plan.Monitor == MonitoringContract.MonitorIdentity(plan.Version, org, plan.Environment, plan.Application, plan.Template, plan.Endpoint) &&
        plan.Template == MonitoringContract.Release(plan.Target.Platform, plan.Template.Id, plan.Template.Version) &&
        (plan.Version != 1 || !MonitoringContract.HasBindingSamples(plan.Template)) &&
        (plan.Template.Id == MonitoringContract.KumaId ? plan.Version == 2 && plan.DashboardCheck == MonitoringContract.KumaSettings(plan.Monitor)
            : plan.DashboardCheck == null) && MonitoringContract.StaticPath(plan.Endpoint.Path);

    private sealed record Claim(Guid Id, string? Receipt, string? Sandbox = null, string? PendingSandbox = null, string? PreviousStart = null, DateTime? ReconnectedUtc = null);
    private static async Task<string?> SandboxAsync(string application, CancellationToken ct)
    {
        var inspect = await DockerCli.RunAsync(["container", "inspect", "--format", "{{.NetworkSettings.SandboxID}}", application], ct);
        return inspect.Success && inspect.Out.Trim() is { Length: > 0 } sandbox ? sandbox : null;
    }
    private string Marker(MonitoringPlan p, string key) => Path.Combine(paths.Project(p.Organization, p.Endpoint.Slot),
        "monitoring", p.Environment.ToString("N"), p.Monitor.ToString("N"), key + ".json");
    private static string Name(MonitoringPlan p, string key) => $"pb-{p.Monitor:N}-{key}";
    private static bool Volume(string key) => key is "history" or "binding";
    private static void Save(string marker, Claim claim, bool replace)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        var temp = marker + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(temp, PortalJson.Encode(claim)); File.Move(temp, marker, replace); }
        finally { File.Delete(temp); }
    }

    private async Task<ActionObservation> InspectAsync(MonitoringPlan p, string key, Claim? claim, CancellationToken ct, bool reconnecting = false)
    {
        var volume = Volume(key);
        var result = await DockerCli.RunAsync([volume ? "volume" : "container", "inspect", Name(p, key)], ct);
        if (!result.Success)
        {
            var missing = result.Error.Contains("no such", StringComparison.OrdinalIgnoreCase);
            if (!missing) throw new InvalidOperationException("The Docker resource could not be inspected.");
            return claim?.Receipt is null ? new("Absent") : new("Conflict", Detail: "A previously recorded resource is missing. Review again.");
        }
        using var json = JsonDocument.Parse(result.Out);
        var item = json.RootElement[0];
        var config = volume ? item : item.GetProperty("Config");
        var labels = config.GetProperty("Labels");
        bool Label(string k, string v) => labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(k, out var value) && value.GetString() == v;
        if (claim == null || !Label("io.packboat.claim", claim.Id.ToString()) || !Label("io.packboat.organization", p.Organization.ToString()) ||
            !Label("io.packboat.plan", MonitoringContract.Fingerprint(p)) || !Label("io.packboat.action", key))
            return new("Conflict", Detail: "This resource belongs to another deployment.");
        var receipt = volume ? item.GetProperty("Name").GetString() + "@" + item.GetProperty("CreatedAt").GetString() : item.GetProperty("Id").GetString();
        if (claim.Receipt != null && receipt != claim.Receipt) return new("Conflict", Detail: "The provider resource was replaced.");
        if (volume) return item.GetProperty("Driver").GetString() == "local" ? new("Succeeded", receipt) : new("Conflict", Detail: "Storage driver changed.");
        var expectedNetwork = key switch
        {
            "connect" => "container:" + p.Endpoint.RuntimeRevision,
            "bridge" => "container:" + (await ClaimAsync(p, "monitor", ct))?.Receipt,
            _ => "none"
        };
        var image = ResourceImage(p, key);
        if (config.GetProperty("Image").GetString() != image ||
            item.GetProperty("HostConfig").GetProperty("NetworkMode").GetString() != expectedNetwork)
            return new("Conflict", Detail: "The resource configuration has changed.");
        if (p.DashboardCheck != null && key == "monitor" && !HasMount(item, Name(p, "history"), "/app/data", writable: true))
            return new("Conflict", Detail: "The retained Kuma storage changed.");
        if (p.DashboardCheck != null && key is ("bridge" or "connect") &&
            !HasMount(item, Name(p, "binding"), "/binding", writable: key == "connect"))
            return new("Conflict", Detail: "The private Kuma connection changed.");
        if (MonitoringContract.HasBindingSamples(p.Template) && key is ("monitor" or "connect") &&
            (!HasMount(item, Name(p, "binding"), "/binding", writable: key == "connect") ||
             key == "monitor" && !HasMount(item, Name(p, "history"), "/history", writable: true)))
            return new("Conflict", Detail: "The reviewed HTTP observation volumes changed.");
        return item.GetProperty("State").GetProperty("Status").GetString() switch {
            "running" => new("Succeeded", receipt), "created" => new("Created", receipt),
            "exited" when reconnecting => new("Stopped", receipt),
            _ => new("Conflict", receipt, "The recorded container is no longer running.")
        };
    }

    private async Task<IResult> StepAsync(Guid org, Guid slot, MonitoringPlan p, string key, bool apply, CancellationToken ct, string? recordReceipt = null)
    {
        if (!Valid(org, slot, p) || !MonitoringContract.Actions(p.Template.Id).Any(a => a.Id == key)) return Results.BadRequest();
        var current = await ApplicationAsync(org, slot, ct);
        if (current.Target != p.Target) return Results.Ok(new ActionObservation("Conflict", Detail: "The authorized execution target changed."));
        if (key == "application" || apply)
        {
            var run = current.Run;
            if (run?.Launch.Id != p.Endpoint.Launch || run.ContainerId != p.Endpoint.RuntimeRevision || run.Image != p.Endpoint.Digest ||
                run.Launch.ContainerPort != p.Endpoint.Port || !current.Endpoints.Contains(p.Endpoint.Path))
                return Results.Ok(new ActionObservation("Conflict", Detail: "The selected application or endpoint changed. Review again."));
            if (key == "application") return Results.Ok(new ActionObservation("Succeeded", run.ContainerId));
        }
        if (key == "check")
            return apply ? Results.BadRequest() : Results.Ok(await InspectKumaCheckAsync(p, ct));
        var marker = Marker(p, key);
        var claim = await ClaimAsync(p, key, ct);
        var observed = await InspectAsync(p, key, claim, ct);
        // Docker can succeed immediately before the runner exits. Finalize the matching ownership
        // claim on apply before issuing a durable success receipt to the worker.
        if (!apply && observed.State == "Succeeded" && claim?.Receipt == null)
            return Results.Ok(new ActionObservation("Unrecorded", observed.ProviderId));
        if (recordReceipt != null)
        {
            if (claim == null || observed.State != "Succeeded" || observed.ProviderId != recordReceipt)
                return Results.Ok(new ActionObservation("Conflict", Detail: "The resource changed before its receipt was recorded."));
            if (claim.Receipt == null) Save(marker, claim with { Receipt = recordReceipt }, true);
            return Results.Ok(observed);
        }
        if (!apply || observed.State == "Conflict") return Results.Ok(observed);
        if (!Volume(key))
        {
            foreach (var dependency in MonitoringContract.Actions(p.Template.Id).Single(a => a.Id == key).DependsOn.Where(id => id != "application"))
            {
                var path = Marker(p, dependency);
                var receipt = File.Exists(path) ? PortalJson.Decode<Claim>(await File.ReadAllTextAsync(path, ct)) : null;
                if ((await InspectAsync(p, dependency, receipt, ct)).State != "Succeeded")
                    return Results.Ok(new ActionObservation("Conflict", Detail: "A required resource is missing or changed."));
            }
        }
        if (key == "connect" && (observed.State is "Absent" or "Created") && current.Run?.Status != "Running")
            return Results.Ok(new ActionObservation("Failed", Detail: "The application is stopped. Start the reviewed instance, then reconcile and resume."));
        if (observed.State == "Absent")
        {
            if (claim == null)
            {
                var sandbox = key == "connect" ? await SandboxAsync(p.Endpoint.RuntimeRevision, ct) : null;
                if (key == "connect" && sandbox == null)
                    return Results.Ok(new ActionObservation("Failed", Detail: "The running application network could not be verified."));
                claim = new(Guid.NewGuid(), null, sandbox);
                try { Save(marker, claim, false); }
                catch (IOException) when (File.Exists(marker)) { claim = PortalJson.Decode<Claim>(await File.ReadAllTextAsync(marker, ct)); }
            }
            List<string> args = Volume(key) ? ["volume", "create", "--driver", "local"] : ["container", "create", "--name", Name(p, key)];
            args.AddRange(["--label", "io.packboat.claim=" + claim.Id, "--label", "io.packboat.organization=" + org,
                "--label", "io.packboat.plan=" + MonitoringContract.Fingerprint(p), "--label", "io.packboat.action=" + key]);
            if (Volume(key)) args.Add(Name(p, key));
            else if (p.DashboardCheck != null && key == "monitor")
                args.AddRange(["--network", "none", "--security-opt", "no-new-privileges",
                    "--mount", $"type=volume,source={Name(p, "history")},target=/app/data,volume-nocopy",
                    "-e", "UPTIME_KUMA_DB_TYPE=sqlite", p.Template.Image]);
            else
            {
                var app = key == "connect";
                var bridge = key == "bridge";
                var network = app ? "container:" + p.Endpoint.RuntimeRevision : "none";
                if (bridge) network = "container:" + (await ClaimAsync(p, "monitor", ct))!.Receipt;
                args.AddRange(["--read-only", "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--network",
                    network,
                    "--mount", $"type=volume,source={Name(p, "binding")},target=/binding,volume-nocopy" + (app ? "" : ",readonly")]);
                if (!app && !bridge) args.AddRange(["--mount", $"type=volume,source={Name(p, "history")},target=/history,volume-nocopy"]);
                var boundSamples = MonitoringContract.HasBindingSamples(p.Template);
                if (app && boundSamples) args.AddRange(["--tmpfs", "/run/packboat:rw,noexec,nosuid,nodev"]);
                var program = app ? boundSamples ? MonitoringContract.BindingRelay : MonitoringContract.Relay
                    : bridge ? MonitoringContract.KumaBridge : boundSamples ? MonitoringContract.BindingMonitor : MonitoringContract.Monitor;
                args.AddRange([ResourceImage(p, key), "python", "-IBuc", program]);
                if (app) args.AddRange([p.Endpoint.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Endpoint.Path]);
            }
            await DockerCli.RequireAsync(args.ToArray(), "Docker did not acknowledge resource creation.", ct);
            observed = await InspectAsync(p, key, claim, ct);
        }
        if (observed.State == "Created")
        {
            if (key == "connect")
            {
                var sandbox = await SandboxAsync(p.Endpoint.RuntimeRevision, ct);
                if (sandbox == null) return Results.Ok(new ActionObservation("Failed", Detail: "Start the reviewed application before connecting its endpoint."));
                if (claim!.Sandbox != sandbox) { claim = claim with { Sandbox = sandbox }; Save(marker, claim, true); }
            }
            await DockerCli.RequireAsync(["container", "start", observed.ProviderId!], "Docker did not acknowledge container startup.", ct);
            observed = await InspectAsync(p, key, claim, ct);
        }
        if (observed.State == "Succeeded" && claim!.Receipt == null) Save(marker, claim with { Receipt = observed.ProviderId }, true);
        return Results.Ok(observed);
    }

    private async Task<AvailabilityObservation> SampleAsync(MonitoringPlan p, CancellationToken ct)
    {
        var marker = Marker(p, "monitor");
        if (!File.Exists(marker) || await TargetAsync(p.Organization, ct) != p.Target) return new("Unknown", null, null);
        var claim = PortalJson.Decode<Claim>(await File.ReadAllTextAsync(marker, ct));
        var state = await InspectAsync(p, "monitor", claim, ct);
        if (state.State != "Succeeded") return new("Unknown", null, null);
        AvailabilityObservation observation;
        if (p.DashboardCheck != null)
        {
            var check = await ReadKumaAsync(p, mayStart: false, ct);
            if (check.State is "Conflict" or "AwaitingSetup") return new("Unknown", null, null, "CheckChanged");
            if (check.Row is not { ObservedAt: { } observed } row) return new("Unknown", null, null, ProviderId: check.ProviderId);
            observation = new(observed < DateTimeOffset.UtcNow.AddSeconds(-60) ? "Stale" : row.State ?? "Unknown", observed, null, ProviderId: check.ProviderId);
        }
        else
        {
            const string query = "import sqlite3,json; db=sqlite3.connect('file:/history/history.db?mode=ro',uri=True); print(json.dumps(db.execute('SELECT observed,status FROM samples ORDER BY id DESC LIMIT 1').fetchone()))";
            var value = await DockerCli.RunAsync(["exec", state.ProviderId!, "python", "-IBc", query], ct);
            if (!value.Success) return new("Unknown", null, null);
            using var doc = JsonDocument.Parse(value.Out);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new("Unknown", null, null);
            var time = doc.RootElement[0].GetDateTimeOffset();
            var status = doc.RootElement[1].GetInt32();
            observation = new(time < DateTimeOffset.UtcNow.AddSeconds(-45) ? "Stale" : status is >= 200 and < 300 ? "Up" : "Down", time, status);
        }
        string? connection = null;
        var bindingMarker = Marker(p, "connect");
        if (File.Exists(bindingMarker))
        {
            var binding = PortalJson.Decode<Claim>(await File.ReadAllTextAsync(bindingMarker, ct));
            var app = await berths.ReadAsync(p.Organization, p.Endpoint.Slot, ct, probeReadiness: false);
            if (app?.ContainerId != p.Endpoint.RuntimeRevision || app.Launch.Id != p.Endpoint.Launch) connection = "ApplicationChanged";
            else if (app.Status == "Running" && binding.Sandbox != null &&
                await SandboxAsync(p.Endpoint.RuntimeRevision, ct) is { } currentSandbox && binding.Sandbox != currentSandbox)
                connection = "ApplicationRestarted";
        }
        return observation with { Connection = connection };
    }
}
