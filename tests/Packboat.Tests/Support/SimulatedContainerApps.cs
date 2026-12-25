using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Packboat.Tests.Support;

/// <summary>
/// The part of Azure Container Apps that a rollout depends on: a change of the template starts a revision beside the others, and
/// traffic moves only when asked. An image whose name contains "broken" keeps crashing, and "silent" never answers its check.
/// </summary>
internal sealed class SimulatedContainerApps : HttpMessageHandler
{
    private readonly Dictionary<string, JsonObject> apps = [];
    private readonly Dictionary<string, SortedDictionary<string, bool>> revisions = [];
    private readonly Dictionary<string, string> images = [];

    /// <summary>Every change in order, such as "start web--pb-1" or "traffic web--pb-1".</summary>
    public List<string> Log { get; } = [];
    /// <summary>Throws before a change is made. Used to stop a worker or to refuse one call.</summary>
    public Action<string>? Before { get; set; }
    public IReadOnlyDictionary<string, JsonObject> Apps => apps;

    public string[] Active(string app) => [.. revisions[app].Where(row => row.Value).Select(row => row.Key)];
    public string? Serving(string app) => (string?)apps[app]["properties"]!["configuration"]!["ingress"]?["traffic"]?[0]?["revisionName"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = request.RequestUri!.AbsolutePath;
        var parts = path[(path.IndexOf("/containerApps", StringComparison.Ordinal) + 14)..].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var body = request.Content is null ? null : (await request.Content.ReadFromJsonAsync<JsonObject>(ct))!;
        if (parts.Length == 0) return Json(new JsonObject { ["value"] = new JsonArray([.. apps.Values.Select(app => app.DeepClone())]) });
        var name = parts[0];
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
            if (configuration["ingress"] is { } ingress) Do("traffic " + (string?)ingress["traffic"]![0]!["revisionName"]);
            foreach (var (key, value) in configuration) app["properties"]!["configuration"]![key] = value?.DeepClone();
            if (body["properties"]!["template"] is { } template)
            {
                app["properties"]!["template"] = template.DeepClone();
                Revise(name);
            }
            return Json(app);
        }
        if (parts.Length == 1) return Json(app);
        if (parts.Length == 2)
            return Json(new JsonObject { ["value"] = new JsonArray([.. revisions[name].Keys.Select(revision => Revision(name, revision))]) });
        if (!revisions[name].TryGetValue(parts[2], out var active)) return new(HttpStatusCode.NotFound);
        if (parts.Length == 3) return Json(Revision(name, parts[2]));
        switch (parts[3])
        {
            case "activate": Do("start " + parts[2]); revisions[name][parts[2]] = true; break;
            case "deactivate": Do("stop " + parts[2]); revisions[name][parts[2]] = false; break;
            case "replicas" when active && images[parts[2]].Contains("broken"):
                return Json(new JsonObject { ["value"] = new JsonArray(new JsonObject { ["properties"] = new JsonObject {
                    ["containers"] = new JsonArray(new JsonObject { ["restartCount"] = 3, ["runningStateDetails"] = "Exit code 134." }) } }) });
            default: return Json(new JsonObject { ["value"] = new JsonArray() });
        }
        return new(HttpStatusCode.OK);
    }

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
        images[revision] = (string)properties["template"]!["containers"]![0]!["image"]!;
        properties["latestRevisionName"] = revision;
    }

    private JsonObject Revision(string app, string revision)
    {
        var active = revisions[app][revision];
        var healthy = active && !images[revision].Contains("broken") && !images[revision].Contains("silent");
        return new()
        {
            ["name"] = revision,
            ["properties"] = new JsonObject
            {
                ["active"] = active, ["provisioningState"] = healthy ? "Provisioned" : "Provisioning",
                ["healthState"] = healthy ? "Healthy" : "None", ["runningState"] = healthy ? "RunningAtMaxScale" : active ? "Processing" : "Stopped"
            }
        };
    }

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body.DeepClone()) };
}
