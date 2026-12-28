using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Packboat.Tests.Support;

/// <summary>A NuGet feed with the packages that a test pushed.</summary>
internal sealed class SimulatedFeed : HttpMessageHandler
{
    public const string Address = "https://feed.example/index.json";
    private readonly ConcurrentDictionary<string, byte[]> packages = new();

    private readonly ConcurrentDictionary<string, Held> held = new();

    public bool Broken { get; set; }

    /// <summary>What a registry here accepts. The feed is public.</summary>
    public string Password { get; set; } = "secret";

    /// <summary>Keeps everybody waiting who asks for this package, until the result is disposed.</summary>
    public Held Hold(string id, string version) => held[File(id, version)] = new();

    internal sealed class Held : IDisposable
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Reached => reached.Task;
        public void Dispose() => released.TrySetResult();
        internal Task PassAsync(CancellationToken ct) { reached.TrySetResult(); return released.Task.WaitAsync(ct); }
    }

    public void Push(string id, string version, string content = "", string address = Address) => packages[File(id, version, address)] = Pack(id, version, content);

    private static string File(string id, string version, string address = Address) => new Uri(new Uri(address), $"/{id}/{version}/{id}.{version}.nupkg").AbsoluteUri;

    /// <param name="content">Makes this another archive with the same version.</param>
    public static byte[] Pack(string id, string version, string content = "")
    {
        using var file = new MemoryStream();
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var manifest = new StreamWriter(archive.CreateEntry(id + ".nuspec").Open());
            manifest.Write($"""<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd"><metadata><id>{id}</id><version>{version}</version><authors>Acme</authors><description>{content}</description></metadata></package>""");
        }
        return file.ToArray();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Broken) return new(HttpStatusCode.BadGateway);
        var address = request.RequestUri!;
        if (address.AbsolutePath == "/oauth2/token")
            return new(Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!)).EndsWith(":" + Password, StringComparison.Ordinal) ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
        if (held.TryGetValue(address.AbsoluteUri, out var pause)) await pause.PassAsync(cancellationToken);
        var content = address.AbsolutePath == "/index.json"
            ? JsonSerializer.SerializeToUtf8Bytes(new { resources = new[] { new Dictionary<string, string> { ["@id"] = new Uri(address, "/").AbsoluteUri, ["@type"] = "PackageBaseAddress/3.0.0" } } })
            : packages.GetValueOrDefault(address.AbsoluteUri);
        return content is null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
    }
}
