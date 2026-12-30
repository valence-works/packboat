using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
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
    /// <summary>A connection breaks after the last line instead of ending.</summary>
    public bool Breaks { get; set; }
    /// <summary>Whether the program of every copy started.</summary>
    public bool Started { get; set; } = true;
    /// <summary>What Azure answers to a question that ends with this, such as "replicas" or "logstream".</summary>
    public Dictionary<string, HttpStatusCode> Fails { get; } = [];
    /// <summary>How often a token works. After that, Azure wants another one.</summary>
    public int? Expires { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var parts = request.RequestUri!.AbsolutePath.Split('/');
        var fails = Fails.TryGetValue(parts[^1], out var failure);
        if (request.RequestUri.Host == "management.azure.com")
        {
            Asked.Enqueue(parts[^1]);
            if (fails) return Task.FromResult(new HttpResponseMessage(failure));
            return Task.FromResult(parts[^1] switch
            {
                "getAuthToken" => Json(new() { ["properties"] = new JsonObject { ["token"] = Expires is null ? "stream-token" : Guid.NewGuid().ToString() } }),
                "replicas" => Json(new() { ["value"] = new JsonArray(new JsonObject
                {
                    ["name"] = parts[^2] + "-0", ["properties"] = new JsonObject { ["containers"] = new JsonArray(new JsonObject { ["started"] = Started }) }
                }) }),
                _ => Json(new() { ["properties"] = new JsonObject { ["eventStreamEndpoint"] = $"{Server}/subscriptions/1/resourceGroups/packboat-test/containerApps/{parts[^1]}/eventstream" } })
            });
        }
        var token = request.Headers.Authorization?.Parameter;
        Read.Enqueue((request.RequestUri, token));
        if (fails) return Task.FromResult(new HttpResponseMessage(failure));
        if (Read.Count(read => read.Token == token) > Expires) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        return Task.FromResult(Lines.TryGetValue(parts[^1] == "eventstream" ? parts[^2] : parts[^4], out var lines)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = Breaks ? new StreamContent(new Broken(lines)) : new StringContent(string.Join('\n', lines)) } : new(HttpStatusCode.NotFound));
    }

    private sealed class Broken(string[] lines) : MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"))
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            await base.ReadAsync(buffer, ct) is > 0 and var read ? read : throw new IOException("The connection was reset.");
    }

    private static HttpResponseMessage Json(JsonObject body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
