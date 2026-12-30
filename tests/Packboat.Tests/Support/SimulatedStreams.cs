using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace Packboat.Tests.Support;

/// <summary>The part of Azure that says what happens to an app and what its only copy prints. Everything else about an app is in <see cref="SimulatedContainerApps"/>.</summary>
internal sealed class SimulatedStreams : HttpMessageHandler
{
    /// <summary>One JSON text per line, by app or by copy. A connection ends after the last line.</summary>
    public Dictionary<string, string[]> Lines { get; } = [];
    public string Server { get; set; } = "https://westeurope.azurecontainerapps.dev";
    /// <summary>What somebody read, with which token.</summary>
    public ConcurrentQueue<(Uri Address, string? Token)> Read { get; } = [];
    /// <summary>What somebody asked the management API, which allows only a limited number of questions.</summary>
    public ConcurrentQueue<string> Asked { get; } = [];
    /// <summary>What Azure answers instead of a token.</summary>
    public HttpStatusCode? Refuses { get; set; }
    /// <summary>How often a token works. After that, Azure wants another one.</summary>
    public int? Expires { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var parts = request.RequestUri!.AbsolutePath.Split('/');
        if (request.RequestUri.Host == "management.azure.com")
        {
            Asked.Enqueue(parts[^1]);
            return Task.FromResult(parts[^1] switch
            {
                "getAuthToken" => Refuses is { } status ? new(status) : Json(new() { ["properties"] = new JsonObject { ["token"] = Expires is null ? "stream-token" : Guid.NewGuid().ToString() } }),
                "replicas" => Json(new() { ["value"] = new JsonArray(new JsonObject { ["name"] = parts[^2] + "-0" }) }),
                _ => Json(new() { ["properties"] = new JsonObject { ["eventStreamEndpoint"] = $"{Server}/subscriptions/1/resourceGroups/packboat-test/containerApps/{parts[^1]}/eventstream" } })
            });
        }
        var token = request.Headers.Authorization?.Parameter;
        Read.Enqueue((request.RequestUri, token));
        if (Read.Count(read => read.Token == token) > Expires) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        return Task.FromResult(Lines.TryGetValue(parts[^1] == "eventstream" ? parts[^2] : parts[^4], out var lines)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(string.Join('\n', lines)) } : new(HttpStatusCode.NotFound));
    }

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
