using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

// Fail after the first image is readable. A retry must reuse it and commit the release last.
internal static class ApplicationReleaseChecks
{
    internal static async Task RunAsync()
    {
        var scratch = Directory.CreateTempSubdirectory();
        try
        {
            var output = scratch.CreateSubdirectory("output");
            const string type = "application/vnd.oci.image.manifest.v1+json";
            const string repo = "localhost:5000/test/app";
            static string Hash(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            var content = new Dictionary<string, byte[]>();
            ApplicationRelease.Image Archive(string name)
            {
                var bytes = Encoding.UTF8.GetBytes(name);
                var digest = Hash(bytes);
                var path = Path.Combine(output.FullName, name + ".oci.tar");
                using (var tar = new TarWriter(File.Create(path)))
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "blobs/sha256/" + digest[7..])
                        { DataStream = new MemoryStream(bytes) });
                content[digest] = bytes;
                return new(name, "linux/amd64", repo + "@" + digest, Hash(File.ReadAllBytes(path)));
            }
            var release = new ApplicationRelease(Guid.NewGuid(), "sample", "1", [], repo, [Archive("web"), Archive("worker")], []);
            var descriptor = "application"u8.ToArray();
            content[Hash(descriptor)] = descriptor;
            var prepared = new ApplicationRelease.Prepared(release, new(Hash(descriptor), type, descriptor), []);
            var tags = new Dictionary<string, string>();
            var fail = true;
            using var http = new HttpClient(new RoutingHandler(request =>
            {
                var reference = request.RequestUri!.Segments.Last();
                if (request.Method == HttpMethod.Put)
                {
                    if (fail && tags.Count == 1) return new(HttpStatusCode.ServiceUnavailable);
                    var bytes = request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    tags.Add(reference, Hash(bytes));
                    return new(HttpStatusCode.Created);
                }
                var digest = tags.GetValueOrDefault(reference, reference);
                if (!tags.ContainsValue(digest)) return new(HttpStatusCode.NotFound);
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content[digest]) };
                response.Content.Headers.ContentType = new(type);
                return response;
            }));
            var registry = new ContainerRegistryReleases.Connection(http, new Uri("http://" + repo + "/manifests/"), null);
            Task Push() => ApplicationRelease.PushAsync(prepared, scratch.FullName, registry, CancellationToken.None);
            try { await Push(); throw new Exception("Expected interrupted transfer."); }
            catch (HttpRequestException) { }
            if (tags.Count != 1 || tags.ContainsValue(prepared.Manifest.Digest)) throw new Exception("Partial release.");
            fail = false;
            await Push();
            await Push();
            if (tags.Count != 3 || tags.Last().Value != prepared.Manifest.Digest) throw new Exception("Release order or retry failed.");
            File.WriteAllText(Path.Combine(output.FullName, "worker.oci.tar"), "changed");
            try { await Push(); throw new Exception("Accepted a changed archive."); }
            catch (InvalidDataException) { }
        }
        finally { scratch.Delete(true); }
    }
}
