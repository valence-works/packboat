using System.Security.Cryptography;
using System.Text.Json;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Registry;

public sealed class ReleaseRequirementsTests
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly ApplicationRelease Release = new(Guid.NewGuid(), "sample", "1", [], "localhost:5000/test/app",
        [new("web", "linux/amd64", "localhost:5000/test/app@" + Digest, Digest)], []);

    private static ReleaseRequirements Read(object manifest, ApplicationRelease release) => ApplicationReleases.ReadBinding(
        JsonSerializer.SerializeToElement(manifest, PortalJson.Options), "requirements-digest", release);

    [Fact]
    public void Binds_requirements_to_the_released_application_and_image()
    {
        var target = new { Id = "web", Platform = "linux/amd64", imageDigest = Digest };
        var connection = new { id = "orders", type = "relational", provider = "postgresql", roles = new[] { "read-write" } };
        var one = new { target = "web", connection = connection.id, stage = "deployment", role = "read-write",
            connection.provider, connection.type, category = "persistence", consumer = "sample/orders" };
        var manifest = new { schema = "acs/application-requirements/pilot-1", application = Release.Preset,
            targets = new[] { target }, connections = new[] { connection },
            requirements = new[] { one, one with { consumer = "sample/audit" } } };
        Check(Read(manifest, Release) is { Connection: "orders", Consumers: ["sample/orders", "sample/audit"] });

        var named = Release with { Application = "sample/app" };
        void Reject(object invalid) => Assert.Throws<InvalidDataException>(() => { Read(invalid, named); });
        Reject(manifest);
        manifest = manifest with { application = named.Application };
        Read(manifest, named);
        Reject(manifest with { targets = [target with { imageDigest = "other" }] });
        Reject(manifest with { connections = [connection with { provider = "other" }] });
        Reject(manifest with { requirements = [one, one with { connection = "elsewhere" }] });
    }

    [Fact]
    public void Reads_the_requirements_file_only_when_its_digest_was_verified()
    {
        var output = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(output.FullName, "application-requirements.json");
            var bytes = "requirements"u8.ToArray();
            var verified = JsonSerializer.SerializeToElement(new[] {
                new { requirementsSha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)) } });
            void Reject(JsonElement images) =>
                Assert.Throws<InvalidDataException>(() => { ApplicationRelease.ReadRequirements(output.FullName, images); });
            Reject(verified);
            File.WriteAllBytes(path, bytes);
            Check(ApplicationRelease.ReadRequirements(output.FullName, verified)!.SequenceEqual(bytes));
            Reject(JsonSerializer.SerializeToElement(new[] { new { id = "web" } }));
            File.AppendAllText(path, "changed");
            Reject(verified);
        }
        finally { output.Delete(true); }
    }
}
