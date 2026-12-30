using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Packboat.Tests.Support;

/// <summary>
/// The part of Azure Container Apps that a rollout depends on: a change of the template starts a revision beside the others, and
/// traffic moves only when asked. An image whose name contains "broken" keeps crashing, and "silent" never answers its check.
/// Of "crowded" only one copy starts, and "restarted" runs after several crashes that Azure hasn't forgotten.
/// All copies of "waning" start and then all but one stop, and "slow" needs a moment before all copies are there.
/// "crashing" stops at once, runs for a moment and stops again, and "settling" stops only once. "replaced" too, and then gets a new copy that knows nothing about that. Azure calls both healthy.
/// A revision never becomes healthy without its secrets in the app, or without sign-in to the Azure registry of its image.
/// </summary>
internal sealed class SimulatedContainerApps : HttpMessageHandler
{
    private readonly Dictionary<string, JsonObject> apps = [];
    private readonly Dictionary<string, SortedDictionary<string, bool>> revisions = [];
    private readonly Dictionary<string, string> images = [];
    private readonly Dictionary<string, string[]> needs = [];
    private readonly Dictionary<string, int> copies = [];
    private readonly Dictionary<string, string?> volumes = [];
    private const string Operation = "/operations/refused", Result = "/results/refused";
    private readonly HashSet<string> seen = [];
    private readonly Dictionary<string, int> warming = [];
    private readonly Dictionary<string, int> glances = [];
    private int looks;

    /// <summary>Every change in order, such as "start web--pb-1" or "traffic web--pb-1".</summary>
    public List<string> Log { get; } = [];
    /// <summary>Throws before a change is made. Used to stop a worker or to refuse one call.</summary>
    public Action<string>? Before { get; set; }
    /// <summary>Runs after a change was made. Used to stop a worker before it can go on.</summary>
    public Action<string>? Done { get; set; }
    /// <summary>Throws when an app is read.</summary>
    public Action<string>? Read { get; set; }
    /// <summary>Throws when a revision or its copies are read.</summary>
    public Action<string>? Look { get; set; }
    /// <summary>Runs after the traffic of an app moved.</summary>
    public Action<string>? Moved { get; set; }
    /// <summary>Names a change that Azure accepts and then fails to make.</summary>
    public string? Refused { get; set; }
    /// <summary>Azure tells how a change ends at one of two addresses. This picks the "Location" one.</summary>
    public bool ByLocation { get; set; }
    public IReadOnlyDictionary<string, JsonObject> Apps => apps;
    /// <summary>The times of the snapshots of every file share.</summary>
    public Dictionary<string, List<string>> Shares { get; } = [];
    /// <summary>The shares that apps in the environment can use, with the storage key each was connected with.</summary>
    public Dictionary<string, string> Connected { get; } = [];

    /// <summary>The last job that ran, and the jobs that exist now with how often each was asked about.</summary>
    public JsonObject? Job { get; private set; }
    public Dictionary<string, int> Jobs { get; } = [];
    public string JobResult { get; set; } = "Succeeded";

    /// <summary>How the registry "shop" in the resource group gives access. Null when it is somewhere else.</summary>
    public string? Registry { get; set; }
    public List<JsonObject> Access { get; } = [];
    public bool MayGiveAccess { get; set; } = true;
    /// <summary>How many more times Azure can't pull the image of an app.</summary>
    public int PullsRefused { get; set; }

    public string[] Active(string app) => [.. revisions[app].Where(row => row.Value).Select(row => row.Key)];
    public string? Serving(string app) => (string?)apps[app]["properties"]!["configuration"]!["ingress"]?["traffic"]?[0]?["revisionName"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = request.RequestUri!.AbsolutePath;
        if (path == Operation) return Json(new JsonObject { ["status"] = "Failed", ["error"] = new JsonObject { ["message"] = "No capacity." } });
        if (path == Result) return looks++ == 0 ? new(HttpStatusCode.Accepted) : new(HttpStatusCode.BadRequest) {
            Content = JsonContent.Create(new JsonObject { ["error"] = new JsonObject { ["message"] = "No capacity." } }) };
        if (path.Contains("/storageAccounts/") || path.Contains("/storages/")) return await StoreAsync(request, path, ct);
        if (path.Contains("/flexibleServers/")) return DatabaseServer is null ? new(HttpStatusCode.NotFound) : Json(new JsonObject { ["properties"] = new JsonObject { ["state"] = DatabaseServer } });
        if (path.EndsWith("/metrics", StringComparison.Ordinal))
        {
            await Task.Delay(Counting, ct);
            return Measure(Uri.UnescapeDataString(request.RequestUri.Query));
        }
        if (path.Contains("/registries/")) return await AdmitAsync(request, path, ct);
        if (path == "/identity") return Json(new JsonObject { ["properties"] = new JsonObject { ["principalId"] = "apps-principal" } });
        if (path.Contains("/jobs/")) return await WorkAsync(request, path[(path.IndexOf("/jobs/", StringComparison.Ordinal) + 6)..].Split('/'), ct);
        var parts = path[(path.IndexOf("/containerApps", StringComparison.Ordinal) + 14)..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var body = request.Content is null ? null : (await request.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        if (parts.Length == 0) return Json(new JsonObject { ["value"] = new JsonArray([.. apps.Values.Select(app => app.DeepClone())]) });
        var name = parts[0];
        if (body?["properties"]?["template"] is not null && PullsRefused > 0)
        {
            PullsRefused--;
            return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new JsonObject { ["error"] = new JsonObject
                { ["message"] = "Field 'template.containers.app.image' is invalid with details: 'GET https: UNAUTHORIZED: authentication required'" } }) };
        }
        if (request.Method == HttpMethod.Put)
        {
            Do("create " + name);
            body!["name"] = name;
            body["properties"]!["provisioningState"] = "Succeeded";
            apps[name] = body;
            revisions[name] = [];
            Revise(name);
            return Json(body);
        }
        if (!apps.TryGetValue(name, out var app)) return new(HttpStatusCode.NotFound);
        if (request.Method == HttpMethod.Delete)
        {
            Do("delete " + name);
            apps.Remove(name);
            return new(HttpStatusCode.Accepted);
        }
        if (request.Method == HttpMethod.Patch)
        {
            var configuration = body!["properties"]!["configuration"]!.AsObject();
            var change = configuration.TryGetPropertyValue("ingress", out var ingress) ? "traffic " + ((string?)ingress?["traffic"]![0]!["revisionName"] ?? name) : null;
            if (change is not null)
            {
                Do(change);
                if (change == Refused) return new(HttpStatusCode.Accepted) { Headers = {
                    { ByLocation ? "Location" : "Azure-AsyncOperation", "https://management.azure.com" + (ByLocation ? Result : Operation) } } };
            }
            var current = app["properties"]!["configuration"]!.AsObject();
            foreach (var (key, value) in configuration)
                if (value is JsonObject fields && current[key] is JsonObject known)
                    foreach (var (field, content) in fields) known[field] = content?.DeepClone();
                else current[key] = value?.DeepClone();
            if (Active(name).SelectMany(revision => needs[revision]).Except(Secrets(name)).Any()) throw new InvalidOperationException("A running revision lost its secret.");
            if (change is null && body["properties"]!["template"] is null && References(app["properties"]!["template"]!["containers"]![0]!).Except(Secrets(name)).Any())
                throw new InvalidOperationException("The last template lost its secret.");
            if (body["properties"]!["template"] is { } template)
            {
                app["properties"]!["template"] = template.DeepClone();
                Revise(name);
            }
            if (change is not null)
            {
                Moved?.Invoke(name);
                Done?.Invoke(change);
            }
            return Json(app);
        }
        if (parts.Length == 1)
        {
            Read?.Invoke(path);
            return Json(app);
        }
        if (parts.Length == 2)
        {
            // One revision per page.
            var page = int.TryParse(request.RequestUri.Query.Split("page=").ElementAtOrDefault(1), out var number) ? number : 0;
            var rows = new JsonObject { ["value"] = new JsonArray([.. revisions[name].Keys.Skip(page).Take(1).Select(revision => Revision(name, revision))]) };
            if (page + 1 < revisions[name].Count) rows["nextLink"] = $"https://management.azure.com{path}?page={page + 1}";
            return Json(rows);
        }
        if (request.Method == HttpMethod.Get) Look?.Invoke(path);
        if (!revisions[name].TryGetValue(parts[2], out var active)) return new(HttpStatusCode.NotFound);
        if (parts.Length == 3)
        {
            var row = Revision(name, parts[2]);
            if (warming.GetValueOrDefault(parts[2]) > 0) warming[parts[2]]--;
            return Json(row);
        }
        switch (parts[3])
        {
            case "activate": Do("start " + parts[2]); revisions[name][parts[2]] = true; warming[parts[2]] = Warmup; break;
            case "deactivate": Do("stop " + parts[2]); revisions[name][parts[2]] = false; break;
            case "replicas" when active:
                var container = images[parts[2]].Contains("broken")
                    ? new JsonObject { ["restartCount"] = 3, ["runningState"] = "Waiting", ["runningStateDetails"] = "Exit code 134." }
                    : new JsonObject { ["restartCount"] = images[parts[2]].Contains("restarted") ? 3 : 0, ["runningState"] = "Running", ["runningStateDetails"] = "Container started at: 12/25/2026 2:39:02 PM.", ["started"] = true, ["ready"] = !images[parts[2]].Contains("silent") };
                // Azure calls a revision healthy as soon as one of its copies is.
                var started = images[parts[2]].Contains("crowded") || images[parts[2]].Contains(seen.Add(parts[2]) ? "slow" : "waning") ? 1 : copies[parts[2]];
                if (images[parts[2]] is var program && (program.Contains("crashing") || program.Contains("settling") || program.Contains("replaced")))
                {
                    var glance = glances[parts[2]] = glances.GetValueOrDefault(parts[2]) + 1;
                    container["restartCount"] = program.Contains("crashing") ? (glance + 1) / 3 : program.Contains("replaced") ? 0 : Math.Min((glance + 1) / 3, 1);
                    if (glance % 3 == 1 && (program.Contains("crashing") || glance == 1))
                        (container["ready"], container["started"], container["runningState"], container["runningStateDetails"]) = (false, false, "Waiting", "CrashLoopBackOff: back-off 10s");
                }
                return Json(new JsonObject { ["value"] = new JsonArray([.. Enumerable.Range(0, copies[parts[2]]).Select(index =>
                {
                    var one = container.DeepClone();
                    if (index >= started) one["ready"] = false;
                    if (Restarts > 0) one["restartCount"] = Restarts;
                    return new JsonObject { ["name"] = $"{parts[2]}-{(images[parts[2]].Contains("replaced") && glances[parts[2]] > 1 ? "new-" : "")}{index}", ["properties"] = new JsonObject { ["containers"] = new JsonArray(one) } };
                })]) });
            default: return Json(new JsonObject { ["value"] = new JsonArray() });
        }
        Done?.Invoke($"{(parts[3] == "activate" ? "start" : "stop")} {parts[2]}");
        return new(HttpStatusCode.OK);
    }

    /// <summary>What Azure says about the PostgreSQL server of the environment. Null when it doesn't exist.</summary>
    public string? DatabaseServer { get; set; } = "Ready";
    /// <summary>What Azure Monitor counted in every minute, by revision and by category such as "5xx". Null when it doesn't answer.</summary>
    public Dictionary<(string Revision, string Category), int>? Requests { get; set; } = [];
    /// <summary>How long Azure Monitor thinks.</summary>
    public TimeSpan Counting { get; set; }
    /// <summary>What Azure Monitor says about the measurement itself.</summary>
    public string MeasureCode { get; set; } = "Success";
    /// <summary>The last question to Azure Monitor.</summary>
    public string? Measured { get; private set; }

    private HttpResponseMessage Measure(string query)
    {
        Measured = query;
        if (Requests is null) return new(HttpStatusCode.Forbidden);
        return Json(new JsonObject { ["value"] = new JsonArray(new JsonObject { ["errorCode"] = MeasureCode, ["timeseries"] = new JsonArray([.. Requests.Where(row => MeasureCode == "Success" && query.Contains($"revisionName eq '{row.Key.Revision}'")).Select(row => new JsonObject
        {
            ["metadatavalues"] = new JsonArray(Named("revisionname", row.Key.Revision), Named("statuscodecategory", row.Key.Category)),
            // Azure leaves out the total of a minute without requests.
            ["data"] = new JsonArray(new JsonObject { ["total"] = (double)row.Value }, new JsonObject { ["timeStamp"] = "2026-12-26T10:20:00Z" }, new JsonObject { ["total"] = (double)row.Value })
        })]) }) });

        static JsonObject Named(string name, string value) => new() { ["name"] = new JsonObject { ["value"] = name }, ["value"] = value };
    }

    private async Task<HttpResponseMessage> AdmitAsync(HttpRequestMessage request, string path, CancellationToken ct)
    {
        if (Registry is null) return new(HttpStatusCode.NotFound);
        if (path.EndsWith("/registries/shop", StringComparison.Ordinal)) return Json(new JsonObject { ["properties"] = new JsonObject { ["roleAssignmentMode"] = Registry, ["loginServer"] = "shop.azurecr.io" } });
        if (request.Method != HttpMethod.Put) return Json(new JsonObject { ["value"] = new JsonArray([.. Access.Select(row => row.DeepClone())]) });
        if (!MayGiveAccess) return new(HttpStatusCode.Forbidden);
        var given = (await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!;
        given["properties"]!["createdOn"] = DateTimeOffset.UtcNow;
        Access.Add(given);
        return Json(given);
    }

    private async Task<HttpResponseMessage> WorkAsync(HttpRequestMessage request, string[] parts, CancellationToken ct)
    {
        var name = parts[0];
        if (request.Method == HttpMethod.Put)
        {
            Job = await request.Content!.ReadFromJsonAsync<JsonObject>(ct);
            Jobs[name] = 0;
        }
        if (!Jobs.ContainsKey(name)) return new(HttpStatusCode.NotFound);
        if (request.Method == HttpMethod.Delete) Jobs.Remove(name);
        else if (parts.ElementAtOrDefault(1) == "start") Do("databases");
        else if (parts.ElementAtOrDefault(1) == "executions")
            // Not listed at first, then running, then done.
            return Json(new JsonObject { ["value"] = Jobs[name]++ is var look && look == 0 ? new JsonArray() : new JsonArray(new JsonObject
                { ["properties"] = new JsonObject { ["status"] = look == 1 ? "Running" : JobResult } }) });
        return Json(new JsonObject { ["properties"] = new JsonObject { ["provisioningState"] = "Succeeded" } });
    }

    private async Task<HttpResponseMessage> StoreAsync(HttpRequestMessage request, string path, CancellationToken ct)
    {
        var name = path.Split('/')[^1];
        if (name == "listKeys") return Json(new JsonObject { ["keys"] = new JsonArray(new JsonObject { ["value"] = "storage-key" }) });
        if (path.Contains("/storages/"))
        {
            var file = (await request.Content!.ReadFromJsonAsync<JsonObject>(ct))!["properties"]!["azureFile"]!;
            Do("connect " + (string?)file["shareName"]);
            Connected[name] = (string)file["accountKey"]!;
            return Json([]);
        }
        var snapshots = request.RequestUri!.Query.Contains("$expand=snapshots");
        // Like Azure, the list only has metadata when the request asks for it.
        var metadata = request.RequestUri.Query.Contains("$expand=snapshots,metadata");
        if (name == "shares")
            return Json(new JsonObject { ["value"] = new JsonArray([.. Shares.SelectMany(share => share.Value.Select(time => new JsonObject
                { ["name"] = share.Key, ["properties"] = new JsonObject { ["snapshotTime"] = time, ["metadata"] = metadata ? new JsonObject { ["packboat"] = "update" } : null } })
                .Append(new JsonObject { ["name"] = share.Key, ["properties"] = new JsonObject() }))]) });
        if (request.Method == HttpMethod.Delete)
        {
            // Without the header, Azure deletes the share itself.
            if (request.Headers.TryGetValues("x-ms-snapshot", out var time)) Shares[name].Remove(time.Single());
            else Shares.Remove(name);
            return new(HttpStatusCode.OK);
        }
        if (request.Method == HttpMethod.Put && snapshots)
        {
            Do("snapshot " + name);
            Shares[name].Add(DateTime.UnixEpoch.AddDays(Log.Count).ToString("O"));
        }
        else if (request.Method == HttpMethod.Put) Shares.Add(name, []);
        return Shares.ContainsKey(name) ? Json([]) : new(HttpStatusCode.NotFound);
    }

    /// <summary>How often Azure restarted every copy.</summary>
    public int Restarts { get; set; }

    /// <summary>A revision that ran starts to crash.</summary>
    public void Break(string revision) => images[revision] = "docker.io/library/broken@sha256:0";
    public void Silence(string revision) => images[revision] = "docker.io/library/silent@sha256:0";
    public void Repair(string revision) => images[revision] = "docker.io/library/ok@sha256:0";
    public void Forget(string app) => apps.Remove(app);
    public void Stop(string revision) => revisions.Values.Single(app => app.ContainsKey(revision))[revision] = false;
    public bool IsHealthy(string revision) =>
        (string?)Revision(revisions.Single(app => app.Value.ContainsKey(revision)).Key, revision)["properties"]!["healthState"] == "Healthy";

    /// <summary>This app is only healthy while the other one sends its callers to a healthy version.</summary>
    public (string App, string Provider)? Needs { get; set; }

    /// <summary>Services that start again need this many looks before they are healthy.</summary>
    public int Warmup { get; set; }

    /// <summary>What happens when somebody changes the image in the Azure portal.</summary>
    public void EditInPortal(string app)
    {
        apps[app]["properties"]!["template"]!.AsObject().Remove("revisionSuffix");
        Revise(app);
    }

    private void Do(string change)
    {
        Before?.Invoke(change);
        Log.Add(change);
    }

    private void Revise(string app)
    {
        var properties = apps[app]["properties"]!;
        var revision = $"{app}--{(string?)properties["template"]!["revisionSuffix"] ?? "0000001"}";
        Do("start " + revision);
        revisions[app][revision] = true;
        var container = properties["template"]!["containers"]![0]!;
        images[revision] = (string)container["image"]!;
        copies[revision] = (int)properties["template"]!["scale"]!["minReplicas"]!;
        volumes[revision] = container["volumeMounts"] is null ? null : (string)properties["template"]!["volumes"]![0]!["storageName"]!;
        needs[revision] = [.. References(container)];
        properties["latestRevisionName"] = revision;
    }

    private JsonObject Revision(string app, string revision)
    {
        var active = revisions[app][revision];
        var host = images[revision].Split('/')[0];
        var known = !host.EndsWith(".azurecr.io", StringComparison.Ordinal) ||
            apps[app]["properties"]!["configuration"]!["registries"]!.AsArray().Any(registry => (string?)registry!["server"] == host);
        var folder = (string?)volumes[revision];
        var healthy = active && (Needs?.App != app || IsHealthy(Serving(Needs.Value.Provider)!)) && warming.GetValueOrDefault(revision) == 0 && known && (folder is null || Connected.ContainsKey(folder)) && !needs[revision].Except(Secrets(app)).Any() && !images[revision].Contains("broken") && !images[revision].Contains("silent") && !images[revision].Contains("restarted");
        return new()
        {
            ["name"] = revision,
            ["properties"] = new JsonObject
            {
                ["template"] = new JsonObject { ["containers"] = new JsonArray(new JsonObject { ["image"] = images[revision],
                    ["env"] = new JsonArray([.. needs[revision].Select(secret => new JsonObject { ["name"] = "KEY", ["secretRef"] = secret })]) }) },
                ["active"] = active, ["provisioningState"] = healthy ? "Provisioned" : "Provisioning",
                ["healthState"] = healthy ? "Healthy" : "None", ["runningState"] = healthy ? "RunningAtMaxScale" : active ? "Processing" : "Stopped"
            }
        };
    }

    private static IEnumerable<string> References(JsonNode container) =>
        container["env"]!.AsArray().Select(row => (string?)row!["secretRef"]).OfType<string>();

    private IEnumerable<string> Secrets(string app) =>
        apps[app]["properties"]!["configuration"]!["secrets"]!.AsArray().Select(secret => (string)secret!["name"]!);

    /// <summary>Whether Azure could restart everything that runs now.</summary>
    public bool Healthy(string app) => Active(app).All(revision => (string?)Revision(app, revision)["properties"]!["healthState"] == "Healthy");

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body.DeepClone()) };
}
