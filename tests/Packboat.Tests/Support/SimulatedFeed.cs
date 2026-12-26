using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace Packboat.Tests.Support;

/// <summary>A NuGet feed with the packages that a test pushed.</summary>
internal sealed class SimulatedFeed : HttpMessageHandler
{
    public const string Address = "https://feed.example/index.json";
    private readonly ConcurrentDictionary<string, byte[]> packages = new();

    public bool Broken { get; set; }

    public void Push(string id, string version, string content = "") => packages[$"/{id}/{version}/{id}.{version}.nupkg"] = Pack(id, version, content);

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

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Broken) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        var path = request.RequestUri!.AbsolutePath;
        var content = path == "/index.json"
            ? JsonSerializer.SerializeToUtf8Bytes(new { resources = new[] { new Dictionary<string, string> { ["@id"] = "https://feed.example/", ["@type"] = "PackageBaseAddress/3.0.0" } } })
            : packages.GetValueOrDefault(path);
        return Task.FromResult(content is null ? new(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
    }
}
