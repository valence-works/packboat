using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Registry;

/// <summary>Publishes two images and the release manifest to an in-memory registry that can fail after the first image.</summary>
public sealed class ApplicationReleaseTests : IDisposable
{
    private const string ManifestType = "application/vnd.oci.image.manifest.v1+json";
    private const string Repository = "localhost:5000/test/app";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory();
    private readonly DirectoryInfo _output;
    private readonly Dictionary<string, byte[]> _content = [];
    private readonly Dictionary<string, string> _tags = [];
    private readonly ApplicationRelease.Prepared _prepared;
    private readonly HttpClient _http;
    private bool _failAfterFirstImage;

    public ApplicationReleaseTests()
    {
        _output = _scratch.CreateSubdirectory("output");
        var release = new ApplicationRelease(Guid.NewGuid(), "sample", "1", [], Repository, [Archive("web"), Archive("worker")], []);
        var descriptor = "application"u8.ToArray();
        _content[Hash(descriptor)] = descriptor;
        _prepared = new(release, new(Hash(descriptor), ManifestType, descriptor), []);
        _http = new(new RoutingHandler(Respond));
    }

    public void Dispose()
    {
        _http.Dispose();
        _scratch.Delete(true);
    }

    [Fact]
    public async Task Retry_reuses_published_images_and_commits_the_release_last()
    {
        _failAfterFirstImage = true;
        await Assert.ThrowsAsync<HttpRequestException>(Push);
        Check(_tags.Count == 1 && !_tags.ContainsValue(_prepared.Manifest.Digest));
        _failAfterFirstImage = false;
        await Push();
        Check(_tags.Count == 3 && _tags.Last().Value == _prepared.Manifest.Digest);
    }

    [Fact]
    public async Task Publishing_twice_uploads_nothing_new()
    {
        await Push();
        await Push(); // Respond throws when a tag is written twice.
        Check(_tags.Count == 3);
    }

    [Fact]
    public async Task Rejects_an_archive_that_changed_after_publication()
    {
        await Push();
        File.WriteAllText(Path.Combine(_output.FullName, "worker.oci.tar"), "changed");
        await Assert.ThrowsAsync<InvalidDataException>(Push);
    }

    private Task Push() => ApplicationRelease.PushAsync(_prepared, _scratch.FullName,
        new ContainerRegistryReleases.Connection(_http, new Uri("http://" + Repository + "/manifests/"), null), CancellationToken.None);

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var reference = request.RequestUri!.Segments.Last();
        if (request.Method == HttpMethod.Put)
        {
            if (_failAfterFirstImage && _tags.Count == 1) return new(HttpStatusCode.ServiceUnavailable);
            _tags.Add(reference, Hash(request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult()));
            return new(HttpStatusCode.Created);
        }
        var digest = _tags.GetValueOrDefault(reference, reference);
        if (!_tags.ContainsValue(digest)) return new(HttpStatusCode.NotFound);
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_content[digest]) };
        response.Content.Headers.ContentType = new(ManifestType);
        return response;
    }

    private ApplicationRelease.Image Archive(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        var digest = Hash(bytes);
        var path = Path.Combine(_output.FullName, name + ".oci.tar");
        using (var tar = new TarWriter(File.Create(path)))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "blobs/sha256/" + digest[7..]) { DataStream = new MemoryStream(bytes) });
        _content[digest] = bytes;
        return new(name, "linux/amd64", Repository + "@" + digest, Hash(File.ReadAllBytes(path)));
    }

    private static string Hash(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
}
