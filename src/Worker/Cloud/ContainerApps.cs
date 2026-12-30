using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>The Container Apps calls that a rollout needs. A change returns when Azure is done with it.</summary>
internal sealed class ContainerApps(AzureManagement azure, AzureCloudScope scope)
{
    private string Apps => $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.App/containerApps";

    private static string Url(string path) => AzureManagement.Url(path, Version);
    private const string Version = "2025-01-01";
    /// <summary>The name of the only container in every app.</summary>
    public const string Container = "app";

    public Task<JsonObject?> FindAsync(string app, CancellationToken ct) => azure.ReadAsync($"{Apps}/{app}", Version, ct);

    /// <summary>Every app in the resource group.</summary>
    public Task<IReadOnlyList<JsonObject>> ListAsync(CancellationToken ct) => azure.PagesAsync(Apps, Version, ct);

    /// <returns>Why Azure could not finish what it had accepted, or null.</returns>
    public Task<string?> PutAsync(string app, JsonObject body, CancellationToken ct) => ChangeAsync(HttpMethod.Put, app, body, $"create {app}", ct);

    /// <summary>Changes only the given properties. Azure keeps the others. The same properties can be sent again.</summary>
    /// <returns>Why Azure could not finish what it had accepted, or null.</returns>
    public Task<string?> PatchAsync(string app, JsonObject properties, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Patch, app, new() { ["location"] = scope.Location, ["properties"] = properties.DeepClone() }, $"change {app}", ct);

    public async Task DeleteAsync(string app, CancellationToken ct)
    {
        using var response = await azure.SendAsync(HttpMethod.Delete, Url($"{Apps}/{app}"), null, ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await AzureManagement.RequireAsync(response, $"remove {app}", ct);
        while (await FindAsync(app, ct) is not null) await Task.Delay(azure.Interval, ct);
    }

    public Task<JsonObject?> RevisionAsync(string app, string revision, CancellationToken ct) => azure.ReadAsync($"{Apps}/{app}/revisions/{revision}", Version, ct);

    public Task<IReadOnlyList<JsonObject>> RevisionsAsync(string app, CancellationToken ct) => azure.PagesAsync($"{Apps}/{app}/revisions", Version, ct);

    /// <summary>The copies of a revision. A crashing container shows only here: Azure keeps the revision in "Processing" meanwhile.</summary>
    public async Task<ContainerAppCopy[]> CopiesAsync(string app, string revision, CancellationToken ct) =>
        [.. ((await azure.ReadAsync($"{Apps}/{app}/revisions/{revision}/replicas", Version, ct))?["value"]?.AsArray().OfType<JsonObject>() ?? []).Select(ContainerAppCopy.From)];

    /// <summary>
    /// What a revision answered to visitors and to other services over HTTP. The last two minutes don't count,
    /// because Azure Monitor has no numbers for them yet. It can take four minutes until the count of a minute is complete.
    /// </summary>
    public async Task<RequestCount> RequestsAsync(string app, string revision, DateTimeOffset now, CancellationToken ct)
    {
        var until = now.AddMinutes(-2);
        var query = "&metricnames=Requests&aggregation=Total&interval=PT1M" +
            string.Create(CultureInfo.InvariantCulture, $"&timespan={until - RequestCount.Window:yyyy-MM-ddTHH:mm:00Z}/{until:yyyy-MM-ddTHH:mm:00Z}") +
            "&$filter=" + Uri.EscapeDataString($"revisionName eq '{revision}' and statusCodeCategory eq '*'");
        using var response = await azure.SendAsync(HttpMethod.Get, AzureManagement.Url($"{Apps}/{app}/providers/Microsoft.Insights/metrics", "2024-02-01") + query, null, ct);
        await AzureManagement.RequireAsync(response, "read the number of requests", ct);
        var (total, failed) = (0L, 0L);
        var metric = (await response.Content.ReadFromJsonAsync<JsonObject>(ct))?["value"]?.AsArray().FirstOrDefault();
        // A failed measurement also comes with HTTP 200, and without numbers.
        if ((string?)metric?["errorCode"] is { } error and not "Success") throw new CloudOperationException($"Azure Monitor could not count the requests ({error}). {(string?)metric["errorMessage"]}");
        foreach (var series in metric?["timeseries"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var count = (long)(series["data"]?.AsArray().Sum(minute => (double?)minute?["total"]) ?? 0);
            var category = series["metadatavalues"]?.AsArray().FirstOrDefault(value => "statusCodeCategory".Equals((string?)value?["name"]?["value"], StringComparison.OrdinalIgnoreCase));
            total += count;
            if (((string?)category?["value"])?.StartsWith('5') == true) failed += count;
        }
        return new(total, failed);
    }

    /// <summary>Where Azure tells what it does with an app. Null until the app exists.</summary>
    public async Task<Uri?> EventStreamAsync(string app, CancellationToken ct)
    {
        if ((string?)(await FindAsync(app, ct))?["properties"]?["eventStreamEndpoint"] is not { Length: > 0 } link) return null;
        // The address comes from a response, and the request carries a token.
        return Uri.TryCreate(link, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.Host.EndsWith(".azurecontainerapps.dev", StringComparison.OrdinalIgnoreCase)
            ? address : throw new InvalidDataException("Azure returned an unexpected link.");
    }

    /// <summary>Where Azure gives what one copy prints. This is on the same server as the events.</summary>
    public Uri ConsoleStream(Uri events, string app, string revision, string copy) =>
        new(events, $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/containerApps/{app}/revisions/{revision}/replicas/{copy}/containers/{Container}/logstream");

    /// <summary>A token that only opens the streams of this app.</summary>
    public async Task<string> StreamTokenAsync(string app, CancellationToken ct)
    {
        using var response = await azure.SendAsync(HttpMethod.Post, Url($"{Apps}/{app}/getAuthToken"), null, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(null, null, response.StatusCode);
        return (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(ct))?["properties"]?["token"] ?? throw new InvalidDataException("Azure returned no token.");
    }

    public async Task SetActiveAsync(string app, string revision, bool active, CancellationToken ct)
    {
        using var response = await azure.SendAsync(HttpMethod.Post, Url($"{Apps}/{app}/revisions/{revision}/{(active ? "activate" : "deactivate")}"), null, ct);
        await AzureManagement.RequireAsync(response, $"{(active ? "start" : "stop")} {revision}", ct);
    }

    private async Task<string?> ChangeAsync(HttpMethod method, string app, JsonObject body, string action, CancellationToken ct)
    {
        using var response = await azure.SendAsync(method, Url($"{Apps}/{app}"), body, ct);
        await AzureManagement.RequireAsync(response, action, ct);
        var problem = await azure.FinishAsync(response, action, ct);
        while (true)
        {
            var found = await FindAsync(app, ct);
            // Azure doesn't always keep an app that it could not create.
            if (found is null && problem is not null) return problem;
            var state = (string?)found?["properties"]?["provisioningState"];
            if (state == "Succeeded") return problem;
            if (state is "Failed" or "Canceled") return problem ?? "Azure did not finish the change.";
            await Task.Delay(azure.Interval, ct);
        }
    }
}

/// <param name="Started">Its program runs, whether it accepts visitors or not.</param>
/// <param name="Restarts">Azure forgets these when it replaces the copy.</param>
/// <param name="Problem">Why a container doesn't run. The details of one that runs only say when it started.</param>
internal sealed record ContainerAppCopy(string Name, bool Ready, bool Started, int Restarts, string? Problem)
{
    /// <summary>It stopped, and Azure waits before it starts it again.</summary>
    public bool Crashes => Problem?.Contains("CrashLoopBackOff", StringComparison.Ordinal) == true;

    public static ContainerAppCopy From(JsonObject replica)
    {
        var containers = replica["properties"]?["containers"]?.AsArray() ?? [];
        bool All(string property) => containers.Count > 0 && containers.All(container => (bool?)container?[property] == true);
        return new((string?)replica["name"] ?? "", All("ready"), All("started"), containers.Max(container => (int?)container?["restartCount"]) ?? 0,
            containers.Where(container => (string?)container?["runningState"] != "Running").Select(container => (string?)container?["runningStateDetails"])
                .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text)));
    }
}
