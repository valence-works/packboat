using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Packboat.Tests.Support;

/// <summary>Has every image and every tag, except the tag "missing". A tag stays the same image until a test pushes another one.</summary>
internal sealed class SimulatedDockerHub : HttpMessageHandler
{
    private readonly ConcurrentDictionary<string, int> pushes = new();
    private readonly ConcurrentDictionary<string, byte[]> contents = new();

    /// <summary>What the registry answers for a repository from now on, instead of the image. 0 is no answer at all, and OK is something else than an image.</summary>
    public ConcurrentDictionary<string, HttpStatusCode> Trouble { get; } = new();

    public void Push(string repository, string tag) => pushes.AddOrUpdate($"{repository}:{tag}", 1, (_, count) => count + 1);

    public string Digest(string repository, string tag) => Store(JsonSerializer.SerializeToUtf8Bytes(new
    {
        schemaVersion = 2, mediaType = "application/vnd.oci.image.manifest.v1+json", layers = Array.Empty<object>(),
        config = new
        {
            mediaType = "application/vnd.oci.image.config.v1+json",
            digest = Store(JsonSerializer.SerializeToUtf8Bytes(new { os = "linux", architecture = "amd64", author = $"{repository}:{tag}/{pushes.GetValueOrDefault($"{repository}:{tag}")}" }))
        }
    }));

    private string Store(byte[] content)
    {
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(content));
        contents[digest] = content;
        return digest;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // /v2/library/nginx/manifests/1 or /v2/library/nginx/blobs/sha256:…
        var parts = request.RequestUri!.AbsolutePath.Split('/');
        var (repository, reference) = (string.Join('/', parts[2..^2]), parts[^1]);
        if (Trouble.TryGetValue(repository, out var status))
            return status == 0 ? throw new TaskCanceledException("The request timed out.") : Answer(status, "{}"u8.ToArray());
        var digest = reference.StartsWith("sha256:", StringComparison.Ordinal) ? reference : reference == "missing" ? "" : Digest(repository, reference);
        if (!contents.TryGetValue(digest, out var content)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Answer(HttpStatusCode.OK, content);
    }

    private static Task<HttpResponseMessage> Answer(HttpStatusCode status, byte[] content)
    {
        var answer = new HttpResponseMessage(status) { Content = new ByteArrayContent(content) };
        answer.Content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.oci.image.manifest.v1+json");
        return Task.FromResult(answer);
    }
}
