using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ServiceMetadataTests
{
    private static readonly ImageIdentity Pin = new("docker.io", "team/example", "sha256:" + new string('c', 64));
    private static readonly DeclaredSetting Secret = new("DB_PASSWORD", "Access", "string", Required: true, Secret: true);
    private static readonly DeclaredSetting Enabled = new("ENABLED", "Enabled", "boolean", Default: "true");
    private static readonly DeclaredSetting Count = new("COUNT", "Count", "integer", Default: "0");
    private static readonly ComposerCatalog.Image Image = new("Example", "example", Pin.Registry, Pin.Repository, Pin.Digest,
        [], [], Settings: [Secret, Enabled, Count]);

    [Fact]
    public void Describes_a_valid_image() =>
        Check(Image.Error() is null && Image.Describe(true) is { Origin: "Workspace descriptor", Settings.Length: 3 });

    [Fact]
    public void Fingerprint_changes_with_the_settings() =>
        Check(Image.Fingerprint() != (Image with { Settings = [Count] }).Fingerprint());

    [Fact]
    public void Rejects_invalid_setting_declarations()
    {
        Check(!(Secret with { Default = "leak" }).Valid() && !(Secret with { Type = "integer" }).Valid());
        Check((Image with { Settings = [Secret, Secret] }).Error() is not null);
        Check((Image with { Settings = [Enabled with { Default = "yes" }] }).Error() is not null);
    }

    [Fact]
    public void Accepts_only_values_of_the_declared_type() =>
        Check(!Count.Accepts("1.2") && !Count.Accepts("2147483648") && Count.Accepts("0") && Enabled.Accepts("false"));

    [Fact]
    public void Checks_settings_against_the_declaration()
    {
        var catalog = new ComposerCatalog("revision", [Image], 0);
        Check(catalog.CheckSettings(Pin, []) is not null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, false, "leak")]) is not null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, true)]) is null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, true), new(Enabled.Name, false, "false"), new(Count.Name, false, "0")]) is null);
        Check(catalog.CheckSettings(Pin, [new(Secret.Name, true), new(Enabled.Name, false, "yes")]) is not null);
    }

    [Fact]
    public void A_file_for_the_old_gallery_can_still_be_read()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var org = Guid.NewGuid();
            var file = JsonSerializer.SerializeToNode(new[] { Image }, ComposerCatalog.Format)!;
            file[0]!["gallery"] = new JsonObject { ["version"] = "1.0.0", ["profiles"] = new JsonArray() };
            File.WriteAllText(Path.Combine(folder.FullName, $"{org:N}.json"), file.ToJsonString());
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Composer:Directory"] = folder.FullName }).Build();
            Check(ComposerCatalog.Read(config, org).Images.Single().Fingerprint() == Image.Fingerprint());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void A_connection_to_a_service_that_speaks_something_else_is_refused()
    {
        var broker = Image with { Service = "broker", Repository = "team/broker", Settings = null, Offers = [new("AMQP", ["publish"], [], 5672)] };
        var cache = Image with { Service = "cache", Repository = "team/cache", Settings = null, Offers = [new("RESP2", ["read"], [], 6379)] };
        var program = Image with { Settings = null, Needs = [new("Events", "AMQP", "publish", [], "BROKER_HOST", "BROKER_PORT")] };
        var catalog = new ComposerCatalog("revision", [broker, cache, program], 0);
        Check(new[] { broker, cache, program }.All(image => image.Error() is null));
        Assert.Null(catalog.Check(Connected("broker", 5672), []));
        Assert.Contains("Requires AMQP", catalog.Check(Connected("cache", 6379), []));

        ContainerApplication Connected(string provider, int port) => new(Guid.NewGuid(), "Example", [Member(broker), Member(cache), Member(program)],
            Connections: [new("example", provider, "BROKER_HOST", "host", null), new("example", provider, "BROKER_PORT", "port", port)]);
        static OciArtifact Source(ComposerCatalog.Image image) =>
            new("", image.Registry, image.Repository, "1", image.Digest, image.Digest, "linux/amd64", "")
            {
                Container = new("unless-stopped", null, "", "", null, image.Service)
            };
        static ApplicationMember Member(ComposerCatalog.Image image) =>
            new(new(Guid.NewGuid(), null, 8080, null, Source(image), image.Service), true, true);
    }

    [Fact]
    public void Leaves_settings_of_an_unknown_image_to_the_user() =>
        Check(new ComposerCatalog("revision", [Image], 0)
            .CheckSettings(Pin with { Repository = "unknown" }, [new("MANUAL", false, "literal")]) is null);
}
