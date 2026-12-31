using System.Globalization;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Moves one application in one Container Apps environment to another release. Every service first starts beside the version
/// that serves. Only when all of them are healthy does the traffic move. Each step looks at what Azure has and skips what is
/// done, so a run that was interrupted can start again from the top.
/// </summary>
internal sealed class AzureApplicationRollout(ContainerApps apps, AzureFolders folders, AzureDatabases databases, AzureRegistryAccess registries, AzureCloudScope scope, AzureEnvironment environment,
    AzureApplicationInput input, Func<AzureApplicationProgress, Task> report, AzureOutput output, AzureRolloutPace pace)
{
    private const string Owner = "packboat-application", Place = "packboat-environment";
    private readonly Dictionary<string, AzureServiceProgress> progress = [];
    private readonly Dictionary<string, string> refusals = [];
    private AzureApplicationProgress Progress => new([.. progress.Values], Address());
    private string StillServing => input.Current is null ? "Nothing is live yet." : "The previous version keeps serving.";

    /// <param name="stop">Leaves everything as it is, so another worker can continue. Everything else that goes wrong is undone.</param>
    public async Task<AzureApplicationProgress> RunAsync(CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(pace.Limit);
        var ct = limit.Token;
        if (input.Release is null) return await RemoveAsync(ct);
        WaitFor(database: null);
        await RequireUnchangedAsync(ct);
        try
        {
            await registries.GrantAsync(input.Release, ct);
            // A new database takes about a minute, in which nothing else moves.
            WaitFor("Preparing its database.");
            await report(Progress);
            try { await databases.PrepareAsync(input, ct); }
            finally { WaitFor(database: null); }
            await report(Progress);
            foreach (var service in input.Release.Services)
            {
                try
                {
                    // Copying its files and changing its settings can take a while.
                    await SayAsync(service, AzureServiceState.Starting, service.Folder is null ? "Getting its settings ready." : "Getting its files and settings ready.");
                    await StartAsync(service, ct);
                    await SayAsync(service, AzureServiceState.Starting);
                }
                catch (Exception error) when (!stop.IsCancellationRequested)
                {
                    Step(service, AzureServiceState.Failed, Reason(error));
                    throw;
                }
            }
            await WaitUntilHealthyAsync(input.Release, ct);
        }
        catch (Exception error) when (!stop.IsCancellationRequested)
        {
            // Going back can take minutes, and the page must not say all that time that a database is being prepared.
            await TryAsync(_ => report(Progress), stop);
            // Usually nothing has switched yet, but the worker before this one can have stopped during its switch.
            var outcome = await GoBackAsync(input.Release, stop);
            await TryAsync(_ => report(Progress), stop);
            Conclude(error, outcome);
            throw new CloudOperationException($"{Reason(error)} {outcome}", error);
        }
        await SwitchAsync(input.Release, ct, stop);
        // Visitors are on the new version. What can't be stopped now, the next deployment stops.
        await TryAsync(StopOthersAsync, stop);
        return Progress;
    }

    /// <summary>Cleans up with time of its own. A failure must not hide what happened before.</summary>
    private async Task<bool> TryAsync(Func<CancellationToken, Task> action, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(pace.Limit);
        try
        {
            await action(limit.Token);
            return true;
        }
        catch (Exception) when (!stop.IsCancellationRequested) { return false; }
    }

    private static string Reason(Exception error)
    {
        var reason = error switch
        {
            CloudOperationException => error.Message,
            OperationCanceledException => "Azure took too long.",
            _ => "Something unexpected went wrong."
        };
        return reason.Length > 200 ? reason[..199] + "…" : reason;
    }

    // Services of both releases. The new release decides about a service that is in both.
    private IEnumerable<AzureService> Services() => [.. input.Release?.Services ?? [], .. input.Current?.Services ?? []];

    private void WaitFor(string? database)
    {
        foreach (var service in input.Release!.Services) Step(service, AzureServiceState.Waiting, service.Database is null ? null : database);
    }

    private Task SayAsync(AzureService service, AzureServiceState state, string? detail = null)
    {
        Step(service, state, detail);
        return report(Progress);
    }

    private void Step(AzureService service, AzureServiceState state, string? detail = null)
    {
        // Saying the same again doesn't start the step again.
        var known = progress.GetValueOrDefault(service.Name);
        var since = known?.State == state && known.Detail == detail ? known.SinceUtc : pace.Clock.GetUtcNow().UtcDateTime;
        progress[service.Name] = new(service.Name, state, detail, since);
        if (known?.State == state && known.Detail == detail) return;
        var said = detail ?? state switch
        {
            AzureServiceState.Starting => "Waits until it is healthy.",
            AzureServiceState.Healthy when known?.State == AzureServiceState.Starting => input.Release!.Services.Length > 1 ? "Healthy. Waits for the others." : "Healthy.",
            AzureServiceState.Serving => "Live.",
            _ => null
        };
        if (said is not null) output.Say(service, said, problem: state == AzureServiceState.Failed);
    }

    private string? Address() => input.Release?.Services.FirstOrDefault(service => service.Public) is { } site &&
        progress.GetValueOrDefault(site.Name)?.State == AzureServiceState.Serving ? AzureApplication.PublicAddress(site.App, environment.Domain) + "/" : null;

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
            if (!input.Replace && (await IsEditedAsync(app, service, ct) || IsChanged(app["properties"]!, service))) changed.Add(service.Name);
        }
        if (changed.Count == 0) return;
        await report(Progress with { Changed = [.. changed] });
        throw new CloudOperationException($"Somebody changed {string.Join(", ", changed)} in Azure outside Packboat. Nothing was changed. To go on, let Packboat replace those changes.");
    }

    /// <summary>Every edit of an image, a variable or a size creates a revision that Azure names itself. Once it stopped, it no longer matters.</summary>
    private async Task<bool> IsEditedAsync(JsonObject app, AzureService service, CancellationToken ct) =>
        (string?)app["properties"]?["latestRevisionName"] is { Length: > 0 } latest && !AzureRelease.IsRevision(latest) &&
        (bool?)(await apps.RevisionAsync(service.App, latest, ct))?["properties"]?["active"] == true;

    private bool IsChanged(JsonNode app, AzureService service)
    {
        var configuration = app["configuration"];
        if (!Same((string?)configuration?["activeRevisionsMode"], "Multiple")) return true;
        var addresses = Secrets(service).DistinctBy(secret => secret.Key).ToDictionary(secret => secret.Key, secret => secret.Id);
        if (configuration?["secrets"]?.AsArray().Any(secret => (string?)secret?["name"] is not { } name || !AzureSecret.IsKey(name) ||
            addresses.TryGetValue(name, out var address) && !Same((string?)secret["keyVaultUrl"], address)) == true) return true;
        // Packboat only ever signs in with the environment's own identity.
        if (configuration?["registries"]?.AsArray().Any(registry => !Same((string?)registry?["identity"], environment.AppsIdentityId)) == true) return true;

        var ingress = configuration?["ingress"];
        if (ingress is not null && Weights(ingress).ToArray() is { Length: > 0 } serving && serving.All(route => IsLeftover(route.Revision))) return false;
        if (input.Current?.Services.FirstOrDefault(old => old.App == service.App) is { } current)
            // The second is where an interrupted run got to.
            return !Matches(ingress, current, input.Current) &&
                (input.Release?.Services.FirstOrDefault(next => next.App == service.App) is not { } next || !Matches(ingress, next, input.Release));
        // Only an attempt that failed, or an earlier version, left this app behind.
        return ingress?["traffic"]?.AsArray().Any(route => (int?)route?["weight"] > 0 && !AzureRelease.IsRevision((string?)route["revisionName"])) == true;
    }

    /// <summary>Whether visitors and other services reach exactly this. Fields that Packboat never sets don't count, such as a custom domain.</summary>
    private static bool Matches(JsonNode? ingress, AzureService service, AzureRelease release)
    {
        if (service.Port is null || ingress is null) return service.Port is null && ingress is null;
        var wanted = Ingress(service, release.Revision(service));
        return (bool?)ingress["external"] == service.Public && (int?)ingress["targetPort"] == service.Port &&
            Same((string?)ingress["transport"], (string?)wanted["transport"]) &&
            (service.Http ? ((bool?)ingress["allowInsecure"] ?? false) == !service.Public : (int?)ingress["exposedPort"] == service.Port) &&
            Weights(ingress).SequenceEqual(Weights(wanted));
    }

    private static IEnumerable<(string? Revision, int? Weight)> Weights(JsonNode ingress) => ingress["traffic"]?.AsArray()
        .Select(route => ((string?)route?["revisionName"], (int?)route?["weight"])).Where(route => route.Item2 > 0) ?? [];

    /// <summary>A failed attempt whose switch could not be undone still has visitors. That is Packboat's own doing.</summary>
    private bool IsLeftover(string? revision) =>
        input.Failed?.Any(release => revision?.EndsWith("--" + AzureRelease.SuffixOf(release), StringComparison.Ordinal) == true) == true;

    private IEnumerable<AzureSecret> Secrets(AzureService service) => Services().Where(other => other.App == service.App).SelectMany(other => other.Secrets);

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private async Task StartAsync(AzureService service, CancellationToken ct)
    {
        var name = input.Release!.Revision(service);
        output.Follow(service, name);
        var app = await apps.FindAsync(service.App, ct);
        var existing = app is null ? null : await apps.RevisionAsync(service.App, name, ct);
        var configuration = await ConfigurationAsync(service, app, keepsTemplate: existing is not null, ct);
        if (service.Folder is { } folder && (bool?)existing?["properties"]?["active"] != true)
        {
            // This version may change files that the one before it can't read, and a rollback doesn't bring them back.
            // The files can also be from before the application was removed.
            await folders.SnapshotAsync(folder.Share, ct);
            await folders.PrepareAsync(folder.Share, ct);
        }
        if (existing is not null)
        {
            // A rollback, or a run that continues.
            if (!Has(app!["properties"]?["configuration"], configuration)) Require(await apps.PatchAsync(service.App, new() { ["configuration"] = configuration }, ct));
            if ((bool?)existing["properties"]?["active"] != true) await apps.SetActiveAsync(service.App, name, true, ct);
            return;
        }
        var template = Template(service, input.Release.Suffix);
        await SayAsync(service, AzureServiceState.Starting, "Azure is getting its image.");
        string? refusal;
        if (app is not null)
        {
            var change = new JsonObject { ["configuration"] = configuration, ["template"] = template };
            refusal = await WhenPullWorksAsync(service.Image, () => apps.PatchAsync(service.App, change, ct), ct);
        }
        else
        {
            // The public address opens in the switch, when every service is healthy.
            if (service.Port is not null) configuration["ingress"] = Ingress(service with { Public = false }, name);
            var created = new JsonObject
            {
                ["location"] = scope.Location,
                ["tags"] = new JsonObject { ["managed-by"] = "packboat", [Owner] = input.DefinitionId.ToString("D"), [Place] = input.EnvironmentId.ToString("D") },
                ["identity"] = new JsonObject { ["type"] = "UserAssigned", ["userAssignedIdentities"] = new JsonObject { [environment.AppsIdentityId] = new JsonObject() } },
                ["properties"] = new JsonObject
                {
                    ["environmentId"] = environment.EnvironmentId, ["workloadProfileName"] = "Consumption",
                    ["configuration"] = configuration, ["template"] = template
                }
            };
            refusal = await WhenPullWorksAsync(service.Image, () => apps.PutAsync(service.App, created, ct), ct);
        }
        // The replicas often tell more than Azure's own message, so the health check decides.
        if (refusal is not null) refusals[service.Name] = refusal;
    }

    /// <summary>Azure pulls the image before it accepts an app, and new access to a registry takes a moment to work.</summary>
    /// <param name="change">Returns why Azure could not finish what it had accepted, or null.</param>
    private async Task<string?> WhenPullWorksAsync(string image, Func<Task<string?>> change, CancellationToken ct)
    {
        while (true)
        {
            string? refusal;
            CloudOperationException? error = null;
            try { refusal = await change(); }
            catch (CloudOperationException caught) { (error, refusal) = (caught, caught.Message); }
            var pull = refusal?.Contains("UNAUTHORIZED", StringComparison.OrdinalIgnoreCase) == true || refusal?.Contains("unable to pull", StringComparison.OrdinalIgnoreCase) == true;
            if (pull && registries.Refused(image) is { } name)
                throw new CloudOperationException($"This environment has no pull access to {name}, and Packboat’s Azure login may not give it. Give the login the role for that, or give the access in Azure.", error);
            if (!pull || registries.Since(image) is not { } since || pace.Clock.GetUtcNow() > since + pace.Patience) return error is null ? refusal : throw error;
            await Task.Delay(pace.Interval, ct);
        }
    }

    /// <summary>
    /// The revisions of an app share its secrets and registries. A revision that still runs needs its own when Azure restarts it, so
    /// those stay. What only stopped revisions used goes, because a value that was withdrawn must not block later deployments.
    /// </summary>
    private async Task<JsonObject> ConfigurationAsync(AzureService service, JsonObject? app, bool keepsTemplate, CancellationToken ct)
    {
        var containers = app is null ? [] : (await apps.RevisionsAsync(service.App, ct)).Where(revision => (bool?)revision["properties"]?["active"] == true)
            // Azure also checks the app's own template, which is the one of the last attempt, even when that failed and stopped.
            .Concat(keepsTemplate ? [app] : [])
            .SelectMany(source => source["properties"]?["template"]?["containers"]?.AsArray() ?? []).ToArray();
        var used = containers.SelectMany(container => container?["env"]?.AsArray() ?? []).Select(variable => (string?)variable?["secretRef"]).ToHashSet();
        // Azure returns the address of a secret, not its value.
        var kept = (app?["properties"]?["configuration"]?["secrets"]?.AsArray() ?? [])
            .Where(secret => AzureSecret.IsKey((string?)secret?["name"]) && used.Contains((string?)secret!["name"]) && secret["keyVaultUrl"] is not null)
            .Select(secret => (Key: (string)secret!["name"]!, Url: (string)secret["keyVaultUrl"]!));
        return new()
        {
            ["activeRevisionsMode"] = "Multiple",
            ["registries"] = new JsonArray([.. containers.Select(container => (string?)container?["image"]).OfType<string>()
                // The previous version may have to start again.
                .Concat(Services().Where(other => other.App == service.App).Select(other => other.Image))
                .Select(image => image.Split('/')[0]).Where(AzureRegistryAccess.IsAzure).Distinct()
                .Select(host => new JsonObject { ["server"] = host, ["identity"] = environment.AppsIdentityId })]),
            ["secrets"] = new JsonArray([.. Secrets(service).Select(secret => (secret.Key, Url: secret.Id)).Concat(kept).DistinctBy(secret => secret.Key)
                .Select(secret => new JsonObject { ["name"] = secret.Key, ["keyVaultUrl"] = secret.Url, ["identity"] = environment.AppsIdentityId })])
        };
    }

    private static bool Has(JsonNode? configuration, JsonObject wanted)
    {
        return Same((string?)configuration?["activeRevisionsMode"], (string?)wanted["activeRevisionsMode"]) &&
            Rows("registries", "server", "identity") && Rows("secrets", "name", "keyVaultUrl");

        bool Rows(string list, string name, string value)
        {
            return Read(configuration).SetEquals(Read(wanted));
            HashSet<string> Read(JsonNode? from) =>
                from?[list]?.AsArray().Select(row => $"{row?[name]} {row?[value]}").ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        }
    }

    private static void Require(string? refusal)
    {
        if (refusal is not null) throw new CloudOperationException(refusal);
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
            ["name"] = ContainerApps.Container, ["image"] = service.Image,
            ["resources"] = new JsonObject { ["cpu"] = service.Cpu, ["memory"] = service.Memory.ToString("0.##", CultureInfo.InvariantCulture) + "Gi" },
            ["env"] = new JsonArray([
                .. service.Variables.Select(variable => new JsonObject { ["name"] = variable.Name, ["value"] = variable.Value }),
                .. service.Secrets.Select(secret => new JsonObject { ["name"] = secret.Name, ["secretRef"] = secret.Key })])
        };
        // Only the arguments, so the entrypoint of the image still prepares the container, as it does with Docker.
        if (service.Command is { } command) container["args"] = new JsonArray([.. command.Select(part => JsonValue.Create(part))]);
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
        var template = new JsonObject
        {
            ["revisionSuffix"] = suffix, ["containers"] = new JsonArray(container),
            ["scale"] = new JsonObject { ["minReplicas"] = service.Copies, ["maxReplicas"] = service.Copies }
        };
        if (service.Folder is { } folder)
        {
            container["volumeMounts"] = new JsonArray(new JsonObject { ["volumeName"] = "files", ["mountPath"] = folder.Path });
            template["volumes"] = new JsonArray(new JsonObject { ["name"] = "files", ["storageType"] = "AzureFile", ["storageName"] = folder.Share });
        }
        return template;
    }

    private async Task WaitUntilHealthyAsync(AzureRelease release, CancellationToken ct)
    {
        var (healthy, stopped) = (new HashSet<string>(), new HashSet<string>());
        var runs = new Dictionary<string, (string Copies, DateTimeOffset Since)>();
        var deadline = pace.Clock.GetUtcNow() + pace.Patience;
        while (true)
        {
            // A copy can stop while another service still starts, so everything has to be healthy in the same round.
            var waiting = false;
            foreach (var service in release.Services)
            {
                var name = release.Revision(service);
                var revision = (await apps.RevisionAsync(service.App, name, ct))?["properties"];
                var copies = await apps.CopiesAsync(service.App, name, ct);
                var runsNow = IsHealthy(service, revision, copies);
                if (!runsNow) runs.Remove(service.Name);
                // Azure can put a new copy in the place of one that stopped, and that one starts to count from zero.
                if (copies.Any(copy => copy.Crashes || copy.Restarts > 0)) stopped.Add(service.Name);
                if (runsNow && KeepsRunning(service, copies))
                {
                    if (healthy.Add(service.Name)) await SayAsync(service, AzureServiceState.Healthy);
                    continue;
                }
                var late = pace.Clock.GetUtcNow() > deadline;
                var refusal = refusals.GetValueOrDefault(service.Name);
                var stops = copies.Any(copy => copy.Restarts >= 3);
                var failed = (string?)revision?["provisioningState"] is "Failed" or "ProvisioningFailed" || (string?)revision?["runningState"] == "Failed" || stops ||
                    revision is null && refusal is not null;
                if (runsNow || !failed && !late)
                {
                    waiting = true;
                    healthy.Remove(service.Name);
                    // Azure can say for some seconds that a stopped program still runs, so these only say what surely happened.
                    var detail = runsNow ? $"It started{(stopped.Contains(service.Name) ? " again" : "")}. Packboat checks that it keeps running." : 
                        copies.Any(copy => copy.Crashes) ? "It stopped, and Azure is starting it again." :
                        // A healthy program can answer this too while it still sets itself up, so it gets all of its time.
                        service.Readiness is { } check && copies.Any(copy => copy is { Started: true, Ready: false }) && output.Answer(service) is { } answer ?
                            StillFails(service, $"It runs, but its check on {check} gives HTTP {answer}.") :
                        // Azure keeps counting the stops of a program that runs again.
                        copies.Any(copy => copy is { Ready: false, Restarts: > 0 }) ? "It stopped, and Azure is starting it again." : null;
                    if (progress[service.Name] is not { State: AzureServiceState.Starting } known || known.Detail != detail) await SayAsync(service, AzureServiceState.Starting, detail);
                    continue;
                }
                var ready = service.Copies == 1 ? 0 : copies.Count(copy => copy.Ready);
                // Azure's own word for a program that keeps stopping says nothing to most people.
                var reason = copies.FirstOrDefault(copy => copy is { Problem: not null, Crashes: false })?.Problem ?? (string?)revision?["provisioningError"] ??
                    (stops ? "It keeps stopping." : null) ??
                    (ready > 0 && ready < service.Copies ? $"Only {ready} of {service.Copies} copies started in time." : null) ?? (string?)revision?["runningStateDetails"] ?? refusal ??
                    (service.Readiness is { } path ? output.Answer(service) is { } last ? $"Its check on {path} kept giving HTTP {last}." : $"Its check on {path} did not succeed in time." : "It did not start in time.");
                await SayAsync(service, AzureServiceState.Failed, reason);
                throw new CloudOperationException($"{service.Name} did not become healthy. {reason}");
            }
            if (!waiting) return;
            await Task.Delay(pace.Interval, ct);
        }

        // The page counts from the moment that this text appears, so the text keeps the time that was left then.
        string StillFails(AzureService service, string answer)
        {
            if (progress[service.Name].Detail is { } said && said.StartsWith(answer, StringComparison.Ordinal)) return said;
            var left = Math.Max(1, Math.Round((deadline - pace.Clock.GetUtcNow()).TotalMinutes));
            return $"{answer} Packboat gives up in about {left} minute{(left == 1 ? "" : "s")}.";
        }

        // A program that crashes a few seconds after its start looks healthy until then, and between two crashes. Azure has nothing to ask
        // a service without a port, so that one has to run longest. One that answers its check and never stopped needs less.
        bool KeepsRunning(AzureService service, ContainerAppCopy[] copies)
        {
            var time = service.Port is null || stopped.Contains(service.Name) ? pace.Steady : pace.Steady / 3;
            var (now, same) = (pace.Clock.GetUtcNow(), string.Join(' ', copies.Where(copy => copy.Ready).Select(copy => $"{copy.Name}:{copy.Restarts}").Order()));
            if (!runs.TryGetValue(service.Name, out var run) || run.Copies != same) runs[service.Name] = run = (same, now);
            return now - run.Since >= time;
        }
    }

    private static bool IsHealthy(AzureService service, JsonNode? revision, ContainerAppCopy[] copies) =>
        (string?)revision?["healthState"] == "Healthy" && (string?)revision["runningState"] is "Running" or "RunningAtMaxScale" &&
        // One healthy copy is enough for Azure to call the revision healthy, and without a port even one that crashes. Visitors need all copies.
        copies.Count(copy => copy.Ready) >= service.Copies;

    /// <summary>Moves the traffic, providers before their consumers. When that fails halfway, the services that moved go back.</summary>
    private async Task SwitchAsync(AzureRelease release, CancellationToken ct, CancellationToken stop)
    {
        AzureService? last = null;
        try
        {
            foreach (var service in release.Services)
            {
                last = service;
                await MoveAsync(service, release, ct);
                await SayAsync(service, AzureServiceState.Serving);
            }
        }
        catch (Exception error) when (!stop.IsCancellationRequested)
        {
            // Going back can take minutes, and the page must not say all that time that some services are live.
            foreach (var service in release.Services) Step(service, AzureServiceState.Healthy);
            Step(last!, AzureServiceState.Failed, "Azure did not move its visitors.");
            await TryAsync(_ => report(Progress), stop);
            var outcome = await GoBackAsync(release, stop);
            await TryAsync(_ => report(Progress), stop);
            Conclude(error, outcome);
            throw new CloudOperationException($"{Reason(error)} {outcome}", error);
        }
    }

    /// <summary>After a failure, the output of every service ends with what that means for visitors.</summary>
    private void Conclude(Exception error, string outcome)
    {
        var failed = input.Release!.Services.Where(service => progress[service.Name].State == AzureServiceState.Failed).Select(service => service.Name).ToArray();
        // Without this, the last line of a service that was fine would be that it waits for the others.
        var why = failed.Length > 0 ? $"{string.Join(", ", failed)} failed." : Reason(error);
        foreach (var service in input.Release.Services) output.Say(service, failed.Contains(service.Name) ? outcome : $"{why} {outcome}");
    }

    /// <summary>
    /// Gives visitors their previous version back wherever Azure sends them to another one, and only then stops the new version.
    /// Who moved them doesn't matter: this worker, the one before it, or an attempt that could not be undone.
    /// </summary>
    /// <returns>What visitors see now.</returns>
    private async Task<string> GoBackAsync(AzureRelease release, CancellationToken stop)
    {
        var switched = false;
        var started = new HashSet<string>();
        // Consumers before their providers.
        var left = Services().DistinctBy(service => service.App).Reverse().ToList();
        await TryAsync(async ct =>
        {
            var deadline = pace.Clock.GetUtcNow() + pace.Patience;
            while (true)
            {
                // A worker that finished its switch may have stopped the previous version before it was interrupted.
                foreach (var service in left) await EachAsync(() => StartPreviousAsync(service, ct));
                foreach (var service in left.ToArray())
                    await EachAsync(async () =>
                    {
                        if (await IsBackAsync(service, ct)) left.Remove(service);
                    });
                if (left.Count == 0 || pace.Clock.GetUtcNow() > deadline) return;
                await Task.Delay(pace.Interval, ct);
            }

            // One service that can't go back must not keep the others from it. It may also need one of them first.
            async Task EachAsync(Func<Task> action)
            {
                try { await action(); }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
        }, stop);
        if (left.Count > 0) return "The switch could not be undone completely, so visitors may see a mix of two versions. Deploy again.";
        await TryAsync(StopAsync, stop);
        return switched ? $"The switch was undone. {StillServing}" : StillServing;

        async Task StartPreviousAsync(AzureService service, CancellationToken ct)
        {
            if (Previous(service) is not { } old || (bool?)(await PreviousRevisionAsync(old, ct))?["active"] != false) return;
            await apps.SetActiveAsync(old.App, input.Current!.Revision(old), true, ct);
            started.Add(old.App);
        }

        // Moves visitors back when that is needed and possible.
        async Task<bool> IsBackAsync(AzureService service, CancellationToken ct)
        {
            if (await apps.FindAsync(service.App, ct) is not { } app) return true;
            var ingress = app["properties"]?["configuration"]?["ingress"];
            if (Previous(service) is not { } old)
            {
                // Nobody could visit it before, so its address closes, also when an earlier attempt left it open.
                if ((bool?)ingress?["external"] != true || Weights(ingress).ToArray() is not [var route] ||
                    new[] { release.Id }.Concat(input.Failed ?? []).Select(id => release with { Id = id })
                        .FirstOrDefault(attempt => attempt.Revision(service) == route.Revision) is not { } opened) return true;
                switched = true;
                await MoveAsync(service with { Public = false }, opened, ct);
                return true;
            }
            var revision = await PreviousRevisionAsync(old, ct);
            var healthy = IsHealthy(old, revision, await apps.CopiesAsync(old.App, input.Current!.Revision(old), ct));
            // Others call a service with a port. One that was already unhealthy before this attempt is no reason to wait.
            if (Matches(ingress, old, input.Current)) return healthy || (bool?)revision?["active"] != false && (old.Port is null || !started.Contains(old.App));
            switched = true;
            if (!healthy) return false;
            await MoveAsync(old, input.Current, ct);
            return true;
        }

        AzureService? Previous(AzureService service) => input.Current?.Services.FirstOrDefault(old => old.App == service.App);

        async Task<JsonNode?> PreviousRevisionAsync(AzureService old, CancellationToken ct) =>
            (await apps.RevisionAsync(old.App, input.Current!.Revision(old), ct))?["properties"];
    }

    private async Task MoveAsync(AzureService service, AzureRelease release, CancellationToken ct)
    {
        if (Matches(await IngressAsync(), service, release)) return;
        var wanted = service.Port is null ? null : Ingress(service, release.Revision(service));
        Require(await apps.PatchAsync(service.App, new() { ["configuration"] = new JsonObject { ["ingress"] = wanted } }, ct));
        // The old revision stops after this, so make sure that nobody still needs it.
        if (!Matches(await IngressAsync(), service, release)) throw new CloudOperationException($"Azure did not move the traffic of {service.Name}.");

        async Task<JsonNode?> IngressAsync() => (await apps.FindAsync(service.App, ct))?["properties"]?["configuration"]?["ingress"];
    }

    private async Task StopAsync(CancellationToken ct)
    {
        // Trying the release that already serves again must not stop it.
        if (input.Release!.Id == input.Current?.Id) return;
        foreach (var service in input.Release.Services)
        {
            var name = input.Release.Revision(service);
            if ((bool?)(await apps.RevisionAsync(service.App, name, ct))?["properties"]?["active"] == true)
                await apps.SetActiveAsync(service.App, name, false, ct);
        }
    }

    private async Task StopOthersAsync(CancellationToken ct)
    {
        var serving = input.Release!.Services.Select(input.Release.Revision).ToHashSet();
        // By tag, because an app whose old version could not be stopped earlier may be in neither release.
        foreach (var app in await MineAsync(ct))
        foreach (var revision in await apps.RevisionsAsync(app, ct))
            if ((bool?)revision["properties"]?["active"] == true && !serving.Contains((string)revision["name"]!))
                await apps.SetActiveAsync(app, (string)revision["name"]!, false, ct);
    }

    private async Task<string[]> MineAsync(CancellationToken ct) =>
        [.. (await apps.ListAsync(ct)).Where(app => (string?)app["tags"]?[Owner] == input.DefinitionId.ToString("D") &&
            (string?)app["tags"]?[Place] == input.EnvironmentId.ToString("D")).Select(app => (string)app["name"]!)];

    /// <summary>Deletes every app that carries this application's tags, also one that an earlier version left behind.</summary>
    private async Task<AzureApplicationProgress> RemoveAsync(CancellationToken ct)
    {
        var names = Services().ToLookup(service => service.App, service => service.Name);
        foreach (var app in await MineAsync(ct))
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
/// <param name="Limit">How long the rollout may take, and again how long undoing it may take.</param>
/// <param name="Steady">How long a service without a port, or one that stopped before, has to keep running before it counts as healthy. Any other needs a third of it.</param>
internal sealed record AzureRolloutPace(TimeSpan Interval, TimeSpan Patience, TimeSpan Steady, TimeSpan Limit, TimeProvider Clock);
