using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>The Container Apps calls that a rollout needs. A change returns when Azure is done with it.</summary>
internal sealed class ContainerApps(HttpClient http, AzureCloudScope scope, TokenCredential credential, TimeSpan interval)
{
    private static readonly TokenRequestContext Arm = new(["https://management.azure.com/.default"]);
    private string Apps => $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.App/containerApps";

    public Task<JsonObject?> FindAsync(string app, CancellationToken ct) => ReadAsync($"{Apps}/{app}", ct);

    /// <summary>Every app in the resource group. Azure returns them in pages.</summary>
    public async Task<IReadOnlyList<JsonObject>> ListAsync(CancellationToken ct)
    {
        var apps = new List<JsonObject>();
        for (var next = $"https://management.azure.com{Apps}?{Version}"; next is not null;)
        {
            RequireAzure(next);
            using var response = await SendAsync(HttpMethod.Get, next, null, ct);
            await RequireAsync(response, "list the Container Apps", ct);
            var page = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
            apps.AddRange(page?["value"]?.AsArray().OfType<JsonObject>() ?? []);
            next = (string?)page?["nextLink"];
        }
        return apps;
    }

    /// <returns>Why Azure could not finish what it had accepted, or null.</returns>
    public Task<string?> PutAsync(string app, JsonObject body, CancellationToken ct) => ChangeAsync(HttpMethod.Put, app, body, $"create {app}", ct);

    /// <summary>Changes only the given properties. Azure keeps the others.</summary>
    /// <returns>Why Azure could not finish what it had accepted, or null.</returns>
    public Task<string?> PatchAsync(string app, JsonObject properties, CancellationToken ct) =>
        ChangeAsync(HttpMethod.Patch, app, new() { ["location"] = scope.Location, ["properties"] = properties }, $"change {app}", ct);

    public async Task DeleteAsync(string app, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, Url($"{Apps}/{app}"), null, ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await RequireAsync(response, $"remove {app}", ct);
        while (await FindAsync(app, ct) is not null) await Task.Delay(interval, ct);
    }

    public Task<JsonObject?> RevisionAsync(string app, string revision, CancellationToken ct) => ReadAsync($"{Apps}/{app}/revisions/{revision}", ct);

    public async Task<IReadOnlyList<JsonObject>> RevisionsAsync(string app, CancellationToken ct) =>
        [.. (await ReadAsync($"{Apps}/{app}/revisions", ct))?["value"]?.AsArray().OfType<JsonObject>() ?? []];

    public async Task<IReadOnlyList<JsonObject>> ReplicasAsync(string app, string revision, CancellationToken ct) =>
        [.. (await ReadAsync($"{Apps}/{app}/revisions/{revision}/replicas", ct))?["value"]?.AsArray().OfType<JsonObject>() ?? []];

    public async Task SetActiveAsync(string app, string revision, bool active, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, Url($"{Apps}/{app}/revisions/{revision}/{(active ? "activate" : "deactivate")}"), null, ct);
        await RequireAsync(response, $"{(active ? "start" : "stop")} {revision}", ct);
    }

    private async Task<string?> ChangeAsync(HttpMethod method, string app, JsonObject body, string action, CancellationToken ct)
    {
        using var response = await SendAsync(method, Url($"{Apps}/{app}"), body, ct);
        await RequireAsync(response, action, ct);
        string? problem = null;
        // Azure sends one of these two, or none when it is done at once.
        if (response.Headers.TryGetValues("Azure-AsyncOperation", out var links) && links.First() is { } link)
        {
            RequireAzure(link);
            while (true)
            {
                using var answer = await SendAsync(HttpMethod.Get, link, null, ct);
                await RequireAsync(answer, action, ct);
                var operation = await answer.Content.ReadFromJsonAsync<JsonObject>(ct);
                var status = (string?)operation?["status"];
                if (status == "Succeeded") break;
                if (status is "Failed" or "Canceled")
                {
                    problem = Message(operation) ?? "Azure did not finish the change.";
                    break;
                }
                await Task.Delay(interval, ct);
            }
        }
        else if (response.Headers.Location is { } location)
        {
            RequireAzure(location.OriginalString);
            while (true)
            {
                using var answer = await SendAsync(HttpMethod.Get, location.OriginalString, null, ct);
                if (answer.StatusCode == HttpStatusCode.Accepted)
                {
                    await Task.Delay(interval, ct);
                    continue;
                }
                // Azure forgets a finished operation after a while. The app itself then tells how it ended.
                if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.NotFound) problem = await ReasonAsync(answer, ct) ?? "Azure did not finish the change.";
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
            await Task.Delay(interval, ct);
        }
    }

    private async Task<JsonObject?> ReadAsync(string path, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, Url(path), null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await RequireAsync(response, "read the Container Apps", ct);
        return await response.Content.ReadFromJsonAsync<JsonObject>(ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await credential.GetTokenAsync(Arm, ct)).Token);
            if (body is not null) request.Content = JsonContent.Create(body);
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, ct); }
            // The client also cancels a request that takes too long.
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (attempt >= 5) throw new CloudOperationException("Azure did not answer.");
                await Task.Delay(interval, ct);
                continue;
            }
            // Every call here can be repeated. A conflict means that Azure is still busy with an earlier change of the same app.
            var again = response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!again || attempt >= 5) return response;
            response.Dispose();
            await Task.Delay(interval * attempt, ct);
        }
    }

    private static async Task RequireAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var reason = await ReasonAsync(response, ct);
        throw new CloudOperationException($"Azure refused to {action} (HTTP {(int)response.StatusCode}).{(reason is { Length: > 0 } ? $" {reason}" : "")}");
    }

    private static async Task<string?> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try { return Message(await response.Content.ReadFromJsonAsync<JsonObject>(ct)); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>The link comes from a response, and the request carries a token.</summary>
    private static void RequireAzure(string link)
    {
        if (!link.StartsWith("https://management.azure.com/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Azure returned an unexpected link.");
    }

    private static string? Message(JsonObject? answer) => (string?)answer?["error"]?["message"];

    private const string Version = "api-version=2025-01-01";
    private static string Url(string path) => $"https://management.azure.com{path}?{Version}";
}
