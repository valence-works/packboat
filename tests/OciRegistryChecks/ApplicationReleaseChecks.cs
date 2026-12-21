using System.Formats.Tar;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
            CheckRequirements(release with { Images = [release.Images[0]] });
            var requirementsPath = Path.Combine(output.FullName, "application-requirements.json");
            var fileBytes = "requirements"u8.ToArray();
            var verified = JsonSerializer.SerializeToElement(new[] { new { requirementsSha256 = Hash(fileBytes) } });
            void RejectFile(JsonElement images)
            {
                try { ApplicationRelease.ReadRequirements(output.FullName, images); throw new Exception("Accepted unverified requirements."); }
                catch (InvalidDataException) { }
            }
            RejectFile(verified);
            File.WriteAllBytes(requirementsPath, fileBytes);
            if (!ApplicationRelease.ReadRequirements(output.FullName, verified)!.SequenceEqual(fileBytes))
                throw new Exception("Lost verified requirements.");
            RejectFile(JsonSerializer.SerializeToElement(new[] { new { id = "web" } }));
            File.AppendAllText(requirementsPath, "changed");
            RejectFile(verified);
            File.Delete(requirementsPath);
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

    private static void CheckRequirements(ApplicationRelease release)
    {
        var image = release.Images.Single();
        var digest = image.Reference.Split('@')[1];
        var target = new { image.Id, image.Platform, imageDigest = digest };
        var connection = new { id = "orders", type = "relational", provider = "postgresql", roles = new[] { "read-write" } };
        var one = new { target = image.Id, connection = connection.id, stage = "deployment", role = "read-write",
            connection.provider, connection.type, category = "persistence", consumer = "sample/orders" };
        var manifest = new { schema = "acs/application-requirements/pilot-1", application = release.Preset,
            targets = new[] { target }, connections = new[] { connection },
            requirements = new[] { one, one with { consumer = "sample/audit" } } };
        ReleaseRequirements Read(object value)
        {
            var json = JsonSerializer.SerializeToElement(value, PortalJson.Options);
            return ApplicationReleases.ReadBinding(json, "requirements-digest", release);
        }
        if (Read(manifest) is not { Connection: "orders", Consumers: ["sample/orders", "sample/audit"] })
            throw new Exception("Lost the shared connection.");
        void Reject(object invalid)
        {
            try { Read(invalid); throw new Exception("Accepted mismatched requirements."); }
            catch (InvalidDataException) { }
        }
        release = release with { Application = "sample/app" };
        Reject(manifest);
        manifest = manifest with { application = release.Application };
        _ = Read(manifest);
        Reject(manifest with { targets = [target with { imageDigest = "other" }] });
        Reject(manifest with { connections = [connection with { provider = "other" }] });
        Reject(manifest with { requirements = [one, one with { connection = "elsewhere" }] });
    }
}
