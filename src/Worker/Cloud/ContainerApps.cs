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

    public Task<JsonObject?> FindAsync(string app, CancellationToken ct) => azure.ReadAsync($"{Apps}/{app}", Version, ct);

    /// <summary>Every app in the resource group.</summary>
    public Task<IReadOnlyList<JsonObject>> ListAsync(CancellationToken ct) => azure.PagesAsync(Apps, Version, ct);

    /// <returns>Why Azure could not finish what it had accepted, or null.</returns>
    public Task<string?> PutAsync(string app, JsonObject body, CancellationToken ct) => ChangeAsync(HttpMethod.Put, app, body, $"create {app}", ct);

    /// <summary>Changes only the given properties. Azure keeps the others.</summary>
    /// <returns>Why Azure could not finish what it had accepted, or null.</returns>
    public Task<string?> PatchAsync(string app, JsonObject properties, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Patch, app, new() { ["location"] = scope.Location, ["properties"] = properties }, $"change {app}", ct);

    public async Task DeleteAsync(string app, CancellationToken ct)
    {
        using var response = await azure.SendAsync(HttpMethod.Delete, Url($"{Apps}/{app}"), null, ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await AzureManagement.RequireAsync(response, $"remove {app}", ct);
        while (await FindAsync(app, ct) is not null) await Task.Delay(azure.Interval, ct);
    }

    public Task<JsonObject?> RevisionAsync(string app, string revision, CancellationToken ct) => azure.ReadAsync($"{Apps}/{app}/revisions/{revision}", Version, ct);

    public Task<IReadOnlyList<JsonObject>> RevisionsAsync(string app, CancellationToken ct) => azure.PagesAsync($"{Apps}/{app}/revisions", Version, ct);

    public async Task<IReadOnlyList<JsonObject>> ReplicasAsync(string app, string revision, CancellationToken ct) =>
        [.. (await azure.ReadAsync($"{Apps}/{app}/revisions/{revision}/replicas", Version, ct))?["value"]?.AsArray().OfType<JsonObject>() ?? []];

    public async Task SetActiveAsync(string app, string revision, bool active, CancellationToken ct)
    {
        using var response = await azure.SendAsync(HttpMethod.Post, Url($"{Apps}/{app}/revisions/{revision}/{(active ? "activate" : "deactivate")}"), null, ct);
        await AzureManagement.RequireAsync(response, $"{(active ? "start" : "stop")} {revision}", ct);
    }

    private async Task<string?> ChangeAsync(HttpMethod method, string app, JsonObject body, string action, CancellationToken ct)
    {
        using var response = await azure.SendAsync(method, Url($"{Apps}/{app}"), body, ct);
        await AzureManagement.RequireAsync(response, action, ct);
        string? problem = null;
        // Azure sends one of these two, or none when it is done at once.
        if (response.Headers.TryGetValues("Azure-AsyncOperation", out var links) && links.First() is { } link)
        {
            AzureManagement.RequireAzure(link);
            while (true)
            {
                using var answer = await azure.SendAsync(HttpMethod.Get, link, null, ct);
                await AzureManagement.RequireAsync(answer, action, ct);
                var operation = await answer.Content.ReadFromJsonAsync<JsonObject>(ct);
                var status = (string?)operation?["status"];
                if (status == "Succeeded") break;
                if (status is "Failed" or "Canceled")
                {
                    problem = AzureManagement.Message(operation) ?? "Azure did not finish the change.";
                    break;
                }
                await Task.Delay(azure.Interval, ct);
            }
        }
        else if (response.Headers.Location is { } location)
        {
            AzureManagement.RequireAzure(location.OriginalString);
            while (true)
            {
                using var answer = await azure.SendAsync(HttpMethod.Get, location.OriginalString, null, ct);
                if (answer.StatusCode == HttpStatusCode.Accepted)
                {
                    await Task.Delay(azure.Interval, ct);
                    continue;
                }
                // Azure forgets a finished operation after a while. The app itself then tells how it ended.
                if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.NotFound) problem = await AzureManagement.ReasonAsync(answer, ct) ?? "Azure did not finish the change.";
                break;
            }
        }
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
