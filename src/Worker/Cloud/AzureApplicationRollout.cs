using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Moves one application in one Container Apps environment to another release. Every service first starts beside the version
/// that serves. Only when all of them are healthy does the traffic move. Each step looks at what Azure has and skips what is
/// done, so a run that was interrupted can start again from the top.
/// </summary>
internal sealed class AzureApplicationRollout(ContainerApps apps, AzureCloudScope scope, AzureEnvironment environment,
    AzureApplicationInput input, Func<AzureApplicationProgress, Task> report, AzureRolloutPace pace)
{
    private const string Owner = "packboat-application", Place = "packboat-environment";
    private readonly Dictionary<string, AzureServiceProgress> progress = [];
    private AzureApplicationProgress Progress => new([.. progress.Values], Address());

    public async Task<AzureApplicationProgress> RunAsync(CancellationToken ct)
    {
        if (input.Release is null) return await RemoveAsync(ct);
        foreach (var service in input.Release.Services) progress[service.Name] = new(service.Name, AzureServiceState.Waiting);
        await RequireUnchangedAsync(ct);
        try
        {
            foreach (var service in input.Release.Services)
            {
                await SayAsync(service, AzureServiceState.Starting);
                await StartAsync(service, ct);
            }
            await WaitUntilHealthyAsync(input.Release, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Nothing has switched yet, so the version that serves keeps serving.
            await StopAsync(input.Release, ct);
            throw;
        }
        await SwitchAsync(input.Release, ct);
        foreach (var app in Services().Select(service => service.App).Distinct())
        foreach (var revision in await apps.RevisionsAsync(app, ct))
        {
            var name = (string)revision["name"]!;
            if ((bool?)revision["properties"]?["active"] == true && input.Release.Services.All(service => input.Release.Revision(service) != name))
                await apps.SetActiveAsync(app, name, false, ct);
        }
        return Progress;
    }

    // Services of both releases. The new release decides about a service that is in both.
    private IEnumerable<AzureService> Services() => [.. input.Release?.Services ?? [], .. input.Current?.Services ?? []];

    private Task SayAsync(AzureService service, AzureServiceState state, string? detail = null)
    {
        progress[service.Name] = new(service.Name, state, detail);
        return report(Progress);
    }

    private string? Address() => input.Release?.Services.FirstOrDefault(service => service.Public) is { } site &&
        progress.GetValueOrDefault(site.Name)?.State == AzureServiceState.Serving ? $"https://{site.App}.{environment.Domain}/" : null;

    /// <summary>Stops before anything changes when somebody edited an app in Azure, unless the owner chose to replace that.</summary>
    private async Task RequireUnchangedAsync(CancellationToken ct)
    {
        var changed = new List<string>();
        foreach (var service in Services().DistinctBy(service => service.App))
        {
            if (await apps.FindAsync(service.App, ct) is not { } app) continue;
            if ((string?)app["tags"]?[Owner] != input.DefinitionId.ToString("D") ||
                !string.Equals((string?)app["properties"]?["managedEnvironmentId"] ?? (string?)app["properties"]?["environmentId"],
                    environment.EnvironmentId, StringComparison.OrdinalIgnoreCase))
                throw new CloudOperationException($"A Container App named {service.App} already exists and doesn't belong to this application.");
            if (!input.Replace && IsChanged(app["properties"]!, service)) changed.Add(service.Name);
        }
        if (changed.Count == 0) return;
        await report(Progress with { Changed = [.. changed] });
        throw new CloudOperationException($"Somebody changed {string.Join(", ", changed)} in Azure outside Packboat. Nothing was changed. Review again to replace those changes.");
    }

    private bool IsChanged(JsonNode app, AzureService service)
    {
        // Every edit of an image, a variable or a size creates a revision that Azure names itself.
        if ((string?)app["latestRevisionName"] is { Length: > 0 } latest && !AzureRelease.IsRevision(latest)) return true;
        var ingress = app["configuration"]?["ingress"];
        if (ingress is null) return service.Port is not null && input.Current?.Services.Any(old => old.App == service.App && old.Port is not null) == true;
        return ingress["traffic"]?.AsArray().Any(route => (int?)route?["weight"] > 0 && !AzureRelease.IsRevision((string?)route["revisionName"])) == true ||
            input.Current?.Services.FirstOrDefault(old => old.App == service.App) is { } current &&
            (bool?)ingress["external"] is { } external && external != current.Public && external != service.Public;
    }

    private async Task StartAsync(AzureService service, CancellationToken ct)
    {
        var name = input.Release!.Revision(service);
        if (await apps.RevisionAsync(service.App, name, ct) is { } existing)
        {
            // A rollback, or a run that continues.
            if ((bool?)existing["properties"]?["active"] != true) await apps.SetActiveAsync(service.App, name, true, ct);
            return;
        }
        var configuration = new JsonObject
        {
            ["activeRevisionsMode"] = "Multiple",
            // An old revision still needs its own secrets when it starts again.
            ["secrets"] = new JsonArray([.. Services().Where(other => other.App == service.App).SelectMany(other => other.Secrets)
                .DistinctBy(secret => secret.Key).Select(secret => new JsonObject
                {
                    ["name"] = secret.Key, ["keyVaultUrl"] = secret.Id, ["identity"] = environment.AppsIdentityId
                })]),
            ["registries"] = Registry(service)
        };
        var template = Template(service, input.Release.Suffix);
        if (await apps.FindAsync(service.App, ct) is not null)
        {
            await apps.PatchAsync(service.App, new() { ["configuration"] = configuration, ["template"] = template }, ct);
            return;
        }
        // There is nothing to protect yet, so a new app may answer as soon as it can.
        if (service.Port is not null) configuration["ingress"] = Ingress(service, name);
        await apps.PutAsync(service.App, new()
        {
            ["location"] = scope.Location,
            ["tags"] = new JsonObject { ["managed-by"] = "packboat", [Owner] = input.DefinitionId.ToString("D"), [Place] = input.EnvironmentId.ToString("D") },
            ["identity"] = new JsonObject { ["type"] = "UserAssigned", ["userAssignedIdentities"] = new JsonObject { [environment.AppsIdentityId] = new JsonObject() } },
            ["properties"] = new JsonObject
            {
                ["environmentId"] = environment.EnvironmentId, ["workloadProfileName"] = "Consumption",
                ["configuration"] = configuration, ["template"] = template
            }
        }, ct);
    }

    private JsonArray Registry(AzureService service)
    {
        var host = service.Image[..service.Image.IndexOf('/')];
        return host.EndsWith(".azurecr.io", StringComparison.Ordinal) ? [new JsonObject { ["server"] = host, ["identity"] = environment.AppsIdentityId }] : [];
    }

    private static JsonObject Ingress(AzureService service, string revision)
    {
        var ingress = new JsonObject
        {
            ["external"] = service.Public, ["targetPort"] = service.Port, ["transport"] = service.Http ? "auto" : "tcp",
            ["traffic"] = new JsonArray(new JsonObject { ["revisionName"] = revision, ["weight"] = 100 })
        };
        // Services call each other over plain HTTP inside the private network. The public address redirects to HTTPS.
        if (service.Http) ingress["allowInsecure"] = !service.Public;
        else ingress["exposedPort"] = service.Port;
        return ingress;
    }

    private static JsonObject Template(AzureService service, string suffix)
    {
        var container = new JsonObject
        {
            ["name"] = "app", ["image"] = service.Image,
            ["resources"] = new JsonObject { ["cpu"] = 0.5, ["memory"] = "1Gi" },
            ["env"] = new JsonArray([
                .. service.Variables.Select(variable => new JsonObject { ["name"] = variable.Name, ["value"] = variable.Value }),
                .. service.Secrets.Select(secret => new JsonObject { ["name"] = secret.Name, ["secretRef"] = secret.Key })])
        };
        if (service.Port is { } port)
        {
            JsonObject Open(string type, int period, int failures) => new()
            {
                ["type"] = type, ["tcpSocket"] = new JsonObject { ["port"] = port }, ["periodSeconds"] = period, ["failureThreshold"] = failures
            };
            container["probes"] = new JsonArray(
                // Azure restarts the container when this keeps failing for 200 seconds.
                Open("Startup", 20, 10), Open("Liveness", 10, 6),
                service.Readiness is { } path ? new JsonObject
                {
                    ["type"] = "Readiness", ["httpGet"] = new JsonObject { ["path"] = path, ["port"] = port },
                    ["periodSeconds"] = 5, ["timeoutSeconds"] = 5, ["failureThreshold"] = 6
                } : Open("Readiness", 5, 6));
        }
        return new()
        {
            ["revisionSuffix"] = suffix, ["containers"] = new JsonArray(container),
            ["scale"] = new JsonObject { ["minReplicas"] = 1, ["maxReplicas"] = 1 }
        };
    }

    private async Task WaitUntilHealthyAsync(AzureRelease release, CancellationToken ct)
    {
        var waiting = release.Services.ToList();
        var deadline = pace.Clock.GetUtcNow() + pace.Patience;
        while (true)
        {
            foreach (var service in waiting.ToArray())
            {
                var name = release.Revision(service);
                var revision = (await apps.RevisionAsync(service.App, name, ct))?["properties"];
                var running = (string?)revision?["runningState"];
                if ((string?)revision?["healthState"] == "Healthy" && running is "Running" or "RunningAtMaxScale")
                {
                    waiting.Remove(service);
                    await SayAsync(service, AzureServiceState.Healthy);
                    continue;
                }
                var late = pace.Clock.GetUtcNow() > deadline;
                var problem = await ProblemAsync(service.App, name, ct);
                var failed = (string?)revision?["provisioningState"] is "Failed" or "ProvisioningFailed" || running == "Failed" || problem.Restarts >= 3;
                if (!failed && !late) continue;
                var reason = problem.Reason ?? (string?)revision?["provisioningError"] ?? (string?)revision?["runningStateDetails"] ??
                    (service.Readiness is { } path ? $"It did not answer on {path} in time." : "It did not start in time.");
                await SayAsync(service, AzureServiceState.Failed, reason);
                throw new CloudOperationException($"{service.Name} did not become healthy. {reason} {(input.Current is null ? "Nothing is live yet." : "The previous version keeps serving.")}");
            }
            if (waiting.Count == 0) return;
            await Task.Delay(pace.Interval, ct);
        }
    }

    /// <summary>A crashing container shows only in its replicas. Azure keeps the revision in "Processing" meanwhile.</summary>
    private async Task<(int Restarts, string? Reason)> ProblemAsync(string app, string revision, CancellationToken ct)
    {
        var containers = (await apps.ReplicasAsync(app, revision, ct)).SelectMany(replica => replica["properties"]?["containers"]?.AsArray() ?? []).ToArray();
        return (containers.Max(container => (int?)container?["restartCount"]) ?? 0,
            containers.Select(container => (string?)container?["runningStateDetails"]).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)));
    }

    /// <summary>Moves the traffic, providers before their consumers. When Azure refuses halfway, the services that moved go back.</summary>
    private async Task SwitchAsync(AzureRelease release, CancellationToken ct)
    {
        var moved = new List<AzureService>();
        try
        {
            foreach (var service in release.Services)
            {
                if (service.Port is not null)
                {
                    moved.Add(service);
                    await MoveAsync(service, release.Revision(service), ct);
                }
                await SayAsync(service, AzureServiceState.Serving);
            }
        }
        catch (CloudOperationException error) when (input.Current is { } current)
        {
            foreach (var service in moved.AsEnumerable().Reverse())
                if (current.Services.FirstOrDefault(old => old.App == service.App && old.Port is not null) is { } old)
                    await MoveAsync(old, current.Revision(old), ct);
            await StopAsync(release, ct);
            throw new CloudOperationException($"The switch was undone, so the previous version serves again. {error.Message}");
        }
    }

    private async Task MoveAsync(AzureService service, string revision, CancellationToken ct)
    {
        var wanted = Ingress(service, revision);
        var ingress = (await apps.FindAsync(service.App, ct))?["properties"]?["configuration"]?["ingress"];
        if ((bool?)ingress?["external"] == service.Public && (int?)ingress?["targetPort"] == service.Port && Weights(ingress).SequenceEqual(Weights(wanted))) return;
        await apps.PatchAsync(service.App, new() { ["configuration"] = new JsonObject { ["ingress"] = wanted } }, ct);

        static IEnumerable<(string?, int?)> Weights(JsonNode? ingress) => ingress?["traffic"]?.AsArray()
            .Select(route => ((string?)route?["revisionName"], (int?)route?["weight"])).Where(route => route.Item2 > 0) ?? [];
    }

    private async Task StopAsync(AzureRelease release, CancellationToken ct)
    {
        // Trying the release that already serves again must not stop it.
        if (release.Id == input.Current?.Id) return;
        foreach (var service in release.Services)
        {
            var name = release.Revision(service);
            if ((bool?)(await apps.RevisionAsync(service.App, name, ct))?["properties"]?["active"] == true)
                await apps.SetActiveAsync(service.App, name, false, ct);
        }
    }

    /// <summary>Deletes every app that carries this application's tags, also one that an earlier version left behind.</summary>
    private async Task<AzureApplicationProgress> RemoveAsync(CancellationToken ct)
    {
        var names = Services().ToLookup(service => service.App, service => service.Name);
        var mine = (await apps.ListAsync(ct)).Where(app => (string?)app["tags"]?[Owner] == input.DefinitionId.ToString("D") &&
            (string?)app["tags"]?[Place] == input.EnvironmentId.ToString("D")).Select(app => (string)app["name"]!).ToArray();
        foreach (var app in mine)
        {
            await apps.DeleteAsync(app, ct);
            var name = names[app].FirstOrDefault() ?? app;
            progress[name] = new(name, AzureServiceState.Stopped);
            await report(Progress);
        }
        return Progress;
    }
}

/// <param name="Interval">How long to wait before looking at Azure again.</param>
/// <param name="Patience">How long all services together may take to become healthy.</param>
internal sealed record AzureRolloutPace(TimeSpan Interval, TimeSpan Patience, TimeProvider Clock);
