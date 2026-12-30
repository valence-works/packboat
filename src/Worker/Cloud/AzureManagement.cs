using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;

namespace Nuplane.Portal.Worker;

/// <summary>Calls Azure Resource Manager as one cloud connection. It repeats a call that Azure was too busy for.</summary>
/// <param name="interval">How long to wait before asking again.</param>
/// <param name="attempts">How often to ask at most.</param>
internal sealed class AzureManagement(HttpClient http, TokenCredential credential, TimeSpan interval, int attempts = 5)
{
    private static readonly TokenRequestContext Arm = new(["https://management.azure.com/.default"]);
    public TimeSpan Interval => interval;
    public static string Url(string path, string version) => $"https://management.azure.com{path}?api-version={version}";

    /// <returns>The resource, or null when it doesn't exist.</returns>
    public async Task<JsonObject?> ReadAsync(string path, string version, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, Url(path, version), null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        await RequireAsync(response, "read the resources", ct);
        return await response.Content.ReadFromJsonAsync<JsonObject>(ct);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, JsonObject? body, CancellationToken ct, params (string Name, string Value)[] headers)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await credential.GetTokenAsync(Arm, ct)).Token);
            foreach (var (name, value) in headers) request.Headers.Add(name, value);
            // JsonContent sends no length, and Application Insights then reads an empty body.
            if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            HttpResponseMessage response;
            try { response = await http.SendAsync(request, ct); }
            // The client also cancels a request that takes too long.
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (attempt >= attempts) throw new CloudOperationException("Azure did not answer.");
                await Task.Delay(Interval, ct);
                continue;
            }
            // Every call here can be repeated. A conflict means that Azure is still busy with an earlier change of the same app.
            var again = response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
            if (!again || attempt >= attempts) return response;
            response.Dispose();
            await Task.Delay(Interval * attempt, ct);
        }
    }

    public static async Task RequireAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var reason = await ReasonAsync(response, ct);
        throw new CloudOperationException($"Azure refused to {action} (HTTP {(int)response.StatusCode}).{(reason is { Length: > 0 } ? $" {reason}" : "")}");
    }

    /// <summary>Follows a change that Azure accepted until it is done.</summary>
    /// <returns>Why Azure could not finish it, or null.</returns>
    public async Task<string?> FinishAsync(HttpResponseMessage response, string action, CancellationToken ct)
    {
        const string Unfinished = "Azure did not finish the change.";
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
                if (status == "Succeeded") return null;
                if (status is "Failed" or "Canceled") return Message(operation) ?? Unfinished;
                await Task.Delay(Interval, ct);
            }
        }
        if (response.Headers.Location is not { } location) return null;
        RequireAzure(location.OriginalString);
        while (true)
        {
            using var answer = await SendAsync(HttpMethod.Get, location.OriginalString, null, ct);
            if (answer.StatusCode == HttpStatusCode.Accepted)
            {
                await Task.Delay(Interval, ct);
                continue;
            }
            // Azure forgets a finished operation after a while. The resource itself then tells how it ended.
            return answer.IsSuccessStatusCode || answer.StatusCode == HttpStatusCode.NotFound ? null : await ReasonAsync(answer, ct) ?? Unfinished;
        }
    }

    private static async Task<string?> ReasonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try { return Message(await response.Content.ReadFromJsonAsync<JsonObject>(ct)); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>The link comes from a response, and the request carries a token.</summary>
    public static void RequireAzure(string link)
    {
        if (!link.StartsWith("https://management.azure.com/", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Azure returned an unexpected link.");
    }

    public static string? Message(JsonObject? answer) => (string?)answer?["error"]?["message"];

    /// <summary>Every row of a list. Azure returns them in pages.</summary>
    public async Task<IReadOnlyList<JsonObject>> PagesAsync(string path, string version, CancellationToken ct, string query = "")
    {
        var rows = new List<JsonObject>();
        for (var next = Url(path, version) + query; next is not null;)
        {
            RequireAzure(next);
            using var response = await SendAsync(HttpMethod.Get, next, null, ct);
            await RequireAsync(response, "list the resources", ct);
            var page = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
            rows.AddRange(page?["value"]?.AsArray().OfType<JsonObject>() ?? []);
            next = (string?)page?["nextLink"];
        }
        return rows;
    }
}
