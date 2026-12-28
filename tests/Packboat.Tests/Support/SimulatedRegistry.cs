using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace Packboat.Tests.Support;

/// <summary>A registry with image manifests and their tags.</summary>
internal sealed class SimulatedRegistry : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, string> manifests = new();

    public bool Broken { get; set; }

    /// <summary>Adds an image, and returns its digest.</summary>
    public string Push(string repository, string content)
    {
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        manifests[$"{repository}:{digest}"] = content;
        return digest;
    }

    public void Tag(string repository, string tag, string digest) => manifests[$"{repository}:{tag}"] = manifests[$"{repository}:{digest}"];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Broken) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/oauth2/token") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = "short-lived" }) });
        var parts = path["/v2/".Length..].Split("/manifests/");
        return Task.FromResult(manifests.TryGetValue($"{parts[0]}:{parts[1]}", out var content)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "application/vnd.oci.image.manifest.v1+json") }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
